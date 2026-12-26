using LLMClient.Core.Models;
using LLMClient.Core.Persistence;
using NUnit.Framework;
using SQLite;

namespace LLMClient.Tests.Storage;

[TestFixture]
public sealed class ReplySourceTests : StorageFixture
{
    // One observed offline turn on Android, documented in docs/LOCAL_TRIAL.md.
    // These are stored texts for testing retrieval. No model is substituted.
    private const string Question = "What is the capital of Italy? Reply with one word.";
    private const string Answer = "Florence";
    private const string Note = "Rome is the capital of Italy.";
    private static readonly DateTime Day = new(2026, 12, 26, 8, 30, 0);

    private static async Task<int> ThreadAsync(SQLiteAsyncConnection db)
    {
        var row = new Conversation { Title = "Italy", CreatedAt = Day };
        await db.InsertAsync(row);
        return row.Id;
    }

    private static async Task<int> AddAsync(SQLiteAsyncConnection db, int thread, string text, bool user,
        int? replyTo = null, int minutes = 0)
    {
        var row = new Message
        {
            Timestamp = Day.AddMinutes(minutes), ConversationId = thread,
            Content = text, IsUser = user, ReplyToId = replyTo
        };
        await db.InsertAsync(row);
        return row.Id;
    }

    private static SavedReply Found(ReplyLookup result) =>
        result is SavedReply found ? found : throw new AssertionException("Expected a saved reply.");

    [Test]
    public async Task ReopeningKeepsAnExplicitLinkEvenWhenTheClockGoesBackwards()
    {
        ReplyReference reference;
        int question;
        await using (var original = new LocalDatabase(DatabasePath, Resolve, ConversationArchive.Migrate))
        {
            using var access = await original.AcquireAsync();
            var db = access.Connection;
            var thread = await ThreadAsync(db);
            question = await AddAsync(db, thread, Question, true);
            await AddAsync(db, thread, "unrelated", true, minutes: -3);
            var id = await AddAsync(db, thread, Answer, false, question, -1);
            reference = new(thread, id);
        }

        await using var reopened = new LocalDatabase(DatabasePath, Resolve, ConversationArchive.Migrate);
        var history = new ConversationArchive(reopened);
        var turn = Found(await history.ReadReplyAsync(reference));
        Assert.That(turn.Prompt is OriginalQuestion { Text: Question }, Is.True);
        Assert.That(turn.Answer, Is.EqualTo(Answer));
        var timeline = await history.ReadTimelineAsync(reference.ThreadId);
        Assert.That(timeline.Single(m => !m.IsUser).ReplyToId, Is.EqualTo(question));
        using var lease = await reopened.AcquireAsync();
        await lease.Connection.DeleteAsync<Message>(question);
        var after = Found(await history.ReadReplyAsync(reference));
        Assert.That(after.Prompt is NoQuestion, Is.True);
        Assert.That(after.SuggestedQuery(), Is.Empty);
        Assert.That(after.Answer, Is.EqualTo(Answer));
    }

    [Test]
    public async Task ClockRollbackCannotAttachANewerQuestionToALegacyAnswer()
    {
        await using var store = new LocalDatabase(DatabasePath, Resolve, ConversationArchive.Migrate);
        using var access = await store.AcquireAsync();
        var db = access.Connection;
        var thread = await ThreadAsync(db);
        var history = new ConversationArchive(store);
        await AddAsync(db, thread, Question, true);
        var legacy = await AddAsync(db, thread, Answer, false, minutes: 2);
        await AddAsync(db, thread, "unrelated", true, minutes: 1);
        var turn = Found(await history.ReadReplyAsync(new(thread, legacy)));
        Assert.That(turn.Prompt is EarlierMessage { Text: Question }, Is.True);
    }

    [Test]
    public async Task NewlyAppendedRepliesPreserveTimelineOrderWhenClocksRepeat()
    {
        await using var store = new LocalDatabase(DatabasePath, Resolve, ConversationArchive.Migrate);
        using var access = await store.AcquireAsync();
        var db = access.Connection;
        var thread = new Conversation { Id = await ThreadAsync(db) };
        var question = new Message
        {
            IsUser = true, Content = Question, ConversationId = thread.Id,
            Timestamp = thread.TimeForAppend(Day)
        };
        await db.InsertAsync(question);
        thread.Messages.Add(question);
        var reply = new Message
        {
            Content = Answer, ConversationId = thread.Id, ReplyToId = question.Id,
            Timestamp = thread.TimeForAppend(Day.AddHours(-1))
        };
        await db.InsertAsync(reply);
        var history = new ConversationArchive(store);
        var ordered = await history.ReadTimelineAsync(thread.Id);
        Assert.That(ordered.Select(m => m.Content), Is.EqualTo(new[] { Question, Answer }));
        var index = (await history.ReadIndexAsync()).Single();
        Assert.That(index.LastMessage, Is.EqualTo(Answer));
        Assert.That(index.TimeForAppend(Day.AddSeconds(-1)), Is.EqualTo(Day));
        Assert.That(index.TimeForAppend(Day.AddSeconds(1)), Is.EqualTo(Day.AddSeconds(1)));
    }

    [Test]
    public async Task OnlyTheRequestedConversationAndRoleCanBeRead()
    {
        await using var store = new LocalDatabase(DatabasePath, Resolve, ConversationArchive.Migrate);
        using var access = await store.AcquireAsync();
        var db = access.Connection;
        var history = new ConversationArchive(store);
        var thread = await ThreadAsync(db);
        var other = await ThreadAsync(db);
        var wrong = await AddAsync(db, other, Question, true);
        var id = await AddAsync(db, thread, Answer, false, wrong);
        var empty = await AddAsync(db, thread, " \t\n", false);
        var next = await AddAsync(db, thread, Answer, false, id);

        Assert.That(Found(await history.ReadReplyAsync(new(thread, id))).Prompt is NoQuestion, Is.True);
        Assert.That(Found(await history.ReadReplyAsync(new(thread, next))).Prompt is NoQuestion, Is.True);
        Assert.That(await history.ReadReplyAsync(new(other, id)) is MissingReply, Is.True);
        Assert.That(await history.ReadReplyAsync(new(other, wrong)) is MissingReply, Is.True);
        Assert.That(await history.ReadReplyAsync(new(thread, empty)) is MissingReply, Is.True);
        await db.DeleteAsync<Message>(id);
        Assert.That(await history.ReadReplyAsync(new(thread, id)) is MissingReply, Is.True);
        await db.DeleteAsync<Conversation>(thread);
        Assert.That(await history.ReadReplyAsync(new(thread, next)) is MissingReply, Is.True);
    }

    [Test]
    public async Task AnUpgradeNeverPromotesAnAdjacentMessageToAnExplicitQuestion()
    {
        int thread;
        await using (var old = new LocalDatabase(DatabasePath, Resolve, db =>
        {
            db.CreateTable<Conversation>();
            db.Execute("""
                CREATE TABLE Message (Id INTEGER PRIMARY KEY AUTOINCREMENT, Content TEXT,
                ConversationId INTEGER, IsUser INTEGER, Timestamp INTEGER, Embedding BLOB, EmbeddingVersion TEXT)
                """);
        }))
        {
            using var access = await old.AcquireAsync();
            var db = access.Connection;
            thread = await ThreadAsync(db);
            var other = await ThreadAsync(db);
            const string add = "INSERT INTO Message(Content,ConversationId,IsUser,Timestamp) VALUES(?,?,?,?)";
            await db.ExecuteAsync(add, Question, thread, 1, Day);
            await db.ExecuteAsync(add, "unrelated", other, 1, Day);
            await db.ExecuteAsync(add, Answer, thread, 0, Day);
            await db.ExecuteAsync(add, Answer, thread, 0, Day);
        }
        for (var pass = 0; pass < 2; pass++)
        {
            await using var current = new LocalDatabase(DatabasePath, Resolve, ConversationArchive.Migrate);
            var history = new ConversationArchive(current);
            var turn = Found(await history.ReadReplyAsync(new(thread, 3)));
            Assert.That(turn.Prompt is EarlierMessage { Text: Question }, Is.True);
            Assert.That(turn.Answer, Is.EqualTo(Answer));
            Assert.That(Found(await history.ReadReplyAsync(new(thread, 4))).Prompt is NoQuestion, Is.True);
            Assert.That((await history.ReadTimelineAsync(thread)).All(row => row.ReplyToId is null), Is.True);
        }
    }

    [Test]
    public async Task TheQuestionFindsASeparateSourceEvenWhenTheAnswerDoesNotOccurInIt()
    {
        await using var store = new LocalDatabase(DatabasePath, Resolve, db =>
        {
            ConversationArchive.Migrate(db);
            db.CreateTable<RagDocument>();
            db.CreateTable<RagChunk>();
        });
        using var access = await store.AcquireAsync();
        var db = access.Connection;
        var thread = await ThreadAsync(db);
        var question = await AddAsync(db, thread, Question, true);
        var answer = await AddAsync(db, thread, Answer, false, question);
        var history = new ConversationArchive(store);
        var turn = Found(await history.ReadReplyAsync(new(thread, answer)));
        Assert.That(turn.SuggestedQuery(), Is.EqualTo("What is the capital of Italy?"));
        await DocumentLibrary.ImportAsync(db, "Italy - EU country profile", Note);
        var chunk = await db.Table<RagChunk>().FirstAsync();
        Assert.That(new PassageRanking(Answer, null, .5f, 0).Match(chunk), Is.Null);
        var match = new PassageRanking(turn.SuggestedQuery(), null, .5f, 0).Match(chunk);
        Assert.That(match, Is.Not.Null);
        Assert.That(match!.Score, Is.EqualTo(5f / 6f).Within(.00001));
        Assert.That(match.Terms, Is.EqualTo(new[] { "is", "the", "capital", "of", "Italy" }));
        Assert.That(chunk.Content, Is.EqualTo(Note));
        Assert.That((await db.GetAsync<Message>(answer)).Content, Is.EqualTo(Answer));
    }

    [Test]
    public async Task CancellationPreventsReadingASavedTurn()
    {
        await using var store = new LocalDatabase(DatabasePath, Resolve, ConversationArchive.Migrate);
        var history = new ConversationArchive(store);
        using var request = new CancellationTokenSource();
        request.Cancel();
        Assert.CatchAsync<OperationCanceledException>(async () =>
            await history.ReadReplyAsync(new(1, 1), request.Token));
        Assert.That(await history.ReadReplyAsync(new(1, 1)) is MissingReply, Is.True);
    }

    [Test]
    public void ASearchSeedPreservesWholeVisibleCharactersAndLeavesTheFullPromptIntact()
    {
        foreach (var mark in new[] { "?", "？", "؟" })
        {
            var input = $"  Jakie\t miasto\n{mark}  Druga część";
            var turn = new SavedReply(Answer, new OriginalQuestion(input));
            Assert.That(turn.SuggestedQuery(), Is.EqualTo($"Jakie miasto {mark}"));
            Assert.That(turn.Prompt is OriginalQuestion prompt && prompt.Text == input, Is.True);
        }
        const string address = "Read /file?name=plan and find the city?";
        Assert.That(new SavedReply(Answer, new OriginalQuestion(address + " One word.")).SuggestedQuery(),
            Is.EqualTo(address));
        const string lead = "? Which city?";
        Assert.That(new SavedReply(Answer, new OriginalQuestion(lead)).SuggestedQuery(), Is.EqualTo(lead));
        var longPhrase = new string('a', SavedReply.QueryLimit - 4);
        Assert.That(new SavedReply(Answer, new OriginalQuestion(longPhrase + " place")).SuggestedQuery(),
            Is.EqualTo(longPhrase));
        var stem = new string('a', SavedReply.QueryLimit - 2);
        Assert.That(new SavedReply(Answer, new EarlierMessage(stem + "👩‍🔬")).SuggestedQuery(), Is.EqualTo(stem));
        Assert.That(new SavedReply(Answer, new EarlierMessage(stem + "z\u0307")).SuggestedQuery(),
            Is.EqualTo(stem + "z\u0307"));
        Assert.That(new SavedReply(Answer, new NoQuestion()).SuggestedQuery(), Is.Empty);
    }

    [Test]
    public void HighlightingUsesTheRankedWordsAndReconstructsTheExactOriginal()
    {
        const string text = "Ło\u0301dz\u0301, las. LAS! lasy\nŁódź. 🌱";
        var match = new PassageRanking("ŁÓDŹ albo las", null, .5f, 0).Match(new RagChunk { Content = text });
        var spans = PassageRanking.Mark(text, match!.Terms).ToArray();
        Assert.That(string.Concat(spans.Select(s => s.Text)), Is.EqualTo(text));
        Assert.That(spans.Where(s => s.Matched).Select(s => s.Text),
            Is.EqualTo(new[] { "Ło\u0301dz\u0301", "las", "LAS", "Łódź" }));
        Assert.That(PassageRanking.Mark(text, []).Single(), Is.EqualTo((text, false)));
        Assert.That(PassageRanking.Mark("", ["las"]), Is.Empty);
    }

    [Test]
    public async Task BeforeTheFirstTokenTheQuestionRemainsVisibleEvenAcrossAnInterruptedStart()
    {
        int threadId;
        int replyId;
        await using (var original = new LocalDatabase(DatabasePath, Resolve, ConversationArchive.Migrate))
        {
            using var access = await original.AcquireAsync();
            var db = access.Connection;
            threadId = await ThreadAsync(db);
            var prompt = await AddAsync(db, threadId, Question, true);
            replyId = await AddAsync(db, threadId, "\u00a0\n \t", false, prompt);
            var thread = await db.GetAsync<Conversation>(threadId);
            thread.Messages.Add(await db.GetAsync<Message>(prompt));
            var placeholder = await db.GetAsync<Message>(replyId);
            placeholder.Writing = true;
            thread.Messages.Add(placeholder);
            Assert.That(placeholder.IsAwaitingText, Is.True);
            Assert.That(thread.LastMessage, Is.EqualTo(Question));
            thread.ReleaseTimeline();
            Assert.That(thread.LastMessage, Is.EqualTo(Question));
        }
        await using var reopened = new LocalDatabase(DatabasePath, Resolve, ConversationArchive.Migrate);
        var history = new ConversationArchive(reopened);
        Assert.That((await history.ReadIndexAsync()).Single().LastMessage, Is.EqualTo(Question));
        Assert.That((await history.ReadTimelineAsync(threadId)).Single().Content, Is.EqualTo(Question));
        Assert.That((await history.CountAsync()).Messages, Is.EqualTo(2));
        Assert.That(await history.ReviseTextAsync(threadId, replyId, "\u00a0\n \t", Answer), Is.True);
        Assert.That((await history.ReadIndexAsync()).Single().LastMessage, Is.EqualTo(Answer));
        Assert.That((await history.ReadTimelineAsync(threadId)).Last().Content, Is.EqualTo(Answer));
    }

    [Test]
    public async Task AStoredImageAloneIsNeitherASourceActionNorAnEmptyCheckpoint()
    {
        await using var store = new LocalDatabase(DatabasePath, Resolve, ConversationArchive.Migrate);
        using var access = await store.AcquireAsync();
        var db = access.Connection;
        var thread = await ThreadAsync(db);
        var history = new ConversationArchive(store);
        var image = new Message { ConversationId = thread, ImageBase64 = "AQID", Timestamp = Day };
        await db.InsertAsync(image);
        await db.ExecuteAsync("UPDATE Message SET Content = NULL WHERE Id = ?", image.Id);
        var row = (await history.ReadTimelineAsync(thread)).Single();
        Assert.That(row.Content, Is.EqualTo(string.Empty));
        Assert.That(row.HasStoredImage, Is.True);
        Assert.That(row.CanCheckSources, Is.False);
        Assert.That(row.ImageBase64, Is.Null);
        Assert.That(await history.DeleteEmptyAsync(thread, row.Id), Is.False);
        Assert.That((await history.ReadIndexAsync()).Single().LastMessage, Is.EqualTo("Italy"));
    }

    [Test]
    public async Task EmptyAttachmentFieldsNeverLoadAsPicturesOrKeepAnEmptyCheckpointVisible()
    {
        await using var store = new LocalDatabase(DatabasePath, Resolve, ConversationArchive.Migrate);
        using var access = await store.AcquireAsync();
        var db = access.Connection;
        var thread = await ThreadAsync(db);
        var history = new ConversationArchive(store);
        var question = await AddAsync(db, thread, Question, true);
        await AddAsync(db, thread, Answer, false, question);
        var blank = await AddAsync(db, thread, "", false, question);
        await db.ExecuteAsync("UPDATE Message SET ImageBase64 = '', ImagePath = ''");
        await db.ExecuteAsync("UPDATE Message SET Content = NULL WHERE Id = ?", blank);
        var timeline = await history.ReadTimelineAsync(thread);
        Assert.That(timeline.Select(m => m.Content), Is.EqualTo(new[] { Question, Answer }));
        Assert.That(timeline.All(m => !m.HasImage && !m.HasStoredImage), Is.True);
        Assert.That((await history.ReadIndexAsync()).Single().LastMessage, Is.EqualTo(Answer));
        Assert.That(await history.DeleteEmptyAsync(thread, blank), Is.True);
        await db.ExecuteAsync("UPDATE Message SET ImageBase64 = 'AQID' WHERE Id = ?", question);
        var loaded = await history.ReadTimelineAsync(thread);
        Assert.That(loaded.Single(m => m.HasStoredImage).Id, Is.EqualTo(question));
        Assert.That(loaded.All(m => m.ImageBase64 is null), Is.True);
    }

    [Test]
    public void ANewAttachmentRefreshesTheThreadPreview()
    {
        var thread = new Conversation { Title = "Italy" };
        thread.Messages.Add(new Message { IsUser = true, Content = Question });
        var reply = new Message { Content = " ", Writing = true };
        thread.Messages.Add(reply);
        Assert.That(thread.LastMessage, Is.EqualTo(Question));
        List<string> previews = [];
        thread.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(Conversation.LastMessage)) previews.Add(thread.LastMessage);
        };
        reply.ImageBase64 = "AQID";
        reply.ImageBase64 = "";
        reply.ImagePath = "sample.png";
        reply.ImagePath = null;
        Assert.That(previews, Is.EqualTo(new[] { "Italy", Question, "Italy", Question }));
    }

    [Test]
    public void TheSourceButtonRequiresASavedReply()
    {
        var row = new Message { Content = Answer };
        Assert.That(row.CanCheckSources, Is.False);
        List<string?> changes = [];
        row.PropertyChanged += (_, e) => changes.Add(e.PropertyName);
        row.Id = 1;
        Assert.That(row.CanCheckSources, Is.True);
        Assert.That(changes, Does.Contain(nameof(Message.CanCheckSources)));
    }

    [TestCase("?? Which city? One word.", "?? Which city?")]
    [TestCase("!? Which city?! One word.", "!? Which city?!")]
    [TestCase("「どこですか？短く", "「どこですか？")]
    [TestCase("Read “Which city?” One word.", "Read “Which city?”")]
    [TestCase("(Which city?) One word.", "(Which city?)")]
    public void AQuestionCanBeginOrEndWithOtherPunctuation(string text, string expected) =>
        Assert.That(new SavedReply(Answer, new OriginalQuestion(text)).SuggestedQuery(), Is.EqualTo(expected));

    [Test]
    public void OnlyReadableRepliesExposeTheSourceActionAfterStreaming()
    {
        var row = new Message { Id = 1, IsUser = true, Content = Question };
        List<bool> changes = [];
        row.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(Message.CanCheckSources)) changes.Add(row.CanCheckSources);
        };
        Assert.That(row.CanCheckSources, Is.False);
        row.Writing = true;
        row.IsUser = false;
        row.Content = Answer[..3];
        row.Content = Answer;
        Assert.That(changes, Is.Empty);
        row.Writing = false;
        row.Content = "\n ";
        row.Content = Answer;
        row.IsUser = true;
        Assert.That(changes, Is.EqualTo(new[] { true, false, true, false }));
    }

    [Test]
    public async Task AWindowReadsOnlyAdjacentPassagesAndNeverDuplicatesTheirKnownOverlap()
    {
        await using var store = new LocalDatabase(DatabasePath, Resolve, db =>
        {
            db.CreateTable<RagDocument>();
            db.CreateTable<RagChunk>();
        });
        using var access = await store.AcquireAsync();
        var db = access.Connection;
        var body = string.Concat(Enumerable.Range(1, 530).Select(i => $"[Łódź {i} 👩‍🔬] "));
        var document = await DocumentLibrary.ImportAsync(db, "city.txt", body);
        var other = await DocumentLibrary.ImportAsync(db, "other.txt", "elsewhere");
        var parts = await db.Table<RagChunk>().Where(r => r.DocumentId == document.Id).OrderBy(r => r.ChunkIndex).ToListAsync();
        Assert.That(parts.Count, Is.GreaterThan(4));
        for (var index = 0; index < parts.Count; index++)
        {
            var part = parts[index];
            var result = await DocumentLibrary.ReadContextAsync(db, document.Id, part.Id, index, "city.txt", part.Content);
            if (result is not AdjacentPassages window) Assert.Fail("Expected readable source context.");
            else
            {
                var start = parts[Math.Max(0, index - 1)].SourceStart!.Value;
                var end = parts[Math.Min(parts.Count - 1, index + 1)].SourceEnd!.Value;
                Assert.That(window.Before + part.Content + window.After, Is.EqualTo(body[start..end]));
            }
        }
        var selected = parts[1];
        Assert.That(await DocumentLibrary.ReadContextAsync(db, other.Id, selected.Id, 1, "other.txt",
            selected.Content) is PassageUnavailable, Is.True);
        Assert.That(await DocumentLibrary.ReadContextAsync(db, document.Id, selected.Id, 1, "renamed.txt",
            selected.Content) is PassageUnavailable, Is.True);
        Assert.That(await DocumentLibrary.ReadContextAsync(db, document.Id, selected.Id, 1, "city.txt",
            "changed") is PassageUnavailable, Is.True);
        await DocumentLibrary.DeleteAsync(db, document.Id);
        Assert.That(await DocumentLibrary.ReadContextAsync(db, document.Id, selected.Id, 1, "city.txt",
            selected.Content) is PassageUnavailable, Is.True);
    }

    [Test]
    public async Task OldOrInconsistentRangesPreserveTextAndAmbiguousRowsAreRejected()
    {
        await using var store = new LocalDatabase(DatabasePath, Resolve, db =>
        {
            db.CreateTable<RagDocument>();
            db.CreateTable<RagChunk>();
        });
        using var access = await store.AcquireAsync();
        var db = access.Connection;
        var doc = new RagDocument { FileName = "notes", Content = "one two three four" };
        await db.InsertAsync(doc);
        await db.InsertAsync(new RagChunk { DocumentId = doc.Id, Content = "one two", ChunkIndex = 0 });
        var middle = new RagChunk { DocumentId = doc.Id, Content = "two three", ChunkIndex = 1, SourceStart = 4, SourceEnd = 13 };
        await db.InsertAsync(middle);
        await db.InsertAsync(new RagChunk { DocumentId = doc.Id, Content = "four", ChunkIndex = 2,
            SourceStart = 12, SourceEnd = 16 });
        Task<PassageContext> Read() => DocumentLibrary.ReadContextAsync(db, doc.Id, middle.Id, 1, doc.FileName, middle.Content);
        Assert.That(await Read() is AdjacentPassages { Before: "one two", After: "four" }, Is.True);
        await db.InsertAsync(new RagChunk { DocumentId = doc.Id, Content = "duplicate", ChunkIndex = 2 });
        Assert.That(await Read() is PassageUnavailable, Is.True);
    }
}
