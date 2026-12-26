using CommunityToolkit.Mvvm.ComponentModel;
using LLMClient.Models;
using LLMClient.Services;

namespace LLMClient.ViewModels;

public sealed class ModelSettingsViewModel : ObservableObject
{
    private readonly DatabaseService _database;
    private readonly MultiModelEmbeddingService _encoder;
    private readonly ILocalizationService _language;
    private readonly MainPageViewModel _chat;
    private EmbeddingModelInfo _selected;
    private bool _ready;
    private double _fontScale;
    private bool _loading;
    private bool _refreshNeeded;
    private CancellationTokenSource? _preparing;
    public bool CanCancel => _preparing is not null;
    public void Stop() => _preparing?.Cancel();


    public ModelSettingsViewModel(DatabaseService database, MultiModelEmbeddingService encoder,
        ILocalizationService language, MainPageViewModel chat)
    {
        _database = database;
        _encoder = encoder;
        _language = language;
        _chat = chat;
        _selected = encoder.CurrentModel;
        SaveCommand = new Command(async () => await SaveAsync());
        ResetCommand = new Command(() =>
        {
            if (!Editable) return;
            SetValues(null);
            Changed();
        });
        StartCommand = new Command(async () => await StartAsync());
        RetryCommand = new Command(async () => await OpenAsync());
    }

    public Command SaveCommand { get; }
    public Command ResetCommand { get; }
    public Command StartCommand { get; }
    public Command RetryCommand { get; }
    public bool Busy { get; private set; }
    public bool Editable => _ready && !Busy;
    public bool ShowRetry => !_ready && !Busy;
    public string Status { get; private set; } = "";
    public bool HasStatus => Status.Length > 0;
    public string CurrentModel => _chat.ActiveModelName ?? _language["NoActiveProfile"];
    public string SystemPrompt { get; set; } = "";
    public bool IncludeMemory { get; set; }

    public double Temperature
    {
        get;
        set => SetProperty(ref field, Math.Round(value, 2));
    }

    public double TopP
    {
        get;
        set => SetProperty(ref field, Math.Round(value, 2));
    }

    public double Penalty
    {
        get;
        set => SetProperty(ref field, Math.Round(value, 2));
    }

    public int Tokens
    {
        get;
        set => SetProperty(ref field, value);
    }

    public double FontScale
    {
        get => _fontScale;
        set
        {
            if (!SetProperty(ref _fontScale, Math.Round(value, 2))) return;
            OnPropertyChanged(nameof(PreviewSize));
        }
    }

    public double PreviewSize => 15 * FontScale;

    public EngineType SelectedEngine { get; set; }
    public EngineType[] Engines { get; } =
#if ANDROID
        [EngineType.OnnxGenAI, EngineType.LLamaSharp, EngineType.MediaPipeGenAI];
#elif IOS
        [EngineType.OnnxGenAI, EngineType.MediaPipeGenAI];
#elif WINDOWS
        [EngineType.OnnxGenAI, EngineType.LLamaSharp];
#else
        [EngineType.OnnxGenAI];
#endif

    public IReadOnlyList<EmbeddingModelInfo> Encoders => _encoder.AvailableModels;
    public EmbeddingModelInfo SelectedEncoder
    {
        get => _selected;
        set
        {
            if (value is null || !SetProperty(ref _selected, value)) return;
            OnPropertyChanged(nameof(CanStart));
        }
    }
    public bool CanStart => _encoder.CurrentModel.Id != _selected.Id || !_encoder.IsInitialized;
    public string ActiveEncoder => _encoder.IsInitialized
        ? $"{_encoder.CurrentModel.DisplayName} · {_language["LocalRunning"]}"
        : _encoder.CurrentModel.DisplayName;

    public async Task OpenAsync()
    {
        if (Busy || _loading) { _refreshNeeded = true; return; }
        _loading = true;
        try
        {
            _ready = false;
            await RunAsync(async () =>
            {
                var settings = await _database.GetModelSettingsAsync();
                SetValues(settings);
                _selected = _encoder.CurrentModel;
                IncludeMemory = Preferences.Get("IncludeMemoryInSystemPrompt", true);
                FontScale = Math.Clamp(Preferences.Get("FontScale", 1.0), .6, 1.4);
                var preferred = EngineSettings.LoadSelectedEngine();
                SelectedEngine = Engines.Contains(preferred) ? preferred : Engines[0];
                _ready = true;
            });
        }
        finally { _loading = false; }
        await RefreshIfNeededAsync();
    }

    private void SetValues(ModelSettings? settings)
    {
        SystemPrompt = settings?.SystemPrompt ?? "You are a helpful AI assistant. Respond in the same language the user writes in.";
        Temperature = Math.Clamp(settings?.Temperature ?? .6, .1, 1);
        Tokens = Math.Clamp(settings?.MaxLength ?? 512, 128, 2048);
        Penalty = Math.Clamp(settings?.RepetitionPenalty ?? 1.15, 1, 2);
        TopP = Math.Clamp(settings?.TopP ?? .85, .1, 1);
        FontScale = 1;
    }

    private Task SaveAsync()
    {
        if (!Editable) return Task.CompletedTask;
        return RunAsync(async () =>
        {
            var settings = new ModelSettings
            {
                Temperature = Temperature, MaxLength = Tokens, TopP = TopP,
                RepetitionPenalty = Penalty, SystemPrompt = SystemPrompt
            };
            if (!await _database.SaveModelSettingsAsync(settings))
            {
                Status = _language["ProfileUnavailable"];
                return;
            }
            Preferences.Set("IncludeMemoryInSystemPrompt", IncludeMemory);
            Preferences.Set("FontScale", FontScale);
            if (SelectedEngine != EngineSettings.LoadSelectedEngine())
                EngineSettings.SaveSelectedEngine(SelectedEngine);
            if (SelectedEngine != EngineSettings.LoadSelectedEngine())
            {
                Status = _language["ProfileUnavailable"];
                return;
            }
            _chat.RefreshPreferences();
            Status = _language["SettingsSaved"];
        });
    }

    private Task StartAsync()
    {
        if (!Editable || !CanStart) return Task.CompletedTask;
        var target = _selected;
        return RunAsync(async () =>
        {
            if (!await _encoder.IsModelDownloadedAsync(target.Id) &&
                (Shell.Current is not { } page || !await page.DisplayAlertAsync(_language["DownloadModel"],
                    target.FileSummary, _language["Download"], _language["Cancel"]))) return;
            using var work = new CancellationTokenSource();
            _preparing = work;
            Status = _language["LoadingModel"];
            Changed();
            void Report(double value) => MainThread.BeginInvokeOnMainThread(() =>
            {
                if (_preparing != work || work.IsCancellationRequested || !CanStart) return;
                Status = $"{_language["PreparingModel"]} {value:P0}";
                OnPropertyChanged(nameof(Status));
            });
            _encoder.DownloadProgress += Report;
            try
            {
                var success = await _encoder.SelectModelAsync(target.Id, work.Token);
                Status = _language[success ? "EncoderReady" : "LocalModelError"];
            }
            catch (OperationCanceledException) when (work.IsCancellationRequested) { Status = _language["Stopped"]; }
            finally
            {
                _encoder.DownloadProgress -= Report;
                _preparing = null;
            }
        });
    }

    private async Task RunAsync(Func<Task> work)
    {
        if (Busy) return;
        Busy = true;
        Status = "";
        Changed();
        try { await work(); }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Settings action failed ({ex.GetType().Name}).");
            Status = _language["ProfileUnavailable"];
        }
        finally
        {
            Busy = false;
            Changed();
        }
        await RefreshIfNeededAsync();
    }

    private Task RefreshIfNeededAsync()
    {
        if (!_refreshNeeded || _loading || Busy) return Task.CompletedTask;
        _refreshNeeded = false;
        return OpenAsync();
    }

    private void Changed() => OnPropertyChanged(string.Empty);
}

public class ModelSettings
{
    [SQLite.PrimaryKey, SQLite.AutoIncrement]
    public int Id { get; set; }
    public string SystemPrompt { get; set; } = "";
    public double Temperature { get; set; } = 0.3;
    public int MaxLength { get; set; } = 128;
    public double RepetitionPenalty { get; set; } = 1.8;
    public double TopP { get; set; } = 0.75;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}
