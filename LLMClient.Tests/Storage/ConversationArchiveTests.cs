using LLMClient.Core.Models;
using LLMClient.Core.Persistence;
using NUnit.Framework;
using SQLite;

namespace LLMClient.Tests.Storage;

[TestFixture]
public sealed class ConversationArchiveTests : StorageFixture
{
    private static readonly DateTime Day = new(2026, 9, 1, 8, 0, 0);

    private static async Task<Conversation> ThreadAsync(SQLiteAsyncConnection db, string name, int days = 0)
    {
        var row = new Conversation { Title = name, CreatedAt = Day.AddDays(days), AiModelId = 3 };
        await db.InsertAsync(row);
        return row;
    }

    private static async Task<Message> EntryAsync(SQLiteAsyncConnection db, Conversation thread, string text, int minutes = 0)
    {
        var row = new Message
        {
            ConversationId = thread.Id, Timestamp = Day.AddMinutes(minutes), IsUser = true,
            Content = text, ImagePath = "sample.png", ImageBase64 = "AQID",
            Embedding = [1, 2, 3], EmbeddingVersion = "1"
        };
        await db.InsertAsync(row);
        return row;
    }

    [Test]
    public async Task IndexReadsOnePreviewPerThreadWithoutHydratingTheArchive()
    {
        await using var store = new LocalDatabase(DatabasePath, Resolve, ConversationArchive.Migrate);
        using var access = await store.AcquireAsync();
        var db = access.Connection;
        var archive = new ConversationArchive(store);
        var first = await ThreadAsync(db, "Łódź");
        var second = await ThreadAsync(db, "Gdańsk");
        var empty = await ThreadAsync(db, "Notes", 10);
        await EntryAsync(db, first, "first");
        await EntryAsync(db, first, "second");
        await EntryAsync(db, second, "earlier", -1);
        await EntryAsync(db, second, new string('a', 250), 2);

        var rows = await archive.ReadIndexAsync();
        Assert.That(rows.Select(r => r.Id), Is.EqualTo(new[] { empty.Id, second.Id, first.Id }));
        Assert.That(rows.All(r => r.Messages.Count == 0), Is.True);
        Assert.That(rows[0].HasPreview, Is.False);
        Assert.That(rows[1].LastMessage.Length, Is.EqualTo(120));
        Assert.That(rows[1].LastMessageTime, Is.EqualTo(Day.AddMinutes(2)));
        Assert.That(rows[2].LastMessage, Is.EqualTo("second"));
        Assert.That(rows[2].AiModelId, Is.EqualTo(3));
        Assert.That(await archive.CountAsync(), Is.EqualTo((3, 4)));
    }

    [Test]
    public async Task ReopeningALongThreadShowsTheLatestMessageAndEveryEarlierHit()
    {
        int selected;
        await using (var store = new LocalDatabase(DatabasePath, Resolve, ConversationArchive.Migrate))
        {
            using var access = await store.AcquireAsync();
            var db = access.Connection;
            var thread = await ThreadAsync(db, "City walk");
            selected = thread.Id;
            var other = await ThreadAsync(db, "Another city");
            for (int i = 0; i < 151; i++)
                await EntryAsync(db, thread, $"entry-{i}", i / 2);
            await EntryAsync(db, other, "outside", 23);
            await EntryAsync(db, thread, "earliest", -5);
        }
        await using var reopened = new LocalDatabase(DatabasePath, Resolve, ConversationArchive.Migrate);
        var history = new ConversationArchive(reopened);
        var rows = await history.ReadTimelineAsync(selected);
        Assert.That(rows, Has.Count.EqualTo(152));
        Assert.That(rows.All(m => m.ConversationId == selected), Is.True);
        Assert.That(rows.All(m => m.ImageBase64 is null && m.Embedding is null), Is.True);
        Assert.That(rows.First().Content, Is.EqualTo("earliest"));
        Assert.That(rows.Select(m => m.Content).Skip(1), Is.EqualTo(Enumerable.Range(0, 151).Select(i => $"entry-{i}")));
        Assert.That(rows.Last().ImagePath, Is.EqualTo("sample.png"));
        Assert.That(rows.Last().EmbeddingVersion, Is.EqualTo("1"));
        Assert.That(rows.Last().HasStoredImage, Is.True);
        Assert.That(await history.ReadTimelineAsync(-1), Is.Empty);
    }

    [Test]
    public async Task IndexAndTextWritesKeepAttachmentsAndRejectStaleCopies()
    {
        await using var store = new LocalDatabase(DatabasePath, Resolve, ConversationArchive.Migrate);
        using var access = await store.AcquireAsync();
        var archive = new ConversationArchive(store);
        var db = access.Connection;
        var first = await ThreadAsync(db, "Notes");
        var second = await ThreadAsync(db, "Ideas");
        var row = await EntryAsync(db, first, "notes");
        Assert.That(await archive.ReviseTextAsync(second.Id, row.Id, "notes", "wrong thread"), Is.False);
        Assert.That(await archive.ReviseTextAsync(first.Id, row.Id, "notes", "revised"), Is.True);
        Assert.That(await archive.ReviseTextAsync(first.Id, row.Id, "notes", "late"), Is.False);
        Assert.That(await archive.WriteEmbeddingAsync(row.Id, "notes", [9], "1"), Is.False);
        var edited = await db.GetAsync<Message>(row.Id);
        Assert.That(edited.Embedding, Is.Null);
        Assert.That(edited.EmbeddingVersion, Is.Null);
        var pending = (await archive.ReadPendingAsync("1")).Single();
        Assert.That(pending.Content, Is.EqualTo("revised"));
        Assert.That(pending.ImageBase64, Is.Null);
        Assert.That(await archive.WriteEmbeddingAsync(row.Id, pending.Content, [7, 8], "2"), Is.True);
        Assert.That(await archive.ReadPendingAsync("2"), Is.Empty);
        var stored = await db.GetAsync<Message>(row.Id);
        Assert.That(stored.ImageBase64, Is.EqualTo(row.ImageBase64));
        Assert.That(stored.ImagePath, Is.EqualTo(row.ImagePath));
        Assert.That(stored.Embedding, Is.EqualTo(new byte[] { 7, 8 }));
        await db.DeleteAsync(stored);
        Assert.That(await archive.ReviseTextAsync(first.Id, row.Id, "revised", "late"), Is.False);
        Assert.That(await db.Table<Message>().CountAsync(), Is.Zero);
    }

    [Test]
    public async Task EarlierSchemaWithoutAnIndexCanReopenTwice()
    {
        await using (var original = new LocalDatabase(DatabasePath, Resolve, db =>
        {
            db.CreateTable<Message>();
            db.CreateTable<Conversation>();
        }))
        {
            using var access = await original.AcquireAsync();
            var thread = await ThreadAsync(access.Connection, "Earlier");
            await EntryAsync(access.Connection, thread, "żółć");
        }

        for (var i = 0; i < 2; i++)
        {
            await using var next = new LocalDatabase(DatabasePath, Resolve, ConversationArchive.Migrate);
            var row = (await new ConversationArchive(next).ReadIndexAsync()).Single();
            Assert.That(row.LastMessage, Is.EqualTo("żółć"));
            using var access = await next.AcquireAsync();
            var count = await access.Connection.ExecuteScalarAsync<int>(
                "SELECT COUNT(*) FROM sqlite_master WHERE name='IX_Message_Conversation_Timeline'");
            Assert.That(count, Is.EqualTo(1));
        }
    }

    [Test]
    public void ReplacingTheCollectionObservesOnlyItsLastEntryAndReleasesOldBodies()
    {
        var thread = new Conversation();
        var old = new Message { Content = "one" };
        thread.Messages.Add(old);
        var next = new Message { Content = "two", Timestamp = Day };
        thread.Messages = [next];
        List<string?> changes = [];
        thread.PropertyChanged += (_, e) => changes.Add(e.PropertyName);
        old.Content = "changed";
        Assert.That(changes, Is.Empty);
        next.Content = new string('z', 119) + "🌿" + new string('b', 60);
        Assert.That(changes, Does.Contain(nameof(Conversation.LastMessage)));
        next.Timestamp = Day.AddMinutes(2);
        Assert.That(changes, Does.Contain(nameof(Conversation.LastMessageTime)));
        next.Timestamp = Day;
        List<bool> previews = [];
        thread.PropertyChanged += (_, _) => previews.Add(thread.HasPreview);
        thread.ReleaseTimeline();
        thread.ReleaseTimeline();
        Assert.That(previews, Is.All.True);
        Assert.That(thread.LastMessage, Is.EqualTo(new string('z', 119)));
        Assert.That(thread.LastMessageTime, Is.EqualTo(Day));
        Assert.That(thread.Messages, Is.Empty);
        changes.Clear();
        next.Content = "too late";
        Assert.That(changes, Is.Empty);
        thread.Messages = [];
        Assert.That(thread.HasPreview, Is.False);
    }

    [Test]
    public async Task PendingPagesStayBoundedWhenWritesChangeTheResultSet()
    {
        await using var store = new LocalDatabase(DatabasePath, Resolve, ConversationArchive.Migrate);
        var archive = new ConversationArchive(store);
        using var access = await store.AcquireAsync();
        var db = access.Connection;
        var thread = await ThreadAsync(db, "Notes");
        await EntryAsync(db, thread, "");
        await EntryAsync(db, thread, " \t\r\n");
        var ids = new List<int>();
        for (int i = 0; i < 9; i++) ids.Add((await EntryAsync(db, thread, $"note {i}")).Id);
        await db.ExecuteAsync("UPDATE Message SET Embedding = NULL WHERE Id = ?", ids[0]);
        await db.ExecuteAsync("UPDATE Message SET EmbeddingVersion = NULL WHERE Id = ?", ids[1]);
        var old = await archive.ReadStatusAsync("1");
        Assert.That((old.Total, old.Missing, old.Outdated, old.Current), Is.EqualTo((9, 1, 1, 7)));
        var status = await archive.ReadStatusAsync("2");
        Assert.That((status.Total, status.Missing, status.Outdated, status.Pending), Is.EqualTo((9, 1, 8, 9)));

        List<int> visited = [];
        List<int> sizes = [];
        await foreach (var page in archive.PendingPagesAsync("2", status.LastId, pageSize: 4))
        {
            sizes.Add(page.Count);
            foreach (var item in page)
            {
                visited.Add(item.Id);
                // Leave one failed row pending without stalling the scan.
                if (item.Id != ids[2]) await archive.WriteEmbeddingAsync(item.Id, item.Content, [4], "2");
            }
            if (visited.Count == 4) await EntryAsync(db, thread, "added mid-run");
        }
        Assert.That(sizes, Is.EqualTo(new[] { 4, 4, 1 }));
        Assert.That(visited, Is.EqualTo(ids));
        Assert.That((await archive.ReadStatusAsync("2")).Pending, Is.EqualTo(2));
    }

    [Test]
    public async Task OnlyAnEmptyReplyInTheExpectedThreadCanBeDiscarded()
    {
        await using var store = new LocalDatabase(DatabasePath, Resolve, ConversationArchive.Migrate);
        var archive = new ConversationArchive(store);
        using var access = await store.AcquireAsync();
        var db = access.Connection;
        var thread = await ThreadAsync(db, "Notebook");
        var row = await EntryAsync(db, thread, "");
        Assert.That(await archive.DeleteEmptyAsync(thread.Id, row.Id), Is.False);
        row.IsUser = false;
        row.Content = "stored";
        await db.UpdateAsync(row);
        Assert.That(await archive.DeleteEmptyAsync(thread.Id, row.Id), Is.False);
        row.Content = "\n\t ";
        await db.UpdateAsync(row);
        Assert.That(await archive.DeleteEmptyAsync(thread.Id, row.Id), Is.False);
        row.ImageBase64 = null;
        await db.UpdateAsync(row);
        Assert.That(await archive.DeleteEmptyAsync(thread.Id, row.Id), Is.False);
        row.ImagePath = null;
        await db.UpdateAsync(row);
        Assert.That(await archive.DeleteEmptyAsync(thread.Id + 1, row.Id), Is.False);
        Assert.That(await archive.DeleteEmptyAsync(thread.Id, row.Id), Is.True);
    }

    [Test]
    public void ShortTitlesKeepWholeVisibleCharactersAndCollapseWhitespace()
    {
        Assert.That(Conversation.TitleFrom("  linia\n\t druga   "), Is.EqualTo("linia druga"));
        Assert.That(Conversation.TitleFrom("raz dwa trzy cztery pięć sześć siedem"), Is.EqualTo("raz dwa trzy cztery pięć sześć…"));
        var prefix = new string('a', 47) + "👩‍🔬";
        Assert.That(Conversation.TitleFrom(prefix + " dalej"), Is.EqualTo(prefix + "…"));
    }

    [Test]
    public async Task ThreadRemovalAndAnEmptyReplacementAreOneTransaction()
    {
        await using var store = new LocalDatabase(DatabasePath, Resolve, ConversationArchive.Migrate);
        var archive = new ConversationArchive(store);
        using var access = await store.AcquireAsync();
        var db = access.Connection;
        var thread = await ThreadAsync(db, "Notes");
        await EntryAsync(db, thread, "do not lose this");
        var second = await ThreadAsync(db, "Extra");
        Assert.That(await archive.DeleteThreadAsync(second.Id, "Blank", Day, 3), Is.Null);
        await db.ExecuteAsync("""
            CREATE TEMP TRIGGER StopReplacement BEFORE INSERT ON Conversation
            BEGIN SELECT RAISE(ABORT, 'test transaction'); END
            """);
        Assert.ThrowsAsync<SQLiteException>(async () =>
            await archive.DeleteThreadAsync(thread.Id, "Blank", Day, 3));
        Assert.That((await archive.ReadIndexAsync()).Single().Id, Is.EqualTo(thread.Id));
        Assert.That((await archive.ReadTimelineAsync(thread.Id)).Single().Content, Is.EqualTo("do not lose this"));
        await db.ExecuteAsync("DROP TRIGGER StopReplacement");
        var fresh = await archive.DeleteThreadAsync(thread.Id, "Blank", Day, 3);
        Assert.That(fresh, Is.Not.Null);
        Assert.That(fresh!.Id, Is.Not.EqualTo(thread.Id));
        Assert.That(fresh.Title, Is.EqualTo("Blank"));
        Assert.That(fresh.AiModelId, Is.EqualTo(3));
        Assert.That(await archive.CountAsync(), Is.EqualTo((1, 0)));
    }

    [TestCase("")]
    [TestCase("existing text")]
    public async Task FailedCheckpointRevertsThePreviewAndKeepsTheBufferRetryable(string original)
    {
        await using var store = new LocalDatabase(DatabasePath, Resolve, ConversationArchive.Migrate);
        var archive = new ConversationArchive(store);
        using var access = await store.AcquireAsync();
        var db = access.Connection;
        var thread = await ThreadAsync(db, "Notes");
        var note = await EntryAsync(db, thread, original);
        var writer = new MessageTextWriter(archive, note);
        await db.ExecuteAsync("""
            CREATE TEMP TRIGGER StopSave BEFORE UPDATE ON Message
            BEGIN SELECT RAISE(ABORT, 'blocked write'); END
            """);
        Assert.ThrowsAsync<SQLiteException>(async () =>
        {
            await writer.AppendAsync(" addendum");
            await writer.FlushAsync();
        });
        Assert.That(note.Content, Is.EqualTo(original));
        Assert.That((await archive.ReadTimelineAsync(thread.Id)).Single().Content, Is.EqualTo(original));
        await db.ExecuteAsync("DROP TRIGGER StopSave");
        Assert.That(await writer.FlushAsync(), Is.True);
        Assert.That(note.Content, Is.EqualTo(original + " addendum"));
    }
}
