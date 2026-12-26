using CommunityToolkit.Mvvm.ComponentModel;
using LLMClient.Services;

namespace LLMClient.ViewModels;

public sealed record DocumentHit(string Name, string Fragment, string Text, string Score);

public sealed class RagViewModel : ObservableObject
{
    private readonly IRagService _library;
    private readonly MultiModelEmbeddingService _encoder;
    private readonly ILocalizationService _language;
    private CancellationTokenSource? _work;
    private int _revision;
    private bool _repair;
    private string? _version;

    public RagViewModel(IRagService library, MultiModelEmbeddingService encoder, ILocalizationService language)
    {
        _library = library;
        _encoder = encoder;
        _language = language;
        ImportCommand = new Command(async () => await RunAsync(ImportAsync));
        IndexCommand = new Command(async () => await RunAsync(IndexAsync));
        SearchCommand = new Command(async () => await RunAsync(SearchAsync));
        PasteCommand = new Command(() => { Editing = true; Status = ""; Changed(); });
        SaveCommand = new Command(async () => await RunAsync(SaveAsync));
        CancelCommand = new Command(CancelEdit);
        ClearCommand = new Command(() => { Query = ""; ResetResults(); });
        StopCommand = new Command(() => _work?.Cancel());
    }

    public Command ImportCommand { get; }
    public Command IndexCommand { get; }
    public Command SearchCommand { get; }
    public Command PasteCommand { get; }
    public Command SaveCommand { get; }
    public Command CancelCommand { get; }
    public Command ClearCommand { get; }
    public Command StopCommand { get; }

    public bool Editing { get; private set; }
    public bool Browsing => !Editing;
    public bool Busy => _work is not null;
    public bool Idle => !Busy;
    public bool CanCancel { get; private set; }
    public string Status { get; private set; } = "";
    public bool HasStatus => Status.Length > 0;
    public string Name { get; set; } = "";
    public string Body { get; set; } = "";
    public IReadOnlyList<RagDocument> Documents { get; private set; } = [];
    public IReadOnlyList<DocumentHit> Hits { get; private set; } = [];
    public bool HasDocuments => Documents.Count != 0;
    public bool Empty => !HasDocuments;
    public bool HasHits => Hits.Count != 0;
    public string SearchSummary { get; private set; } = "";
    public bool HasSearch => SearchSummary.Length != 0;
    private bool Missing => Documents.Any(d => d.IndexedChunkCount < d.ChunkCount);
    public bool CanIndex => HasDocuments && (Missing || !_encoder.IsInitialized);
    public string IndexLabel => _language[Missing ? "GenerateEmbeddings" : "LoadModel"];
    public string Encoder => _encoder.CurrentModel.FileSummary;
    public string Coverage => $"{_language["VectorCoverage"]}   {Documents.Sum(d => d.IndexedChunkCount)} / {Documents.Sum(d => d.ChunkCount)}";

    public string Query
    {
        get;
        set
        {
            if (SetProperty(ref field, value ?? "")) ResetResults();
        }
    } = "";

    public Task OpenAsync() => Editing ? Task.CompletedTask : RunAsync(async _ => await ReloadAsync(preserve: true));

    private async Task ReloadAsync(bool preserve = false)
    {
        var documents = await _library.GetDocumentsAsync(includeContent: false);
        var sameIndex = _version == _encoder.ModelVersion;
        if (!sameIndex) _repair = false;
        if (!preserve || !sameIndex ||
            !Documents.Select(d => (d.Id, d.VectorCoverage)).SequenceEqual(documents.Select(d => (d.Id, d.VectorCoverage))))
            ResetResults();
        _version = _encoder.ModelVersion;
        Documents = documents;
    }

    private void ResetResults()
    {
        Hits = [];
        SearchSummary = "";
        OnPropertyChanged(nameof(SearchSummary));
        OnPropertyChanged(nameof(Hits));
        OnPropertyChanged(nameof(HasHits));
        OnPropertyChanged(nameof(HasSearch));
    }

    public void CancelEdit()
    {
        if (Busy) return;
        Editing = false;
        Name = Body = Status = "";
        Changed();
    }

    private async Task SaveAsync(CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(Name) || string.IsNullOrWhiteSpace(Body))
        {
            Status = string.Format(_language["FieldRequired"], _language[string.IsNullOrWhiteSpace(Name) ? "DocumentTitle" : "DocumentBody"]);
            return;
        }
        ct.ThrowIfCancellationRequested();
        await _library.AddDocumentFromContentAsync(Name.Trim(), Body);
        Editing = false;
        Name = Body = "";
        await ReloadAsync();
        Status = _language["DocumentSaved"];
    }

    private async Task ImportAsync(CancellationToken ct)
    {
        var types = new FilePickerFileType(new Dictionary<DevicePlatform, IEnumerable<string>>
        {
            { DevicePlatform.WinUI, [".pdf", ".docx", ".txt", ".md", ".csv", ".markdown", ".json", ".xml", ".htm", ".html"] },
            { DevicePlatform.Android, ["application/pdf", "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
                "text/plain", "text/markdown", "text/csv", "application/json", "application/xml", "text/xml", "text/html"] },
            { DevicePlatform.iOS, ["com.adobe.pdf", "org.openxmlformats.wordprocessingml.document", "public.plain-text",
                "net.daringfireball.markdown", "public.json", "public.xml", "public.html", "public.comma-separated-values-text"] },
            { DevicePlatform.MacCatalyst, ["com.adobe.pdf", "org.openxmlformats.wordprocessingml.document",
                "public.plain-text", "net.daringfireball.markdown", "public.json", "public.xml", "public.html", "public.comma-separated-values-text"] }
        });
        var files = (await FilePicker.Default.PickMultipleAsync(
            new PickOptions { PickerTitle = _language["AddDocuments"], FileTypes = types }))?.ToArray() ?? [];
        if (files.Length == 0) return;
        var completed = 0;
        var failed = new List<string>();
        bool? useWindows1250 = null;
        CanCancel = true;
        try
        {
            foreach (var file in files)
            {
                ct.ThrowIfCancellationRequested();
                Status = $"{completed + failed.Count + 1} / {files.Length}   {file.FileName}";
                Changed();
                try
                {
                    try
                    {
                        await using var input = await file.OpenReadAsync();
                        await _library.ImportStreamAsync(file.FileName, input, ct);
                    }
                    catch (System.Text.DecoderFallbackException) when (
                        Path.GetExtension(file.FileName).ToLowerInvariant() is ".txt" or ".csv")
                    {
                        useWindows1250 ??= Shell.Current is { } page && await page.DisplayAlertAsync(
                            "Windows-1250", _language["LegacyEncoding"], _language["Yes"], _language["No"]);
                        if (!useWindows1250.Value) throw;
                        await using var retry = await file.OpenReadAsync();
                        var content = await DocumentText.ReadAsync(file.FileName, retry, ct, windows1250: true);
                        ct.ThrowIfCancellationRequested();
                        await _library.AddDocumentFromContentAsync(Path.GetFileName(file.FileName), content);
                    }
                    completed++;
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
                {
                    failed.Add(file.FileName);
                    System.Diagnostics.Debug.WriteLine($"Document could not be read ({ex.GetType().Name}).");
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        CanCancel = false;
        await ReloadAsync(preserve: true);
        Status = $"{_language["Added"]}   {completed} / {files.Length}";
        if (failed.Count > 0) Status += $"\n{_language["ReadFailed"]}   {string.Join(", ", failed.Take(3))}";
        if (ct.IsCancellationRequested) Status = _language["Stopped"] + "\n" + Status;
    }

    private async Task SearchAsync(CancellationToken ct)
    {
        var query = Query.Trim();
        if (query.Length == 0)
        {
            ResetResults();
            return;
        }
        CanCancel = true;
        Status = _language["Searching"];
        Changed();
        var mode = Documents.Any(d => d.IndexedChunkCount > 0) && _encoder.IsInitialized
            ? RetrievalMode.Hybrid : RetrievalMode.Keyword;
        var result = await _library.GetRelevantContextWithTraceAsync(query, topK: 5, mode: mode, ct: ct);
        Status = "";
        ct.ThrowIfCancellationRequested();
        if (!Query.Trim().Equals(query, StringComparison.Ordinal)) return;
        var label = _language[result.Trace?.RetrievalMode == RetrievalMode.Hybrid ? "HybridMode" : "TextMode"];
        Hits = result.Chunks.ConvertAll(c => new DocumentHit(
            c.DocumentName, $"{_language["Passage"]} {c.ChunkIndex + 1}", c.Content,
            $"{_language["MatchScore"]} {c.Score:F3}"));
        SearchSummary = Hits.Count == 0 ? _language["NoPassages"] :
            $"{label} · {_language["SearchResults"]} {Hits.Count}";
    }

    private async Task IndexAsync(CancellationToken ct)
    {
        if (!CanIndex) return;
        CanCancel = true;
        if (!_encoder.IsInitialized)
        {
            Status = _language["LoadingModel"];
            Changed();
            void Prepare(double fraction) => MainThread.BeginInvokeOnMainThread(() =>
            {
                if (_work?.Token != ct || ct.IsCancellationRequested || _encoder.IsInitialized) return;
                Status = $"{_language["PreparingModel"]} {fraction:P0}";
                OnPropertyChanged(nameof(Status));
            });
            _encoder.DownloadProgress += Prepare;
            try
            {
                if (!_repair && await _encoder.IsModelDownloadedAsync())
                {
                    if (!await _encoder.OpenInstalledAsync(ct))
                    {
                        Status = _language["LocalModelError"];
                        _repair = !await _encoder.IsModelDownloadedAsync();
                        return;
                    }
                }
                else
                {
                    if (Shell.Current is not { } page || !await page.DisplayAlertAsync(
                        _language["DownloadModel"], Encoder, _language["Download"], _language["Cancel"]))
                    {
                        Status = "";
                        return;
                    }
                    await _encoder.InitializeAsync(ct);
                    _repair = false;
                }
            }
            finally { _encoder.DownloadProgress -= Prepare; }
        }
        if (!Missing)
        {
            Status = _language["LocalRunning"];
            ResetResults();
            return;
        }
        Status = _language["GenerateEmbeddings"];
        Changed();
        var revision = _revision;
        var progress = new Progress<string>(message =>
        {
            if (_revision != revision || !Busy) return;
            Status = $"{_language["GenerateEmbeddings"]}   {message}";
            OnPropertyChanged(nameof(Status));
        });
        try { await _library.GenerateEmbeddingsAsync(progress, ct); }
        finally { await ReloadAsync(); }
        Status = Missing ? _language["IndexIncomplete"] : Coverage;
    }

    public Task DeleteAsync(RagDocument document) => RunAsync(async _ =>
    {
        if (Shell.Current is not { } shell || !await shell.DisplayAlertAsync(
            _language["DeleteDocument"], document.FileName, _language["Delete"], _language["Cancel"])) return;
        await _library.DeleteDocumentAsync(document.Id);
        await ReloadAsync();
    });

    private async Task RunAsync(Func<CancellationToken, Task> action)
    {
        if (Busy) return;
        using var request = new CancellationTokenSource();
        _work = request;
        Status = "";
        _revision++;
        Changed();
        try { await action(request.Token); }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
            Status = _language["Stopped"];
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Document operation failed ({ex.GetType().Name}).");
            Status = _language["DocumentFailure"];
        }
        finally
        {
            CanCancel = false;
            _work = null;
            Changed();
        }
    }

    private void Changed() => OnPropertyChanged(string.Empty);
}
