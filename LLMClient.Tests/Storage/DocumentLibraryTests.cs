using LLMClient.Core.Models;
using LLMClient.Core.Persistence;
using NUnit.Framework;
using SQLite;

namespace LLMClient.Tests.Storage;

[TestFixture]
public sealed class DocumentLibraryTests : StorageFixture
{
    private static void Migrate(SQLiteConnection db)
    {
        db.CreateTable<RagDocument>();
        db.CreateTable<RagChunk>();
    }

    [Test]
    public async Task ReopeningPreservesOffsetsCountsAndContentWithoutLoadingVectors()
    {
        var longNote = new string('x', 1392) + "\r\n" + new string('ą', 800);
        int original;
        await using (var first = new LocalDatabase(DatabasePath, Resolve, Migrate))
        {
            using var lease = await first.AcquireAsync();
            var doc = await DocumentLibrary.ImportAsync(lease.Connection, "notes.txt", longNote);
            original = doc.Id;
            Assert.That(doc.ChunkCount, Is.EqualTo(2));
            await DocumentLibrary.ImportAsync(lease.Connection, "small.txt", "Zażółć gęślą jaźń");
        }

        await using var reopened = new LocalDatabase(DatabasePath, Resolve, Migrate);
        using var access = await reopened.AcquireAsync();
        var db = access.Connection;
        var rows = await DocumentLibrary.ReadAsync(db);
        var saved = rows.Single(doc => doc.Id == original);
        Assert.That(rows, Has.Count.EqualTo(2));
        var summaries = await DocumentLibrary.ReadAsync(db, includeContent: false);
        Assert.That(summaries.Select(d => d.Id), Is.EqualTo(rows.Select(d => d.Id)));
        Assert.That(summaries.All(d => d.Content.Length == 0), Is.True);
        Assert.That(summaries.Select(d => d.VectorCoverage), Is.EqualTo(rows.Select(d => d.VectorCoverage)));
        Assert.That(saved.VectorCoverage, Is.EqualTo("0/2"));
        Assert.That(await DocumentLibrary.CountPendingAsync(db), Is.EqualTo(3));
        var chunks = await db.Table<RagChunk>().Where(part => part.DocumentId == original)
            .OrderBy(part => part.ChunkIndex).ToListAsync();
        foreach (var part in chunks)
        {
            Assert.That(part.Content, Is.EqualTo(saved.Content[part.SourceStart!.Value..part.SourceEnd!.Value]));
            Assert.That(part.Embedding, Is.Null);
        }

        await DocumentLibrary.DeleteAsync(db, original);
        Assert.That(await DocumentLibrary.CountPendingAsync(db), Is.EqualTo(1));
        var remaining = (await DocumentLibrary.ReadAsync(db)).Single();
        Assert.That(remaining.FileName, Is.EqualTo("small.txt"));
        Assert.That(remaining.VectorCoverage, Is.EqualTo("0/1"));
    }

    [Test]
    public async Task AnInterruptedImportLeavesNeitherHeaderNorPartialPassages()
    {
        await using var store = new LocalDatabase(DatabasePath, Resolve, Migrate);
        using var lease = await store.AcquireAsync();
        var db = lease.Connection;
        await db.ExecuteAsync("""
            CREATE TEMP TRIGGER reject_second BEFORE INSERT ON RagChunk
            WHEN NEW.ChunkIndex = 1 BEGIN SELECT RAISE(ABORT, 'interrupted import'); END
            """);
        Assert.CatchAsync<SQLiteException>(async () =>
            await DocumentLibrary.ImportAsync(db, "partial.txt", new string('x', 2200)));
        Assert.That(await db.Table<RagDocument>().CountAsync(), Is.Zero);
        Assert.That(await db.Table<RagChunk>().CountAsync(), Is.Zero);
    }

    [Test]
    public async Task SchemaUpgradeDoesNotInventOffsetsForEarlierPassages()
    {
        await using (var previous = new LocalDatabase(DatabasePath, Resolve, db =>
        {
            db.CreateTable<RagDocument>();
            db.Execute("""
                CREATE TABLE RagChunk (Id INTEGER PRIMARY KEY AUTOINCREMENT, DocumentId INTEGER,
                    ChunkIndex INTEGER, Content TEXT, Embedding BLOB, EmbeddingVersion INTEGER, Section TEXT)
                """);
        }))
        {
            using var lease = await previous.AcquireAsync();
            var note = new RagDocument { FileName = "old.txt", Content = "Widok z mostu" };
            await lease.Connection.InsertAsync(note);
            await lease.Connection.ExecuteAsync(
                "INSERT INTO RagChunk (DocumentId,ChunkIndex,Content,EmbeddingVersion) VALUES (?,0,?,0)",
                note.Id, "Widok z mostu");
        }

        await using var current = new LocalDatabase(DatabasePath, Resolve, Migrate);
        using var access = await current.AcquireAsync();
        var chunk = await access.Connection.Table<RagChunk>().FirstAsync();
        Assert.That(chunk.SourceStart, Is.Null);
        Assert.That(chunk.SourceEnd, Is.Null);
        Assert.That(chunk.Content, Is.EqualTo("Widok z mostu"));
        Assert.That((await DocumentLibrary.ReadAsync(access.Connection)).Single().ChunkCount, Is.EqualTo(1));
    }

    [Test]
    public async Task CancelledImportDoesNotWriteAHeader()
    {
        await using var store = new LocalDatabase(DatabasePath, Resolve, Migrate);
        using var lease = await store.AcquireAsync();
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        Assert.CatchAsync<OperationCanceledException>(async () =>
            await DocumentLibrary.ImportAsync(lease.Connection, "draft.txt", "Sample", stop.Token));
        Assert.That(await lease.Connection.Table<RagDocument>().CountAsync(), Is.Zero);
    }
}
