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

    [GeneratedRegex(@"[\p{L}\p{M}\p{N}]+", RegexOptions.CultureInvariant)]
    private static partial Regex Words();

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
        string[] matched = [];
        if (_weight < 1 && _terms.Length > 0)
        {
            var words = Words().Matches(ConversationArchive.Compose(chunk.Content))
                .Select(m => m.Value).ToHashSet(StringComparer.OrdinalIgnoreCase);
            matched = [.. _terms.Where(words.Contains)];
        }
        var fraction = _terms.Length == 0 ? 0 : (float)matched.Length / _terms.Length;
        var cosine = _query?.Score(chunk.EncoderVersion, chunk.Embedding);
        var vectorHit = _weight > 0 && cosine >= _threshold;
        if (!vectorHit && fraction < .3f) return null;
        // The threshold selects candidates. Within that set a positive
        // similarity must not disappear at the threshold boundary.
        var vector = Math.Max(0, cosine.GetValueOrDefault());
        var final = vector * _weight + fraction * (1 - _weight);
        return new PassageMatch(chunk, matched, fraction, vector, final);
    }
}
