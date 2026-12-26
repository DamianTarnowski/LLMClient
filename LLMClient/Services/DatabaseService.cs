using SQLite;
using LLMClient.Core.Persistence;
using LLMClient.Models;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Collections.ObjectModel;
using System.Security.Cryptography;
using System.Text;

namespace LLMClient.Services
{
    public class DatabaseService : IDatabaseService, IAsyncDisposable
    {
        private readonly LocalDatabase _store;
        private readonly ModelCatalog _models;
        public ConversationArchive History { get; }
        public MemoryJournal MemoryChanges { get; }
        private readonly ISecureApiKeyService _secureApiKeyService;
        private readonly IEmbeddingService? _embeddingService;
        private const string DB_ENCRYPTION_KEY_NAME = "llmclient_db_key";
        private const string APPLICATION_ID_KEY_NAME = "llmclient_app_id";
        private const string DB_CUSTOM_KEY_NAME = "llmclient_db_custom_key";
        private const int PBKDF2_ITERATIONS = 10000;
        private const int PBKDF2_KEY_SIZE = 32;

        public DatabaseService(ISecureApiKeyService secureApiKeyService, IEmbeddingService? embeddingService = null)
        {
            _secureApiKeyService = secureApiKeyService;
            _embeddingService = embeddingService;
            var folder = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData,
                Environment.SpecialFolderOption.Create);
            if (string.IsNullOrWhiteSpace(folder)) folder = FileSystem.Current.AppDataDirectory;
            var path = Path.Combine(folder, "llmclient.db3");
            _store = new LocalDatabase(path, ResolveKeyAsync, CreateSchema);
            _models = new ModelCatalog(_store);
            History = new ConversationArchive(_store);
            MemoryChanges = new MemoryJournal(_store);
        }

        public ValueTask DisposeAsync() => _store.DisposeAsync();

        private static void CreateSchema(SQLiteConnection db)
        {
            db.CreateTable<AiModel>();
            ConversationArchive.Migrate(db);
            MemoryJournal.Migrate(db);
            db.CreateTable<LLMClient.ViewModels.ModelSettings>();
            db.CreateTable<RagDocument>();
            db.CreateTable<RagChunk>();
        }

        private async Task<string?> ResolveKeyAsync(bool canCreate)
        {
            var key = await GetOrGenerateEncryptionKeyAsync(canCreate);
            if (!string.IsNullOrEmpty(key)) await GetOrGenerateApplicationIdAsync();
            return key;
        }

        private async Task<string?> GetOrGenerateEncryptionKeyAsync(bool canCreate)
        {
            try
            {
                // Sprawdź custom key najpierw
                var customKey = await SecureStorage.GetAsync(DB_CUSTOM_KEY_NAME);
                if (!string.IsNullOrEmpty(customKey))
                    return customKey;

                // Potem legacy auto-generated
                var existingKey = await SecureStorage.GetAsync(DB_ENCRYPTION_KEY_NAME);
                if (!string.IsNullOrEmpty(existingKey))
                    return existingKey;

                if (!canCreate) return null;

                var newKey = GenerateEncryptionKey();
                await SecureStorage.SetAsync(DB_ENCRYPTION_KEY_NAME, newKey);
                return newKey;
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException($"Nie udało się pobrać/wygenerować klucza szyfrowania: {ex.Message}", ex);
            }
        }

        /// <summary>
        /// Generuje bezpieczny klucz szyfrowania
        /// </summary>
        private string GenerateEncryptionKey()
        {
            using (var rng = RandomNumberGenerator.Create())
            {
                var keyBytes = new byte[32]; // 256-bit klucz
                rng.GetBytes(keyBytes);
                return Convert.ToBase64String(keyBytes);
            }
        }

        /// <summary>
        /// Pobiera istniejący identyfikator aplikacji z SecureStorage lub generuje nowy jeśli nie istnieje
        /// </summary>
        private async Task<string> GetOrGenerateApplicationIdAsync()
        {
            try
            {
                // Sprawdź czy Application ID już istnieje
                var existingId = await SecureStorage.GetAsync(APPLICATION_ID_KEY_NAME);
                
                if (!string.IsNullOrEmpty(existingId))
                {
                    return existingId;
                }

                // Wygeneruj nowy unikalny identyfikator
                var newId = GenerateApplicationId();
                
                // Zapisz w SecureStorage
                await SecureStorage.SetAsync(APPLICATION_ID_KEY_NAME, newId);
                
                return newId;
            }
            catch (Exception ex)
            {
                // W przypadku błędu, wygeneruj tymczasowy ID
                throw new InvalidOperationException($"Nie udało się pobrać/wygenerować Application ID: {ex.Message}", ex);
            }
        }

        /// <summary>
        /// Generuje unikalny identyfikator aplikacji
        /// </summary>
        private string GenerateApplicationId()
        {
            // Generuj GUID + timestamp dla dodatkowej unikalności
            var guid = Guid.NewGuid();
            var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            return $"{guid:N}-{timestamp:X}";
        }

        /// <summary>
        /// Sprawdza czy baza danych jest zaszyfrowana
        /// </summary>
        public async Task<bool> IsDatabaseEncryptedAsync()
        {
            try
            {
                // Próba wykonania prostego zapytania na zaszyfrowanej bazie
                using var lease = await _store.AcquireAsync();
                var database = lease.Connection;
                await database.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM sqlite_master");
                return true;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Regeneruje klucz szyfrowania bazy danych (wymaga ponownego uruchomienia aplikacji)
        /// </summary>
        public async Task<bool> RegenerateEncryptionKeyAsync()
        {
            try
            {
                // Wygeneruj nowy klucz
                var newKey = GenerateEncryptionKey();
                
                // Zapisz nowy klucz w SecureStorage
                await SecureStorage.SetAsync(DB_ENCRYPTION_KEY_NAME, newKey);
                
                // Uwaga: Zmiana klucza wymaga ponownego uruchomienia aplikacji
                // Alternatywnie można by użyć PRAGMA rekey, ale to jest bardziej skomplikowane
                return true;
            }
            catch (Exception ex)
            {
                // Log error
                System.Diagnostics.Debug.WriteLine($"Błąd podczas regeneracji klucza: {ex.Message}");
                return false;
            }
        }

        /// <summary>
        /// Pobiera informacje o szyfrowaniu bazy danych
        /// </summary>
        public async Task<string> GetEncryptionInfoAsync()
        {
            try
            {
                var isEncrypted = await IsDatabaseEncryptedAsync();
                var keyExists = !string.IsNullOrEmpty(await SecureStorage.GetAsync(DB_CUSTOM_KEY_NAME)) ||
                    !string.IsNullOrEmpty(await SecureStorage.GetAsync(DB_ENCRYPTION_KEY_NAME));
                
                if (isEncrypted && keyExists)
                {
                    return "Baza danych jest zaszyfrowana i bezpieczna 🔒";
                }
                else if (keyExists)
                {
                    return "Klucz szyfrowania istnieje, ale status niejasny ⚠️";
                }
                else
                {
                    return "Baza danych nie jest zaszyfrowana ❌";
                }
            }
            catch (Exception ex)
            {
                return $"Błąd sprawdzania szyfrowania: {ex.Message}";
            }
        }

        /// <summary>
        /// Pobiera unikalny identyfikator aplikacji
        /// </summary>
        public async Task<string> GetApplicationIdAsync()
        {
            try
            {
                var applicationId = await SecureStorage.GetAsync(APPLICATION_ID_KEY_NAME);
                return applicationId ?? "ID nie został jeszcze wygenerowany";
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException($"Nie udało się pobrać Application ID: {ex.Message}", ex);
            }
        }

        /// <summary>
        /// Pobiera informacje o identyfikatorze aplikacji
        /// </summary>
        public async Task<string> GetApplicationInfoAsync()
        {
            try
            {
                var applicationId = await SecureStorage.GetAsync(APPLICATION_ID_KEY_NAME);
                
                if (!string.IsNullOrEmpty(applicationId))
                {
                    // Pokaż tylko pierwsze 8 znaków dla bezpieczeństwa
                    var shortId = applicationId.Length > 8 ? applicationId.Substring(0, 8) + "..." : applicationId;
                    return $"ID: {shortId} ✅";
                }
                else
                {
                    return "ID aplikacji nie został wygenerowany ❌";
                }
            }
            catch (Exception ex)
            {
                return $"Błąd pobierania ID: {ex.Message}";
            }
        }

        /// <summary>
        /// Regeneruje identyfikator aplikacji (ostrożnie - zmieni to sposób identyfikacji użytkownika!)
        /// </summary>
        public async Task<bool> RegenerateApplicationIdAsync()
        {
            try
            {
                // Usuń stary ID
                SecureStorage.Remove(APPLICATION_ID_KEY_NAME);
                
                // Wygeneruj nowy
                var newId = GenerateApplicationId();
                await SecureStorage.SetAsync(APPLICATION_ID_KEY_NAME, newId);
                
                return true;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Błąd podczas regeneracji Application ID: {ex.Message}");
                return false;
            }
        }

        public async Task<bool> SetCustomPassphraseAsync(string passphrase)
        {
            if (string.IsNullOrWhiteSpace(passphrase) || passphrase.Length < 8)
                return false; // Walidacja

            try
            {
                // 1. Zapewnij, że baza jest zainicjalizowana (potrzebujemy starego klucza)
                using var lease = await _store.AcquireAsync();
                var database = lease.Connection;
                
                // 2. Wygeneruj nowy klucz z nowego hasła
                var salt = new byte[16];
                RandomNumberGenerator.Fill(salt);
                var keyBytes = Rfc2898DeriveBytes.Pbkdf2(passphrase, salt, PBKDF2_ITERATIONS, HashAlgorithmName.SHA256, PBKDF2_KEY_SIZE);
                var newKey = Convert.ToBase64String(keyBytes) + ":" + Convert.ToBase64String(salt);

                // 3. Wykonaj REKEY na otwartej bazie danych
                // W SQLCipher PRAGMA rekey zmienia klucz szyfrujący aktualnie otwartej bazy
                await database.ExecuteAsync($"PRAGMA rekey = '{newKey}'");

                // 4. Jeśli rekey się udał, zaktualizuj SecureStorage
                await SecureStorage.SetAsync(DB_CUSTOM_KEY_NAME, newKey);
                
                // Usuń stary auto-key jeśli istnieje
                SecureStorage.Remove(DB_ENCRYPTION_KEY_NAME);
                
                System.Diagnostics.Debug.WriteLine("DatabaseService: Passphrase changed and database rekeyed successfully.");
                return true;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"DatabaseService: Failed to change passphrase: {ex.Message}");
                return false;
            }
        }

        // Metody dla AiModel
        public Task<List<AiModel>> GetModelsAsync() =>
            _models.ReadAsync(_secureApiKeyService.GetApiKeyAsync);

        public Task<ModelSaveResult> SaveModelAsync(AiModel model)
        {
            var setting = model.ApiKey;
            return _models.SaveAsync(model, model.RequiresApiKey && !string.IsNullOrWhiteSpace(setting)
                ? id => _secureApiKeyService.SetApiKeyAsync(id, setting)
                : null, _secureApiKeyService.DeleteApiKeyAsync);
        }

        public Task DeleteModelAsync(AiModel model) =>
            _models.DeleteAsync(model, _secureApiKeyService.DeleteApiKeyAsync);

        public async Task<List<Conversation>> GetConversationsAsync()
        {
            using var lease = await _store.AcquireAsync();
            var database = lease.Connection;
            
            // Pobierz wszystkie konwersacje
            var conversations = await database.Table<Conversation>().ToListAsync();
            
            // Pobierz wiadomości BEZ ImageBase64 i Embedding (oszczędność pamięci i czasu startu)
            // Te kolumny są ładowane lazy gdy potrzebne (np. przy semantic search)
            var query = @"
                SELECT Id, ConversationId, Content, IsUser, Timestamp, ImagePath, EmbeddingVersion 
                FROM Message 
                ORDER BY Timestamp, Id
            ";
            var allMessages = await database.QueryAsync<Message>(query);
            
            // Grupuj wiadomości po ConversationId dla O(1) lookup
            var messagesByConversation = allMessages
                .GroupBy(m => m.ConversationId)
                .ToDictionary(g => g.Key, g => g.ToList());

            foreach (var conversation in conversations)
            {
                conversation.Messages = messagesByConversation.TryGetValue(conversation.Id, out var messages)
                    ? new ObservableCollection<Message>(messages)
                    : new ObservableCollection<Message>();
            }

            return conversations;
        }
        
        /// <summary>
        /// Ładuje ImageBase64 dla wiadomości (lazy loading)
        /// </summary>
        public async Task<string?> GetMessageImageBase64Async(int messageId)
        {
            using var lease = await _store.AcquireAsync();
            var database = lease.Connection;
            var result = await database.QueryAsync<Message>(
                "SELECT ImageBase64 FROM Message WHERE Id = ?", messageId);
            return result.FirstOrDefault()?.ImageBase64;
        }
        
        /// <summary>
        /// Ładuje Embedding dla wiadomości (lazy loading)
        /// </summary>
        public async Task<byte[]?> GetMessageEmbeddingAsync(int messageId)
        {
            using var lease = await _store.AcquireAsync();
            var database = lease.Connection;
            var result = await database.QueryAsync<Message>(
                "SELECT Embedding FROM Message WHERE Id = ?", messageId);
            return result.FirstOrDefault()?.Embedding;
        }

        public async Task<int> SaveConversationAsync(Conversation conversation)
        {
            using var lease = await _store.AcquireAsync();
            var database = lease.Connection;
            if (conversation.Id != 0)
            {
                await database.UpdateAsync(conversation);
                return conversation.Id;
            }
            else
            {
                await database.InsertAsync(conversation);
                return conversation.Id; // SQLite automatycznie ustawia ID
            }
        }

        public async Task DeleteConversationAsync(int conversationId)
        {
            using var lease = await _store.AcquireAsync();
            var database = lease.Connection;
            await database.RunInTransactionAsync(db =>
            {
                db.Table<Message>().Delete(message => message.ConversationId == conversationId);
                db.Delete<Conversation>(conversationId);
            });
        }

        public Task DeleteConversationAsync(Conversation conversation) => DeleteConversationAsync(conversation.Id);

        public async Task<List<Message>> GetMessagesAsync(int conversationId, int limit = 50, int offset = 0)
        {
            using var lease = await _store.AcquireAsync();
            var database = lease.Connection;
            return await database.Table<Message>()
                .Where(m => m.ConversationId == conversationId)
                .OrderBy(m => m.Timestamp)
                .ThenBy(m => m.Id)
                .Skip(offset)
                .Take(limit)
                .ToListAsync();
        }

        public async Task<int> SaveMessageAsync(Message message)
        {
            using var lease = await _store.AcquireAsync();
            var database = lease.Connection;
            if (message.Id != 0)
            {
                await database.UpdateAsync(message);
                return message.Id;
            }
            else
            {
                await database.InsertAsync(message);
                return message.Id; // SQLite automatycznie ustawia ID
            }
        }

        public async Task DeleteMessageAsync(Message message)
        {
            using var lease = await _store.AcquireAsync();
            var database = lease.Connection;
            await database.DeleteAsync(message);
        }

        // Dodatkowa metoda do pobierania konkretnej konwersacji
        public async Task<Conversation?> GetConversationAsync(int id)
        {
            using var lease = await _store.AcquireAsync();
            var database = lease.Connection;
            var conversation = await database.FindAsync<Conversation>(id);

            if (conversation != null)
            {
                var messages = await database.Table<Message>()
                    .Where(m => m.ConversationId == conversation.Id)
                    .OrderBy(m => m.Timestamp)
                    .ThenBy(m => m.Id)
                    .ToListAsync();

                conversation.Messages = new ObservableCollection<Message>(messages);
            }

            return conversation;
        }

        // ===== EMBEDDING METHODS =====

        /// <summary>
        /// Generuje i zapisuje embedding dla wiadomości
        /// </summary>
        public Task<bool> GenerateAndSaveEmbeddingAsync(Message message) => GenerateAndSaveEmbeddingAsync(message, default);

        public async Task<bool> GenerateAndSaveEmbeddingAsync(Message message, CancellationToken ct)
        {
            if (_embeddingService == null || !_embeddingService.IsInitialized || string.IsNullOrWhiteSpace(message.Content))
                return false;

            try
            {
                var source = message.Content;
                var version = _embeddingService.ModelVersion;
                var embedding = await _embeddingService.GenerateEmbeddingAsync(source, false, ct);
                ct.ThrowIfCancellationRequested();
                if (embedding is null || _embeddingService.ModelVersion != version) return false;

                var data = _embeddingService.FloatArrayToBytes(embedding);
                if (!await History.WriteEmbeddingAsync(message.Id, source, data, version)) return false;
                if (message.Content == source)
                {
                    message.Embedding = data;
                    message.EmbeddingVersion = version;
                }
                return true;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Błąd generowania embeddingu: {ex.Message}");
                return false;
            }
        }

        /// <summary>
        /// Znajduje wiadomości bez embeddingów lub z przestarzałą wersją
        /// </summary>
        public Task<List<Message>> GetMessagesNeedingEmbeddingsAsync() =>
            _embeddingService is null ? Task.FromResult<List<Message>>([]) :
                History.ReadPendingAsync(_embeddingService.ModelVersion);

        /// <summary>
        /// Wyszukiwanie semantyczne w konkretnej konwersacji
        /// </summary>
        public async Task<List<(Message message, float similarity)>> SemanticSearchInConversationAsync(
            int conversationId, 
            float[] queryEmbedding, 
            float minSimilarity = 0.3f, 
            int maxResults = 10)
        {
            if (_embeddingService is null || queryEmbedding.Length == 0) return [];
            var query = new VectorQuery(_embeddingService.ModelVersion, queryEmbedding);
            var results = await History.SearchVectorsAsync(query, minSimilarity, maxResults, conversationId);
            return results.ConvertAll(r => (r.message, r.similarity));
        }

        // Klasa pomocnicza do mapowania wyników SQL
        public class MessageWithConversationTitle : Message
        {
            public string ConversationTitle { get; set; } = string.Empty;
        }

        /// <summary>
        /// Wyszukiwanie semantyczne we wszystkich konwersacjach (z opcjonalnym pre-filtrowaniem keyword)
        /// </summary>
        public async Task<List<(Message message, float similarity, string conversationTitle)>> SemanticSearchAcrossConversationsAsync(
            float[] queryEmbedding, 
            float minSimilarity = 0.3f, 
            int maxResults = 20,
            string[]? keywordPrefilter = null)
        {
            if (_embeddingService is null || queryEmbedding.Length == 0) return [];
            var query = new VectorQuery(_embeddingService.ModelVersion, queryEmbedding);
            return await History.SearchVectorsAsync(query, minSimilarity, maxResults, keywords: keywordPrefilter);
        }

        /// <summary>Local literal search, independent of the embedding model.</summary>
        public Task<List<(Message message, float matchScore, string conversationTitle)>> TextSearchAcrossConversationsAsync(
            string searchQuery, int maxResults = 20) => History.SearchTextAsync(searchQuery, maxResults);

        /// <summary>
        /// Zlicza wiadomości z embeddingami
        /// </summary>
        public async Task<(int withEmbeddings, int total)> GetEmbeddingStatsAsync()
        {
            var status = await History.ReadStatusAsync(_embeddingService?.ModelVersion ?? "");
            return (status.Current, status.Total);
        }

        /// <summary>
        /// Usuwa wszystkie embeddingi (przydatne przy zmianie modelu)
        /// </summary>
        public async Task<int> ClearAllEmbeddingsAsync()
        {
            using var lease = await _store.AcquireAsync();
            var database = lease.Connection;
            
            return await database.ExecuteAsync(@"
                UPDATE Message 
                SET Embedding = NULL, EmbeddingVersion = NULL 
                WHERE Embedding IS NOT NULL
            ");
        }

        /// <summary>
        /// Aktualizuje embeddingi do nowej wersji modelu
        /// </summary>
        public async Task<int> UpdateEmbeddingsToCurrentVersionAsync()
        {
            if (_embeddingService == null || !_embeddingService.IsInitialized) return 0;
            
            var version = _embeddingService.ModelVersion;
            var status = await History.ReadStatusAsync(version);
            var updateCount = 0;
            await foreach (var page in History.PendingPagesAsync(version, status.LastId))
            {
                foreach (var message in page)
                {
                    if (_embeddingService.ModelVersion != version) return updateCount;
                    if (await GenerateAndSaveEmbeddingAsync(message)) updateCount++;
                }
            }
            return updateCount;
        }

        // Memory operations
        public async Task<List<Memory>> GetAllMemoriesAsync()
        {
            System.Diagnostics.Debug.WriteLine("[DatabaseService] GetAllMemoriesAsync called");
            using var lease = await _store.AcquireAsync();
            var database = lease.Connection;
            
            var memories = await database.Table<Memory>()
                .OrderByDescending(m => m.UpdatedAt)
                .ToListAsync();
            System.Diagnostics.Debug.WriteLine($"[DatabaseService] Retrieved {memories.Count} memories from database");
            // Note: Not logging Memory.Key/Value to avoid leaking sensitive user data to logs
            
            return memories;
        }

        public async Task<Memory?> GetMemoryByKeyAsync(string key)
        {
            using var lease = await _store.AcquireAsync();
            var database = lease.Connection;
            return await database.Table<Memory>()
                .Where(m => m.Key == key)
                .FirstOrDefaultAsync();
        }

        public async Task<List<Memory>> SearchMemoriesAsync(string searchTerm)
        {
            using var lease = await _store.AcquireAsync();
            var database = lease.Connection;
            var lowerSearchTerm = searchTerm.ToLower();
            return await database.Table<Memory>()
                .Where(m => m.Key.ToLower().Contains(lowerSearchTerm) || 
                           m.Value.ToLower().Contains(lowerSearchTerm) ||
                           m.Category.ToLower().Contains(lowerSearchTerm) ||
                           m.Tags.ToLower().Contains(lowerSearchTerm))
                .OrderByDescending(m => m.UpdatedAt)
                .ToListAsync();
        }

        public async Task<List<Memory>> GetMemoriesByCategoryAsync(string category)
        {
            using var lease = await _store.AcquireAsync();
            var database = lease.Connection;
            return await database.Table<Memory>()
                .Where(m => m.Category == category)
                .OrderByDescending(m => m.UpdatedAt)
                .ToListAsync();
        }

        public async Task<int> AddMemoryAsync(Memory memory)
        {
            using var lease = await _store.AcquireAsync();
            var database = lease.Connection;
            memory.CreatedAt = DateTime.Now;
            memory.UpdatedAt = DateTime.Now;
            
            var result = await database.InsertAsync(memory);
            return result;
        }

        public async Task<int> UpdateMemoryAsync(Memory memory)
        {
            using var lease = await _store.AcquireAsync();
            var database = lease.Connection;
            memory.UpdatedAt = DateTime.Now;
            return await database.UpdateAsync(memory);
        }

        public async Task<int> DeleteMemoryAsync(int memoryId)
        {
            using var lease = await _store.AcquireAsync();
            var database = lease.Connection;
            return await database.DeleteAsync<Memory>(memoryId);
        }

        public async Task<int> UpsertMemoryAsync(string key, string value, string category = "", string tags = "", bool isImportant = false)
        {
            using var lease = await _store.AcquireAsync();
            var changed = 0;
            await lease.Connection.RunInTransactionAsync(db =>
            {
                var old = db.Table<Memory>().FirstOrDefault(row => row.Key == key);
                var item = old ?? new Memory { Key = key, CreatedAt = DateTime.Now };
                item.Value = value;
                item.Category = category;
                item.Tags = tags;
                item.IsImportant = isImportant;
                item.UpdatedAt = DateTime.Now;
                changed = old is null ? db.Insert(item) : db.Update(item);
            });
            return changed;
        }

        public async Task<List<string>> GetMemoryCategoriesAsync()
        {
            using var lease = await _store.AcquireAsync();
            var database = lease.Connection;
            var memories = await database.Table<Memory>().ToListAsync();
            return memories.Where(m => !string.IsNullOrEmpty(m.Category))
                          .Select(m => m.Category)
                          .Distinct()
                          .OrderBy(c => c)
                          .ToList();
        }

        public async Task<List<string>> GetMemoryTagsAsync()
        {
            using var lease = await _store.AcquireAsync();
            var database = lease.Connection;
            var memories = await database.Table<Memory>().ToListAsync();
            var allTags = new List<string>();
            
            foreach (var memory in memories.Where(m => !string.IsNullOrEmpty(m.Tags)))
            {
                var tags = memory.Tags.Split(',', StringSplitOptions.RemoveEmptyEntries)
                                    .Select(tag => tag.Trim())
                                    .Where(tag => !string.IsNullOrEmpty(tag));
                allTags.AddRange(tags);
            }
            
            return allTags.Distinct().OrderBy(t => t).ToList();
        }
        
        // Model Settings methods
        public async Task<LLMClient.ViewModels.ModelSettings?> GetModelSettingsAsync()
        {
            using var lease = await _store.AcquireAsync();
            return await lease.Connection.Table<LLMClient.ViewModels.ModelSettings>()
                .OrderByDescending(item => item.UpdatedAt).ThenByDescending(item => item.Id).FirstOrDefaultAsync();
        }
        
        public async Task<bool> SaveModelSettingsAsync(LLMClient.ViewModels.ModelSettings settings)
        {
            try
            {
                using var lease = await _store.AcquireAsync();
                var changed = 0;
                await lease.Connection.RunInTransactionAsync(db =>
                {
                    var existing = db.Table<LLMClient.ViewModels.ModelSettings>()
                        .OrderByDescending(item => item.UpdatedAt).ThenByDescending(item => item.Id).FirstOrDefault();
                    settings.UpdatedAt = DateTime.UtcNow;
                    if (existing is null) changed = db.Insert(settings);
                    else
                    {
                        settings.Id = existing.Id;
                        changed = db.Update(settings);
                    }
                });
                return changed == 1;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[DatabaseService] Error saving model settings: {ex.Message}");
                return false;
            }
        }

        // ==================== RAG Document Methods ====================

        public async Task<RagDocument> ImportRagDocumentAsync(string fileName, string content)
        {
            using var lease = await _store.AcquireAsync();
            var database = lease.Connection;
            return await DocumentLibrary.ImportAsync(database, fileName, content);
        }

        public async Task<List<RagDocument>> GetRagDocumentsAsync(bool includeContent = true)
        {
            using var lease = await _store.AcquireAsync();
            var database = lease.Connection;
            return await DocumentLibrary.ReadAsync(database, includeContent, _embeddingService?.ModelVersion);
        }

        public async Task<int> CountPendingRagChunksAsync()
        {
            using var lease = await _store.AcquireAsync();
            var database = lease.Connection;
            return await DocumentLibrary.CountPendingAsync(database, _embeddingService?.ModelVersion);
        }

        public async Task DeleteRagDocumentAsync(int documentId)
        {
            using var lease = await _store.AcquireAsync();
            var database = lease.Connection;
            await DocumentLibrary.DeleteAsync(database, documentId);
        }

        public async Task<PassageContext> ReadContextAsync(int documentId, int id, int index,
            string name, string content, CancellationToken ct)
        {
            using var lease = await _store.AcquireAsync(ct);
            return await DocumentLibrary.ReadContextAsync(lease.Connection, documentId, id, index, name, content, ct);
        }

        public async IAsyncEnumerable<IReadOnlyList<RagChunk>> ReadRagPagesAsync(string? version,
            bool pendingOnly = false, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
        {
            long cursor = -1;
            int last;
            using (var access = await _store.AcquireAsync(ct))
                last = await access.Connection.ExecuteScalarAsync<int>("SELECT coalesce(max(Id), -1) FROM RagChunk");
            while (cursor < last)
            {
                List<RagChunk> rows;
                using (var access = await _store.AcquireAsync(ct))
                    rows = await access.Connection.QueryAsync<RagChunk>("""
                        SELECT Id, DocumentId, Content, ChunkIndex, Section, SourceStart, SourceEnd,
                               EmbeddingVersion, EncoderVersion,
                               CASE WHEN EncoderVersion = ? THEN Embedding END AS Embedding
                          FROM RagChunk WHERE Id > ? AND Id <= ?
                           AND (? = 0 OR Embedding IS NULL OR length(Embedding) = 0 OR
                                EncoderVersion IS NULL OR EncoderVersion IS NOT ?)
                         ORDER BY Id LIMIT 64
                        """, version, cursor, last, pendingOnly, version);
                if (rows.Count == 0) yield break;
                cursor = rows[^1].Id;
                yield return rows;
            }
        }

        public async Task ClearRagEmbeddingsAsync()
        {
            using var access = await _store.AcquireAsync();
            await access.Connection.ExecuteAsync("""
                UPDATE RagChunk SET Embedding = NULL, EmbeddingVersion = 0, EncoderVersion = NULL
                 WHERE Embedding IS NOT NULL OR EncoderVersion IS NOT NULL
                """);
        }

        public async Task<List<RagChunk>> GetAllRagChunksAsync()
        {
            using var lease = await _store.AcquireAsync();
            var database = lease.Connection;
            return await database.Table<RagChunk>().ToListAsync();
        }
        
        /// <summary>
        /// Pobiera chunki RAG z pre-filtrowaniem keyword (optymalizacja - mniejszy zbiór do vector search)
        /// </summary>
        public async Task<List<RagChunk>> GetRagChunksWithKeywordFilterAsync(string[] keywords, int limit = 100)
        {
            using var lease = await _store.AcquireAsync();
            var database = lease.Connection;
            
            if (keywords == null || keywords.Length == 0)
            {
                // Fallback: pobierz tylko chunki z embeddingami, z limitem
                return await database.QueryAsync<RagChunk>(
                    "SELECT * FROM RagChunk WHERE Embedding IS NOT NULL LIMIT ?", limit);
            }
            
            // Buduj query z LIKE dla każdego słowa kluczowego
            var conditions = keywords.Select(k => $"Content LIKE '%{k.Replace("'", "''")}%'");
            var whereClause = string.Join(" OR ", conditions);
            
            var query = $@"
                SELECT * FROM RagChunk 
                WHERE ({whereClause}) 
                ORDER BY 
                    CASE WHEN Embedding IS NOT NULL THEN 0 ELSE 1 END,
                    Id DESC
                LIMIT {limit}
            ";
            
            return await database.QueryAsync<RagChunk>(query);
        }
        
        /// <summary>
        /// Pobiera wiadomości z embeddingami z pre-filtrowaniem keyword (optymalizacja semantic search)
        /// </summary>
        public async Task<List<MessageWithConversationTitle>> GetMessagesWithEmbeddingsFilteredAsync(
            string[]? keywords = null, 
            int limit = 200)
        {
            using var lease = await _store.AcquireAsync();
            var database = lease.Connection;
            
            string query;
            if (keywords == null || keywords.Length == 0)
            {
                // Bez filtrowania - pobierz ostatnie wiadomości z embeddingami
                query = $@"
                    SELECT m.Id, m.Content, m.IsUser, m.Timestamp, m.ConversationId, m.Embedding, 
                           m.EmbeddingVersion, m.ImagePath, c.Title as ConversationTitle 
                    FROM Message m 
                    INNER JOIN Conversation c ON m.ConversationId = c.Id 
                    WHERE m.Embedding IS NOT NULL
                    ORDER BY m.Timestamp DESC
                    LIMIT {limit}
                ";
            }
            else
            {
                // Pre-filtrowanie keyword
                var conditions = keywords.Select(k => $"m.Content LIKE '%{k.Replace("'", "''")}%'");
                var whereClause = string.Join(" OR ", conditions);
                
                query = $@"
                    SELECT m.Id, m.Content, m.IsUser, m.Timestamp, m.ConversationId, m.Embedding, 
                           m.EmbeddingVersion, m.ImagePath, c.Title as ConversationTitle 
                    FROM Message m 
                    INNER JOIN Conversation c ON m.ConversationId = c.Id 
                    WHERE m.Embedding IS NOT NULL AND ({whereClause})
                    ORDER BY m.Timestamp DESC
                    LIMIT {limit}
                ";
            }
            
            return await database.QueryAsync<MessageWithConversationTitle>(query);
        }

        public async Task<List<RagChunk>> GetRagChunksByDocumentAsync(int documentId)
        {
            using var lease = await _store.AcquireAsync();
            var database = lease.Connection;
            return await database.Table<RagChunk>().Where(c => c.DocumentId == documentId).ToListAsync();
        }

        public async Task<bool> UpdateRagChunkEmbeddingAsync(RagChunk chunk)
        {
            using var lease = await _store.AcquireAsync();
            var database = lease.Connection;
            return await DocumentLibrary.WriteVectorAsync(database, chunk);
        }
    }
}