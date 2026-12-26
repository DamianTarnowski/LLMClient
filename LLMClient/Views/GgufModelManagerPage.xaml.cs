using LLMClient.Messaging;
using LLMClient.Models;
using LLMClient.Services;
using LLMClient.ViewModels;
using CommunityToolkit.Mvvm.Messaging;

namespace LLMClient.Views;

public sealed record GgufChoice(string Id, string Name, string Size, string Publisher, bool Selected, bool Installed)
{
    public bool ShowInstalled => Installed && !Selected;
}

public partial class GgufModelManagerPage : ContentPage
{
    private bool _leaving;
    private bool _updating = false;
    private ILocalizationService? _language;
#if WINDOWS || ANDROID
    private LlamaSharpLocalModelService? _service;
    private LocalModelStatusViewModel? _status;
#endif

    public GgufModelManagerPage() => InitializeComponent();

#if WINDOWS || ANDROID
    public GgufModelManagerPage(LlamaSharpLocalModelService service, LocalModelStatusViewModel status,
        ILocalizationService language) : this()
    {
        _service = service;
        _status = status;
        _language = language;
    }
#endif

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        _leaving = false;
        try
        {
            var services = Handler?.MauiContext?.Services ?? Application.Current?.Handler?.MauiContext?.Services ??
                IPlatformApplication.Current?.Services;
            _language ??= services?.GetRequiredService<ILocalizationService>();
            Feedback.IsVisible = false;
#if WINDOWS || ANDROID
            _service ??= services?.GetRequiredService<LlamaSharpLocalModelService>();
            _status ??= services?.GetRequiredService<LocalModelStatusViewModel>();
            ActiveStatus.BindingContext = _status;
            if (_service is null) { ShowFailure(); return; }
            _service.StateChanged -= OnState;
            _service.StateChanged += OnState;
            await RefreshAsync();
#else
            ShowFailure();
            await Task.CompletedTask;
#endif
        }
        catch (Exception ex) { ShowFailure(ex); }
    }

    protected override void OnDisappearing()
    {
#if WINDOWS || ANDROID
        if (_service is not null) _service.StateChanged -= OnState;
#endif
        base.OnDisappearing();
    }

    private void ShowFailure(Exception? error = null)
    {
        if (error is not null)
            System.Diagnostics.Debug.WriteLine($"Model manager unavailable ({error.GetType().Name}).");
        Feedback.Text = _language?["LocalModelError"] ?? "GGUF";
        Feedback.IsVisible = true;
    }

#if WINDOWS || ANDROID
    private void OnState(LocalModelState state) => MainThread.BeginInvokeOnMainThread(async () =>
    {
        if (!_updating && !_leaving) await RefreshAsync();
    });

    private async Task RefreshAsync()
    {
        if (_service is not { } service) return;
        try
        {
            var files = await service.GetDownloadedModelsAsync();
            var active = EngineSettings.LoadSelectedEngine() == EngineType.LLamaSharp;
            ActiveStatus.IsVisible = active;
            var busy = service.State is LocalModelState.Loading or LocalModelState.Downloading;
            DeleteSelected.IsVisible = active && !busy && !service.IsLoaded && files.GetValueOrDefault(service.SelectedModel.Id);
            ModelRows.ItemsSource = service.GetAvailableModels()
                .Select(model => new GgufChoice(model.Id, model.DisplayName, model.SizeText,
                    model.HuggingFaceRepo.Split('/')[0], active && model.Id == service.SelectedModel.Id,
                    files.GetValueOrDefault(model.Id)))
                .OrderByDescending(row => row.Selected).ThenByDescending(row => row.Installed)
                .ToList();
            if (_status is not null && active) await _status.RefreshModelInfoAsync();
        }
        catch (Exception ex) { ShowFailure(ex); }
    }
#endif

    private async void Choose(object? sender, EventArgs e)
    {
#if WINDOWS || ANDROID
        if (_updating || sender is not Button { BindingContext: GgufChoice row } ||
            _service is not { } service || row.Selected) return;
        _updating = true;
        Feedback.IsVisible = false;
        try
        {
            if (!await service.SelectModelAsync(row.Id)) { ShowFailure(); return; }
            if (EngineSettings.LoadSelectedEngine() != EngineType.LLamaSharp)
                EngineSettings.SaveSelectedEngine(EngineType.LLamaSharp);
            WeakReferenceMessenger.Default.Send(new GgufModelSelectedMessage(row.Id));
            await RefreshAsync();
            if (!_leaving && Shell.Current is { } shell) await shell.GoToAsync("..");
        }
        catch (Exception ex) { ShowFailure(ex); }
        finally { _updating = false; }
#else
        await Task.CompletedTask;
#endif
    }

    private async void Remove(object? sender, EventArgs e)
    {
#if WINDOWS || ANDROID
        if (_updating || _service is not { } service || _language is null) return;
        _updating = true;
        Feedback.IsVisible = false;
        try
        {
            var model = service.SelectedModel;
            if (!await DisplayAlertAsync(_language["DeleteModel"], model.DisplayName,
                _language["Delete"], _language["Cancel"])) return;
            if (service.SelectedModel.Id != model.Id || !await service.DeleteModelAsync()) ShowFailure();
            await RefreshAsync();
        }
        catch (Exception ex) { ShowFailure(ex); }
        finally { _updating = false; }
#else
        await Task.CompletedTask;
#endif
    }

    private async void GoBack(object? sender, EventArgs e)
    {
        if (_leaving || _updating || Shell.Current is not { } shell) return;
        _leaving = true;
        try { await shell.GoToAsync(".."); }
        catch (Exception ex) { _leaving = false; ShowFailure(ex); }
    }
}
