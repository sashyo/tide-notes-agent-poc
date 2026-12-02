using System.Text.Json;
using TideNotes.Server.Notes;

namespace TideNotes.Server.Agent;

/// <summary>
/// The agent's tools. Each one runs as the signed-in owner. The owner id is passed in by the server and is
/// never read from the model's output, so the model cannot reach another user's notes.
/// There is deliberately no delete or export tool: the agent can read and add, not destroy.
/// </summary>
public sealed class NoteTools(NoteService notes)
{
    public List<OllamaTool> Definitions { get; } =
    [
        Make("search_notes",
            "Search the user's notes by text in the title or body. Returns up to 10 matches as JSON with id, title and body.",
            new { query = new { type = "string", maxLength = NoteService.MaxTitleLength, description = "Text to look for" } },
            "query"),
        Make("read_note",
            "Read one of the user's notes by id. Use an id returned by search_notes.",
            new { id = new { type = "string", description = "Note id" } },
            "id"),
        Make("create_note",
            "Create a new note for the user. Use only when the user asks to save or write a note.",
            new
            {
                title = new { type = "string", maxLength = NoteService.MaxTitleLength },
                body = new { type = "string", maxLength = NoteService.MaxBodyLength },
            },
            "title", "body"),
    ];

    /// <summary>Runs one tool call. Returns the result text and whether it is an error the model should see.</summary>
    public async Task<(string Content, bool IsError)> InvokeAsync(string ownerId, string name, JsonElement input)
    {
        try
        {
            switch (name)
            {
                case "search_notes":
                {
                    var hits = await notes.SearchAsync(ownerId, Required(input, "query"));
                    return (hits.Count == 0 ? "[]" : JsonSerializer.Serialize(hits), false);
                }
                case "read_note":
                {
                    var note = await notes.GetAsync(ownerId, Required(input, "id"));
                    return note is null ? ("No note with that id.", true) : (JsonSerializer.Serialize(note), false);
                }
                case "create_note":
                {
                    var created = await notes.CreateAsync(ownerId, Required(input, "title"), Required(input, "body", allowEmpty: true));
                    return (JsonSerializer.Serialize(created), false);
                }
                default:
                    return ($"Unknown tool '{name}'.", true);
            }
        }
        catch (ArgumentException ex)
        {
            // bad input from the model: report it back so it can correct the call. Crypto and auth errors are not caught here.
            return (ex.Message, true);
        }
    }

    private static string Required(JsonElement input, string property, bool allowEmpty = false)
    {
        if (input.ValueKind != JsonValueKind.Object || !input.TryGetProperty(property, out var value) || value.ValueKind != JsonValueKind.String)
            throw new ArgumentException($"'{property}' must be a string.");
        var text = value.GetString() ?? string.Empty;
        if (!allowEmpty && string.IsNullOrWhiteSpace(text))
            throw new ArgumentException($"'{property}' must not be empty.");
        return text;
    }

    private static OllamaTool Make(string name, string description, object properties, params string[] required)
    {
        var parameters = JsonSerializer.SerializeToElement(new { type = "object", properties, required });
        return new OllamaTool(new OllamaFunction(name, description, parameters));
    }
}
