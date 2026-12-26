using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using CommunityToolkit.Mvvm.Messaging;
using LLMClient.Core.Models;
using LLMClient.Core.Persistence;
using LLMClient.Messaging;
using LLMClient.Services;

namespace LLMClient.ViewModels;

public sealed class ModelConfigurationViewModel : INotifyPropertyChanged
{
    private readonly DatabaseService _database;
    private readonly ILocalModelService _local;
    private readonly ILocalizationService _language;
    private ModelDraft? _draft;
    private bool _ready;
    private bool _working;

    public ModelConfigurationViewModel(DatabaseService database, ILocalModelService local,
        ILocalizationService language)
    {
        _database = database;
        _local = local;
        _language = language;
        AddNewModelCommand = new Command(() =>
        {
            if (CanEdit) Edit(new ModelDraft());
        });
        SaveModelCommand = new Command(async () => await RunAsync(SaveAsync));
        DeleteModelCommand = new Command(async () => await RunAsync(DeleteAsync));
        TestModelCommand = new Command(async () => await RunAsync(TestAsync));
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    public ICommand AddNewModelCommand { get; }
    public ICommand SaveModelCommand { get; }
    public ICommand DeleteModelCommand { get; }
    public ICommand TestModelCommand { get; }
    public ObservableCollection<AiModel> Models { get; private set; } = [];
    public AiModel? SelectedModelForEdit => _draft?.Form;
    public bool IsEditing => _draft is not null;
    public bool HasModels => Models.Count != 0;
    public bool Empty => _ready && !HasModels;
    public bool Working => _working;
    public bool CanEdit => _ready && !_working;
    public bool RetryAvailable => !_ready && !_working;
    public bool Stored => SelectedModelForEdit?.IsPersisted == true;
    public bool CanTest => SelectedModelForEdit?.RequiresApiKey == true;
    public string SettingHint => _language[_draft?.CanKeepSetting == true ? "KeepSetting" : "ApiKey"];
    public bool FeedbackVisible => StatusMessage.Length > 0;
    public string StatusMessage { get; private set; } = "";
    public string EditorTitle => _language[Stored ? "EditModel" : "NewModel"];

    // New local devices use the actual on-device model manager. Existing
    // local records can still be opened, edited or removed here.
    public IReadOnlyList<AiProvider> AvailableProviders { get; private set; } = [];

    public bool StreamingEnabled
    {
        get => Preferences.Get("StreamingEnabled", true);
        set
        {
            if (value == StreamingEnabled) return;
            Preferences.Set("StreamingEnabled", value);
            Notify();
        }
    }

    public bool IsLightTheme
    {
        get => Appearance.IsLight;
        set
        {
            if (value == IsLightTheme) return;
            Appearance.SetLight(value);
            Notify();
        }
    }

    public Task OpenAsync() => _ready ? Task.CompletedTask : RunAsync(ReloadAsync);

    public void BeginEdit(AiModel selected)
    {
        if (CanEdit && Models.Contains(selected)) Edit(new ModelDraft(selected));
    }

    public void CancelEdit()
    {
        if (!_working) Edit(null);
    }

    private void Edit(ModelDraft? draft)
    {
        if (_draft is not null) _draft.Form.PropertyChanged -= DetailsChanged;
        _draft = draft;
        if (_draft is not null) _draft.Form.PropertyChanged += DetailsChanged;
        AvailableProviders = Enum.GetValues<AiProvider>()
            .Where(p => p != AiProvider.LocalModel || draft?.Form.IsLocalModel == true).ToArray();
        Notify(nameof(AvailableProviders));
        Notify(nameof(SelectedModelForEdit));
        Notify(nameof(EditorTitle));
        Notify(nameof(Stored));
        Notify(nameof(IsEditing));
        Notify(nameof(CanTest));
        Notify(nameof(SettingHint));
        Status(draft?.Form.SettingPending == true ? _language["ProfilePending"] : "");
    }

    private void DetailsChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName is nameof(AiModel.Provider) or nameof(AiModel.Endpoint))
        {
            Notify(nameof(SettingHint));
            Notify(nameof(CanTest));
        }
    }

    private async Task RunAsync(Func<Task> operation)
    {
        if (_working) return;
        _working = true;
        NotifyState();
        try { await operation(); }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Profile action failed ({ex.GetType().Name}).");
            Status(_language[_ready ? "ProfileUnavailable" : "ProfileReadFailed"]);
        }
        finally
        {
            _working = false;
            NotifyState();
        }
    }

    private void NotifyState()
    {
        Notify(nameof(Working));
        Notify(nameof(CanEdit));
        Notify(nameof(RetryAvailable));
    }

    private async Task ReloadAsync()
    {
        _ready = false;
        Models = [];
        Notify(nameof(Models));
        Notify(nameof(HasModels));
        Notify(nameof(Empty));
        Models = new(await _database.GetModelsAsync());
        _ready = true;
        Notify(nameof(Models));
        Notify(nameof(HasModels));
        Notify(nameof(Empty));
        Status("");
    }

    private bool Check(ModelDraft draft)
    {
        switch (draft.Validate())
        {
            case ProfileReady: return true;
            case BadAddress:
                Status(_language["InvalidEndpoint"]);
                break;
            case MissingField field:
                Status(string.Format(_language["FieldRequired"], _language[field.Resource]));
                break;
        }
        return false;
    }

    private async Task SaveAsync()
    {
        if (!_ready || _draft is not { } draft || !Check(draft)) return;
        switch (await _database.SaveModelAsync(draft.Form))
        {
            case StoredModel saved:
                if (draft.Form is { IsActive: true, IsLocalModel: false })
                    Preferences.Set("LastSelectedModelId", saved.Id);
                await FinishAsync("ProfileSaved");
                break;
            case MissingModel:
                await FinishAsync("ProfileMissing");
                break;
            case SettingRequired:
                Status(string.Format(_language["FieldRequired"], _language["ApiKey"]));
                break;
            case PendingSetting:
                await FinishAsync("ProfilePending");
                break;
        }
    }

    private async Task FinishAsync(string message)
    {
        Edit(null);
        WeakReferenceMessenger.Default.Send(new ModelsChangedMessage());
        await ReloadAsync();
        Status(_language[message]);
    }

    private async Task DeleteAsync()
    {
        if (!_ready || SelectedModelForEdit is not { IsPersisted: true } model || Shell.Current is not { } shell) return;
        if (!await shell.DisplayAlertAsync(_language["DeleteProfile"], model.Name, _language["Delete"], _language["Cancel"]))
            return;
        try { await _database.DeleteModelAsync(model); }
        catch
        {
            await FinishAsync("ProfileUnavailable");
            return;
        }
        await FinishAsync("ProfileRemoved");
    }

    private async Task TestAsync()
    {
        if (!_ready || _draft is not { } draft || !CanTest || !Check(draft)) return;
        Status(_language["TestInProgress"]);
        // A user-triggered check must not switch the active chat provider
        // or include conversation history, saved memories or the system prompt.
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(35));
        var probe = new AiService(localModelService: _local);
        try
        {
            await probe.UpdateConfiguration(draft.ForConnectionTest());
            var answer = await probe.GetResponseAsync("Test", [], limit.Token);
            Status(_language[string.IsNullOrWhiteSpace(answer) ? "TestFailed" : "TestSucceeded"]);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Profile test failed ({ex.GetType().Name}).");
            Status(_language["TestFailed"]);
        }
        finally { probe.ClearConfiguration(); }
    }

    private void Status(string message)
    {
        StatusMessage = message;
        Notify(nameof(StatusMessage));
        Notify(nameof(FeedbackVisible));
    }

    private void Notify([CallerMemberName] string? property = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
}
