using System.ComponentModel;
using System.Windows.Input;
using CommunityToolkit.Mvvm.Messaging;
using LLMClient.Messaging;
using LLMClient.Services;
using LLMClient.Views;

namespace LLMClient.ViewModels;

public sealed class LocalModelStatusViewModel : INotifyPropertyChanged
{
    private readonly ILocalModelService _service;
    private readonly ILocalizationService _language;
    private readonly IDeviceMemoryService? _memory;
    private LocalModelInfo? _info;
    private bool _executing;
    private bool _opening;
    private bool _failed;
    private int _revision;
    private double _progress;

    public LocalModelStatusViewModel(ILocalModelService service, ILocalizationService language,
        IDeviceMemoryService? memory = null)
    {
        _service = service;
        _language = language;
        _memory = memory;
        ActionCommand = new Command(async () => await ExecuteAsync());
        SelectModelCommand = new Command(async () => await OpenSelectorAsync());
        language.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ILocalizationService.CurrentCulture)) Notify();
        };
        service.StateChanged += state => MainThread.BeginInvokeOnMainThread(() =>
        {
            _failed = state == LocalModelState.Error;
            if (state != LocalModelState.Downloading) _progress = 0;
            Notify();
            _ = RefreshModelInfoAsync();
        });
        service.ErrorOccurred += _ => MainThread.BeginInvokeOnMainThread(() =>
        {
            _failed = true;
            Notify();
        });
        service.DownloadProgress += ReportProgress;
        WeakReferenceMessenger.Default.Register<GgufModelSelectedMessage>(this, (recipient, _) =>
            MainThread.BeginInvokeOnMainThread(async () =>
                await ((LocalModelStatusViewModel)recipient).RefreshModelInfoAsync()));
        _ = RefreshModelInfoAsync();
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    public ICommand ActionCommand { get; }
    public ICommand SelectModelCommand { get; }
    public string ModelName => _info?.DisplayName ?? _language["LocalModel"];
    public string ModelSize => _info?.SizeInMB switch
    {
        >= 1000 and var size => $"{size / 1000.0:F2} GB",
        > 0 and var size => $"{size} MB",
        _ => ""
    };
    public bool HasSize => !string.IsNullOrEmpty(ModelSize);
    public bool Downloading => _service.State == LocalModelState.Downloading;
    public double Progress => _progress;
    public bool CanChange => !_executing && !Downloading && _service.State != LocalModelState.Loading;
    public bool CanAct => Downloading ||
        (!_executing && _info is not null && _service.State != LocalModelState.Loading);

    public string Status => _failed ? _language["LocalModelError"] : _service.State switch
    {
        LocalModelState.NotDownloaded => _language["LocalMissing"],
        LocalModelState.Downloading => $"{_language["DownloadingModel"]} {_progress:P0}",
        LocalModelState.Downloaded => _language["LocalStored"],
        LocalModelState.Loading => _language["LoadingModel"],
        LocalModelState.Loaded => _language["LocalRunning"],
        _ => _language["LocalModelError"]
    };

    public string ActionText => _language[_service.State switch
    {
        LocalModelState.Downloading => "Cancel",
        LocalModelState.Loaded => "UnloadModel",
        LocalModelState.Downloaded => "LoadModel",
        LocalModelState.Loading => "Loading",
        LocalModelState.Error => "RetryDownload",
        _ => "Download"
    }];

    public async Task RefreshModelInfoAsync()
    {
        var revision = ++_revision;
        try
        {
            var info = await _service.GetModelInfoAsync();
            if (_revision == revision) _info = info;
        }
        catch (Exception ex)
        {
            if (_revision != revision) return;
            _info = null;
            _failed = true;
            System.Diagnostics.Debug.WriteLine($"Model information failed ({ex.GetType().Name}).");
        }
        Notify();
    }

    private void ReportProgress(double percent) => MainThread.BeginInvokeOnMainThread(() =>
    {
        if (!Downloading || !double.IsFinite(percent)) return;
        var current = Math.Clamp(percent / 100, 0, 1);
        if (Math.Abs(current - _progress) < 0.002 && current < 1) return;
        _progress = current;
        PropertyChanged?.Invoke(this, new(nameof(Progress)));
        PropertyChanged?.Invoke(this, new(nameof(Status)));
    });

    private async Task ExecuteAsync()
    {
        if (!CanAct) return;
        if (Downloading)
        {
            try { _service.CancelDownload(); }
            catch { _failed = true; Notify(); }
            return;
        }

        _executing = true;
        _failed = false;
        Notify();
        try
        {
            switch (_service.State)
            {
                case LocalModelState.NotDownloaded:
                case LocalModelState.Error:
                    if (_info is not { } info || !await ConfirmDownloadAsync(info)) return;
                    if (_info?.ModelId != info.ModelId || Downloading) return;
                    _progress = 0;
                    await _service.DownloadModelAsync();
                    break;
                case LocalModelState.Downloaded:
                    if (await _service.LoadModelAsync())
                        WeakReferenceMessenger.Default.Send(new LocalModelLoadedMessage());
                    else
                        _failed = true;
                    break;
                case LocalModelState.Loaded:
                    await _service.UnloadModelAsync();
                    if (!_service.IsLoaded) Preferences.Set("UseLocalModel", false);
                    WeakReferenceMessenger.Default.Send(new LocalModelUnloadedMessage());
                    break;
            }
        }
        catch (Exception ex)
        {
            _failed = true;
            System.Diagnostics.Debug.WriteLine($"Local action failed ({ex.GetType().Name}).");
        }
        finally
        {
            _executing = false;
            Notify();
        }
    }

    private async Task<bool> ConfirmDownloadAsync(LocalModelInfo info)
    {
        if (Shell.Current?.CurrentPage is not { } page) return false;
        var details = HasSize ? $"{ModelName} · {ModelSize}" : ModelName;
        if (info.RequiredRamMB > 0)
        {
            details += $"\n{_language["ModelMemory"]} {info.RequiredRamMB / 1024.0:F1} GB";
            if (_memory?.GetTotalRamMB() is > 0 and var total && total < info.RequiredRamMB)
                details += $"\n{_language["MemoryWarning"]} ({total / 1024.0:F1} GB)";
        }
        return await page.DisplayAlertAsync(_language["DownloadModel"], details,
            _language["Download"], _language["Cancel"]);
    }

    private async Task OpenSelectorAsync()
    {
        if (!CanChange || _opening || Shell.Current is not { } shell) return;
        _opening = true;
        try { await shell.GoToAsync(nameof(GgufModelManagerPage)); }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Model selection failed ({ex.GetType().Name}).");
            await shell.DisplayAlertAsync(_language["Error"], _language["PageUnavailable"], "OK");
        }
        finally { _opening = false; }
    }

    private void Notify() => PropertyChanged?.Invoke(this, new(string.Empty));
}
