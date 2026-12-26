using System.Globalization;
using System.Text;
using LLMClient.Core.Persistence;
using NUnit.Framework;

namespace LLMClient.Tests.Storage;

[TestFixture]
public sealed class PassageSplitterTests
{
    [Test]
    public void SmallNotesRemainSearchable()
    {
        const string note = "Krótka notatka.";
        Assert.That(PassageSplitter.Split(note), Is.EqualTo(new[] { new Passage(0, note.Length) }));
        Assert.That(PassageSplitter.Split(" \r\n\t "), Is.Empty);
    }

    [Test]
    public void ALongSentenceWithoutSpacesIsSplitAndNeverLosesTheTail()
    {
        var text = new string('a', 2801);
        Assert.That(PassageSplitter.Split(text), Is.EqualTo(new[]
        {
            new Passage(0, 1500), new Passage(1300, 2800), new Passage(2600, 2801)
        }));
    }

    [Test]
    public void RandomizedUnicodeRangesReconstructTheSource()
    {
        string[] units = ["a", "ź", "z\u0301", "黒", "🌿", "👩‍🔬", " ", "\r\n", "。", "\n\n", "łódź"];
        var random = new Random(26012);
        for (var trial = 0; trial < 240; trial++)
        {
            var text = new StringBuilder("początek");
            for (var j = 0; j < 80; j++) text.Append(units[random.Next(units.Length)]);
            var raw = text.ToString();
            var size = random.Next(5, 65);
            var overlap = random.Next(size);
            var segments = PassageSplitter.Split(raw, size, overlap);
            var boundaries = StringInfo.ParseCombiningCharacters(raw).ToHashSet();
            boundaries.Add(raw.Length);
            var rebuilt = new StringBuilder();
            var previous = 0;
            foreach (var range in segments)
            {
                Assert.That(boundaries.Contains(range.Start) && boundaries.Contains(range.End), Is.True);
                Assert.That(range.Start, Is.InRange(Math.Max(0, previous - overlap), previous));
                Assert.That(range.End, Is.GreaterThan(previous));
                Assert.That(range.Length <= size || StringInfo.GetNextTextElement(raw, range.Start).Length == range.Length,
                    Is.True);
                rebuilt.Append(raw.AsSpan(previous, range.End - previous));
                previous = range.End;
            }
            Assert.That(rebuilt.ToString(), Is.EqualTo(raw));
        }
    }

    [Test]
    public void AClusterTakesOnlyTheOverlapNeededForProgress()
    {
        var ranges = PassageSplitter.Split("0123456789👩‍🔬abcdefghij", 10, 7);
        Assert.That(ranges[1], Is.EqualTo(new Passage(5, 15)));
        Assert.That(ranges[^1].End, Is.EqualTo(25));
    }

    [Test]
    public void InvalidLimitsAreRejectedWithoutStartingASplit()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => PassageSplitter.Split("tekst", 0, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => PassageSplitter.Split("tekst", 4, -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => PassageSplitter.Split("tekst", 4, 4));
    }
}
