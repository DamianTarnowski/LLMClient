using LLMClient.Core.Models;

namespace LLMClient.Core.Persistence;

public sealed partial class ConversationArchive
{
    private sealed class SearchRow
    {
        public SearchRow() { }
        public int Id { get; set; }
        public int ConversationId { get; set; }
        public string Title { get; set; } = "";
        public string Content { get; set; } = "";
        public DateTime Timestamp { get; set; }
        public bool IsUser { get; set; }
        public string? EmbeddingVersion { get; set; }
        public byte[]? Embedding { get; set; }
    }

    /// <summary>
    /// Literal substring search, including punctuation. Built-in SQLite
    /// NOCASE does not fold all Polish letters. Match normalized text in
    /// bounded pages and keep only the best rows across the whole archive.
    /// </summary>
    public Task<List<(Message message, float matchScore, string conversationTitle)>> SearchTextAsync(
        string input, int limit = 20, CancellationToken ct = default) =>
        ScanAsync(input, null, 0, 0, limit, null, null, ct);

    public Task<List<(Message message, float similarity, string conversationTitle)>> SearchVectorsAsync(
        VectorQuery query, float threshold, int limit, int? thread = null, string[]? keywords = null,
        CancellationToken ct = default) =>
        ScanAsync("", query, 1, threshold, limit, thread, keywords, ct);

    public Task<List<(Message message, float score, string conversationTitle)>> SearchHybridAsync(
        string input, VectorQuery query, float vectorWeight, float threshold, int limit, CancellationToken ct = default) =>
        ScanAsync(input, query, Math.Clamp(vectorWeight, 0, 1), threshold, limit, null, null, ct);

    private async Task<List<(Message message, float score, string conversationTitle)>> ScanAsync(
        string input, VectorQuery? vector, float weight, float threshold, int limit, int? thread, string[]? keywords,
        CancellationToken ct)
    {
        if (limit <= 0 || !float.IsFinite(weight) || !float.IsFinite(threshold)) return [];
        if (weight < 1 && string.IsNullOrWhiteSpace(input)) return [];
        var query = Compose(input.Trim());
        var filters = keywords?.Where(k => !string.IsNullOrWhiteSpace(k)).Select(Compose).ToArray();
        var best = new PriorityQueue<SearchRow, (float Score, long Ticks, int Id)>();
        long cursor = -1;
        const int pageSize = 96;
        int through;
        using (var access = await store.AcquireAsync(ct).ConfigureAwait(false))
            through = await access.Connection.ExecuteScalarAsync<int>(
                "SELECT coalesce(max(Id), -1) FROM Message").ConfigureAwait(false);

        while (cursor < through)
        {
            ct.ThrowIfCancellationRequested();
            List<SearchRow> page;
            using (var access = await store.AcquireAsync(ct).ConfigureAwait(false))
                page = await access.Connection.QueryAsync<SearchRow>("""
                    SELECT m.Id, m.ConversationId, m.Content, m.Timestamp, m.IsUser, c.Title, m.EmbeddingVersion,
                           CASE WHEN m.EmbeddingVersion = ? THEN m.Embedding END AS Embedding
                      FROM Message AS m JOIN Conversation AS c ON c.Id = m.ConversationId
                     WHERE m.Id > ? AND m.Id <= ? AND m.Content <> ''
                       AND (? IS NULL OR m.ConversationId = ?)
                     ORDER BY m.Id LIMIT ?
                    """, weight > 0 ? vector?.Version : null, cursor, through, thread, thread, pageSize).ConfigureAwait(false);
            if (page.Count == 0) break;
            cursor = page[^1].Id;
            foreach (var row in page)
            {
                ct.ThrowIfCancellationRequested();
                var content = weight < 1 || filters?.Length > 0 ? Compose(row.Content) : "";
                if (filters?.Length > 0 && !filters.Any(k => content.Contains(k, StringComparison.OrdinalIgnoreCase))) continue;
                var textScore = weight < 1 ? MatchScore(content, query) / 100f : 0f;
                var similarity = vector?.Score(row.EmbeddingVersion, row.Embedding);
                var matched = weight > 0 && similarity >= Math.Clamp(threshold, 0, 1);
                if (textScore == 0 && !matched) continue;
                var score = textScore * (1 - weight) + Math.Max(0, similarity.GetValueOrDefault()) * weight;
                row.Embedding = null;
                var priority = (score, row.Timestamp.Ticks, row.Id);
                if (best.Count < limit) best.Enqueue(row, priority);
                else best.EnqueueDequeue(row, priority);
            }
        }

        List<(Message, float, string)> result = new(best.Count);
        while (best.TryDequeue(out var row, out var rank))
        {
            result.Add((new Message
            {
                Id = row.Id, ConversationId = row.ConversationId, Timestamp = row.Timestamp,
                IsUser = row.IsUser, Content = row.Content
            }, rank.Score, row.Title));
        }
        result.Reverse();
        return result;
    }

    public static string Excerpt(string content, string query)
    {
        const int length = 150;
        var normalized = Compose(content);
        if (normalized.Length <= length) return content;
        var offset = normalized.IndexOf(Compose(query.Trim()), StringComparison.OrdinalIgnoreCase);
        var starts = System.Globalization.StringInfo.ParseCombiningCharacters(normalized);
        if (starts.Length <= length) return content;
        var position = Array.BinarySearch(starts, Math.Max(0, offset));
        if (position < 0) position = Math.Max(0, ~position - 1);
        var first = Math.Clamp(position - 36, 0, starts.Length - length);
        var last = first + length;
        var end = last < starts.Length ? starts[last] : normalized.Length;
        return (first == 0 ? "" : "…") + normalized[starts[first]..end] + (last == starts.Length ? "" : "…");
    }

    internal static string Compose(string value)
    {
        try { return value.Normalize(); }
        catch (ArgumentException) { return value; }
    }

    private static int MatchScore(string content, string query)
    {
        if (string.Equals(content, query, StringComparison.OrdinalIgnoreCase)) return 100;
        var found = 0;
        var whole = false;
        int start = 0;
        while (start < content.Length)
        {
            var hit = content.IndexOf(query, start, StringComparison.OrdinalIgnoreCase);
            if (hit == -1) break;
            found++;
            start = hit + query.Length;
            whole |= (hit == 0 || !char.IsLetterOrDigit(content[hit - 1])) &&
                (start == content.Length || !char.IsLetterOrDigit(content[start]));
            if (found >= 3 && whole) break;
        }
        return found == 0 ? 0 : 44 + 12 * Math.Min(found, 3) + (whole ? 16 : 0);
    }
}
