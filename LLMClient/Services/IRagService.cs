using LLMClient.Models;

namespace LLMClient.Services;

public enum RetrievalMode
{
    Vector,
    Keyword,
    Hybrid
}

public interface IRagService
{
    Task<RagDocument> AddDocumentAsync(string filePath);
    Task<RagDocument> ImportStreamAsync(string name, Stream input, CancellationToken ct = default);
    Task<RagDocument> AddDocumentFromContentAsync(string fileName, string content);
    Task<List<RagDocument>> GetDocumentsAsync(bool includeContent = true);
    Task DeleteDocumentAsync(int documentId);
    Task<string> GetRelevantContextAsync(string query, int topK = 3, float minSimilarity = 0.5f, RetrievalMode mode = RetrievalMode.Hybrid);
    Task<RetrievalResult> GetRelevantContextWithTraceAsync(string query, int topK = 3, float minSimilarity = 0.5f, RetrievalMode mode = RetrievalMode.Hybrid, CancellationToken ct = default);
    Task GenerateEmbeddingsAsync(IProgress<string>? progress = null, CancellationToken cancellationToken = default);
    Task<int> GetPendingChunksCountAsync();
    Task ClearAllEmbeddingsAsync();
}
