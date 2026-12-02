using System.Text.Json;

namespace TideNotes.Server.Notes;

/// <summary>A note as the signed-in owner sees it: decrypted by Tide for this request only.</summary>
public sealed record NoteDto(string Id, string Title, string Body, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);

/// <summary>
/// The only place that combines storage and crypto. Every method takes the owner id from the verified
/// token, never from the request body or from the AI agent's tool input.
/// </summary>
public sealed class NoteService(NoteStore store, TideNoteCrypto crypto)
{
    public const int MaxTitleLength = 200;
    public const int MaxBodyLength = 20_000;
    public const int MaxListSize = 200; // one Tide unlock call per list, capped to keep it bounded

    private sealed record Payload(string Title, string Body);

    /// <summary>Null when locking works; otherwise a message saying why it does not yet (policy approval).</summary>
    public Task<string?> EnsureReadyAsync() => crypto.EnsurePolicyAsync();

    public async Task<List<NoteDto>> ListAsync(string ownerId)
    {
        var stored = await store.ForOwnerAsync(ownerId);
        if (stored.Count > MaxListSize) stored = stored.Take(MaxListSize).ToList();
        return await DecryptAsync(stored);
    }

    public async Task<NoteDto?> GetAsync(string ownerId, string id)
    {
        var stored = await store.GetAsync(ownerId, id);
        if (stored is null) return null;
        return (await DecryptAsync([stored])).FirstOrDefault();
    }

    public async Task<List<NoteDto>> SearchAsync(string ownerId, string query)
    {
        if (string.IsNullOrWhiteSpace(query) || query.Length > 200)
            throw new ArgumentException("query must be 1-200 characters.");

        var all = await ListAsync(ownerId);
        return all
            .Where(n => n.Title.Contains(query, StringComparison.OrdinalIgnoreCase)
                     || n.Body.Contains(query, StringComparison.OrdinalIgnoreCase))
            .Take(10)
            .ToList();
    }

    public async Task<NoteDto> CreateAsync(string ownerId, string title, string body)
    {
        Validate(title, body);
        var now = DateTimeOffset.UtcNow;
        var cipher = await crypto.LockAsync(Serialize(title, body));
        var stored = new StoredNote(Guid.NewGuid().ToString("N"), ownerId, Convert.ToBase64String(cipher), now, now);
        await store.UpsertAsync(stored);
        return new NoteDto(stored.Id, title, body, now, now);
    }

    public async Task<NoteDto?> UpdateAsync(string ownerId, string id, string title, string body)
    {
        Validate(title, body);
        var existing = await store.GetAsync(ownerId, id);
        if (existing is null) return null;

        var cipher = await crypto.LockAsync(Serialize(title, body));
        var updated = existing with { Cipher = Convert.ToBase64String(cipher), UpdatedAt = DateTimeOffset.UtcNow };
        await store.UpsertAsync(updated);
        return new NoteDto(updated.Id, title, body, updated.CreatedAt, updated.UpdatedAt);
    }

    public Task<bool> DeleteAsync(string ownerId, string id) => store.DeleteAsync(ownerId, id);

    private async Task<List<NoteDto>> DecryptAsync(IReadOnlyList<StoredNote> stored)
    {
        if (stored.Count == 0) return [];

        var items = stored.Select(n => (n.Id, Convert.FromBase64String(n.Cipher))).ToList();
        var plaintexts = await crypto.UnlockAsync(items);

        return stored.Select(n =>
        {
            var payload = JsonSerializer.Deserialize<Payload>(plaintexts[n.Id])!;
            return new NoteDto(n.Id, payload.Title, payload.Body, n.CreatedAt, n.UpdatedAt);
        }).ToList();
    }

    private static string Serialize(string title, string body) => JsonSerializer.Serialize(new Payload(title, body));

    private static void Validate(string title, string body)
    {
        if (string.IsNullOrWhiteSpace(title) || title.Length > MaxTitleLength)
            throw new ArgumentException($"title must be 1-{MaxTitleLength} characters.");
        if (body is null || body.Length > MaxBodyLength)
            throw new ArgumentException($"body must be at most {MaxBodyLength} characters.");
    }
}
