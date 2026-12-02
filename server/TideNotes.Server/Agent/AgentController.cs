using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Tide.Asgard.AspNetCore.Authentication.TokenExchange;
using TideNotes.Server.Notes;

namespace TideNotes.Server.Agent;

public sealed record AgentRequest(string Message);

[Authorize]
[ApiController]
[Route("api/agent")]
public sealed class AgentController(NotesAgent agent, NoteService notes) : ControllerBase
{
    private const int MaxMessageLength = 4_000;

    /// <summary>One chat turn. The agent may search, read or create notes on the caller's behalf.</summary>
    [HttpPost]
    [RequireExchangeApproval(ApprovalRequirement.TideEnabled)]
    public async Task<IActionResult> Ask(AgentRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Message) || request.Message.Length > MaxMessageLength)
            return BadRequest(new { message = $"message must be 1-{MaxMessageLength} characters." });

        if (await notes.EnsureReadyAsync() is { } pending) return Accepted(new { message = pending });

        var owner = User.FindFirst("sub")?.Value ?? User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value ?? throw new UnauthorizedAccessException("Token has no sub claim.");
        var reply = await agent.RunAsync(owner, request.Message, ct);
        return Ok(new { reply });
    }
}
