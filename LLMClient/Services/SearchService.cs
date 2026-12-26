using LLMClient.Core.Persistence;
using LLMClient.Models;
using System.Text.RegularExpressions;

namespace LLMClient.Services
{
    public enum SearchMode
    {
        Vector,     // Wyszukiwanie semantyczne (embeddingi)
        Text,       // Wyszukiwanie tekstowe (regex)
        Hybrid      // Połączenie obu metod
    }

    public class SearchResult
    {
        public Message Message { get; set; } = null!;
        public int StartIndex { get; set; }
        public int Length { get; set; }
        public string HighlightedContent { get; set; } = string.Empty;
        public float SimilarityScore { get; set; } = 0f;
        public bool IsSemanticResult { get; set; } = false;
    }

    public class SemanticSearchResult
    {
        public Message Message { get; set; } = null!;
        public float SimilarityScore { get; set; }
        public string ConversationTitle { get; set; } = string.Empty;
        public DateTime MessageTimestamp { get; set; }
        public string Preview { get; set; } = string.Empty;
        public bool IsSemanticResult { get; set; } = true;
        public Dictionary<string, object>? SearchMetadata { get; set; }
    }

    public interface ISearchService
    {
        List<SearchResult> SearchInConversation(Conversation conversation, string searchTerm);
        Task<List<SearchResult>> SearchInConversationAsync(Conversation conversation, string searchTerm);
        Task<List<SemanticSearchResult>> SemanticSearchAcrossConversationsAsync(List<Conversation> conversations, string query, float minSimilarity = 0.3f, int maxResults = 20);
        Task<List<SemanticSearchResult>> TextSearchAcrossConversationsAsync(string query, int maxResults = 20);
        Task<List<SemanticSearchResult>> HybridSearchAcrossConversationsAsync(string query, float minSimilarity = 0.3f, int maxResults = 20, float vectorWeight = 0.7f);
        Task<List<SemanticSearchResult>> SearchAsync(string query, SearchMode mode, float minSimilarity = 0.3f, int maxResults = 20, float vectorWeight = 0.7f, CancellationToken ct = default);
        Task<List<SearchResult>> SemanticSearchInConversationAsync(Conversation conversation, string query, float minSimilarity = 0.3f);
        string HighlightText(string text, string searchTerm);
        bool HasResults { get; }
        int CurrentResultIndex { get; set; }
        List<SearchResult> CurrentResults { get; }
        SearchResult? GetCurrentResult();
        SearchResult? GetNextResult();
        SearchResult? GetPreviousResult();
        void ClearResults();
    }

    public class SearchService : ISearchService
    {
        private readonly IEmbeddingService? _embeddingService;
        private readonly DatabaseService _databaseService;
        private List<SearchResult> _currentResults = new();
        private int _currentResultIndex = -1;

        public SearchService(DatabaseService databaseService)
        {
            _databaseService = databaseService;
            _embeddingService = null;
        }

        public SearchService(DatabaseService databaseService, IEmbeddingService embeddingService)
        {
            _databaseService = databaseService;
            _embeddingService = embeddingService;
        }

        public bool HasResults => _currentResults.Count > 0;
        public int CurrentResultIndex 
        { 
            get => _currentResultIndex; 
            set 
            { 
                if (value >= 0 && value < _currentResults.Count)
                    _currentResultIndex = value;
            } 
        }
        public List<SearchResult> CurrentResults => _currentResults;

        public List<SearchResult> SearchInConversation(Conversation conversation, string searchTerm)
        {
            _currentResults.Clear();
            _currentResultIndex = -1;

            if (string.IsNullOrWhiteSpace(searchTerm) || conversation?.Messages == null)
                return _currentResults;

            var trimmedSearchTerm = searchTerm.Trim();
            
            foreach (var message in conversation.Messages)
            {
                if (string.IsNullOrWhiteSpace(message.Content))
                    continue;

                // Case-insensitive search
                var matches = Regex.Matches(message.Content, Regex.Escape(trimmedSearchTerm), 
                    RegexOptions.IgnoreCase);

                foreach (Match match in matches)
                {
                    var result = new SearchResult
                    {
                        Message = message,
                        StartIndex = match.Index,
                        Length = match.Length,
                        HighlightedContent = HighlightText(message.Content, trimmedSearchTerm)
                    };
                    _currentResults.Add(result);
                }
            }

            if (_currentResults.Count > 0)
                _currentResultIndex = 0;

            return _currentResults;
        }

        public async Task<List<SearchResult>> SearchInConversationAsync(Conversation conversation, string searchTerm)
        {
            if (string.IsNullOrWhiteSpace(searchTerm) || conversation?.Messages == null)
            {
                _currentResults.Clear();
                _currentResultIndex = -1;
                return _currentResults;
            }

            var trimmedSearchTerm = searchTerm.Trim();
            var messages = conversation.Messages.ToList(); // Snapshot for thread safety
            
            // Run regex matching on background thread to avoid blocking UI
            var results = await Task.Run(() =>
            {
                var localResults = new List<SearchResult>();
                var pattern = Regex.Escape(trimmedSearchTerm);
                var regex = new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.Compiled);
                
                foreach (var message in messages)
                {
                    if (string.IsNullOrWhiteSpace(message.Content))
                        continue;

                    var matches = regex.Matches(message.Content);

                    foreach (Match match in matches)
                    {
                        var result = new SearchResult
                        {
                            Message = message,
                            StartIndex = match.Index,
                            Length = match.Length,
                            HighlightedContent = regex.Replace(message.Content, match => $"**{match.Value}**")
                        };
                        localResults.Add(result);
                    }
                }
                
                return localResults;
            });
            
            // Update state on calling thread
            _currentResults = results;
            _currentResultIndex = results.Count > 0 ? 0 : -1;
            
            return _currentResults;
        }

        public string HighlightText(string text, string searchTerm)
        {
            if (string.IsNullOrWhiteSpace(text) || string.IsNullOrWhiteSpace(searchTerm))
                return text;

            // Simple highlight - replace with styled version
            var pattern = Regex.Escape(searchTerm.Trim());
            return Regex.Replace(text, pattern, match => $"**{match.Value}**", RegexOptions.IgnoreCase);
        }

        public SearchResult? GetCurrentResult()
        {
            if (!HasResults || _currentResultIndex < 0 || _currentResultIndex >= _currentResults.Count)
                return null;

            return _currentResults[_currentResultIndex];
        }

        public SearchResult? GetNextResult()
        {
            if (!HasResults) return null;

            _currentResultIndex = (_currentResultIndex + 1) % _currentResults.Count;
            return GetCurrentResult();
        }

        public SearchResult? GetPreviousResult()
        {
            if (!HasResults) return null;

            _currentResultIndex = _currentResultIndex <= 0 ? _currentResults.Count - 1 : _currentResultIndex - 1;
            return GetCurrentResult();
        }

        public void ClearResults()
        {
            _currentResults.Clear();
            _currentResultIndex = -1;
        }

        public Task<List<SemanticSearchResult>> SemanticSearchAcrossConversationsAsync(
            List<Conversation> conversations, string query, float minSimilarity = 0.3f, int maxResults = 20) =>
            SearchAsync(query, SearchMode.Vector, minSimilarity, maxResults);

        public async Task<List<SearchResult>> SemanticSearchInConversationAsync(
            Conversation conversation, string query, float minSimilarity = 0.3f)
        {
            if (string.IsNullOrWhiteSpace(query) || _embeddingService is not { IsInitialized: true } service)
                return [];
            var version = service.ModelVersion;
            if (await service.GenerateEmbeddingAsync(query, true) is not { Length: > 0 } values ||
                service.ModelVersion != version) return [];
            var matches = await _databaseService.History.SearchVectorsAsync(
                new VectorQuery(version, values), minSimilarity, 10, conversation.Id);
            return matches.ConvertAll(r => new SearchResult
            {
                Message = r.message, SimilarityScore = r.similarity, IsSemanticResult = true
            });
        }

        public Task<List<SemanticSearchResult>> TextSearchAcrossConversationsAsync(
            string query, int maxResults = 20) => SearchAsync(query, SearchMode.Text, maxResults: maxResults);

        public Task<List<SemanticSearchResult>> HybridSearchAcrossConversationsAsync(
            string query, float minSimilarity = 0.3f, int maxResults = 20, float vectorWeight = 0.7f) =>
            SearchAsync(query, SearchMode.Hybrid, minSimilarity, maxResults, vectorWeight);

        public async Task<List<SemanticSearchResult>> SearchAsync(
            string query, SearchMode mode, float minSimilarity = 0.3f, int maxResults = 20, float vectorWeight = 0.7f, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(query) || maxResults <= 0) return [];
            var history = _databaseService.History;
            List<(Message message, float score, string title)> rows;
            if (mode == SearchMode.Text || (mode == SearchMode.Hybrid && vectorWeight <= 0))
            {
                rows = await history.SearchTextAsync(query, maxResults, ct);
            }
            else
            {
                if (_embeddingService is not { IsInitialized: true } service)
                    throw new InvalidOperationException("The selected search model is unavailable.");
                var version = service.ModelVersion;
                if (await service.GenerateEmbeddingAsync(query, true, ct) is not { Length: > 0 } values ||
                    service.ModelVersion != version)
                    throw new InvalidOperationException("No matching query vector.");
                var vector = new VectorQuery(version, values);
                rows = mode == SearchMode.Vector
                    ? await history.SearchVectorsAsync(vector, minSimilarity, maxResults, ct: ct)
                    : await history.SearchHybridAsync(query, vector, vectorWeight, minSimilarity, maxResults, ct);
                if (version != service.ModelVersion)
                    throw new InvalidOperationException("The model changed during the search.");
            }

            return rows.ConvertAll(row => new SemanticSearchResult
            {
                Message = row.message, ConversationTitle = row.title,
                MessageTimestamp = row.message.Timestamp, SimilarityScore = row.score,
                IsSemanticResult = mode != SearchMode.Text,
                Preview = ConversationArchive.Excerpt(row.message.Content, query)
            });
        }
    }
}