using LLMClient.Core.Models;
using SQLite;

namespace LLMClient.Core.Persistence;

/// <summary>Keep only thread previews and the active text timeline in the conversation browser.</summary>
public sealed partial class ConversationArchive(LocalDatabase store)
{
    // White space accepted by string.IsNullOrWhiteSpace, including NBSP.
    private const string Blanks = "\t\n\v\f\r \u0085\u00A0\u1680\u2000\u2001\u2002\u2003\u2004\u2005\u2006" +
                                  "\u2007\u2008\u2009\u200A\u2028\u2029\u202F\u205F\u3000";

    public static void Migrate(SQLiteConnection db)
    {
        db.CreateTable<Conversation>();
        db.CreateTable<Message>();
        db.Execute("""
            CREATE INDEX IF NOT EXISTS IX_Message_Conversation_Timeline
            ON Message (ConversationId, Timestamp, Id)
            """);
        // A legacy reply can only refer to an earlier insertion. Local
        // timestamps may repeat or move backwards during a clock change.
        db.Execute("""
            CREATE INDEX IF NOT EXISTS IX_Message_Conversation_Insertion
            ON Message (ConversationId, Id)
            """);
        // One small index entry per saved attachment. An empty string in
        // an older row is not a picture. The timeline only needs the IDs.
        db.Execute("""
            CREATE INDEX IF NOT EXISTS IX_Message_StoredImage
            ON Message (ConversationId, Id) WHERE ImageBase64 <> ''
            """);
        // Cover counts without reading the full text or binary columns.
        db.Execute("""
            CREATE INDEX IF NOT EXISTS IX_Message_IndexState
            ON Message (EmbeddingVersion, Embedding IS NOT NULL, Id)
            WHERE trim(Content, char(9,10,13,32)) <> ''
            """);
    }

    private sealed class Preview
    {
        public Preview() { }
        public int Id { get; set; }
        public string Title { get; set; } = "";
        public DateTime CreatedAt { get; set; }
        public int AiModelId { get; set; }
        public string? Summary { get; set; }
        public DateTime? LastAt { get; set; }
    }

    public async Task<List<Conversation>> ReadIndexAsync()
    {
        using var access = await store.AcquireAsync().ConfigureAwait(false);
        var rows = await access.Connection.QueryAsync<Preview>("""
            SELECT c.Id, c.Title, c.CreatedAt, c.AiModelId,
                   substr(m.Content, 1, 120) AS Summary, m.Timestamp AS LastAt
              FROM Conversation c
              LEFT JOIN Message m ON m.Id = (
                  SELECT Id FROM Message WHERE ConversationId = c.Id
                   AND (IsUser = 1 OR trim(Content, ?) <> '' OR ImagePath <> '' OR ImageBase64 <> '')
                   ORDER BY Timestamp DESC, Id DESC LIMIT 1
              )
             ORDER BY COALESCE(m.Timestamp, c.CreatedAt) DESC, c.Id DESC
            """, Blanks).ConfigureAwait(false);

        List<Conversation> result = new(rows.Count);
        foreach (var row in rows)
        {
            var conversation = new Conversation
            {
                Id = row.Id, Title = row.Title, CreatedAt = row.CreatedAt, AiModelId = row.AiModelId
            };
            conversation.SetPreview(row.Summary, row.LastAt);
            result.Add(conversation);
        }
        return result;
    }

    private sealed class TimelineRow
    {
        public TimelineRow() { }
        public int Id { get; set; }
        public int ConversationId { get; set; }
        public int? ReplyToId { get; set; }
        public string Content { get; set; } = "";
        public bool IsUser { get; set; }
        public DateTime Timestamp { get; set; }
        public string? ImagePath { get; set; }
        public string? EmbeddingVersion { get; set; }
        public bool HasStoredImage { get; set; }
    }

    public async Task<List<Message>> ReadTimelineAsync(int conversationId)
    {
        using var access = await store.AcquireAsync().ConfigureAwait(false);
        // Keep binary payloads out of the list. A visible image can be read by ID.
        var rows = await access.Connection.QueryAsync<TimelineRow>("""
            SELECT Id, ConversationId, ReplyToId, coalesce(Content, '') AS Content, IsUser, Timestamp, ImagePath, EmbeddingVersion,
                   Id IN (SELECT Id FROM Message WHERE ConversationId = ? AND ImageBase64 <> '') AS HasStoredImage
              FROM Message WHERE ConversationId = ? ORDER BY Timestamp, Id
            """, conversationId, conversationId).ConfigureAwait(false);
        // Keep interrupted, empty checkpoints out of the timeline without
        // deleting any data or concealing an image-only message.
        rows.RemoveAll(row => !row.IsUser && string.IsNullOrWhiteSpace(row.Content) &&
            string.IsNullOrEmpty(row.ImagePath) && !row.HasStoredImage);
        return rows.ConvertAll(row => new Message
        {
            Id = row.Id, ConversationId = row.ConversationId, ReplyToId = row.ReplyToId,
            IsUser = row.IsUser, Content = row.Content, Timestamp = row.Timestamp, ImagePath = row.ImagePath,
            EmbeddingVersion = row.EmbeddingVersion, HasStoredImage = row.HasStoredImage
        });
    }

    public async Task<(int Conversations, int Messages)> CountAsync()
    {
        using var access = await store.AcquireAsync().ConfigureAwait(false);
        var db = access.Connection;
        var threads = await db.ExecuteScalarAsync<int>("SELECT count(*) FROM Conversation").ConfigureAwait(false);
        var messages = await db.ExecuteScalarAsync<int>("SELECT count(*) FROM Message").ConfigureAwait(false);
        return (threads, messages);
    }

    public async Task<bool> WriteEmbeddingAsync(int id, string source, byte[] vector, string version)
    {
        using var access = await store.AcquireAsync().ConfigureAwait(false);
        var changed = await access.Connection.ExecuteAsync("""
            UPDATE Message SET Embedding = ?, EmbeddingVersion = ?
             WHERE Id = ? AND Content = ?
            """, vector, version, id, source).ConfigureAwait(false);
        return changed == 1;
    }

    public sealed class IndexStatus
    {
        public int LastId { get; set; }
        public int Total { get; set; }
        public int Current { get; set; }
        public int Missing { get; set; }
        public int Outdated => Total - Current - Missing;
        public int Pending => Total - Current;
    }

    public async Task<IndexStatus> ReadStatusAsync(string version)
    {
        using var access = await store.AcquireAsync().ConfigureAwait(false);
        var rows = await access.Connection.QueryAsync<IndexStatus>("""
            SELECT COALESCE(max(Id), 0) AS LastId, count(*) AS Total,
                   count(*) FILTER (WHERE Embedding IS NOT NULL AND EmbeddingVersion = ?) AS Current,
                   count(*) FILTER (WHERE Embedding IS NULL) AS Missing
              FROM Message WHERE trim(Content, char(9,10,13,32)) <> ''
            """, version).ConfigureAwait(false);
        return rows.Single();
    }

    public async IAsyncEnumerable<IReadOnlyList<Message>> PendingPagesAsync(string version, int lastId,
        int pageSize = 50, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(pageSize);
        long after = -1;
        while (after < lastId)
        {
            ct.ThrowIfCancellationRequested();
            List<Message> rows;
            using (var access = await store.AcquireAsync(ct).ConfigureAwait(false))
                rows = await access.Connection.QueryAsync<Message>("""
                    SELECT Id, ConversationId, Content, IsUser, Timestamp
                      FROM Message WHERE Id > ? AND Id <= ?
                       AND (Embedding IS NULL OR EmbeddingVersion IS NULL OR EmbeddingVersion <> ?)
                       AND trim(Content, char(9,10,13,32)) <> ''
                     ORDER BY Id LIMIT ?
                    """, after, lastId, version, pageSize).ConfigureAwait(false);
            if (rows.Count == 0) yield break;
            after = rows[^1].Id;
            yield return rows;
        }
    }

    public async Task<List<Message>> ReadPendingAsync(string version)
    {
        var status = await ReadStatusAsync(version).ConfigureAwait(false);
        List<Message> rows = new(status.Pending);
        if (status.Pending != 0)
            await foreach (var page in PendingPagesAsync(version, status.LastId)) rows.AddRange(page);
        return rows;
    }

    /// <summary>Only the authoring session may advance the stored text. Never
    /// overwrite an unrelated edit, resurrect a deletion or retain a stale index.</summary>
    public async Task<bool> ReviseTextAsync(int conversationId, int id, string previous, string text)
    {
        using var access = await store.AcquireAsync().ConfigureAwait(false);
        var changed = await access.Connection.ExecuteAsync("""
            UPDATE Message SET Content = ?, Embedding = NULL, EmbeddingVersion = NULL
             WHERE ConversationId = ? AND Id = ? AND Content = ?
            """, text, conversationId, id, previous).ConfigureAwait(false);
        return changed == 1;
    }

    /// <summary>
    /// Delete one conversation and, when needed, create its empty replacement
    /// in the very same transaction. Publish the new ID only after commit.
    /// </summary>
    public async Task<Conversation?> DeleteThreadAsync(int conversationId, string emptyTitle, DateTime now, int modelId)
    {
        using var access = await store.AcquireAsync().ConfigureAwait(false);
        Conversation? replacement = null;
        await access.Connection.RunInTransactionAsync(db =>
        {
            db.Execute("DELETE FROM Message WHERE ConversationId = ?", conversationId);
            db.Delete<Conversation>(conversationId);
            if (db.ExecuteScalar<int>("SELECT EXISTS(SELECT 1 FROM Conversation)") != 0) return;
            replacement = new Conversation { Title = emptyTitle, CreatedAt = now, AiModelId = modelId };
            db.Insert(replacement);
        }).ConfigureAwait(false);
        return replacement;
    }

    public async Task<bool> DeleteEmptyAsync(int conversationId, int id)
    {
        using var access = await store.AcquireAsync().ConfigureAwait(false);
        var changed = await access.Connection.ExecuteAsync("""
            DELETE FROM Message WHERE ConversationId = ? AND Id = ?
             AND IsUser = 0 AND trim(coalesce(Content, ''), ?) = ''
             AND coalesce(ImagePath, '') = '' AND coalesce(ImageBase64, '') = ''
            """, conversationId, id, Blanks).ConfigureAwait(false);
        return changed == 1;
    }
}
