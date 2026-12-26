using LLMClient.Core.Persistence;
using LLMClient.Models;

namespace LLMClient.Services;

public class RagService : IRagService
{
    private readonly IDatabaseService _databaseService;
    private readonly IEmbeddingService? _embeddingService;


    public RagService(IDatabaseService databaseService, IEmbeddingService? embeddingService = null)
    {
        _databaseService = databaseService;
        _embeddingService = embeddingService;
    }

    public async Task<RagDocument> AddDocumentAsync(string filePath)
    {
        await using var input = File.OpenRead(filePath);
        return await ImportStreamAsync(Path.GetFileName(filePath), input);
    }

    public async Task<RagDocument> ImportStreamAsync(string name, Stream input, CancellationToken ct = default)
    {
        var content = await DocumentText.ReadAsync(name, input, ct);
        ct.ThrowIfCancellationRequested();
        return await AddDocumentFromContentAsync(Path.GetFileName(name), content);
    }

    public Task<RagDocument> AddDocumentFromContentAsync(string fileName, string content)
    {
        if (string.IsNullOrWhiteSpace(content))
            throw new InvalidDataException("This document has no readable text.");
        return _databaseService.ImportRagDocumentAsync(fileName, content);
    }

    public async Task<List<RagDocument>> GetDocumentsAsync(bool includeContent = true)
    {
        return await _databaseService.GetRagDocumentsAsync(includeContent);
    }

    public async Task DeleteDocumentAsync(int documentId)
    {
        await _databaseService.DeleteRagDocumentAsync(documentId);
    }

    public async Task<string> GetRelevantContextAsync(string query, int topK = 3, float minSimilarity = 0.5f,
        RetrievalMode mode = RetrievalMode.Hybrid) =>
        (await GetRelevantContextWithTraceAsync(query, topK, minSimilarity, mode)).Context;

    public async Task<RetrievalResult> GetRelevantContextWithTraceAsync(string query, int topK = 3,
        float minSimilarity = 0.5f, RetrievalMode mode = RetrievalMode.Hybrid, CancellationToken ct = default)
    {
        var time = System.Diagnostics.Stopwatch.StartNew();
        var trace = new RagTrace { Query = query, RetrievalMode = mode };
        if (string.IsNullOrWhiteSpace(query) || topK <= 0) return new RetrievalResult { Trace = trace };

        VectorQuery? vector = null;
        if (mode != RetrievalMode.Keyword && _embeddingService is { IsInitialized: true } service)
        {
            var version = service.ModelVersion;
            if (await service.GenerateEmbeddingAsync(query, isQuery: true, ct) is { Length: > 0 } values &&
                version == service.ModelVersion && !string.IsNullOrWhiteSpace(version) &&
                values.All(float.IsFinite) && values.Any(v => v != 0))
                vector = new VectorQuery(version, values);
        }

        if (vector is null && mode == RetrievalMode.Vector)
        {
            trace.FusionFormula = "unavailable";
            trace.Timings.Add(new RagTiming("Query", time.ElapsedMilliseconds));
            return new RetrievalResult { Trace = trace, RetrievalTimeMs = time.ElapsedMilliseconds };
        }
        if (vector is null) mode = RetrievalMode.Keyword;
        trace.RetrievalMode = mode;
        trace.FusionFormula = mode switch
        {
            RetrievalMode.Vector => "cosine",
            RetrievalMode.Hybrid => "0.7 × max(0, cosine) + 0.3 × term coverage",
            _ => "term coverage"
        };
        var firstStep = time.ElapsedMilliseconds;
        trace.Timings.Add(new RagTiming("Query", firstStep));
        var documents = await _databaseService.GetRagDocumentsAsync(includeContent: false);
        var sources = documents.ToDictionary(d => d.Id);
        var ranking = new PassageRanking(query, vector, minSimilarity, mode == RetrievalMode.Vector ? 1f : .7f);
        trace.QueryTermCount = ranking.TermCount;
        // Keep the requested context and a bounded set of nearby alternatives.
        var retained = Math.Max(topK, 50);
        var matches = new PriorityQueue<PassageMatch, (float Score, int Tie)>();
        var examined = 0;
        await foreach (var page in _databaseService.ReadRagPagesAsync(vector?.Version, ct: ct))
        {
            foreach (var chunk in page)
            {
                ct.ThrowIfCancellationRequested();
                examined++;
                var match = ranking.Match(chunk);
                // The trace retains text and scores, never the vector payload.
                chunk.Embedding = null;
                if (match is null) continue;
                var priority = (match.Score, -chunk.Id);
                if (matches.Count < retained) matches.Enqueue(match, priority);
                else matches.EnqueueDequeue(match, priority);
            }
        }

        var ranked = matches.UnorderedItems.Select(x => x.Element)
            .OrderByDescending(row => row.Score).ThenBy(row => row.Source.Id).ToList();
        var selected = new List<RetrievedChunk>();
        for (var i = 0; i < ranked.Count; i++)
        {
            var item = ranked[i];
            var source = item.Source;
            var document = sources.GetValueOrDefault(source.DocumentId);
            var name = document?.FileName ?? "";
            var preview = new System.Globalization.StringInfo(source.Content);
            trace.Candidates.Add(new RagChunkCandidate(source.Id, name, source.Section, source.ChunkIndex,
                item.VectorScore, item.TextScore, item.Score, (source.Content.Length + 3) / 4, i < topK,
                preview.LengthInTextElements > 100 ? preview.SubstringByTextElements(0, 100) + "…" : source.Content,
                [.. item.Terms]) { Rank = i + 1 });
            if (i >= topK) continue;
            selected.Add(new RetrievedChunk
            {
                ChunkId = source.Id, DocumentId = source.DocumentId, DocumentName = name,
                Content = source.Content, Score = item.Score, ChunkIndex = source.ChunkIndex,
                HasNeighbours = document?.ChunkCount > 1
            });
        }
        time.Stop();
        trace.Timings.Add(new RagTiming("Read and rank", time.ElapsedMilliseconds - firstStep));
        return new RetrievalResult
        {
            Context = string.Join("\n\n---\n\n", selected.Select(row => row.Content)),
            Trace = trace, TotalChunksEvaluated = examined, RetrievalTimeMs = time.ElapsedMilliseconds,
            Chunks = selected
        };
    }

    public async Task GenerateEmbeddingsAsync(IProgress<string>? progress = null, CancellationToken cancellationToken = default)
    {
        if (_embeddingService is not { IsInitialized: true } encoder) return;

        var version = encoder.ModelVersion;
        if (string.IsNullOrWhiteSpace(version)) return;
        var pending = await _databaseService.CountPendingRagChunksAsync();
        var processed = 0;
        await foreach (var page in _databaseService.ReadRagPagesAsync(version, pendingOnly: true)
            .WithCancellation(cancellationToken))
        {
            foreach (var chunk in page)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (version != encoder.ModelVersion) return;
                var values = await encoder.GenerateEmbeddingAsync(chunk.Content);
                cancellationToken.ThrowIfCancellationRequested();
                if (version != encoder.ModelVersion) return;
                if (values is { Length: > 0 })
                {
                    chunk.Embedding = encoder.FloatArrayToBytes(values);
                    chunk.EmbeddingVersion = 2;
                    chunk.EncoderVersion = version;
                    if (await _databaseService.UpdateRagChunkEmbeddingAsync(chunk))
                        progress?.Report($"{++processed}/{pending}");
                }
            }
        }
    }

    public Task<int> GetPendingChunksCountAsync() => _databaseService.CountPendingRagChunksAsync();

    public Task ClearAllEmbeddingsAsync() => _databaseService.ClearRagEmbeddingsAsync();
}
