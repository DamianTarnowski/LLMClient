using CommunityToolkit.Mvvm.Messaging;
using LLMClient.Messaging;
using LLMClient.Services;
using LLMClient.Views;

namespace LLMClient.ViewModels;

public partial class MainPageViewModel
{
    private readonly SemaphoreSlim _activation = new(1, 1);
    private bool _refreshPending;
    private bool _refreshing;
    private bool _navigating;
    private bool _restoringDevice;

    public bool UseLocalModel => _localModelService.IsLoaded;
    public bool HasCloudModels => AiConfiguration.Models.Count > 0;
    public bool ShowPicker => HasCloudModels && !UseLocalModel && !IsLocalModelBusy;
    public bool ChatReady => !_refreshing && !IsLocalModelBusy && _aiService.IsConfigured &&
        AiConfiguration.SelectedModel is { } profile && profile.IsLocalModel == UseLocalModel;
    public bool LabAvailable => TokenLab.Available;
    public bool HasMessages => SelectedConversation?.Messages.Count > 0;
    public bool IsEmpty => !HasMessages;
    public string? ActiveModelName => ChatReady ? AiConfiguration.SelectedModel?.Name : null;

    // Picker.SelectedItem can transiently become null during a collection
    // replacement. The list and the selected provider are committed together.
    public AiModel? SelectedCloud
    {
        get => !UseLocalModel && AiConfiguration.SelectedModel is { IsLocalModel: false } model ? model : null;
        set
        {
            if (value is null || !CanBrowse || _refreshing || UseLocalModel ||
                ReferenceEquals(value, SelectedCloud) || !AiConfiguration.Models.Contains(value)) return;
            _ = ConfigureAsync(value);
        }
    }

    private void RefreshIndicators()
    {
        OnPropertyChanged(nameof(CanBrowse));
        OnPropertyChanged(nameof(UseLocalModel));
        OnPropertyChanged(nameof(HasCloudModels));
        OnPropertyChanged(nameof(ShowPicker));
        OnPropertyChanged(nameof(SelectedCloud));
        OnPropertyChanged(nameof(ActiveModelName));
        OnPropertyChanged(nameof(ChatReady));
        OnPropertyChanged(nameof(SupportsImages));
        ((Command)SendMessageCommand).ChangeCanExecute();
    }

    private async Task LoadDataAsync()
    {
        await LoadThreadsAsync();
        RefreshPreferences();
        _restoringDevice = Preferences.Get("UseLocalModel", false) &&
            _localModelService.State == LocalModelState.Downloaded;
        if (_restoringDevice) IsLocalModelBusy = true;
        else await ConfigureAsync(reload: true);
    }

    private async Task RestoreDeviceAsync()
    {
        // History and tools are usable while a large model is verified.
        // Never start a download or a cloud request on this path.
        try
        {
            await Task.Yield();
            await _localModelService.LoadModelAsync();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Local model restore failed ({ex.GetType().Name}).");
        }
        finally
        {
            _restoringDevice = false;
            IsLocalModelBusy = false;
        }
        await ConfigureAsync(reload: true);
    }

    private void OnLocalModelStateChanged(LocalModelState state)
    {
        MainThread.BeginInvokeOnMainThread(() =>
        {
            if (!_loaded || _restoringDevice) return;
            IsLocalModelBusy = _localModelService.State == LocalModelState.Loading;
            if (!IsLocalModelBusy) _ = ConfigureAsync();
            else RefreshIndicators();
        });
    }

    private async Task ConfigureAsync(AiModel? requested = null, bool reload = false)
    {
        if (_restoringDevice) return;
        var failed = false;
        await _activation.WaitAsync();
        try
        {
            if (IsSending)
            {
                _refreshPending = true;
                return;
            }
            _refreshing = true;
            OnPropertyChanged(nameof(CanBrowse));
            ((Command)SendMessageCommand).ChangeCanExecute();
            if (reload)
            {
                var saved = await _databaseService.GetModelsAsync();
                AiConfiguration.Models = new(saved.Where(m => m.CanUseForChat && !m.IsLocalModel &&
                    !string.IsNullOrWhiteSpace(m.ModelId)));
            }

            AiModel? selected = null;
            if (_localModelService.IsLoaded)
            {
                var info = await _localModelService.GetModelInfoAsync();
                selected = new AiModel
                {
                    Id = -1, Name = info.DisplayName, ModelId = info.ModelId, Provider = AiProvider.LocalModel,
                    IsActive = true, SupportsStreaming = true
                };
                if (!_localModelService.IsLoaded) selected = null;
            }
            if (selected is null)
            {
                var last = requested?.Id ?? Preferences.Get("LastSelectedModelId", -1);
                var profiles = AiConfiguration.Models;
                selected = profiles.FirstOrDefault(m => m.Id == last) ??
                    profiles.FirstOrDefault(m => m.IsActive) ?? profiles.FirstOrDefault();
            }

            if (selected is null)
                _aiService.ClearConfiguration();
            else
                await _aiService.UpdateConfiguration(selected);
            // If a concurrent local state notification overtook the read,
            // its queued refresh will reconcile the final selection.
            if (selected?.IsLocalModel == true && !_localModelService.IsLoaded)
            {
                _aiService.ClearConfiguration();
                selected = null;
            }
            AiConfiguration.SelectedModel = selected;
            if (selected is not null)
            {
                Preferences.Set("UseLocalModel", selected.IsLocalModel);
                if (!selected.IsLocalModel) Preferences.Set("LastSelectedModelId", selected.Id);
            }
            WeakReferenceMessenger.Default.Send(new LocalModelActiveChangedMessage(selected?.IsLocalModel == true));
        }
        catch (Exception ex)
        {
            _aiService.ClearConfiguration();
            AiConfiguration.SelectedModel = null;
            System.Diagnostics.Debug.WriteLine($"Profile activation failed ({ex.GetType().Name}).");
            failed = true;
        }
        finally
        {
            _refreshing = false;
            _activation.Release();
            RefreshIndicators();
        }
        if (failed) await DisplayAlertAsync(L["Error"], L["ProfileUnavailable"], "OK");
        await OpenPendingAsync();
    }

    public double MessageTextSize { get; private set; } = 15;

    public void RefreshPreferences()
    {
        MessageTextSize = 15 * Math.Clamp(Preferences.Get("FontScale", 1.0), .6, 1.4);
        OnPropertyChanged(nameof(MessageTextSize));
        StreamingEnabled = Preferences.Get("StreamingEnabled", true);
        _isLightTheme = Appearance.IsLight;
        OnPropertyChanged(nameof(IsLightTheme));
    }

    private Task OpenModelConfigurationAsync() => OpenPageAsync(nameof(ModelConfigurationPage));

    private async Task OpenPageAsync(string route)
    {
        if (_navigating || !CanBrowse || Shell.Current is not { } shell) return;
        _navigating = true;
        try { await shell.GoToAsync(route); }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Navigation failed ({ex.GetType().Name}).");
            await DisplayAlertAsync(L["Error"], L["PageUnavailable"], "OK");
        }
        finally { _navigating = false; }
    }
}
