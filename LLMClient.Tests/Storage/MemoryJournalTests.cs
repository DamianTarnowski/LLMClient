using LLMClient.Core.Models;
using LLMClient.Core.Persistence;
using NUnit.Framework;
using SQLite;

namespace LLMClient.Tests.Storage;

[TestFixture]
public sealed class MemoryJournalTests : StorageFixture
{
    private static readonly MemoryFields City = new("city", "Łódź", "travel", "map", true);
    private LocalDatabase Open() => new(DatabasePath, Resolve, MemoryJournal.Migrate);

    private static int Queued(MemoryReply result) =>
        result is QueuedChange queued ? queued.Id : throw new AssertionException("Expected a suggestion.");

    private static int Applied(MemoryReply result) =>
        result is AppliedChange saved ? saved.Id : throw new AssertionException("Expected an applied change.");

    [Test]
    public async Task PrivateNotesRemainUnchangedUntilTheSuggestionIsAccepted()
    {
        int id;
        await using (var first = Open())
        {
            var journal = new MemoryJournal(first);
            var policy = await journal.ReadPolicyAsync();
            Assert.That(policy.AnalyzeReplies, Is.False);
            Assert.That(policy.Mode, Is.EqualTo(AiAutomationMode.Suggest));
            Assert.That(await journal.SubmitAsync(new AddNote(City), true) is UnchangedMemory, Is.True);
            await journal.SetPolicyAsync(AiAutomationMode.Suggest, true);
            id = Queued(await journal.SubmitAsync(new AddNote(City), true));
            Assert.That(await journal.SubmitAsync(new AddNote(City), true) is UnchangedMemory, Is.True);
            using var access = await first.AcquireAsync();
            Assert.That(await access.Connection.Table<Memory>().CountAsync(), Is.Zero);
        }

        await using var reopened = Open();
        using var lease = await reopened.AcquireAsync();
        var next = new MemoryJournal(reopened);
        var review = (await next.ReviewAsync()).Single();
        Assert.That(review.Next, Is.EqualTo(City.Value));
        Assert.That(review.Pending, Is.True);
        Assert.That(Applied(await next.AcceptAsync(id)), Is.EqualTo(id));
        Assert.That(await next.AcceptAsync(id) is StaleChange, Is.True);
        Assert.That((await lease.Connection.Table<Memory>().FirstAsync()).Value, Is.EqualTo(City.Value));
        Assert.That(await next.UndoAsync(id) is ClosedChange, Is.True);
        Assert.That(await next.UndoAsync(id) is StaleChange, Is.True);
        Assert.That(await lease.Connection.Table<Memory>().CountAsync(), Is.Zero);
        Assert.That(await next.ReviewAsync(), Is.Empty);
        var audit = await next.AuditAsync();
        Assert.That(audit.Select(row => row.Outcome), Is.EqualTo(new[] { "Undone", "Applied", "Suggested" }));
        Assert.That(audit.All(row => row.ChangeId == id && row.Mode == AiAutomationMode.Suggest), Is.True);
    }

    [Test]
    public async Task AutomaticChangesCanBeUndoneInReverseOrderAcrossRestarts()
    {
        int added, updated, removed, originalId;
        await using (var store = Open())
        {
            using var access = await store.AcquireAsync();
            var journal = new MemoryJournal(store);
            await journal.SetPolicyAsync(AiAutomationMode.AutoExecute, true);
            added = Applied(await journal.SubmitAsync(new AddNote(City), true));
            originalId = (await access.Connection.Table<Memory>().FirstAsync()).Id;
            updated = Applied(await journal.SubmitAsync(new ReviseNote(City with { Value = "Kraków", IsImportant = false })));
            Assert.That(await journal.UndoAsync(added) is StaleChange, Is.True);
            removed = Applied(await journal.SubmitAsync(new RemoveNote(City.Key)));
            Assert.That(await access.Connection.Table<Memory>().CountAsync(), Is.Zero);
        }

        await using var reopened = Open();
        using var lease = await reopened.AcquireAsync();
        var next = new MemoryJournal(reopened);
        Assert.That((await next.ReadPolicyAsync()).Mode, Is.EqualTo(AiAutomationMode.AutoExecute));
        Assert.That(await next.UndoAsync(removed) is ClosedChange, Is.True);
        var intermediate = await lease.Connection.Table<Memory>().FirstAsync();
        Assert.That(intermediate.Id, Is.EqualTo(originalId));
        Assert.That(intermediate.Value, Is.EqualTo("Kraków"));
        Assert.That(intermediate.IsImportant, Is.False);
        Assert.That(await next.UndoAsync(updated) is ClosedChange, Is.True);
        var original = await lease.Connection.Table<Memory>().FirstAsync();
        Assert.That(original.IsImportant, Is.True);
        Assert.That(original.Value, Is.EqualTo(City.Value));
        Assert.That(original.Tags, Is.EqualTo(City.Tags));
        Assert.That(await next.UndoAsync(added) is ClosedChange, Is.True);
        Assert.That(await lease.Connection.Table<Memory>().CountAsync(), Is.Zero);
        Assert.That(await next.AuditAsync(), Has.Count.EqualTo(7));
    }

    [Test]
    public async Task DismissAndSwitchingModesNeverApprovePendingWork()
    {
        await using var store = Open();
        var journal = new MemoryJournal(store);
        var first = Queued(await journal.SubmitAsync(new AddNote(City)));
        await journal.SetPolicyAsync(AiAutomationMode.AutoExecute, true);
        Assert.That((await journal.ReviewAsync()).Single().Pending, Is.True);
        Assert.That(await journal.DismissAsync(first) is ClosedChange, Is.True);
        Assert.That(await journal.AcceptAsync(first) is StaleChange, Is.True);
        Assert.That(await journal.ReviewAsync(), Is.Empty);
        Assert.That((await journal.AuditAsync()).First().Outcome, Is.EqualTo("Dismissed"));
        using var access = await store.AcquireAsync();
        Assert.That(await access.Connection.Table<Memory>().CountAsync(), Is.Zero);
    }

    [Test]
    public async Task AnInterveningManualEditCannotBeOverwrittenByAcceptOrUndo()
    {
        await using var store = Open();
        var journal = new MemoryJournal(store);
        await journal.SetPolicyAsync(AiAutomationMode.AutoExecute, false);
        var first = Applied(await journal.SubmitAsync(new AddNote(City)));
        await journal.SetPolicyAsync(AiAutomationMode.Suggest, false);
        var second = Queued(await journal.SubmitAsync(new RemoveNote(City.Key)));
        using var access = await store.AcquireAsync();
        var db = access.Connection;
        var note = await db.Table<Memory>().FirstAsync();
        note.Value = "Warszawa";
        await db.UpdateAsync(note);
        Assert.That(await journal.AcceptAsync(second) is StaleChange, Is.True);
        Assert.That(await journal.UndoAsync(first) is StaleChange, Is.True);
        Assert.That((await db.Table<Memory>().FirstAsync()).Value, Is.EqualTo("Warszawa"));
        Assert.That((await journal.AuditAsync()).Count(entry => entry.Outcome == "Conflict"), Is.EqualTo(2));
        Assert.That(await journal.ReviewAsync(), Is.Empty);
        Assert.That(await journal.SubmitAsync(new ReviseNote(City)) is QueuedChange, Is.True);
    }

    [Test]
    public async Task MissingAuditRollsBackBothTheChangeAndItsPayload()
    {
        await using var store = Open();
        var journal = new MemoryJournal(store);
        await journal.SetPolicyAsync(AiAutomationMode.AutoExecute, true);
        using var access = await store.AcquireAsync();
        var db = access.Connection;
        await db.ExecuteAsync("""
            CREATE TEMP TRIGGER StopLog BEFORE INSERT ON MemoryAudit
            BEGIN SELECT RAISE(ABORT, 'no room for audit'); END
            """);
        Assert.ThrowsAsync<SQLiteException>(async () => await journal.SubmitAsync(new AddNote(City)));
        Assert.That(await db.Table<Memory>().CountAsync(), Is.Zero);
        Assert.That(await journal.ReviewAsync(), Is.Empty);
        Assert.That(await journal.AuditAsync(), Is.Empty);
    }

    [Test]
    public async Task ConcurrentDuplicateSuggestionsAndAcceptanceProduceOneRow()
    {
        await using var store = Open();
        var journal = new MemoryJournal(store);
        var attempts = await Task.WhenAll(Enumerable.Range(0, 8)
            .Select(_ => journal.SubmitAsync(new AddNote(City))));
        Assert.That(attempts.Count(r => r is QueuedChange), Is.EqualTo(1));
        var review = (await journal.ReviewAsync()).Single();
        var results = await Task.WhenAll(journal.AcceptAsync(review.Id), journal.AcceptAsync(review.Id));
        Assert.That(results.Count(r => r is AppliedChange), Is.EqualTo(1));
        using var access = await store.AcquireAsync();
        Assert.That(await access.Connection.Table<Memory>().CountAsync(), Is.EqualTo(1));
        Assert.That(await journal.AuditAsync(), Has.Count.EqualTo(2));
    }

    [Test]
    public async Task EarlierDeletionsStayBlockedUntilTheLatestRevisionIsUndone()
    {
        await using var store = Open();
        var journal = new MemoryJournal(store);
        await journal.SetPolicyAsync(AiAutomationMode.AutoExecute, true);
        await journal.SubmitAsync(new AddNote(City));
        var old = Applied(await journal.SubmitAsync(new RemoveNote(City.Key)));
        var added = Applied(await journal.SubmitAsync(new AddNote(City with { Value = "Gdańsk" })));
        var latest = Applied(await journal.SubmitAsync(new RemoveNote(City.Key)));
        Assert.That(await journal.UndoAsync(old) is StaleChange, Is.True);
        Assert.That((await journal.ReviewAsync()).Single().Id, Is.EqualTo(latest));
        Assert.That(await journal.UndoAsync(latest) is ClosedChange, Is.True);
        Assert.That(await journal.UndoAsync(added) is ClosedChange, Is.True);
        Assert.That(await journal.UndoAsync(old) is ClosedChange, Is.True);
        using var access = await store.AcquireAsync();
        Assert.That((await access.Connection.Table<Memory>().FirstAsync()).Value, Is.EqualTo(City.Value));
    }

    [Test]
    public async Task OlderDuplicateLabelsArePreservedUntilTheUserChoosesAnExactRow()
    {
        await using var store = Open();
        var journal = new MemoryJournal(store);
        using var access = await store.AcquireAsync();
        var db = access.Connection;
        var a = new Memory { Key = City.Key, Value = City.Value };
        var b = new Memory { Key = City.Key, Value = "Gdańsk" };
        await db.InsertAsync(a);
        await db.InsertAsync(b);
        await journal.SetPolicyAsync(AiAutomationMode.AutoExecute, true);
        Assert.That(await journal.SubmitAsync(new RemoveNote(City.Key)) is StaleChange, Is.True);
        Assert.That(await db.Table<Memory>().CountAsync(), Is.EqualTo(2));
        Assert.That(await journal.DeleteUserNoteAsync(b) is ClosedChange, Is.True);
        Assert.That((await db.Table<Memory>().FirstAsync()).Id, Is.EqualTo(a.Id));
    }

    [Test]
    public async Task UserChangesReleaseStalePayloadsButNotTheAudit()
    {
        await using var store = Open();
        var journal = new MemoryJournal(store);
        await journal.SetPolicyAsync(AiAutomationMode.AutoExecute, false);
        var original = Applied(await journal.SubmitAsync(new AddNote(City)));
        Assert.That(await journal.SubmitAsync(new ReviseNote(City with { Key = " city " })) is UnchangedMemory, Is.True);
        using var access = await store.AcquireAsync();
        var note = await access.Connection.Table<Memory>().FirstAsync();
        var changed = City with { Category = "route" };
        Assert.That(await journal.SaveUserNoteAsync(changed, note) is AppliedChange, Is.True);
        Assert.That(await journal.UndoAsync(original) is StaleChange, Is.True);
        Assert.That(await journal.DeleteUserNoteAsync(note) is StaleChange, Is.True);
        Assert.That(await journal.ReviewAsync(), Is.Empty);
        Assert.That((await journal.AuditAsync()).First().Outcome, Is.EqualTo("Superseded"));
        Assert.That((await access.Connection.Table<Memory>().FirstAsync()).Category, Is.EqualTo("route"));
    }
}
