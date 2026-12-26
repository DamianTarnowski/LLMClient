using LLMClient.Models;
using LLMClient.Services.LocalSearch;
using Microsoft.Extensions.Logging;

namespace LLMClient.Services;

/// <summary>One verified encoder for the selected local model. Unavailable
/// inference leaves the item pending, so text search can still be used.</summary>
public sealed class MultiModelEmbeddingService : IEmbeddingService, IAsyncDisposable, IDisposable
{
    private const string Selected = "EmbeddingService_SelectedModelId";
    private readonly IDeviceMemoryService _memory;
    private readonly ILogger<MultiModelEmbeddingService> _logger;
    private readonly string _root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "LLMClient", "Data", "models");
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly SemaphoreSlim _selection = new(1, 1);
    private readonly CancellationTokenSource _shutdown = new();
    private volatile string? _damaged;
    private volatile EmbeddingModelInfo _current;
    private volatile OnnxTextEncoder? _encoder;
    private bool _disposed;

    public MultiModelEmbeddingService(ILogger<MultiModelEmbeddingService> logger, IDeviceMemoryService memory)
    {
        _logger = logger;
        _memory = memory;
        var id = Preferences.Get(Selected, "");
        _current = EmbeddingModels.All.FirstOrDefault(m => m.Id == id) ?? GetRecommendedModelForDevice();
    }

    public string ModelVersion => EncoderFiles.For(_current.Id).IndexVersion;
    public bool IsInitialized => _encoder is not null;
    public EmbeddingModelInfo CurrentModel => _current;
    public IReadOnlyList<EmbeddingModelInfo> AvailableModels => EmbeddingModels.All;
    public event Action<double>? DownloadProgress;
    public event Action<string>? ModelChanged;

    public static EmbeddingModelInfo GetRecommendedModelForDevice() =>
        OperatingSystem.IsAndroid() || OperatingSystem.IsIOS()
            ? EmbeddingModels.Compact
            : EmbeddingModels.GetRecommendedForRAM(GC.GetGCMemoryInfo().TotalAvailableMemoryBytes);

    public static int GetDeviceRAMInGB() => (int)(GC.GetGCMemoryInfo().TotalAvailableMemoryBytes >> 30);

    public Task<bool> IsModelDownloadedAsync() => IsModelDownloadedAsync(_current.Id);

    public Task<bool> IsModelDownloadedAsync(string modelId) =>
        Task.FromResult(_damaged != modelId && AvailableModels.Any(m => m.Id == modelId) &&
            EncoderFiles.For(modelId).HasFiles(_root));

    public Task InitializeAsync() => InitializeAsync(default);

    public async Task InitializeAsync(CancellationToken ct)
    {
        if (!await OpenAsync(null, true, ct).ConfigureAwait(false))
            throw new InvalidOperationException("The selected search model could not be opened.");
    }

    public Task<bool> OpenInstalledAsync(CancellationToken ct = default) => OpenAsync(null, false, ct);

    public Task<bool> SelectModelAsync(string modelId, CancellationToken ct = default)
    {
        var next = AvailableModels.FirstOrDefault(m => m.Id == modelId);
        return next is null ? Task.FromResult(false) : OpenAsync(next, true, ct);
    }

    private async Task<bool> OpenAsync(EmbeddingModelInfo? target, bool download, CancellationToken ct)
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct, _shutdown.Token);
        var token = lifetime.Token;
        await _selection.WaitAsync(token).ConfigureAwait(false);
        string? activated = null;
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var next = target ?? _current;
            if (_encoder is not null && next.Id == _current.Id) return true;
            var files = EncoderFiles.For(next.Id);
            if (!download && !files.HasFiles(_root)) return false;

            // Transfers and file verification never evict a working engine or
            // occupy its inference lock, including cancellation during resume.
            try
            {
                await files.EnsureAsync(_root, download, new FileProgress(this), token).ConfigureAwait(false);
                if (_damaged == next.Id) _damaged = null;
            }
            catch (InvalidDataException)
            {
                _damaged = next.Id;
                return false;
            }

            await _gate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                var old = _encoder;
                if (old is not null)
                {
                    _encoder = null;
                    await old.DisposeAsync().ConfigureAwait(false);
                }

                OnnxTextEncoder? prepared = null;
                try
                {
                    token.ThrowIfCancellationRequested();
                    if (OperatingSystem.IsAndroid() || OperatingSystem.IsIOS())
                    {
                        var ram = _memory.GetAvailableRamMB();
                        var reserve = (files.Weights.Bytes >> 20) + 384;
                        if (ram > 0 && ram < reserve) return false;
                    }
                    prepared = await OnnxTextEncoder.OpenVerifiedAsync(files, _root, token).ConfigureAwait(false);
                    token.ThrowIfCancellationRequested();
                    Preferences.Set(Selected, next.Id);
                    if (next.Id != _current.Id) activated = next.Id;
                    _current = next;
                    _encoder = prepared;
                    prepared = null;
                    return true;
                }
                finally
                {
                    if (prepared is not null) await prepared.DisposeAsync().ConfigureAwait(false);
                    if (old is not null && _encoder is null && !_shutdown.IsCancellationRequested)
                    {
                        try
                        {
                            _encoder = await OnnxTextEncoder.OpenAsync(EncoderFiles.For(_current.Id),
                                _root, false, ct: _shutdown.Token).ConfigureAwait(false);
                        }
                        catch (Exception ex)
                        {
                            _logger.LogWarning("Previous model unavailable ({Reason})", ex.GetType().Name);
                        }
                    }
                }
            }
            finally { _gate.Release(); }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            _logger.LogWarning("Search model could not start ({Reason})", ex.GetType().Name);
            return false;
        }
        finally
        {
            _selection.Release();
            if (activated is not null) ModelChanged?.Invoke(activated);
        }
    }

    private sealed class FileProgress(MultiModelEmbeddingService owner) : IProgress<double>
    {
        public void Report(double value) => owner.DownloadProgress?.Invoke(value);
    }

    public Task<float[]?> GenerateEmbeddingAsync(string text, bool isQuery = false) =>
        GenerateEmbeddingAsync(text, isQuery, default);

    public async Task<float[]?> GenerateEmbeddingAsync(string text, bool isQuery, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        using var request = CancellationTokenSource.CreateLinkedTokenSource(ct, _shutdown.Token);
        await _gate.WaitAsync(request.Token).ConfigureAwait(false);
        try
        {
            if (_encoder is not { } encoder) return null;
            return await encoder.EncodeAsync(text, isQuery, request.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            _logger.LogWarning("Embedding unavailable ({Reason})", ex.GetType().Name);
            return null;
        }
        finally { _gate.Release(); }
    }

    public byte[] FloatArrayToBytes(float[] embedding)
    {
        if (embedding.Length != _current.Dimensions || !embedding.All(float.IsFinite))
            throw new InvalidDataException("This vector does not match the selected encoder.");
        var data = new byte[embedding.Length * sizeof(float)];
        Buffer.BlockCopy(embedding, 0, data, 0, data.Length);
        return data;
    }

    public float[] BytesToFloatArray(byte[] bytes)
    {
        if (bytes.Length != _current.Dimensions * sizeof(float)) return [];
        var result = new float[bytes.Length / sizeof(float)];
        Buffer.BlockCopy(bytes, 0, result, 0, bytes.Length);
        return result.All(float.IsFinite) ? result : [];
    }

    public float CalculateSimilarity(float[] embedding1, float[] embedding2)
    {
        if (embedding1.Length != _current.Dimensions || embedding2.Length != embedding1.Length) return 0;
        double dot = 0;
        for (var i = 0; i < embedding1.Length; i++) dot += (double)embedding1[i] * embedding2[i];
        return double.IsFinite(dot) ? Math.Clamp((float)dot, -1, 1) : 0;
    }

    public async ValueTask DisposeAsync()
    {
        await _shutdown.CancelAsync().ConfigureAwait(false);
        await _selection.WaitAsync().ConfigureAwait(false);
        try
        {
            await _gate.WaitAsync().ConfigureAwait(false);
            try
            {
                if (_disposed) return;
                _disposed = true;
                var previous = _encoder;
                _encoder = null;
                if (previous is not null) await previous.DisposeAsync().ConfigureAwait(false);
            }
            finally { _gate.Release(); }
        }
        finally { _selection.Release(); }
    }

    public void Dispose() => DisposeAsync().AsTask().GetAwaiter().GetResult();
}
