using CommunityToolkit.Mvvm.ComponentModel;
using LLMClient.Core.Persistence;
using LLMClient.Models;
using LLMClient.Services;

namespace LLMClient.ViewModels;

public sealed class SourcePassage : ObservableObject
{
    internal RetrievedChunk Chunk { get; }
    public string Name => Chunk.DocumentName;
    public string Details { get; }
    public FormattedString Quote { get; } = new();
    public bool CanExpand => Chunk.HasNeighbours && !Expanded;
    public bool Expanded { get; private set; }
    public string Before { get; private set; } = "";
    public string After { get; private set; } = "";
    public bool HasBefore => Expanded && !string.IsNullOrEmpty(Before);
    public bool HasAfter => Expanded && !string.IsNullOrEmpty(After);

    public SourcePassage(RetrievedChunk chunk, RagTrace trace, ILocalizationService language)
    {
        Chunk = chunk;
        var words = trace.Candidates.Single(c => c.ChunkId == chunk.ChunkId).MatchedTerms ?? [];
        Details = string.Format(language["SourceTerms"], chunk.ChunkIndex + 1, words.Count, trace.QueryTermCount);
        foreach (var (text, matched) in PassageRanking.Mark(chunk.Content, words))
            Quote.Spans.Add(new Span { Text = text, FontAttributes = matched ? FontAttributes.Bold : FontAttributes.None });
    }

    internal void Show(AdjacentPassages neighbours)
    {
        Before = neighbours.Before;
        After = neighbours.After;
        Expanded = true;
        OnPropertyChanged(string.Empty);
    }

    public void Collapse()
    {
        Expanded = false;
        OnPropertyChanged(string.Empty);
    }
}

public sealed class SourceCheckViewModel(DatabaseService database, IRagService library,
    ILocalizationService language) : ObservableObject
{
    private readonly ILocalizationService _language = language;
    private CancellationTokenSource? _work;
    public bool Busy => _work is not null;
    public bool Idle => !Busy;
    public bool Saving { get; private set; }
    public bool CanStop => Busy && !Saving;
    public bool Editing { get; private set; }
    public bool Comparing => !Editing && HasReply;
    public bool HasReply => Answer.Length != 0;
    public bool CanRetry => !HasReply && Idle && HasStatus;
    public string Status { get; private set; } = "";
    public bool HasStatus => Status.Length != 0;
    public string PromptLabel { get; private set; } = "";
    public string Prompt { get; private set; } = "";
    public bool HasPrompt => Prompt.Length != 0;
    public string Answer { get; private set; } = "";
    public string Name
    {
        get;
        set { if (SetProperty(ref field, value ?? "")) ClearNoteError(); }
    } = "";
    public string Body
    {
        get;
        set { if (SetProperty(ref field, value ?? "")) ClearNoteError(); }
    } = "";

    private void ClearNoteError()
    {
        if (!Editing || !HasStatus || Busy) return;
        Status = "";
        OnPropertyChanged(nameof(HasStatus));
    }

    public string Hint { get; private set; } = "";
    public bool HasHint => Hint.Length != 0;
    public IReadOnlyList<SourcePassage> Hits { get; private set; } = [];

    public string Query
    {
        get;
        set
        {
            if (!SetProperty(ref field, value ?? "")) return;
            Hits = [];
            Hint = "";
            Status = "";
            OnPropertyChanged(nameof(Hits));
            OnPropertyChanged(nameof(HasHint));
            OnPropertyChanged(nameof(HasStatus));
        }
    } = "";

    public Task OpenAsync(ReplyReference reference) => RunAsync(async ct =>
    {
        var result = await database.History.ReadReplyAsync(reference, ct);
        ct.ThrowIfCancellationRequested();
        if (result is not SavedReply reply)
        {
            Status = _language["TurnGone"];
            return;
        }
        Answer = reply.Answer;
        (PromptLabel, Prompt) = reply.Prompt switch
        {
            OriginalQuestion question => (_language["YourQuestion"], question.Text),
            EarlierMessage earlier => (_language["EarlierText"], earlier.Text),
            NoQuestion => ("", "")
        };
        Query = reply.SuggestedQuery();
        Changed();
        await FindAsync(ct);
    });

    public Task SearchAsync() => RunAsync(FindAsync);

    private async Task FindAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        Hits = [];
        Hint = "";
        var text = Query.Trim();
        if (text.Length == 0)
        {
            Hint = _language["ChooseTerms"];
            return;
        }

        // Always use local words. Do not initialize an encoder, prompt
        // an assistant, or use the answer itself as a search term.
        Changed();
        var result = await Task.Run(() => library.GetRelevantContextWithTraceAsync(
            text, topK: 5, mode: RetrievalMode.Keyword, ct: ct), ct);
        ct.ThrowIfCancellationRequested();
        if (text != Query.Trim()) return;
        if (result.Trace is not { RetrievalMode: RetrievalMode.Keyword } trace)
            throw new InvalidDataException("A keyword trace is required.");
        Hits = [.. result.Chunks.Select(chunk => new SourcePassage(chunk, trace, _language))];
        if (Hits.Count == 0)
            Hint = result.TotalChunksEvaluated == 0 ? _language["NoDocuments"] : _language["NoPassages"];
    }

    public Task ExpandAsync(SourcePassage passage) => RunAsync(async ct =>
    {
        if (!Hits.Contains(passage) || !passage.CanExpand) return;
        var chunk = passage.Chunk;
        var result = await database.ReadContextAsync(chunk.DocumentId, chunk.ChunkId, chunk.ChunkIndex,
            chunk.DocumentName, chunk.Content, ct);
        ct.ThrowIfCancellationRequested();
        if (result is AdjacentPassages neighbours && (neighbours.Before.Length > 0 || neighbours.After.Length > 0))
            passage.Show(neighbours);
        else
        {
            await FindAsync(ct);
            Status = _language["SourceChanged"];
        }
    });

    public void Edit(bool open)
    {
        if (Busy) return;
        Editing = open;
        Name = Body = Status = "";
        Changed();
    }

    public Task SaveAsync() => RunAsync(async ct =>
    {
        if (!Editing) return;
        if (string.IsNullOrWhiteSpace(Name) || string.IsNullOrWhiteSpace(Body))
        {
            Status = string.Format(_language["FieldRequired"],
                string.IsNullOrWhiteSpace(Name) ? _language["DocumentTitle"] : _language["DocumentBody"]);
            return;
        }
        ct.ThrowIfCancellationRequested();
        Saving = true;
        Changed();
        try { await library.AddDocumentFromContentAsync(Name.Trim(), Body); }
        finally { Saving = false; }
        // A refresh failure must not invite a second insert.
        Editing = false;
        Body = Name = "";
        Status = _language["DocumentSaved"];
        try { await FindAsync(ct); }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Refresh after save stopped ({ex.GetType().Name}).");
            Status = $"{_language["DocumentSaved"]} {_language["SearchIncomplete"]}";
        }
    });

    // An in-flight database write commits or rolls back atomically. Stopping
    // the page can still cancel the read following a successful insert.
    public void Stop() => _work?.Cancel();

    private async Task RunAsync(Func<CancellationToken, Task> action)
    {
        if (Busy) return;
        using var request = new CancellationTokenSource();
        _work = request;
        Status = "";
        Changed();
        try { await action(request.Token); }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
            Status = _language["Stopped"];
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Source comparison failed ({ex.GetType().Name}).");
            Status = _language["SourceError"];
        }
        finally
        {
            _work = null;
            Changed();
        }
    }

    private void Changed() => OnPropertyChanged(string.Empty);
}
