namespace LLMClient.Services;

/// <summary>One isolated native tokenizer per visible lab page.</summary>
public sealed class TokenLab : IAsyncDisposable
{
    // A quick pop/push can race native initialization, which cannot be
    // cancelled mid-call. Wait for the retiring page to release its model.
    private static readonly SemaphoreSlim Slot = new(1, 1);
    private const string Asset = "lab/tokenizer.json";
    private readonly string _name = $"text-preview-{Guid.NewGuid():N}";
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool _ready;
    private bool _closed;

    public static bool Available => OperatingSystem.IsAndroid() ||
        OperatingSystem.IsWindows() && File.Exists(Path.Combine(AppContext.BaseDirectory, "tokenizer_rust.dll"));

    public async Task<TokenInspection> InspectAsync(string text, CancellationToken ct)
    {
        if (!Available) return new InspectionRejected("TokenizerUnavailable");
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_closed, this);
            if (!_ready)
            {
                await Slot.WaitAsync(ct).ConfigureAwait(false);
                try { await PrepareAsync(ct).ConfigureAwait(false); }
                finally
                {
                    if (!_ready) Slot.Release();
                }
            }
            ct.ThrowIfCancellationRequested();
            if (!_ready) return new InspectionRejected("TokenizerUnavailable");
            return await TokenizerNative.InspectAsync(_name, text, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task PrepareAsync(CancellationToken ct)
    {
        // The native API accepts a path. Copy the packaged vocabulary only,
        // never the user's text, and remove that copy after initialization.
        await using var model = await FileSystem.Current.OpenAppPackageFileAsync(Asset).ConfigureAwait(false);
        var path = Path.Combine(FileSystem.Current.CacheDirectory, _name + ".json");
        var created = false;
        try
        {
            await using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                bufferSize: 64 * 1024, useAsync: true))
            {
                created = true;
                await model.CopyToAsync(file, ct).ConfigureAwait(false);
            }
            ct.ThrowIfCancellationRequested();
            _ready = await TokenizerNative.InitNamedAsync(_name, path).ConfigureAwait(false) == 0;
        }
        finally
        {
            if (created)
            {
                try { File.Delete(path); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    System.Diagnostics.Debug.WriteLine("The packaged tokenizer remains in the OS cache.");
                }
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_closed) return;
            _closed = true;
            if (_ready)
            {
                try
                {
                    await Task.Run(() => TokenizerNative.tokenizer_cleanup_named(_name)).ConfigureAwait(false);
                }
                finally
                {
                    _ready = false;
                    Slot.Release();
                }
            }
        }
        finally
        {
            _gate.Release();
        }
    }
}
