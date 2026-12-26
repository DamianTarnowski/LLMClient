using CommunityToolkit.Mvvm.ComponentModel;
using LLMClient.Services;

namespace LLMClient.ViewModels;

public sealed class SemanticSearchViewModel : ObservableObject
{
    private readonly ISearchService _search;
    private readonly MultiModelEmbeddingService _encoder;
    private readonly IEmbeddingPipelineService _pipeline;
    private readonly ILocalizationService _language;
    private SearchMode _mode = SearchMode.Text;
    private string _query = "";
    private int _limit = 20;
    private float _threshold = .3f;
    private float _weight = .7f;
    private bool _onDisk;
    private int _total;
    private int _indexed;
    private int _revision;
    private bool _refreshNeeded;
    private string? _version;
    private CancellationTokenSource? _work;
    public void Stop() => _work?.Cancel();


    public SemanticSearchViewModel(ISearchService search, MultiModelEmbeddingService encoder,
        IEmbeddingPipelineService pipeline, ILocalizationService language)
    {
        _search = search;
        _encoder = encoder;
        _pipeline = pipeline;
        _language = language;
        SearchCommand = new Command(async () => await SearchAsync(), () => CanSearch);
        PrepareCommand = new Command(async () => await PrepareAsync());
        GenerateCommand = new Command(async () => await GenerateAsync());
    }

    public Command SearchCommand { get; }
    public Command PrepareCommand { get; }
    public Command GenerateCommand { get; }

    public string SearchQuery
    {
        get => _query;
        set { if (SetProperty(ref _query, value ?? "")) ResetResults(); }
    }

    public SearchMode SelectedSearchMode
    {
        get => _mode;
        set { if (!IsBusy && SetProperty(ref _mode, value)) ResetResults(); }
    }

    public int MaxResults
    {
        get => _limit;
        set { if (SetProperty(ref _limit, Math.Clamp(value, 1, 100))) ResetResults(); }
    }

    public float MinSimilarity
    {
        get => _threshold;
        set { if (SetProperty(ref _threshold, Math.Clamp(value, 0, 1))) ResetResults(); }
    }

    public float VectorWeight
    {
        get => _weight;
        set { if (SetProperty(ref _weight, Math.Clamp(value, 0, 1))) ResetResults(); }
    }

    public bool IsTextMode => _mode == SearchMode.Text;
    public bool IsVectorMode => _mode == SearchMode.Vector;
    public bool IsHybridMode => _mode == SearchMode.Hybrid;
    public bool NeedsVector => IsVectorMode || (IsHybridMode && VectorWeight > 0);
    public bool IsBusy { get; private set; }
    public bool Idle => !IsBusy;
    public bool CanSearch => Idle && !string.IsNullOrWhiteSpace(_query) &&
        (!NeedsVector || (_encoder.IsInitialized && (!IsVectorMode || _indexed > 0)));
    public bool NeedsSetup => NeedsVector && !_encoder.IsInitialized;
    public bool CanIndex => NeedsVector && _encoder.IsInitialized && _indexed < _total;
    public string PrepareLabel => _language[_onDisk ? "LoadModel" : "DownloadModel"];
    public string FileInfo => _encoder.CurrentModel.FileSummary;
    public string Coverage => $"{_language["MessageCoverage"]}   {_indexed} / {_total}";
    public string Threshold => $"{_language["Threshold"]}   {MinSimilarity:P0}";
    public string WeightText => $"{_language["VectorMode"]}   {VectorWeight:P0}";
    public string LimitText => $"{_language["Limit"]}   {MaxResults}";
    public IReadOnlyList<SemanticSearchResult> Results { get; private set; } = [];
    public string Status { get; private set; } = "";
    public bool HasStatus => Status.Length != 0;

    private void Refresh()
    {
        OnPropertyChanged(string.Empty);
        SearchCommand.ChangeCanExecute();
    }

    private void ResetResults()
    {
        _revision++;
        Results = [];
        if (!IsBusy) Status = "";
        Refresh();
    }

    public async Task OnAppearingAsync()
    {
        if (IsBusy) { _refreshNeeded = true; return; }
        await RunAsync(CheckIndexAsync);
    }

    private async Task CheckIndexAsync(CancellationToken ct)
    {
        // Checking file sizes and reading counts never starts a download or inference.
        _onDisk = await _encoder.IsModelDownloadedAsync();
        var counts = await _pipeline.GetEmbeddingStatsAsync();
        ct.ThrowIfCancellationRequested();
        if (_encoder.ModelVersion != _version || counts.TotalMessages != _total || counts.MessagesWithEmbeddings != _indexed)
        {
            ResetResults();
            Status = "";
        }
        _version = _encoder.ModelVersion;
        _total = counts.TotalMessages;
        _indexed = counts.MessagesWithEmbeddings;
    }

    private async Task RunAsync(Func<CancellationToken, Task> action)
    {
        if (IsBusy) return;
        using var request = new CancellationTokenSource();
        _work = request;
        IsBusy = true;
        Refresh();
        try { await action(request.Token); }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
            Status = _language["Stopped"];
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Search action failed ({ex.GetType().Name}).");
            Status = _language["SearchUnavailable"];
        }
        finally
        {
            _work = null;
            IsBusy = false;
            Refresh();
        }
        if (_refreshNeeded)
        {
            _refreshNeeded = false;
            await OnAppearingAsync();
        }
    }

    private async Task PrepareAsync()
    {
        if (!NeedsSetup) return;
        await RunAsync(async ct =>
        {
            if (!_onDisk && (Shell.Current is not { } page ||
                !await page.DisplayAlertAsync(_language["DownloadModel"], FileInfo,
                    _language["Download"], _language["Cancel"]))) return;
            Status = _language["LoadingModel"];
            Refresh();
            void Progress(double value) => MainThread.BeginInvokeOnMainThread(() =>
            {
                if (_work?.Token != ct || ct.IsCancellationRequested || _encoder.IsInitialized) return;
                Status = $"{_language["PreparingModel"]} {value:P0}";
                OnPropertyChanged(nameof(Status));
            });
            _encoder.DownloadProgress += Progress;
            try
            {
                if (_onDisk)
                {
                    if (!await _encoder.OpenInstalledAsync(ct))
                    {
                        _onDisk = await _encoder.IsModelDownloadedAsync();
                        Status = _language["LocalModelError"];
                        return;
                    }
                }
                else await _encoder.InitializeAsync(ct);
                await CheckIndexAsync(ct);
                Status = _language["LocalRunning"];
            }
            finally { _encoder.DownloadProgress -= Progress; }
        });
    }

    private async Task GenerateAsync()
    {
        if (!CanIndex) return;
        await RunAsync(async ct =>
        {
            var progress = new Progress<EmbeddingPipelineProgress>(row =>
            {
                if (_work?.Token != ct || ct.IsCancellationRequested) return;
                Status = $"{_language["IndexMessages"]}   {row.ProcessedMessages} / {row.TotalMessages}";
                OnPropertyChanged(nameof(Status));
                OnPropertyChanged(nameof(HasStatus));
            });
            EmbeddingPipelineResult result;
            try { result = await _pipeline.GenerateEmbeddingsForAllMessagesAsync(progress, ct); }
            finally { await CheckIndexAsync(CancellationToken.None); }
            Status = result.Success ? Coverage : _language["IndexIncomplete"];
        });
    }

    private Task SearchAsync()
    {
        if (!CanSearch) return Task.CompletedTask;
        var revision = _revision;
        return RunAsync(async ct =>
        {
            Results = [];
            Status = _language["Searching"];
            Refresh();
            var matches = await _search.SearchAsync(_query.Trim(), _mode, _threshold, _limit, _weight, ct);
            ct.ThrowIfCancellationRequested();
            if (revision != _revision)
            {
                Status = "";
                return;
            }
            Results = matches;
            Status = matches.Count == 0 ? _language["NoResults"] : $"{_language["SearchResults"]}   {matches.Count}";
        });
    }

    public async Task OpenAsync(SemanticSearchResult? result = null)
    {
        Stop();
        if (Shell.Current is not { } shell) return;
        var route = result is null ? "//MainPage" :
            $"//MainPage?conversationId={result.Message.ConversationId}&messageId={result.Message.Id}";
        try { await shell.GoToAsync(route); }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Search navigation failed ({ex.GetType().Name}).");
            Status = _language["PageUnavailable"];
            Refresh();
        }
    }
}
