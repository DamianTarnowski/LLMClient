using System.Globalization;

namespace LLMClient.Core.Persistence;

public readonly record struct Passage(int Start, int End)
{
    public int Length => End - Start;
}

public static class PassageSplitter
{
    /// <summary>
    /// Half-open UTF-16 ranges, aligned to complete text elements. A single
    /// grapheme longer than the limit is kept intact in its own passage.
    /// </summary>
    public static List<Passage> Split(string text, int limit = 1500, int overlap = 200)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        ArgumentOutOfRangeException.ThrowIfNegative(overlap);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(overlap, limit);
        if (string.IsNullOrWhiteSpace(text)) return [];

        // Advance both cursors along grapheme boundaries. A long document
        // does not need a second array containing every character offset.
        List<Passage> result = [];
        var start = 0;
        var covered = 0;
        while (covered < text.Length)
        {
            var nextSize = StringInfo.GetNextTextElementLength(text.AsSpan(covered));
            var roomForPrevious = Math.Min(overlap, Math.Max(0, limit - nextSize));
            var earliest = Math.Max(covered - roomForPrevious, result.Count == 0 ? 0 : start + 1);
            while (start < earliest)
                start += StringInfo.GetNextTextElementLength(text.AsSpan(start));

            var target = Math.Min((long)text.Length, (long)start + limit);
            var preferred = Math.Max(covered + 1L, start + (long)limit * 2 / 3);
            var end = covered;
            var word = -1;
            var paragraph = -1;
            while (end < text.Length)
            {
                var size = StringInfo.GetNextTextElementLength(text.AsSpan(end));
                if (end > covered && end + size > target) break;
                end += size;
                if (end >= preferred)
                {
                    if (text[end - 1] is '\n' or '\r') paragraph = end;
                    else if (char.IsWhiteSpace(text[end - 1])) word = end;
                }
            }

            if (end < text.Length)
                end = paragraph > covered ? paragraph : word > covered ? word : end;
            result.Add(new Passage(start, end));
            covered = end;
        }
        return result;
    }
}
