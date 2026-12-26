using LLMClient.Core.Models;
using LLMClient.Core.Persistence;
using NUnit.Framework;

namespace LLMClient.Tests.Storage;

[TestFixture]
public sealed class MessageTextWriterTests : StorageFixture
{
    private static async Task<Message> SaveNoteAsync(LocalDatabase store, string content = "")
    {
        using var access = await store.AcquireAsync();
        var thread = new Conversation { Title = "Field notes", CreatedAt = DateTime.UtcNow };
        await access.Connection.InsertAsync(thread);
        var note = new Message
        {
            Timestamp = thread.CreatedAt, Content = content,
            ConversationId = thread.Id, IsUser = true
        };
        await access.Connection.InsertAsync(note);
        return note;
    }

    [TestCase(1)]
    [TestCase(10)]
    [TestCase(103)]
    public async Task LastWriteIsDurableBeforeTheStoreCloses(int length)
    {
        int id;
        var words = Enumerable.Range(0, length).Select(i => $"łąka {i} ").ToArray();
        await using (var store = new LocalDatabase(DatabasePath, Resolve, ConversationArchive.Migrate))
        {
            var note = await SaveNoteAsync(store);
            id = note.ConversationId;
            var writer = new MessageTextWriter(new ConversationArchive(store), note);
            foreach (var word in words) Assert.That(await writer.AppendAsync(word), Is.True);
            Assert.That(await writer.FlushAsync(), Is.True);
            Assert.That(await writer.FlushAsync(), Is.True);
            Assert.That(note.Content, Is.EqualTo(string.Concat(words)));
        }

        await using var reopened = new LocalDatabase(DatabasePath, Resolve, ConversationArchive.Migrate);
        var saved = (await new ConversationArchive(reopened).ReadTimelineAsync(id)).Single();
        Assert.That(saved.Content, Is.EqualTo(string.Concat(words)));
    }

    [Test]
    public async Task TwoIndependentEditorsCannotOverwriteEachOther()
    {
        await using var store = new LocalDatabase(DatabasePath, Resolve, ConversationArchive.Migrate);
        var archive = new ConversationArchive(store);
        var first = await SaveNoteAsync(store, "trasa");
        var second = (await archive.ReadTimelineAsync(first.ConversationId)).Single();
        var a = new MessageTextWriter(archive, first);
        var b = new MessageTextWriter(archive, second);
        Assert.That(await a.AppendAsync(" nr 1"), Is.True);
        Assert.That(await a.FlushAsync(), Is.True);
        var accepted = await b.AppendAsync(" nr 2");
        if (!accepted) Assert.That(second.Content, Is.EqualTo("trasa"));
        Assert.That(await b.FlushAsync(), Is.False);
        Assert.That(second.Content, Is.EqualTo("trasa"));
        Assert.That((await archive.ReadTimelineAsync(first.ConversationId)).Single().Content, Is.EqualTo("trasa nr 1"));
        Assert.That(await archive.ReviseTextAsync(first.ConversationId, first.Id, first.Content, "trasa"), Is.True);
        Assert.That(await b.AppendAsync(" nr 3"), Is.False);
        Assert.That(await b.FlushAsync(), Is.False);
        Assert.That((await archive.ReadTimelineAsync(first.ConversationId)).Single().Content, Is.EqualTo("trasa"));
    }

    [Test]
    public async Task FailedWriteCanBeRetriedWithoutLosingOrRepeatingTheInput()
    {
        await using var store = new LocalDatabase(DatabasePath, Resolve, ConversationArchive.Migrate);
        var archive = new ConversationArchive(store);
        var note = await SaveNoteAsync(store, "Łódź");
        using var access = await store.AcquireAsync();
        await access.Connection.ExecuteAsync("""
            CREATE TEMP TRIGGER StopWrite BEFORE UPDATE ON Message
            BEGIN SELECT RAISE(ABORT, 'test transaction'); END
            """);
        var writer = new MessageTextWriter(archive, note, new TestClock());
        Assert.ThrowsAsync<SQLite.SQLiteException>(async () =>
        {
            await writer.AppendAsync(" Fabryczna");
            await writer.FlushAsync();
        });
        Assert.That(note.Content, Is.EqualTo("Łódź"));
        await access.Connection.ExecuteAsync("DROP TRIGGER StopWrite");
        Assert.That(await writer.AppendAsync("!"), Is.True);
        Assert.That(await writer.FlushAsync(), Is.True);
        Assert.That(note.Content, Is.EqualTo("Łódź Fabryczna!"));
        Assert.That((await archive.ReadTimelineAsync(note.ConversationId)).Single().Content, Is.EqualTo(note.Content));
    }

    private sealed class TestClock : TimeProvider
    {
        public long Milliseconds { get; set; }
        public override long TimestampFrequency => 1000;
        public override long GetTimestamp() => Milliseconds;
    }

    [Test]
    public async Task RapidTypingUpdatesTheDisplayBeforeTheNextCheckpoint()
    {
        await using var store = new LocalDatabase(DatabasePath, Resolve, ConversationArchive.Migrate);
        var note = await SaveNoteAsync(store, "A");
        var archive = new ConversationArchive(store);
        var clock = new TestClock();
        note.Embedding = [4];
        note.EmbeddingVersion = "1";
        Assert.That(await archive.WriteEmbeddingAsync(note.Id, note.Content, note.Embedding, "1"), Is.True);
        var writer = new MessageTextWriter(archive, note, clock);
        Assert.That(await writer.AppendAsync(""), Is.True);
        for (var i = 0; i < 500; i++)
            Assert.That(await writer.AppendAsync("b"), Is.True);
        Assert.That(note.Content, Is.EqualTo("A"));
        clock.Milliseconds = 80;
        Assert.That(await writer.AppendAsync("c"), Is.True);
        Assert.That(note.Content, Has.Length.EqualTo(502));
        Assert.That(note.Embedding, Is.Null);
        Assert.That(note.EmbeddingVersion, Is.Null);
        Assert.That((await archive.ReadTimelineAsync(note.ConversationId)).Single().Content, Is.EqualTo("A"));
        clock.Milliseconds = 1000;
        Assert.That(await writer.AppendAsync("d"), Is.True);
        Assert.That((await archive.ReadTimelineAsync(note.ConversationId)).Single().Content, Is.EqualTo(note.Content));
        Assert.That((await archive.ReadStatusAsync("1")).Missing, Is.EqualTo(1));
    }

    [Test]
    public void OnlyAnActiveEmptyReplyShowsTheWaitingIndicator()
    {
        var row = new Message();
        List<bool> transitions = [];
        row.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(Message.IsAwaitingText)) transitions.Add(row.IsAwaitingText);
        };
        Assert.That(row.IsAwaitingText, Is.False);
        row.Writing = true;
        row.Content = "r";
        row.Content = "row";
        row.Writing = false;
        row.Content = "";
        Assert.That(transitions, Is.EqualTo(new[] { true, false }));
    }
}
