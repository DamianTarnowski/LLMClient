#if WINDOWS || ANDROID
using System.Text;
using Microsoft.Extensions.Logging;
using LLama;
using LLama.Common;
using LLama.Abstractions;
using LLama.Sampling;
using LLama.Native;
using LLMClient.Core.Persistence;
using LLMClient.Models;

namespace LLMClient.Services;

public sealed record GgufModelInfo(string Id, string DisplayName, string ChatTemplate, long EstimatedRamMB,
    string[] SupportedLanguages)
{
    public ModelArtifact Asset { get; } = GgufCatalog.For(Id);
    public string HuggingFaceRepo => Asset.Repository;
    public string FileName => Asset.Name;
    public long SizeInMB => (Asset.Bytes + 999_999) / 1_000_000;
    public string SizeText => SizeInMB >= 1000 ? $"{SizeInMB / 1000.0:F2} GB" : $"{SizeInMB} MB";
}

public sealed class LlamaSharpLocalModelService : ILocalModelService, IDisposable
{
    private readonly ILogger<LlamaSharpLocalModelService> _logger;
    private LLamaWeights? _weights;
    private ILLamaExecutor? _executor;
    private volatile LocalModelState _state = LocalModelState.NotDownloaded;
    private readonly string _modelDir;
    private GgufModelInfo _selectedModel;
    private string ModelPath => Path.Combine(_modelDir, _selectedModel.FileName);
    private CancellationTokenSource? _transfer;
    private CancellationTokenSource? _active;
    private LocalModelState? _completed;
    private int _closing;
    private int _unloading;
    private bool Stopping => Volatile.Read(ref _closing) != 0 || Volatile.Read(ref _unloading) != 0;

    public static IReadOnlyList<GgufModelInfo> AvailableModels { get; } =
    [
        new("gemma-3-1b-it", "Gemma 3 1B Instruct", "gemma", 1500, ["en", "pl", "de", "es", "fr", "it", "ja", "ko", "zh", "ru"]),
        new("gemma-3-1b-it-q8", "Gemma 3 1B Instruct (Q8)", "gemma", 2000, ["en", "pl", "de", "es", "fr", "it", "ja", "ko", "zh", "ru"]),
        new("qwen2.5-0.5b-it", "Qwen2.5 0.5B Instruct", "chatml", 800, ["en", "pl", "de", "es", "fr", "it", "ja", "ko", "zh", "ru"]),
        new("qwen2-0.5b-it", "Qwen2 0.5B Instruct", "chatml", 700, ["en", "pl", "de", "es", "fr", "it", "ja", "ko", "zh", "ru"]),
        new("gemma-3-4b-it", "Gemma 3 4B Instruct", "gemma", 5000, ["en", "pl", "de", "es", "fr", "it", "ja", "ko", "zh", "ru"]),
        new("gemma-3-4b-it-q8", "Gemma 3 4B Instruct (Q8)", "gemma", 7000, ["en", "pl", "de", "es", "fr", "it", "ja", "ko", "zh", "ru"]),
        new("gemma-3-12b-it", "Gemma 3 12B Instruct", "gemma", 12000, ["en", "pl", "de", "es", "fr", "it", "ja", "ko", "zh", "ru"]),
        new("gemma-3n-4b-it", "Gemma 3n E4B Instruct", "gemma", 6400, ["en", "pl", "de", "es", "fr", "it", "ja", "ko", "zh", "ru"]),
        new("gemma-3n-2b-it", "Gemma 3n E2B Instruct", "gemma", 4600, ["en", "pl", "de", "es", "fr", "it", "ja", "ko", "zh", "ru"]),
        new("smollm2-1.7b-it", "SmolLM2 1.7B Instruct", "chatml", 2000, ["en"]),
        new("tinyllama-1.1b-chat", "TinyLlama 1.1B Chat", "chatml", 1000, ["en"]),
        new("qwen3-1.7b-it", "Qwen3 1.7B", "chatml", 2000, ["en", "pl", "de", "es", "fr", "it", "ja", "ko", "zh", "ru"]),
        new("qwen3-4b-it", "Qwen3 4B Instruct", "chatml", 4500, ["en", "pl", "de", "es", "fr", "it", "ja", "ko", "zh", "ru"]),
        new("phi-3-mini", "Phi-3 Mini 3.8B", "chatml", 4000, ["en"])
    ];

    private LocalModelInfo _modelInfo;
    private readonly DatabaseService? _database;
    private readonly SemaphoreSlim _genLock = new(1, 1);

    public LlamaSharpLocalModelService(ILogger<LlamaSharpLocalModelService> logger, DatabaseService? database = null)
    {
        _logger = logger;
        _database = database;
#if ANDROID
        try
        {
            var nativeLibDir = Android.App.Application.Context.ApplicationInfo?.NativeLibraryDir;
            if (!string.IsNullOrEmpty(nativeLibDir))
            {
                var llamaPath = Path.Combine(nativeLibDir, "libllama.so");
                if (File.Exists(llamaPath))
                {
                    NativeLibraryConfig.LLama.WithLibrary(llamaPath);
                    _logger.LogInformation("[LLamaSharp] Android: Using native library from {Path}", llamaPath);
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[LLamaSharp] Android: Failed to configure native library path");
        }
        _modelDir = Path.Combine(Microsoft.Maui.Storage.FileSystem.AppDataDirectory, "Models", "gguf");
#else
        _modelDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LLMClient", "Models", "gguf");
#endif
        try { Directory.CreateDirectory(_modelDir); }
        catch (Exception ex) { _logger.LogError(ex, "[LLamaSharp] Cannot create model dir: {Dir}", _modelDir); throw; }

        var savedModelId = LoadSelectedModelId();
        _selectedModel = AvailableModels.FirstOrDefault(m => m.Id == savedModelId) ?? AvailableModels.First(m => m.Id == "qwen2.5-0.5b-it");
        _modelInfo = CreateModelInfo();
        _state = InstalledState();
    }

    public IReadOnlyList<GgufModelInfo> GetAvailableModels() => AvailableModels;
    public GgufModelInfo SelectedModel => _selectedModel;

    public async Task<bool> SelectModelAsync(string modelId)
    {
        var next = AvailableModels.FirstOrDefault(m => m.Id == modelId);
        if (next is null || !await BeginChangeAsync(cancelTransfer: true)) return false;
        try
        {
            if (Stopping) return false;
            if (_selectedModel.Id == next.Id) return true;
            Microsoft.Maui.Storage.Preferences.Set("LlamaSharp_SelectedModelId", next.Id);
            ReleaseWeights();
            _selectedModel = next;
            _modelInfo = CreateModelInfo();
            SetState(InstalledState());
            return true;
        }
        finally { FinishOperation(); }
    }

    public Task<Dictionary<string, bool>> GetDownloadedModelsAsync() =>
        Task.FromResult(AvailableModels.ToDictionary(m => m.Id, m => m.Asset.IsPresent(Path.Combine(_modelDir, m.FileName))));

    private LocalModelInfo CreateModelInfo() => new()
    {
        ModelId = _selectedModel.Id,
        DisplayName = _selectedModel.DisplayName,
        Version = _selectedModel.Asset.Revision[..12],
        SizeInMB = _selectedModel.SizeInMB,
        RequiredRamMB = _selectedModel.EstimatedRamMB,
        HuggingFaceRepo = _selectedModel.HuggingFaceRepo,
        SupportedLanguages = _selectedModel.SupportedLanguages,
        IsOnboardingCapable = true,
        SupportsRealtimeChat = true
    };

    private static string LoadSelectedModelId()
    {
        // Default to Qwen 2.5 - more stable than Gemma 3 on llama.cpp Android
        try { return Microsoft.Maui.Storage.Preferences.Get("LlamaSharp_SelectedModelId", "qwen2.5-0.5b-it"); }
        catch { return "qwen2.5-0.5b-it"; }
    }

    private LocalModelState InstalledState() => _selectedModel.Asset.IsPresent(ModelPath)
        ? LocalModelState.Downloaded : LocalModelState.NotDownloaded;

    private void SetState(LocalModelState state)
    {
        if (_state == state) return;
        _state = state;
        if (state is LocalModelState.Loading or LocalModelState.Downloading)
            Notify(() => { if (_state == state) StateChanged?.Invoke(state); });
        else
            _completed = state;
    }

    private void Notify(Action action)
    {
        if (Volatile.Read(ref _closing) != 0) return;
        MainThread.BeginInvokeOnMainThread(() =>
        {
            if (Volatile.Read(ref _closing) != 0) return;
            try { action(); }
            catch (Exception ex) { _logger.LogWarning("Model observer failed ({Reason})", ex.GetType().Name); }
        });
    }

    private async Task<bool> BeginChangeAsync(bool cancelTransfer = false)
    {
        if (Stopping) return false;
        if (_genLock.Wait(0)) return true;
        var transfer = Volatile.Read(ref _transfer);
        if (transfer is null) return false;
        if (cancelTransfer) RequestStop(transfer);
        if (!transfer.IsCancellationRequested) return false;
        await _genLock.WaitAsync().ConfigureAwait(false);
        return true;
    }

    private static void RequestStop(CancellationTokenSource? source)
    {
        try { source?.Cancel(); }
        catch (ObjectDisposedException) { }
    }

    public LocalModelState State => _state;
    public bool IsLoaded => State == LocalModelState.Loaded;
    public bool IsDownloading => State == LocalModelState.Downloading;
    public event Action<LocalModelState>? StateChanged;
    public event Action<double>? DownloadProgress;
    public event Action<string>? ErrorOccurred;
    public Task<LocalModelInfo> GetModelInfoAsync() => Task.FromResult(_modelInfo);

    public Task<bool> IsModelDownloadedAsync() => Task.FromResult(_selectedModel.Asset.IsPresent(ModelPath));

    private sealed class TransferProgress(LlamaSharpLocalModelService owner, IProgress<double>? target) : IProgress<double>
    {
        public void Report(double value)
        {
            var percent = Math.Clamp(value * 100, 0, 100);
            owner.Notify(() =>
            {
                if (!owner.IsDownloading && percent < 100) return;
                target?.Report(percent);
                owner.DownloadProgress?.Invoke(percent);
            });
        }
    }

    public async Task<bool> DownloadModelAsync(IProgress<double>? progress = null)
    {
        var requested = _selectedModel;
        if (!await BeginChangeAsync()) return false;
        using var transfer = new CancellationTokenSource();
        try
        {
            if (IsLoaded || _selectedModel != requested) return false;
            Volatile.Write(ref _transfer, transfer);
            if (Stopping) return false;
            SetState(LocalModelState.Downloading);
            await _selectedModel.Asset.EnsureAsync(ModelPath, true, new TransferProgress(this, progress),
                transfer.Token).ConfigureAwait(false);
            SetState(LocalModelState.Downloaded);
            return true;
        }
        catch (OperationCanceledException) when (transfer.IsCancellationRequested)
        {
            SetState(InstalledState());
            return false;
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Model transfer stopped ({Error})", ex.GetType().Name);
            SetState(LocalModelState.Error);
            return false;
        }
        finally
        {
            Interlocked.Exchange(ref _transfer, null);
            FinishOperation();
        }
    }

    public void CancelDownload() => RequestStop(Volatile.Read(ref _transfer));

    public async Task<bool> LoadModelAsync()
    {
        var requested = _selectedModel;
        if (!await BeginChangeAsync()) return false;
        using var operation = new CancellationTokenSource();
        try
        {
            Volatile.Write(ref _active, operation);
            if (Stopping || requested != _selectedModel) return false;
            if (IsLoaded) return true;
            if (!_selectedModel.Asset.IsPresent(ModelPath))
            {
                SetState(LocalModelState.NotDownloaded);
                return false;
            }

            SetState(LocalModelState.Loading);
            await _selectedModel.Asset.EnsureAsync(ModelPath, false, ct: operation.Token).ConfigureAwait(false);
            operation.Token.ThrowIfCancellationRequested();
            await Task.Run(() =>
            {
#if ANDROID
                OpenWeights(false);
#else
                try { OpenWeights(true); }
                catch { OpenWeights(false); }
#endif
            }, operation.Token).ConfigureAwait(false);
            operation.Token.ThrowIfCancellationRequested();
            SetState(LocalModelState.Loaded);
            return true;
        }
        catch (OperationCanceledException) when (operation.IsCancellationRequested)
        {
            ReleaseWeights();
            SetState(InstalledState());
            return false;
        }
        catch (Exception ex)
        {
            ReleaseWeights();
            _logger.LogWarning("Model could not be loaded ({Error})", ex.GetType().Name);
            SetState(LocalModelState.Error);
            return false;
        }
        finally
        {
            Interlocked.Exchange(ref _active, null);
            FinishOperation();
        }
    }

    private void OpenWeights(bool gpu)
    {
        var parameters = BuildModelParams(ModelPath, gpu);
        var weights = LLamaWeights.LoadFromFile(parameters);
        try
        {
            // StatelessExecutor owns its per-inference context.
            _executor = new StatelessExecutor(weights, parameters);
            _weights = weights;
        }
        catch
        {
            weights.Dispose();
            throw;
        }
    }

    public async Task UnloadModelAsync()
    {
        Interlocked.Increment(ref _unloading);
        CancelDownload();
        RequestStop(Volatile.Read(ref _active));
        await _genLock.WaitAsync().ConfigureAwait(false);
        try
        {
            ReleaseWeights();
            SetState(InstalledState());
        }
        finally
        {
            Interlocked.Decrement(ref _unloading);
            FinishOperation();
        }
    }

    public async Task<bool> DeleteModelAsync()
    {
        var requested = _selectedModel;
        if (!await BeginChangeAsync(cancelTransfer: true)) return false;
        try
        {
            if (Stopping || requested != _selectedModel) return false;
            ReleaseWeights();
            GgufCatalog.Remove(_modelDir, _selectedModel.Id);
            SetState(LocalModelState.NotDownloaded);
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Selected model could not be removed ({Error})", ex.GetType().Name);
            SetState(InstalledState());
            return false;
        }
        finally { FinishOperation(); }
    }

    private void ReleaseWeights()
    {
        var executor = _executor;
        var weights = _weights;
        _executor = null;
        _weights = null;
        try { (executor as IDisposable)?.Dispose(); }
        finally { weights?.Dispose(); }
    }

    private bool IsGemmaModel() => _selectedModel.ChatTemplate == "gemma" || _selectedModel.Id.Contains("gemma", StringComparison.OrdinalIgnoreCase);
    private bool IsChatMLModel() => _selectedModel.ChatTemplate == "chatml" || _selectedModel.Id.Contains("qwen", StringComparison.OrdinalIgnoreCase) || _selectedModel.Id.Contains("tinyllama", StringComparison.OrdinalIgnoreCase);

    private List<string> GetAntiPrompts()
    {
        var stops = new List<string> { "</s>" };
        if (IsGemmaModel())
        {
            stops.Add("<end_of_turn>");
        }
        else if (IsChatMLModel())
        {
            stops.Add("<" + "|im_end|" + ">");
            stops.Add("<" + "|endoftext|" + ">");
        }
        return stops;
    }

    public async Task<string> GenerateResponseAsync(string prompt, CancellationToken cancellationToken = default)
    {
        var sb = new StringBuilder();
        await foreach (var chunk in GenerateStreamingResponseAsync(prompt, cancellationToken))
            sb.Append(chunk);
        return sb.ToString();
    }

    public Task<string> GenerateResponseAsync(List<Message> conversationHistory, string newMessage, CancellationToken cancellationToken = default)
    {
        var prompt = BuildPrompt(conversationHistory, newMessage);
        return GenerateResponseAsync(prompt, cancellationToken);
    }

    private string BuildPrompt(List<Message> conversationHistory, string newMessage)
    {
        var sb = new StringBuilder();

        var historyEndsWithSameUserMessage = conversationHistory.Count > 0
            && conversationHistory[^1].IsUser
            && string.Equals(conversationHistory[^1].Content?.Trim(), newMessage?.Trim(), StringComparison.Ordinal);

        if (IsGemmaModel())
        {
            // Gemma 3 format: <bos><start_of_turn>user\n...<end_of_turn>\n<start_of_turn>model\n
            sb.Append("<bos>");
            foreach (var msg in conversationHistory.TakeLast(3))
            {
                sb.Append("<start_of_turn>");
                sb.Append(msg.IsUser ? "user" : "model");
                sb.Append('\n');
                sb.Append(msg.Content);
                sb.Append("<end_of_turn>\n");
            }
            if (historyEndsWithSameUserMessage)
            {
                sb.Append("<start_of_turn>model\n");
            }
            else
            {
                sb.Append("<start_of_turn>user\n");
                sb.Append(newMessage);
                sb.Append("<end_of_turn>\n");
                sb.Append("<start_of_turn>model\n");
            }
        }
        else if (IsChatMLModel())
        {
            // ChatML format for Qwen, TinyLlama, etc.
            var imStart = "<" + "|im_start|" + ">";
            var imEnd = "<" + "|im_end|" + ">";

            sb.Append(imStart + "system\n");
            sb.Append("You are a helpful AI assistant. Answer in the user's language." + imEnd + "\n");

            foreach (var msg in conversationHistory.TakeLast(3))
            {
                sb.Append(imStart);
                sb.Append(msg.IsUser ? "user" : "assistant");
                sb.Append('\n');
                sb.Append(msg.Content);
                sb.Append(imEnd + "\n");
            }
            if (historyEndsWithSameUserMessage)
            {
                sb.Append(imStart + "assistant\n");
            }
            else
            {
                sb.Append(imStart + "user\n");
                sb.Append(newMessage);
                sb.Append(imEnd + "\n");
                sb.Append(imStart + "assistant\n");
            }
        }
        else
        {
            // Plain format (fallback)
            sb.Append("System: You are a helpful AI assistant. Answer in the user's language.\n\n");
            foreach (var msg in conversationHistory.TakeLast(3))
            {
                sb.Append(msg.IsUser ? "User: " : "Assistant: ");
                sb.Append(msg.Content);
                sb.Append('\n');
            }
            if (historyEndsWithSameUserMessage)
            {
                sb.Append("Assistant: ");
            }
            else
            {
                sb.Append("User: ");
                sb.Append(newMessage);
                sb.Append("\nAssistant: ");
            }
        }

        return sb.ToString();
    }

    public async IAsyncEnumerable<string> GenerateStreamingResponseAsync(string prompt, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var requested = _selectedModel;
        await _genLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        using var generation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        try
        {
            Volatile.Write(ref _active, generation);
            if (Stopping || requested != _selectedModel || !IsLoaded || _executor is null)
                throw new InvalidOperationException("Model not loaded");
            _logger.LogInformation("Starting local inference with {ModelId} and {Length} input characters",
                _selectedModel.Id, prompt.Length);

            var settings = _database is null ? null : await _database.GetModelSettingsAsync().ConfigureAwait(false);
            using var samplingPipeline = new DefaultSamplingPipeline
            {
                Temperature = (float)Math.Clamp(settings?.Temperature ?? .7, .1, 1),
                TopP = (float)Math.Clamp(settings?.TopP ?? .95, .1, 1),
                TopK = 40,
                RepeatPenalty = (float)Math.Clamp(settings?.RepetitionPenalty ?? 1.1, 1, 2)
            };

            var inferenceParams = new InferenceParams
            {
                MaxTokens = Math.Clamp(settings?.MaxLength ?? 512, 128, 2048),
                SamplingPipeline = samplingPipeline,
                AntiPrompts = GetAntiPrompts()
            };

            generation.Token.ThrowIfCancellationRequested();
            var stream = _executor.InferAsync(prompt, inferenceParams, generation.Token);
            await foreach (var text in stream.WithCancellation(generation.Token).ConfigureAwait(false))
            {
                generation.Token.ThrowIfCancellationRequested();
                yield return text;
            }
        }
        finally
        {
            Interlocked.Exchange(ref _active, null);
            FinishOperation();
        }
    }

    public Task<string> GenerateOnboardingResponseAsync(string userLanguage, string topic = "general", CancellationToken cancellationToken = default)
    {
        var languageName = GetLanguageName(userLanguage);
        var prompts = new Dictionary<string, string>
        {
            ["general"] = $"You are a helpful AI assistant for the LLMClient app. Please introduce yourself in {languageName} and explain the key features of this AI chat application: conversations, memory system, semantic search, multi-language support, and local AI models. Be friendly and concise.",
            ["memory"] = $"Explain in {languageName} how the memory system works in LLMClient.",
            ["search"] = $"Explain in {languageName} how to use the semantic search feature in LLMClient.",
            ["languages"] = $"Explain in {languageName} how to change the interface language in LLMClient."
        };
        var prompt = prompts.GetValueOrDefault(topic, prompts["general"]);
        return GenerateResponseAsync(prompt, cancellationToken);
    }

    public Task<string> GenerateHelpResponseAsync(string question, string userLanguage, CancellationToken cancellationToken = default)
    {
        var languageName = GetLanguageName(userLanguage);
        var prompt = $"You are a helpful assistant for the LLMClient app. Answer this question in {languageName}: {question}. Provide a helpful answer about the app's features.";
        return GenerateResponseAsync(prompt, cancellationToken);
    }

    private string GetLanguageName(string languageCode)
    {
        return languageCode.ToLower() switch
        {
            "pl" or "pl-pl" => "Polish",
            "de" or "de-de" => "German",
            "es" or "es-es" => "Spanish",
            "fr" or "fr-fr" => "French",
            "it" or "it-it" => "Italian",
            "ja" or "ja-jp" => "Japanese",
            "ko" or "ko-kr" => "Korean",
            "zh" or "zh-cn" => "Chinese",
            "ru" or "ru-ru" => "Russian",
            "tr" or "tr-tr" => "Turkish",
            "nl" or "nl-nl" => "Dutch",
            "pt" or "pt-br" => "Portuguese",
            _ => "English"
        };
    }

    private int GetOptimalContextSize()
    {
#if ANDROID
        return 2048;
#else
        return 4096;
#endif
    }

    private ModelParams BuildModelParams(string modelPath, bool useGpu)
    {
        var parameters = new ModelParams(modelPath)
        {
            ContextSize = (uint)GetOptimalContextSize(),
            BatchSize = 256,
            Threads = Math.Max(1, Environment.ProcessorCount - 1),
            LoadMode = LLama.Native.LLamaLoadMode.MemoryMap,
            GpuLayerCount = useGpu ? int.MaxValue : 0,
        };
#if ANDROID
        parameters.Threads = Math.Max(1, Math.Min(4, Environment.ProcessorCount - 2));
#endif
        // Fix Gemma 3 gibberish: override sliding window attention metadata
        // See: https://huggingface.co/google/gemma-3-1b-it-qat-q4_0-gguf/discussions/1
        if (IsGemmaModel())
        {
            parameters.MetadataOverrides.Add(new MetadataOverride("gemma3.attention.sliding_window", 512));
        }
        return parameters;
    }

    private void FinishOperation()
    {
        var completed = _completed;
        _completed = null;
        _genLock.Release();
        if (Volatile.Read(ref _closing) != 0)
            ReleaseWhenIdle();
        else if (completed is { } current)
        {
            Notify(() =>
            {
                if (_state != current) return;
                StateChanged?.Invoke(current);
                if (current == LocalModelState.Error) ErrorOccurred?.Invoke("LocalModelError");
            });
        }
    }

    private void ReleaseWhenIdle()
    {
        if (!_genLock.Wait(0)) return;
        try
        {
            ReleaseWeights();
            _state = LocalModelState.NotDownloaded;
        }
        finally { _genLock.Release(); }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _closing, 1) != 0) return;
        CancelDownload();
        RequestStop(Volatile.Read(ref _active));
        ReleaseWhenIdle();
    }
}
#endif
