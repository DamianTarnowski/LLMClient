using LLMClient.Core.Models;
using LLMClient.Core.Persistence;
using NUnit.Framework;

namespace LLMClient.Tests.Storage;

[TestFixture]
public sealed class ConversationSearchTests : StorageFixture
{
    private static async Task PopulateAsync(LocalDatabase store, params string[] entries)
    {
        using var access = await store.AcquireAsync();
        await access.Connection.RunInTransactionAsync(db =>
        {
            var a = new Conversation { Title = "Notatki" };
            var b = new Conversation { Title = "Trasa" };
            db.Insert(a);
            db.Insert(b);
            for (int i = 0; i < entries.Length; i++)
            {
                db.Insert(new Message
                {
                    ConversationId = i % 2 == 0 ? a.Id : b.Id,
                    Timestamp = new DateTime(2026, 8, 24, 10, 0, 0).AddMinutes(i / 2),
                    IsUser = true, Content = entries[i], Embedding = [4, 8], ImageBase64 = "AQID"
                });
            }
        });
    }

    [TestCase("ŁÓDŹ", "Ło\u0301dz\u0301")]
    [TestCase("łódź", "ŁÓDŹ")]
    [TestCase("łódź", "Łódź")]
    [TestCase("  GDAŃSK  ", "Gdańsk")]
    [TestCase("O'Neil", "O'Neil")]
    [TestCase("50%", "50%")]
    [TestCase("_", "karta_A")]
    [TestCase("🇵🇱", "Start 🇵🇱")]
    public async Task LiteralUnicodeMatchReturnsTheOriginalSource(string query, string text)
    {
        await using var store = new LocalDatabase(DatabasePath, Resolve, ConversationArchive.Migrate);
        await PopulateAsync(store, "inny temat", text, "karta-A", "500", "Lodz");
        var hit = (await new ConversationArchive(store).SearchTextAsync(query)).Single();
        Assert.That(hit.message.Content, Is.EqualTo(text));
        Assert.That(hit.message.ImageBase64, Is.Null);
        Assert.That(hit.message.Embedding, Is.Null);
        Assert.That(hit.conversationTitle, Is.EqualTo("Trasa"));
    }

    [Test]
    public async Task RanksAcrossAllPagesAndBreaksTimestampTiesById()
    {
        await using var store = new LocalDatabase(DatabasePath, Resolve, ConversationArchive.Migrate);
        var entries = Enumerable.Repeat("Wstęp do planu podróży", 320).ToArray();
        entries[0] = "plan";
        entries[105] = "Plan, plan!";
        entries[173] = "Plan";
        entries[^1] = "nowy PLAN.";
        await PopulateAsync(store, entries);
        var archive = new ConversationArchive(store);
        var hits = await archive.SearchTextAsync("plan", 4);
        Assert.That(hits.Select(h => h.message.Content), Is.EqualTo(new[] { "Plan", "plan", "Plan, plan!", "nowy PLAN." }));
        Assert.That(hits.Select(h => h.matchScore), Is.Ordered.Descending);
        Assert.That((await archive.SearchTextAsync("plan", 1)).Single().message.Id, Is.EqualTo(hits[0].message.Id));
        var ties = await archive.SearchTextAsync("Wstęp", 4);
        Assert.That(ties.Select(h => h.message.Id), Is.Ordered.Descending);
        Assert.That(ties.Select(h => h.message.Id).Distinct().Count(), Is.EqualTo(4));
    }

    [Test]
    public async Task EmptyLimitAndCancelledReadsNeverStartAFullScan()
    {
        await using var store = new LocalDatabase(DatabasePath, Resolve, ConversationArchive.Migrate);
        var archive = new ConversationArchive(store);
        Assert.That(await archive.SearchTextAsync("\t"), Is.Empty);
        Assert.That(await archive.SearchTextAsync("plan", 0), Is.Empty);
        Assert.That(File.Exists(DatabasePath), Is.False);
        using var source = new CancellationTokenSource();
        source.Cancel();
        Assert.CatchAsync<OperationCanceledException>(async () =>
            await archive.SearchTextAsync("plan", ct: source.Token));
        Assert.That(File.Exists(DatabasePath), Is.False);
    }

    [Test]
    public void ExcerptShowsAnOlderExactHitWithoutSplittingEmojiOrAccentClusters()
    {
        var prefix = string.Concat(Enumerable.Repeat("👩‍🔬e\u0301", 85));
        var input = prefix + "Ło\u0301dz\u0301" + new string('a', 250);
        var excerpt = ConversationArchive.Excerpt(input, "ŁÓDŹ");
        Assert.That(excerpt, Does.Contain("Łódź"));
        Assert.That(excerpt, Does.StartWith("…"));
        Assert.That(excerpt, Does.EndWith("…"));
        Assert.That(new System.Globalization.StringInfo(excerpt).LengthInTextElements, Is.EqualTo(152));
        Assert.DoesNotThrow(() => new System.Text.UTF8Encoding(false, true).GetBytes(excerpt));
    }
}
