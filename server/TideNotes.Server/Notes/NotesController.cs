using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Tide.Asgard.AspNetCore.Authentication.TokenExchange;

namespace TideNotes.Server.Notes;

public sealed record NoteInput(string Title, string Body);

/// <summary>
/// REST API for notes. Actions that lock or unlock carry [RequireExchangeApproval(TideEnabled)]: the
/// browser must have delegated to this backend, signed with its Tide session key. Until then Asgard
/// answers 401 and tidecloak-js signs the approval and retries.
/// </summary>
[Authorize]
[ApiController]
[Route("api/notes")]
public sealed class NotesController(NoteService notes) : ControllerBase
{
    private string OwnerId => User.FindFirst("sub")?.Value ?? User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value
        ?? throw new UnauthorizedAccessException("Token has no sub claim.");

    [HttpGet]
    [RequireExchangeApproval(ApprovalRequirement.TideEnabled)]
    public async Task<IActionResult> List()
    {
        if (await notes.EnsureReadyAsync() is { } pending) return Accepted(new { message = pending });
        return Ok(await notes.ListAsync(OwnerId));
    }

    [HttpPost]
    [RequireExchangeApproval(ApprovalRequirement.TideEnabled)]
    public async Task<IActionResult> Create(NoteInput input)
    {
        if (await notes.EnsureReadyAsync() is { } pending) return Accepted(new { message = pending });
        try { return Ok(await notes.CreateAsync(OwnerId, input.Title, input.Body)); }
        catch (ArgumentException ex) { return BadRequest(new { message = ex.Message }); }
    }

    [HttpPut("{id}")]
    [RequireExchangeApproval(ApprovalRequirement.TideEnabled)]
    public async Task<IActionResult> Update(string id, NoteInput input)
    {
        if (await notes.EnsureReadyAsync() is { } pending) return Accepted(new { message = pending });
        try
        {
            var updated = await notes.UpdateAsync(OwnerId, id, input.Title, input.Body);
            return updated is null ? NotFound() : Ok(updated);
        }
        catch (ArgumentException ex) { return BadRequest(new { message = ex.Message }); }
    }

    [HttpDelete("{id}")]
    public async Task<IActionResult> Delete(string id)
    {
        return await notes.DeleteAsync(OwnerId, id) ? NoContent() : NotFound();
    }
}
