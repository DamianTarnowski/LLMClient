namespace LLMClient.Services;

/// <summary>Local embeddings are optional. A failed or missing model returns no vector.</summary>
public interface IEmbeddingService
{
    Task InitializeAsync();
    Task<bool> IsModelDownloadedAsync();
    Task<float[]?> GenerateEmbeddingAsync(string text, bool isQuery = false);
    async Task<float[]?> GenerateEmbeddingAsync(string text, bool isQuery, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return await GenerateEmbeddingAsync(text, isQuery).WaitAsync(ct);
    }
    byte[] FloatArrayToBytes(float[] embedding);
    float[] BytesToFloatArray(byte[] bytes);
    float CalculateSimilarity(float[] embedding1, float[] embedding2);
    string ModelVersion { get; }
    bool IsInitialized { get; }
    event Action<double> DownloadProgress;
}
