using LLMClient.Core.Models;
using SQLite;

namespace LLMClient.Core.Persistence;

public static class DocumentLibrary
{
    public static async Task<RagDocument> ImportAsync(SQLiteAsyncConnection connection,
        string fileName, string content, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var ranges = PassageSplitter.Split(content);
        var document = new RagDocument { FileName = fileName, Content = content, CreatedAt = DateTime.Now };
        await connection.RunInTransactionAsync(db =>
        {
            ct.ThrowIfCancellationRequested();
            db.Insert(document);
            for (var index = 0; index < ranges.Count; index++)
            {
                ct.ThrowIfCancellationRequested();
                var range = ranges[index];
                db.Insert(new RagChunk
                {
                    DocumentId = document.Id,
                    ChunkIndex = index,
                    Content = content[range.Start..range.End],
                    SourceStart = range.Start,
                    SourceEnd = range.End
                });
            }
        }).ConfigureAwait(false);
        document.ChunkCount = ranges.Count;
        return document;
    }

    /// <summary>One snapshot, no per-document query and no vector payloads.</summary>
    public static async Task<List<RagDocument>> ReadAsync(SQLiteAsyncConnection connection,
        bool includeContent = true, string? version = null)
    {
        const string query = """
            SELECT d.Id, d.FileName, CASE WHEN ? THEN d.Content ELSE '' END AS Content, d.CreatedAt,
                   coalesce(parts.Total, 0) AS Total, coalesce(parts.Ready, 0) AS Ready
            FROM RagDocument AS d
            LEFT JOIN (
                SELECT DocumentId, count(*) AS Total,
                   sum(CASE WHEN length(Embedding) > 0 AND EncoderVersion = ? THEN 1 ELSE 0 END) AS Ready
                FROM RagChunk GROUP BY DocumentId
            ) AS parts ON parts.DocumentId = d.Id
            ORDER BY d.Id DESC
            """;
        var rows = await connection.QueryAsync<DocumentRow>(query, includeContent, version).ConfigureAwait(false);
        return [.. rows.Select(row => new RagDocument
        {
            Id = row.Id,
            FileName = row.FileName,
            Content = row.Content,
            CreatedAt = row.CreatedAt,
            ChunkCount = row.Total,
            IndexedChunkCount = row.Ready
        })];
    }

    public static Task<int> CountPendingAsync(SQLiteAsyncConnection db, string? version = null) =>
        db.ExecuteScalarAsync<int>("""
            SELECT count(*) FROM RagChunk WHERE Embedding IS NULL OR length(Embedding) = 0
                OR EncoderVersion IS NULL OR EncoderVersion IS NOT ?
            """, version);

    public static async Task<bool> WriteVectorAsync(SQLiteAsyncConnection db, RagChunk chunk)
    {
        if (chunk.Embedding is { Length: > 0 } && string.IsNullOrWhiteSpace(chunk.EncoderVersion))
            return false;
        return await db.ExecuteAsync("""
            UPDATE RagChunk SET Embedding = ?, EmbeddingVersion = ?, EncoderVersion = ?
             WHERE Id = ? AND DocumentId = ? AND Content = ?
            """, chunk.Embedding, chunk.EmbeddingVersion, chunk.EncoderVersion,
                chunk.Id, chunk.DocumentId, chunk.Content).ConfigureAwait(false) == 1;
    }

    public static Task DeleteAsync(SQLiteAsyncConnection connection, int documentId) =>
        connection.RunInTransactionAsync(db =>
        {
            db.Table<RagChunk>().Delete(part => part.DocumentId == documentId);
            db.Delete<RagDocument>(documentId);
        });

    private sealed class DocumentRow
    {
        public int Id { get; set; }
        public string FileName { get; set; } = string.Empty;
        public string Content { get; set; } = string.Empty;
        public DateTime CreatedAt { get; set; }
        public int Total { get; set; }
        public int Ready { get; set; }
    }
}
