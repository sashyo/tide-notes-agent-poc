using System.Text;
using Ork.Models;
using Tide.Asgard.AspNetCore.Authentication;
using Tide.Asgard.AspNetCore.Authentication.TokenExchange;
using Microsoft.Extensions.Logging;
using Tide.Asgard.Core.PolicyHelpers;

namespace TideNotes.Server.Notes;

/// <summary>The policy notes are locked under, plus the mutable state for adding it to TideCloak once.</summary>
public sealed class NotesPolicy(string id, ReadOnlyMemory<byte> data)
{
    public string Id { get; } = id;
    public ReadOnlyMemory<byte> Data { get; } = data;
    public bool Ready { get; set; }
    public string? PendingChangeRequestId { get; set; }
    public SemaphoreSlim Gate { get; } = new(1, 1);
}

/// <summary>
/// Locks and unlocks note text with Tide. The Tide network does the cryptography: this class never
/// holds a key. It sends the caller's delegated token along, so the policy is checked against the
/// caller's realm roles on every call.
/// </summary>
public sealed class TideNoteCrypto(IAspAsgardService asgard, TidecloakPolicyProvider policies, NotesPolicy policy, ILogger<TideNoteCrypto> log)
{
    /// <summary>Tag on every note. The policy maps it to _tide_note.encrypt / _tide_note.decrypt.</summary>
    public const string Tag = "note";
    private const string ItemId = "note";

    /// <summary>
    /// Adds the policy to TideCloak the first time it is needed. Returns null when locking works, or a
    /// message when TideCloak is still waiting for an admin to approve the policy change request.
    /// </summary>
    public async Task<string?> EnsurePolicyAsync()
    {
        if (policy.Ready) return null;

        await policy.Gate.WaitAsync();
        try
        {
            if (policy.Ready) return null;

            // the provider reaches TideCloak as this backend, acting for the caller
            policies.SetAuthentication(await asgard.ExchangeContextTokenForApplicationToken());
            if (await policies.GetPolicy(policy.Id) is not null)
            {
                policy.Ready = true;
                return null;
            }

            policy.PendingChangeRequestId ??= await policies.AddPolicyWithChangeRequest(policy.Id, policy.Data);
            if (policy.PendingChangeRequestId is null)
            {
                policy.Ready = true; // QEA disabled: the policy is live at once
                return null;
            }
            return $"Policy {policy.Id} is awaiting approval - change request {policy.PendingChangeRequestId}. Try again once an admin has approved it.";
        }
        finally
        {
            policy.Gate.Release();
        }
    }

    public async Task<byte[]> LockAsync(string plaintext)
    {
        var options = new LockOptions().AddItemToLock(new ItemToLock
        {
            ItemId = ItemId,
            Tags = [Tag],
            Data = Encoding.UTF8.GetBytes(plaintext),
        });

        var response = await asgard.CreateLockContext().UsePolicy(policy.Id).Lock(options);
        log.LogInformation("TIDE LOCK: 1 item encrypted under policy {Policy}; ciphertext {Bytes} bytes", policy.Id, response.GetLockedItemById(ItemId).Cipher.Length);
        return response.GetLockedItemById(ItemId).Cipher.ToArray();
    }

    /// <summary>
    /// Unlocks many ciphers in one Tide call. Each item's id is the caller's key for it in the result.
    /// </summary>
    public async Task<Dictionary<string, string>> UnlockAsync(IReadOnlyList<(string Id, byte[] Cipher)> items)
    {
        var result = new Dictionary<string, string>();
        if (items.Count == 0) return result;

        var options = new UnlockOptions();
        foreach (var (id, cipher) in items)
        {
            options.AddItemToUnlock(new ItemToUnlock { ItemId = id, Tags = [Tag], Data = cipher });
        }

        var response = await asgard.CreateLockContext().UsePolicy(policy.Id).Unlock(options);
        log.LogInformation("TIDE UNLOCK: {Count} item(s) decrypted by Tide under policy {Policy}: {Ids}", items.Count, policy.Id, string.Join(",", items.Select(i => i.Id)));
        foreach (var (id, _) in items)
        {
            result[id] = Encoding.UTF8.GetString(response.GetUnlockedItemById(id).PlainText.Span);
        }
        return result;
    }
}
