using LLMClient.Core.Models;
using SQLite;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace LLMClient.Core.Persistence;

public enum AiAutomationMode { Suggest, AutoExecute }

/// <summary>One preference for the owner of this app's local, encrypted database.</summary>
public sealed class MemoryPolicy
{
    [PrimaryKey] public int Id { get; set; } = 1;
    public AiAutomationMode Mode { get; set; } = AiAutomationMode.Suggest;
    public bool AnalyzeReplies { get; set; }
}

public sealed record MemoryFields(string Key, string Value, string Category, string Tags, bool IsImportant);
public sealed record AddNote(MemoryFields Fields);
public sealed record ReviseNote(MemoryFields Fields);
public sealed record RemoveNote(string Key);
public union MemoryEdit(AddNote, ReviseNote, RemoveNote);

public sealed record QueuedChange(int Id);
public sealed record AppliedChange(int Id);
public sealed record ClosedChange(int Id);
public sealed record StaleChange;
public sealed record UnchangedMemory;
public union MemoryReply(QueuedChange, AppliedChange, ClosedChange, StaleChange, UnchangedMemory);

public sealed record MemoryReview(int Id, string Kind, string Key, string Previous, string Next,
    bool Pending, DateTime CreatedUtc);

public sealed class MemoryAudit
{
    [PrimaryKey, AutoIncrement] public int Id { get; set; }
    [Indexed] public int ChangeId { get; set; }
    public string Operation { get; set; } = "";
    public string Outcome { get; set; } = "";
    public AiAutomationMode Mode { get; set; }
    public DateTime AtUtc { get; set; }
}

internal sealed record NoteState(int Id, MemoryFields Fields, long Created, long Updated)
{
    public static NoteState Capture(Memory item) => new(item.Id,
        new(item.Key, item.Value, item.Category, item.Tags, item.IsImportant),
        item.CreatedAt.Ticks, item.UpdatedAt.Ticks);

    public Memory Restore() => new()
    {
        Id = Id, Key = Fields.Key, Value = Fields.Value, Category = Fields.Category, Tags = Fields.Tags,
        IsImportant = Fields.IsImportant, CreatedAt = new DateTime(Created), UpdatedAt = new DateTime(Updated)
    };
}

[JsonSerializable(typeof(NoteState))]
internal partial class MemoryJson : JsonSerializerContext { }

/// <summary>Review payloads live only while a suggestion or its undo is available.
/// Audit records keep the operation, outcome, mode and time without the note text.</summary>
public sealed class MemoryJournal(LocalDatabase store)
{
    [Table("MemoryChange")]
    private sealed class Change
    {
        public Change() { }
        [PrimaryKey, AutoIncrement] public int Id { get; set; }
        [Indexed] public string Key { get; set; } = "";
        public string Kind { get; set; } = "";
        public bool Pending { get; set; }
        public string Before { get; set; } = "";
        public string After { get; set; } = "";
        public AiAutomationMode Mode { get; set; }
        public DateTime AtUtc { get; set; }
    }

    public static void Migrate(SQLiteConnection db)
    {
        db.CreateTable<Memory>();
        // Earlier data can contain duplicate labels. Preserve those notes
        // and reject ambiguous automatic edits until the user resolves them.
        db.Execute("CREATE INDEX IF NOT EXISTS IX_Memory_Key ON Memory (Key)");
        db.CreateTable<MemoryPolicy>();
        db.CreateTable<Change>();
        db.CreateTable<MemoryAudit>();
    }

    public async Task<MemoryPolicy> ReadPolicyAsync()
    {
        using var access = await store.AcquireAsync();
        return await access.Connection.FindAsync<MemoryPolicy>(1) ?? new();
    }

    public async Task SetPolicyAsync(AiAutomationMode mode, bool analyze)
    {
        using var access = await store.AcquireAsync();
        await access.Connection.InsertOrReplaceAsync(new MemoryPolicy { Mode = mode, AnalyzeReplies = analyze });
    }

    public async Task<List<MemoryReview>> ReviewAsync()
    {
        using var access = await store.AcquireAsync();
        var rows = await access.Connection.Table<Change>().OrderByDescending(row => row.Id).ToListAsync();
        HashSet<string> latest = new(StringComparer.Ordinal);
        return rows.Where(row => row.Pending || latest.Add(row.Key)).ToList().ConvertAll(row =>
            new MemoryReview(row.Id, row.Kind, row.Key,
            Read(row.Before)?.Fields.Value ?? "", Read(row.After)?.Fields.Value ?? "",
            row.Pending, DateTime.SpecifyKind(row.AtUtc, DateTimeKind.Utc)));
    }

    public async Task<List<MemoryAudit>> AuditAsync(int limit = 50)
    {
        using var access = await store.AcquireAsync();
        return await access.Connection.Table<MemoryAudit>().OrderByDescending(row => row.Id)
            .Take(Math.Clamp(limit, 1, 200)).ToListAsync();
    }

    // Manual edits are committed against the note seen by the user. Release
    // obsolete undo payloads but retain the non-content audit trail.
    public Task<MemoryReply> SaveUserNoteAsync(MemoryFields input, Memory? original = null) =>
        TransactAsync(db =>
        {
            var key = original?.Key ?? input.Key.Trim();
            if (string.IsNullOrEmpty(key) || string.IsNullOrWhiteSpace(input.Value)) return new UnchangedMemory();
            var value = input with { Key = key, Value = input.Value.Trim() };
            var current = original is null ? Find(db, key) : FindById(db, original.Id);
            if (original is null ? current is not null : current != NoteState.Capture(original))
                return new StaleChange();
            if (current?.Fields == value) return new UnchangedMemory();
            var now = DateTime.Now.Ticks;
            var note = new NoteState(current?.Id ?? 0, value, current?.Created ?? now, now).Restore();
            if (current is null) db.Insert(note);
            else db.Update(note);
            ReleaseChanges(db, key);
            return new AppliedChange(note.Id);
        });

    public Task<MemoryReply> DeleteUserNoteAsync(Memory original) => TransactAsync(db =>
    {
        if (FindById(db, original.Id) != NoteState.Capture(original)) return new StaleChange();
        db.Delete<Memory>(original.Id);
        ReleaseChanges(db, original.Key);
        return new ClosedChange(original.Id);
    });

    private static void ReleaseChanges(SQLiteConnection db, string key)
    {
        foreach (var row in db.Table<Change>().Where(row => row.Key == key).ToList())
            Close(db, row, "Superseded");
    }

    public Task<MemoryReply> SubmitAsync(MemoryEdit edit, bool fromConversation = false) => TransactAsync(db =>
    {
        var policy = db.Find<MemoryPolicy>(1) ?? new();
        if (fromConversation && !policy.AnalyzeReplies) return new UnchangedMemory();
        var (operation, key, fields) = edit switch
        {
            AddNote create => ("Add", create.Fields.Key, create.Fields),
            ReviseNote update => ("Edit", update.Fields.Key, update.Fields),
            RemoveNote remove => ("Delete", remove.Key, (MemoryFields?)null)
        };
        key = key.Trim();
        if (fields is not null) fields = fields with { Key = key };
        if (Ambiguous(db, key)) return new StaleChange();
        if (key.Length == 0 || (fields is not null && string.IsNullOrWhiteSpace(fields.Value)))
            return new UnchangedMemory();
        var mode = policy.Mode == AiAutomationMode.AutoExecute ? AiAutomationMode.AutoExecute : AiAutomationMode.Suggest;
        if (db.Table<Change>().Count(x => x.Key == key && x.Pending) != 0) return new UnchangedMemory();
        var current = Find(db, key);
        if ((operation == "Add") != (current is null) || (current is not null && current.Fields == fields))
            return new UnchangedMemory();

        var now = DateTime.Now.Ticks;
        var next = fields is null ? null : new NoteState(current?.Id ?? 0, fields,
            current?.Created ?? now, now);
        var row = new Change
        {
            Key = key, Kind = operation, Mode = mode, Pending = true,
            Before = Write(current), After = Write(next), AtUtc = DateTime.UtcNow
        };
        db.Insert(row);
        if (mode == AiAutomationMode.AutoExecute) return Apply(db, row);
        Log(db, row, "Suggested");
        return new QueuedChange(row.Id);
    });

    public Task<MemoryReply> AcceptAsync(int id) => TransactAsync(db =>
        db.Find<Change>(id) is { Pending: true } row ? Apply(db, row) : new StaleChange());

    public Task<MemoryReply> DismissAsync(int id) => TransactAsync(db =>
        db.Find<Change>(id) is { Pending: true } row ? Close(db, row, "Dismissed") : new StaleChange());

    public Task<MemoryReply> UndoAsync(int id) => TransactAsync(db =>
    {
        if (db.Find<Change>(id) is not { Pending: false } row) return new StaleChange();
        var after = Read(row.After);
        if (db.ExecuteScalar<int>("SELECT EXISTS(SELECT 1 FROM MemoryChange WHERE Key = ? AND Pending = 0 AND Id > ?)",
                row.Key, row.Id) != 0)
        {
            // Ordered undo is still possible after the newer action is undone.
            Log(db, row, "Conflict");
            return new StaleChange();
        }
        if (Ambiguous(db, row.Key) || Find(db, row.Key) != after) return Conflict(db, row);
        var before = Read(row.Before);
        if (before is null && after is not null)
            db.Delete<Memory>(after.Id);
        else if (before is not null && after is not null)
            db.Update(before.Restore());
        else if (before is not null)
        {
            if (db.Find<Memory>(before.Id) is not null) return Conflict(db, row);
            // SQLite-net normally omits the autoincrement column on insert.
            // Retain the identity so earlier revisions may be undone in order.
            var note = before.Restore();
            db.Execute("""
                INSERT INTO Memory (Id, Key, Value, Category, Tags, IsImportant, CreatedAt, UpdatedAt)
                VALUES (?, ?, ?, ?, ?, ?, ?, ?)
                """, note.Id, note.Key, note.Value, note.Category, note.Tags, note.IsImportant, note.CreatedAt, note.UpdatedAt);
        }
        return Close(db, row, "Undone");
    });

    private static MemoryReply Apply(SQLiteConnection db, Change row)
    {
        var current = Find(db, row.Key);
        if (Ambiguous(db, row.Key) || current != Read(row.Before)) return Conflict(db, row);
        var after = Read(row.After);
        if (after is null && current is not null)
            db.Delete<Memory>(current.Id);
        else if (after is not null)
        {
            var note = after.Restore();
            note.UpdatedAt = DateTime.Now;
            if (current is null)
            {
                note.CreatedAt = note.UpdatedAt;
                db.Insert(note);
            }
            else db.Update(note);
            row.After = Write(NoteState.Capture(note));
        }
        row.Pending = false;
        db.Update(row);
        Log(db, row, "Applied");
        return new AppliedChange(row.Id);
    }

    private static MemoryReply Conflict(SQLiteConnection db, Change row)
    {
        Close(db, row, "Conflict");
        return new StaleChange();
    }

    private static MemoryReply Close(SQLiteConnection db, Change row, string action)
    {
        db.Delete(row);
        Log(db, row, action);
        return new ClosedChange(row.Id);
    }

    private static bool Ambiguous(SQLiteConnection db, string key) =>
        db.ExecuteScalar<int>("SELECT EXISTS(SELECT 1 FROM Memory WHERE Key = ? LIMIT 1 OFFSET 1)", key) != 0;

    private static NoteState? FindById(SQLiteConnection db, int id) =>
        db.Find<Memory>(id) is { } note ? NoteState.Capture(note) : null;

    private static NoteState? Find(SQLiteConnection db, string key) =>
        db.Table<Memory>().FirstOrDefault(m => m.Key == key) is { } note ? NoteState.Capture(note) : null;

    private static void Log(SQLiteConnection db, Change row, string outcome) =>
        db.Insert(new MemoryAudit
        {
            ChangeId = row.Id, Operation = row.Kind, Outcome = outcome, Mode = row.Mode, AtUtc = DateTime.UtcNow
        });

    private static string Write(NoteState? state) =>
        state is null ? "" : JsonSerializer.Serialize(state, MemoryJson.Default.NoteState);

    private static NoteState? Read(string json) =>
        json.Length == 0 ? null : JsonSerializer.Deserialize(json, MemoryJson.Default.NoteState)
            ?? throw new InvalidDataException("This change cannot be restored.");

    private async Task<MemoryReply> TransactAsync(Func<SQLiteConnection, MemoryReply> operation)
    {
        using var access = await store.AcquireAsync();
        MemoryReply result = new StaleChange();
        await access.Connection.RunInTransactionAsync(db => result = operation(db));
        return result;
    }
}
