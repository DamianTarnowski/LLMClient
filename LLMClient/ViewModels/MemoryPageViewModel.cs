using CommunityToolkit.Mvvm.ComponentModel;
using LLMClient.Core.Persistence;
using LLMClient.Services;

namespace LLMClient.ViewModels;

public sealed record ReviewItem(int Id, string Title, string Body, bool Pending)
{
    public bool CanUndo => !Pending;
}

public sealed class MemoryPageViewModel : ObservableObject
{
    private readonly IMemoryService _notes;
    private readonly MemoryJournal _journal;
    private readonly ILocalizationService _language;
    private List<Memory> _all = [];
    private string _searchTerm = "";
    private string? _selectedCategory;
    private Memory? _original;
    private Memory? _editor;
    private bool _automation;
    private bool _busy;
    private bool _loaded;
    private bool _auto;
    private bool _analyze;

    public MemoryPageViewModel(IMemoryService notes, MemoryJournal journal, ILocalizationService language)
    {
        _notes = notes;
        _journal = journal;
        _language = language;
        RefreshCommand = new Command(async () => await InitializeAsync());
        AddCommand = new Command(() => Edit(null));
        SaveCommand = new Command(async () => await SaveAsync());
        CancelCommand = new Command(() => { _editor = null; Refresh(); });
        ShowChangesCommand = new Command(async () =>
        {
            _automation = !_automation;
            await InitializeAsync();
        });
        SavePolicyCommand = new Command(async () => await RunAsync(async () =>
        {
            var mode = _auto ? AiAutomationMode.AutoExecute : AiAutomationMode.Suggest;
            await _journal.SetPolicyAsync(mode, _analyze);
            Status = _language["MemorySettingsSaved"];
        }));
    }

    public Command RefreshCommand { get; }
    public Command AddCommand { get; }
    public Command SaveCommand { get; }
    public Command CancelCommand { get; }
    public Command ShowChangesCommand { get; }
    public Command SavePolicyCommand { get; }
    public bool Busy => _busy;
    public bool Idle => !_busy;
    public bool CanEdit => Idle && _loaded;
    public bool HasStatus => Status.Length != 0;
    public bool ListVisible => !_automation && _editor is null;
    public bool EditorVisible => _editor is not null;
    public bool NewEntry => _original is null;
    public bool ShowAutomation => _automation;
    public bool HasAudit => Audit.Count > 0;
    public bool HasChanges => Changes.Count > 0;
    public string TabTitle => _language[_automation ? "Memory" : "MemoryChanges"];
    public string EditorTitle => _language[NewEntry ? "AddMemory" : "Edit"];
    public string Status { get; private set; } = "";
    public Memory? Editor => _editor;
    public IReadOnlyList<string> Audit { get; private set; } = [];
    public IReadOnlyList<ReviewItem> Changes { get; private set; } = [];
    public IReadOnlyList<Memory> FilteredMemories { get; private set; } = [];
    public IReadOnlyList<string> Categories { get; private set; } = [];
    public bool ShowCategories => Categories.Count > 1;
    public bool IsEmpty => _loaded && FilteredMemories.Count == 0;
    public string EmptyText => _language[_all.Count == 0 ? "NoMemories" : "NoResults"];
    public bool AnalyzeReplies { get => _analyze; set => SetProperty(ref _analyze, value); }
    public bool Automatic
    {
        get => _auto;
        set
        {
            if (SetProperty(ref _auto, value)) OnPropertyChanged(nameof(ModeDescription));
        }
    }

    public string ModeDescription => _language[_auto ? "AutoExplanation" : "SuggestExplanation"];
    public string SearchTerm
    {
        get => _searchTerm;
        set { if (SetProperty(ref _searchTerm, value ?? "")) ApplyFilters(); }
    }

    public string? SelectedCategory
    {
        get => _selectedCategory;
        set { if (SetProperty(ref _selectedCategory, value)) ApplyFilters(); }
    }

    public Task InitializeAsync() => RunAsync(ReloadAsync);

    private async Task ReloadAsync()
    {
        _loaded = false;
        _all = await _notes.GetAllMemoriesAsync();
        var policy = await _journal.ReadPolicyAsync();
        _auto = policy.Mode == AiAutomationMode.AutoExecute;
        _analyze = policy.AnalyzeReplies;
        var rows = await _journal.ReviewAsync();
        Changes = rows.ConvertAll(row => new ReviewItem(row.Id,
            $"{_language[row.Kind]} · {row.Key}", row.Kind switch
            {
                "Delete" => row.Previous,
                "Edit" => $"{row.Previous}\n{row.Next}",
                _ => row.Next
            }, row.Pending));
        var events = await _journal.AuditAsync();
        Audit = events.ConvertAll(item =>
        {
            var at = DateTime.SpecifyKind(item.AtUtc, DateTimeKind.Utc).ToLocalTime();
            return $"{at:dd.MM HH:mm}   #{item.ChangeId}   {_language["Audit" + item.Outcome]} · {_language[item.Mode.ToString()]}";
        });

        var all = _language["All"];
        Categories = [all, .. _all.Select(row => row.Category)
            .Where(c => !string.IsNullOrWhiteSpace(c)).Distinct().Order()];
        if (_selectedCategory is null || !Categories.Contains(_selectedCategory)) _selectedCategory = all;
        _loaded = true;
        ApplyFilters();
    }

    private void ApplyFilters()
    {
        var term = _searchTerm.Trim();
        FilteredMemories = _all.Where(note =>
            (string.IsNullOrEmpty(_selectedCategory) || _selectedCategory == _language["All"] || note.Category == _selectedCategory) &&
            (term.Length == 0 || note.Key.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                note.Value.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                note.Category.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                note.Tags.Contains(term, StringComparison.OrdinalIgnoreCase))).ToList();
        OnPropertyChanged(nameof(FilteredMemories));
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(EmptyText));
    }

    public void Edit(Memory? note)
    {
        if (!CanEdit) return;
        _original = note;
        _editor = note is null ? new() : new Memory
        {
            Key = note.Key, Value = note.Value, Category = note.Category, Tags = note.Tags, IsImportant = note.IsImportant
        };
        Status = "";
        Refresh();
    }

    private Task SaveAsync() => RunAsync(async () =>
    {
        if (_editor is not { } entry) return;
        if (string.IsNullOrWhiteSpace(entry.Key) || string.IsNullOrWhiteSpace(entry.Value))
        {
            Status = string.Format(_language["FieldRequired"], _language[string.IsNullOrWhiteSpace(entry.Key) ? "Key" : "Value"]);
            return;
        }
        var values = new MemoryFields(entry.Key, entry.Value, entry.Category?.Trim() ?? "", entry.Tags?.Trim() ?? "", entry.IsImportant);
        if (await _journal.SaveUserNoteAsync(values, _original) is StaleChange)
        {
            Status = _language["MemoryConflict"];
            return;
        }
        _editor = null;
        _searchTerm = "";
        _selectedCategory = null;
        await ReloadAsync();
        Status = _language["MemorySaved"];
    });

    public Task DeleteAsync(Memory note) => RunAsync(async () =>
    {
        if (Shell.Current is not { } shell ||
            !await shell.DisplayAlertAsync(_language["ConfirmDelete"], note.Key, _language["Delete"], _language["Cancel"])) return;
        var result = await _journal.DeleteUserNoteAsync(note);
        await ReloadAsync();
        Status = _language[result is StaleChange ? "MemoryConflict" : "MemoryDeleted"];
    });

    public Task ResolveAsync(ReviewItem review, bool dismiss) => RunAsync(async () =>
    {
        var result = dismiss ? await _journal.DismissAsync(review.Id) :
            review.Pending ? await _journal.AcceptAsync(review.Id) : await _journal.UndoAsync(review.Id);
        await ReloadAsync();
        Status = _language[result is StaleChange ? "MemoryConflict" : "MemoryChanged"];
    });

    private async Task RunAsync(Func<Task> action)
    {
        if (_busy) return;
        _busy = true;
        Status = "";
        Refresh();
        try { await action(); }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Memory operation failed ({ex.GetType().Name}).");
            Status = _language["MemoryUnavailable"];
        }
        finally
        {
            _busy = false;
            Refresh();
        }
    }

    private void Refresh() => OnPropertyChanged(string.Empty);
}
