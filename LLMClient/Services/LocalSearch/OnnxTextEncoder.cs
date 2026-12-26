using Microsoft.ML.OnnxRuntime;

namespace LLMClient.Services.LocalSearch;

/// <summary>A named native tokenizer and the matching graph. One active inference
/// at a time bounds peak memory on phones. Only a tested pair can become ready.</summary>
public sealed class OnnxTextEncoder : IAsyncDisposable
{
    private readonly EncoderFiles _model;
    private readonly string _name;
    private readonly InferenceSession _session;
    private readonly string _output;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool _closed;
    private const int MaxTokens = 512;

    private OnnxTextEncoder(EncoderFiles model, string name, InferenceSession session)
    {
        _model = model;
        _name = name;
        _session = session;
        if (!session.InputMetadata.ContainsKey("input_ids") ||
            !session.InputMetadata.ContainsKey("attention_mask") ||
            session.InputMetadata.Any(p => p.Value.ElementType != typeof(long) ||
                p.Key is not ("input_ids" or "attention_mask" or "token_type_ids")))
            throw new InvalidDataException("Unexpected encoder inputs.");

        // Gemma exports both token and sentence embeddings. E5 exports
        // hidden states and needs mean pooling across the actual input.
        var rank = model.Id == EncoderFiles.E5Id ? 3 : 2;
        _output = session.OutputMetadata.Single(p => p.Value.ElementType == typeof(float) &&
            p.Value.Dimensions.Length == rank).Key;
    }

    public static async Task<OnnxTextEncoder> OpenAsync(EncoderFiles model, string root, bool download,
        IProgress<double>? progress = null, CancellationToken ct = default)
    {
        await model.EnsureAsync(root, download, progress, ct).ConfigureAwait(false);
        return await OpenVerifiedAsync(model, root, ct).ConfigureAwait(false);
    }

    internal static async Task<OnnxTextEncoder> OpenVerifiedAsync(EncoderFiles model, string root, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var name = $"index-{Guid.NewGuid():N}";
        if (await TokenizerNative.InitNamedAsync(name, model.VocabularyPath(root)).ConfigureAwait(false) != 0)
            throw new InvalidDataException("The native tokenizer could not open this vocabulary.");
        InferenceSession? session = null;
        try
        {
            session = await Task.Run(() =>
            {
                using var options = new SessionOptions
                {
                    InterOpNumThreads = 1,
                    IntraOpNumThreads = 2,
                    EnableCpuMemArena = false,
                    EnableMemoryPattern = false,
                    ExecutionMode = ExecutionMode.ORT_SEQUENTIAL,
                    GraphOptimizationLevel = model.Id == EncoderFiles.GemmaCompactId
                        ? GraphOptimizationLevel.ORT_DISABLE_ALL : GraphOptimizationLevel.ORT_ENABLE_EXTENDED
                };
                // Limit native allocations on smaller devices.
                options.AddSessionConfigEntry("session.disable_prepacking", "1");
                ct.ThrowIfCancellationRequested();
                return new InferenceSession(model.GraphPath(root), options);
            }, ct).ConfigureAwait(false);
            var encoder = new OnnxTextEncoder(model, name, session);
            _ = await encoder.EncodeAsync("test", isQuery: true, ct).ConfigureAwait(false);
            return encoder;
        }
        catch
        {
            try { session?.Dispose(); }
            finally { TokenizerNative.tokenizer_cleanup_named(name); }
            throw;
        }
    }

    public async Task<float[]> EncodeAsync(string text, bool isQuery = false, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_closed, this);
            var input = string.Concat(isQuery ? _model.QueryPrefix : _model.PassagePrefix, text);
            var scratch = new int[MaxTokens + 1];
            var count = await TokenizerNative.EncodeNamedAsync(_name, input, scratch, scratch.Length)
                .ConfigureAwait(false);
            if (count < 1) throw new InvalidDataException("No valid tokens were returned.");
            if (count > MaxTokens)
            {
                count = MaxTokens;
                scratch[count - 1] = _model.Id == EncoderFiles.E5Id ? 2 : 1;
            }
            return await Task.Run(() => Run(scratch, count, ct), ct).ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }

    private float[] Run(int[] tokens, int count, CancellationToken ct)
    {
        // No padding for a single text. E5's start token, ID zero, is valid.
        long[] shape = [1, count];
        var ids = new long[count];
        for (var i = 0; i < count; i++) ids[i] = tokens[i];
        var mask = new long[count];
        Array.Fill(mask, 1L);
        using var idInput = OrtValue.CreateTensorValueFromMemory(ids, shape);
        using var maskInput = OrtValue.CreateTensorValueFromMemory(mask, shape);
        using var types = _session.InputMetadata.ContainsKey("token_type_ids")
            ? OrtValue.CreateTensorValueFromMemory(new long[count], shape) : null;
        Dictionary<string, OrtValue> inputs = new()
        {
            ["input_ids"] = idInput,
            ["attention_mask"] = maskInput
        };
        if (types is not null) inputs["token_type_ids"] = types;
        using var options = new RunOptions();
        using var cancellation = ct.Register(static state => ((RunOptions)state!).Terminate = true, options);
        ct.ThrowIfCancellationRequested();
        using var output = RunWithCancellation(options, inputs, ct);
        ct.ThrowIfCancellationRequested();
        var tensor = output.Single();
        var actual = tensor.GetTensorTypeAndShape().Shape;
        var data = tensor.GetTensorDataAsSpan<float>();
        var width = _model.Dimensions;
        var vector = new float[width];
        if (actual is [1, var size] && size == width)
        {
            data.CopyTo(vector);
        }
        else if (actual is [1, var length, var hidden] && length == count && hidden == width)
        {
            for (var row = 0; row < count; row++)
                for (var column = 0; column < width; column++)
                    vector[column] += data[row * width + column];
            for (var i = 0; i < width; i++) vector[i] /= count;
        }
        else throw new InvalidDataException("Unexpected embedding shape.");

        double sum = 0;
        foreach (var value in vector) sum += (double)value * value;
        if (!double.IsFinite(sum) || sum <= 0) throw new InvalidDataException("Invalid embedding.");
        var norm = Math.Sqrt(sum);
        for (var i = 0; i < width; i++) vector[i] = (float)(vector[i] / norm);
        return vector;
    }

    private IDisposableReadOnlyCollection<OrtValue> RunWithCancellation(
        RunOptions options, IReadOnlyDictionary<string, OrtValue> inputs, CancellationToken ct)
    {
        try { return _session.Run(options, inputs, [_output]); }
        catch (OnnxRuntimeException ex) when (ct.IsCancellationRequested)
        {
            throw new OperationCanceledException("Inference was cancelled.", ex, ct);
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_closed) return;
            _closed = true;
            await Task.Run(() =>
            {
                try { _session.Dispose(); }
                finally { TokenizerNative.tokenizer_cleanup_named(_name); }
            }).ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }
}
