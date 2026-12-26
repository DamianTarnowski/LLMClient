using LLMClient.Core.Models;
using LLMClient.Core.Persistence;
using NUnit.Framework;

namespace LLMClient.Tests.Storage;

[TestFixture]
public sealed class PassageRankingTests : StorageFixture
{
    [Test]
    public void KeywordSearchUsesDistinctTermsWithoutAWorkingModel()
    {
        var ranking = new PassageRanking("ŁÓDŹ, Łódź i las", null, .9f, .7f);
        var chunk = new RagChunk { Content = "Ło\u0301dz\u0301 i las." };
        var match = ranking.Match(chunk);
        Assert.That(match, Is.Not.Null);
        Assert.That(match!.Terms, Has.Length.EqualTo(2));
        Assert.That(match.TextScore, Is.EqualTo(1));
        Assert.That(match.Score, Is.EqualTo(1));
        Assert.That(match.VectorScore, Is.Zero);
        Assert.That(ranking.Match(new RagChunk { Content = "morze" }), Is.Null);
    }

    [Test]
    public void ConnectorsAndSubstringsDoNotOutrankAnActualPolishWord()
    {
        var ranking = new PassageRanking("w „Łodzi” i na rowerze", null, float.NaN, float.NaN);
        Assert.That(ranking.Match(new RagChunk { Content = "Widoki z zamku i owoce." }), Is.Null);
        Assert.That(ranking.Match(new RagChunk { Content = "Przewoźnicy i wiosna." }), Is.Null);
        Assert.That(ranking.Match(new RagChunk { Content = "W ŁODZI, na rowerze." }), Is.Not.Null);
    }

    [Test]
    public void InvalidInputAndImportedCharactersDoNotAbortTheSearch()
    {
        var ranking = new PassageRanking("Łódź \uD800", null, 0, .7f);
        var result = ranking.Match(new RagChunk { Content = "Łódź \uDC00" });
        Assert.That(result?.Terms, Is.EqualTo(new[] { "Łódź" }));
    }

    [Test]
    public void FragmentsWithNoMatchedWordsHaveNoScore()
    {
        var ranking = new PassageRanking("!?, ", null, 0, 0);
        Assert.That(ranking.Match(new RagChunk { Content = "notes" }), Is.Null);
    }

    [Test]
    public async Task EarlierUnversionedDataStaysReadableButPending()
    {
        await using var store = new LocalDatabase(DatabasePath, Resolve, db =>
        {
            db.CreateTable<RagDocument>();
            db.CreateTable<RagChunk>();
        });
        using var access = await store.AcquireAsync();
        var db = access.Connection;
        var document = await DocumentLibrary.ImportAsync(db, "city.txt", "Łódź");
        await db.ExecuteAsync("UPDATE RagChunk SET Embedding = X'00', EmbeddingVersion = 1");
        var old = await db.Table<RagChunk>().FirstAsync();
        Assert.That(old.Content, Is.EqualTo(document.Content));
        Assert.That(old.Embedding, Is.Not.Null);
        Assert.That(old.EncoderVersion, Is.Null);
        Assert.That((await DocumentLibrary.ReadAsync(db, false, "local")).Single().IndexedChunkCount, Is.Zero);
        Assert.That(await DocumentLibrary.CountPendingAsync(db, "local"), Is.EqualTo(1));
        Assert.That(await DocumentLibrary.WriteVectorAsync(db, old), Is.False);
        await db.ExecuteAsync("UPDATE RagChunk SET Content = ?", "Gdańsk");
        old.Embedding = null;
        Assert.That(await DocumentLibrary.WriteVectorAsync(db, old), Is.False);
        Assert.That((await db.Table<RagChunk>().FirstAsync()).Content, Is.EqualTo("Gdańsk"));
    }
}
