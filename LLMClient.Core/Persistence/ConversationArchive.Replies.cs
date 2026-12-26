using System.Globalization;

namespace LLMClient.Core.Persistence;

public readonly record struct ReplyReference(int ThreadId, int MessageId);
public sealed record OriginalQuestion(string Text);
public sealed record EarlierMessage(string Text);
public sealed record NoQuestion;
public union ReplyPrompt(OriginalQuestion, EarlierMessage, NoQuestion);
public sealed record SavedReply(string Answer, ReplyPrompt Prompt)
{
    public const int QueryLimit = 200;

    // Seed a local search without the formatting instruction that often
    // follows a question. The complete original text remains available.
    public string SuggestedQuery()
    {
        var text = Prompt switch
        {
            OriginalQuestion q => q.Text,
            EarlierMessage earlier => earlier.Text,
            NoQuestion => ""
        };
        text = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        // Ignore leading punctuation and an embedded '?' in an address.
        var hasWord = false;
        for (var i = 0; i < Math.Min(text.Length, QueryLimit); i++)
        {
            hasWord |= char.IsLetterOrDigit(text, i);
            if (!hasWord || text[i] is not ('?' or '？' or '؟')) continue;
            var endMark = i + 1;
            while (endMark < text.Length && text[endMark] is '"' or '\'' or '”' or '»' or ')' or ']' or '!' or '?')
                endMark++;
            if (text[i] == '?' && endMark < text.Length && text[endMark] != ' ') continue;
            text = text[..endMark];
            break;
        }
        if (text.Length <= QueryLimit) return text;
        var end = 0;
        while (end < QueryLimit)
        {
            var next = end + StringInfo.GetNextTextElementLength(text.AsSpan(end));
            if (next > QueryLimit) break;
            end = next;
        }
        if (end > 0 && text[end] != ' ' && text[..end].LastIndexOf(' ') is > 0 and var boundary)
            end = boundary;
        return text[..end].TrimEnd();
    }
}

public sealed record MissingReply;
public union ReplyLookup(SavedReply, MissingReply);

public sealed partial class ConversationArchive
{
    private sealed class ReplyRow
    {
        public ReplyRow() { }
        public string Answer { get; set; } = "";
        public int? ReplyToId { get; set; }
        public string? Prompt { get; set; }
    }

    /// <summary>
    /// Read one turn from one snapshot. Earlier rows have no explicit
    /// association. For those rows expose only the preceding row in insertion
    /// order, if written by the user, always labelled as a neighbour.
    /// Never follow a missing explicit reference to an older question.
    /// </summary>
    public async Task<ReplyLookup> ReadReplyAsync(ReplyReference reply, CancellationToken ct = default)
    {
        using var access = await store.AcquireAsync(ct).ConfigureAwait(false);
        var rows = await access.Connection.QueryAsync<ReplyRow>("""
            SELECT a.Content AS Answer, a.ReplyToId, q.Content AS Prompt
            FROM Message a
            JOIN Conversation c ON c.Id = a.ConversationId
            LEFT JOIN Message q
              ON q.Id = coalesce(a.ReplyToId, (
                  SELECT p.Id FROM Message p
                  WHERE p.ConversationId = a.ConversationId AND p.Id < a.Id
                  ORDER BY p.Id DESC LIMIT 1
              )) AND q.ConversationId = a.ConversationId AND q.IsUser = 1
            WHERE a.Id = ? AND a.ConversationId = ? AND a.IsUser = 0
            """, reply.MessageId, reply.ThreadId).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (rows is not [var row] || string.IsNullOrWhiteSpace(row.Answer)) return new MissingReply();
        ReplyPrompt prompt = string.IsNullOrWhiteSpace(row.Prompt) ? new NoQuestion()
            : row.ReplyToId is null ? new EarlierMessage(row.Prompt) : new OriginalQuestion(row.Prompt);
        return new SavedReply(row.Answer, prompt);
    }
}
