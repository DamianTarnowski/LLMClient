using LLMClient.Core.Models;
using System.Text.RegularExpressions;

namespace LLMClient.Core.Persistence;

public sealed record PassageMatch(RagChunk Source, string[] Terms, float TextScore, float VectorScore, float Score);

/// <summary>One ranking implementation for the actual context and its inspection view.</summary>
public sealed partial class PassageRanking
{
    private readonly string[] _terms;
    private readonly VectorQuery? _query;
    private readonly float _threshold;
    private readonly float _weight;

    public int TermCount => _terms.Length;

    [GeneratedRegex(@"[\p{L}\p{M}\p{N}]+", RegexOptions.CultureInvariant)]
    private static partial Regex Words();

    /// <summary>Mark whole words while preserving the original spelling, spacing and accents.</summary>
    public static IEnumerable<(string Text, bool Matched)> Mark(string text, IEnumerable<string> matchedTerms)
    {
        var terms = matchedTerms.Select(ConversationArchive.Compose).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var position = 0;
        foreach (Match word in Words().Matches(text))
        {
            if (!terms.Contains(ConversationArchive.Compose(word.Value))) continue;
            if (word.Index > position) yield return (text[position..word.Index], false);
            yield return (word.Value, true);
            position = word.Index + word.Length;
        }
        if (position < text.Length) yield return (text[position..], false);
    }

    public PassageRanking(string input, VectorQuery? query, float threshold, float vectorWeight)
    {
        var terms = Words().Matches(ConversationArchive.Compose(input)).Select(m => m.Value)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        // In a longer question, single-letter connectors such as Polish
        // "w" and "i" are not sufficient evidence for a passage.
        _terms = terms.Any(t => t.Length > 1)
            ? [.. terms.Where(t => t.Length > 1 || char.IsDigit(t[0]))] : terms;
        _query = query;
        _threshold = float.IsFinite(threshold) ? Math.Clamp(threshold, 0, 1) : .5f;
        _weight = query is null || !float.IsFinite(vectorWeight) ? 0f : Math.Clamp(vectorWeight, 0f, 1f);
    }

    public PassageMatch? Match(RagChunk chunk)
    {
        if (string.IsNullOrWhiteSpace(chunk.Content)) return null;
        var cosine = _query?.Score(chunk.EncoderVersion, chunk.Embedding);
        var vectorHit = _weight > 0 && cosine >= _threshold;
        if (_weight == 1 && !vectorHit) return null;
        // A vector-only result can still explain which words matched.
        // Those words have no influence on selection or ordering here.
        string[] matched = [];
        if (_terms.Length > 0)
        {
            var words = Words().Matches(ConversationArchive.Compose(chunk.Content))
                .Select(m => m.Value).ToHashSet(StringComparer.OrdinalIgnoreCase);
            matched = [.. _terms.Where(words.Contains)];
        }
        var fraction = _terms.Length == 0 ? 0 : (float)matched.Length / _terms.Length;
        if (!vectorHit && fraction < .3f) return null;
        // The threshold selects candidates. Within that set a positive
        // similarity must not disappear at the threshold boundary.
        var vector = Math.Max(0, cosine.GetValueOrDefault());
        var final = vector * _weight + fraction * (1 - _weight);
        return new PassageMatch(chunk, matched, fraction, vector, final);
    }
}
