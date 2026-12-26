using Microsoft.Extensions.Logging;

namespace LLMClient.Services
{
    public interface IEmbeddingPipelineService
    {
        Task<EmbeddingPipelineResult> GenerateEmbeddingsForAllMessagesAsync(IProgress<EmbeddingPipelineProgress>? progress = null, CancellationToken ct = default);
        Task<EmbeddingPipelineResult> UpdateEmbeddingsToLatestVersionAsync(IProgress<EmbeddingPipelineProgress>? progress = null);
        Task<EmbeddingStats> GetEmbeddingStatsAsync();
    }

    public sealed record EmbeddingPipelineProgress
    {
        public int TotalMessages { get; set; }
        public int ProcessedMessages { get; set; }
        public int SuccessfulEmbeddings { get; set; }
        public int FailedEmbeddings { get; set; }
        public double ProgressPercentage => TotalMessages > 0 ? (double)ProcessedMessages / TotalMessages * 100 : 0;
        public string CurrentMessage { get; set; } = string.Empty;
        public TimeSpan ElapsedTime { get; set; }
        public TimeSpan EstimatedTimeRemaining { get; set; }
    }

    public class EmbeddingPipelineResult
    {
        public bool Success { get; set; }
        public int TotalProcessed { get; set; }
        public int SuccessfulEmbeddings { get; set; }
        public int FailedEmbeddings { get; set; }
        public TimeSpan TotalTime { get; set; }
        public string ErrorMessage { get; set; } = string.Empty;
        public List<string> Warnings { get; set; } = new();
    }

    public class EmbeddingStats
    {
        public int TotalMessages { get; set; }
        public int MessagesWithEmbeddings { get; set; }
        public int MessagesWithoutEmbeddings { get; set; }
        public int MessagesWithOutdatedEmbeddings { get; set; }
        public string CurrentModelVersion { get; set; } = string.Empty;
        public double EmbeddingCoverage => TotalMessages > 0 ? (double)MessagesWithEmbeddings / TotalMessages * 100 : 0;
    }

    public class EmbeddingPipelineService : IEmbeddingPipelineService
    {
        private readonly DatabaseService _databaseService;
        private readonly IEmbeddingService _embeddingService;
        private readonly ILogger<EmbeddingPipelineService> _logger;
        private const int BatchSize = 50; // Przetwarzaj po 50 wiadomości na raz

        public EmbeddingPipelineService(
            DatabaseService databaseService,
            IEmbeddingService embeddingService,
            ILogger<EmbeddingPipelineService> logger)
        {
            _databaseService = databaseService;
            _embeddingService = embeddingService;
            _logger = logger;
        }

        public async Task<EmbeddingPipelineResult> GenerateEmbeddingsForAllMessagesAsync(IProgress<EmbeddingPipelineProgress>? progress = null, CancellationToken ct = default)
        {
            var stopwatch = System.Diagnostics.Stopwatch.StartNew();
            var result = new EmbeddingPipelineResult();

            try
            {
                _logger.LogInformation("Starting embedding generation pipeline for all messages");

                if (!_embeddingService.IsInitialized)
                {
                    result.ErrorMessage = "Embedding service is not initialized. Please initialize it before generating embeddings.";
                    _logger.LogError(result.ErrorMessage);
                    result.Success = false;
                    return result;
                }

                // Pobierz wszystkie wiadomości bez embeddingów
                var version = _embeddingService.ModelVersion;
                var status = await _databaseService.History.ReadStatusAsync(version);
                var totalMessages = status.Pending;

                if (totalMessages == 0)
                {
                    _logger.LogInformation("No messages need embeddings");
                    result.Success = true;
                    return result;
                }

                _logger.LogInformation($"Found {totalMessages} messages that need embeddings");

                var progressData = new EmbeddingPipelineProgress
                {
                    TotalMessages = totalMessages
                };

                // Page by row ID. A successful write removes that row from
                // the pending set, so OFFSET would skip work on the next page.
                await foreach (var batch in _databaseService.History.PendingPagesAsync(version, status.LastId, BatchSize, ct))
                {
                    foreach (var message in batch)
                    {
                    ct.ThrowIfCancellationRequested();
                    if (_embeddingService.ModelVersion != version) break;
                        try
                        {

                        var success = await _databaseService.GenerateAndSaveEmbeddingAsync(message, ct);
                            
                            if (success)
                            {
                                progressData.SuccessfulEmbeddings++;
                                result.SuccessfulEmbeddings++;
                                _logger.LogDebug($"Generated embedding for message {message.Id}");
                            }
                            else
                            {
                                progressData.FailedEmbeddings++;
                                result.FailedEmbeddings++;
                                result.Warnings.Add($"Failed to generate embedding for message {message.Id}");
                                _logger.LogWarning($"Failed to generate embedding for message {message.Id}");
                            }
                        }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                        catch (Exception ex)
                        {
                            progressData.FailedEmbeddings++;
                            result.FailedEmbeddings++;
                            result.Warnings.Add($"Message {message.Id} could not be indexed ({ex.GetType().Name}).");
                            _logger.LogError(ex, $"Error processing message {message.Id}");
                        }
                        progressData.CurrentMessage = $"ID {message.Id}";
                        progressData.ProcessedMessages++;
                        progressData.TotalMessages = Math.Max(progressData.TotalMessages, progressData.ProcessedMessages);
                        progressData.ElapsedTime = stopwatch.Elapsed;
                        var remaining = progressData.TotalMessages - progressData.ProcessedMessages;
                        progressData.EstimatedTimeRemaining = TimeSpan.FromMilliseconds(
                            progressData.ElapsedTime.TotalMilliseconds / progressData.ProcessedMessages * remaining);
                        progress?.Report(progressData with { });
                    }
                    if (_embeddingService.ModelVersion != version) break;
                }

                result.TotalProcessed = progressData.ProcessedMessages;
                result.Success = result.FailedEmbeddings == 0 && _embeddingService.ModelVersion == version &&
                    (await _databaseService.History.ReadStatusAsync(version)).Pending == 0;
                _logger.LogInformation("Indexing completed. Stored {Stored} of {Processed} messages",
                    result.SuccessfulEmbeddings, result.TotalProcessed);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                result.ErrorMessage = $"Pipeline failed: {ex.Message}";
                _logger.LogError(ex, "Embedding pipeline failed");
            }
            finally
            {
                stopwatch.Stop();
                result.TotalTime = stopwatch.Elapsed;
            }

            return result;
        }

        public async Task<EmbeddingPipelineResult> UpdateEmbeddingsToLatestVersionAsync(IProgress<EmbeddingPipelineProgress>? progress = null)
        {
            _logger.LogInformation("Starting embedding update pipeline for outdated versions");
            return await GenerateEmbeddingsForAllMessagesAsync(progress);
        }

        public async Task<EmbeddingStats> GetEmbeddingStatsAsync()
        {
            try
            {
                var stats = new EmbeddingStats
                {
                    CurrentModelVersion = _embeddingService.ModelVersion
                };

                var counts = await _databaseService.History.ReadStatusAsync(stats.CurrentModelVersion);
                stats.TotalMessages = counts.Total;
                stats.MessagesWithEmbeddings = counts.Current;
                stats.MessagesWithoutEmbeddings = counts.Missing;
                stats.MessagesWithOutdatedEmbeddings = counts.Outdated;

                return stats;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to get embedding stats");
                return new EmbeddingStats();
            }
        }
    }
} 