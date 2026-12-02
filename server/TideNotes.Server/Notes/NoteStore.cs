using System.Text.Json;

namespace TideNotes.Server.Notes;

/// <summary>What is stored: ciphertext and an owner id. No titles, no bodies.</summary>
public sealed record StoredNote(string Id, string OwnerId, string Cipher, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);

/// <summary>
/// JSON-file store for ciphertext. A demo store: one process, one file, rewritten on each change.
/// Replace with a database for production. Every query takes the owner id, so one user never sees another's rows.
/// </summary>
public sealed class NoteStore
{
    private readonly string _path;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private List<StoredNote> _notes;

    public NoteStore(IConfiguration configuration, IHostEnvironment environment)
    {
        _path = Path.GetFullPath(configuration["Notes:DataFile"] ?? "data/notes.json", environment.ContentRootPath);
        _notes = File.Exists(_path)
            ? JsonSerializer.Deserialize<List<StoredNote>>(File.ReadAllText(_path)) ?? []
            : [];
    }

    public async Task<List<StoredNote>> ForOwnerAsync(string ownerId)
    {
        await _gate.WaitAsync();
        try { return _notes.Where(n => n.OwnerId == ownerId).OrderBy(n => n.CreatedAt).ToList(); }
        finally { _gate.Release(); }
    }

    public async Task<StoredNote?> GetAsync(string ownerId, string id)
    {
        await _gate.WaitAsync();
        try { return _notes.FirstOrDefault(n => n.Id == id && n.OwnerId == ownerId); }
        finally { _gate.Release(); }
    }

    /// <summary>Inserts or replaces a note. The caller must have set OwnerId from the verified token.</summary>
    public async Task UpsertAsync(StoredNote note)
    {
        await _gate.WaitAsync();
        try
        {
            _notes.RemoveAll(n => n.Id == note.Id && n.OwnerId == note.OwnerId);
            _notes.Add(note);
            Persist();
        }
        finally { _gate.Release(); }
    }

    public async Task<bool> DeleteAsync(string ownerId, string id)
    {
        await _gate.WaitAsync();
        try
        {
            var removed = _notes.RemoveAll(n => n.Id == id && n.OwnerId == ownerId) > 0;
            if (removed) Persist();
            return removed;
        }
        finally { _gate.Release(); }
    }

    private void Persist()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var temp = _path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(_notes));
        File.Move(temp, _path, overwrite: true);
    }
}
