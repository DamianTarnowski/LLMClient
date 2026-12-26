using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Input;
using LLMClient.Models;
using LLMClient.Services;
using LLMClient.Views;
using Microsoft.Maui.Controls;
using System.Globalization;
using System.Linq;
using CommunityToolkit.Mvvm.Messaging;
using LLMClient.Messaging;

namespace LLMClient.ViewModels
{
    public partial class MainPageViewModel : INotifyPropertyChanged, IQueryAttributable
    {
        private readonly IAiService _aiService;
        private readonly DatabaseService _databaseService;
        private readonly IStreamingBatchService _streamingBatchService;
        private readonly ISearchService _searchService;
        private readonly IExportService _exportService;
        private readonly ILocalizationService _localizationService;
        private readonly ILocalModelService _localModelService;
        private readonly IMemoryExtractionService? _memoryExtractionService;
        private ObservableCollection<Conversation> _conversations = new();
        private Conversation? _selectedConversation;
        private string _newMessage = string.Empty;
        private bool _isSending;
        private AiConfiguration _aiConfiguration = new();
        private bool _streamingEnabled = true;
        private string _searchTerm = string.Empty;
        private ObservableCollection<Message> _filteredMessages = new();
        private string _encryptionStatus = string.Empty;
        private string _applicationInfo = string.Empty;
        private string? _selectedImagePath;
        private string? _selectedImageBase64;
        private bool _isLocalModelBusy;
        private bool _isUpdatingFilteredMessages;
        private CancellationTokenSource? _searchDebounceToken;

        public ObservableCollection<Conversation> Conversations
        {
            get => _conversations;
            set
            {
                _conversations = value;
                OnPropertyChanged();
            }
        }

        public Conversation? SelectedConversation
        {
            get => _selectedConversation;
            set
            {
                if (_selectedConversation is not null) _selectedConversation.IsSelected = false;
                _selectedConversation = value;
                if (value is not null) value.IsSelected = true;
                OnPropertyChanged();
                UpdateFilteredMessages();
            }
        }

        public ObservableCollection<Message> FilteredMessages
        {
            get => _filteredMessages;
            set
            {
                _filteredMessages = value;
                OnPropertyChanged();
            }
        }

        public string NewMessage
        {
            get => _newMessage;
            set
            {
                _newMessage = value;
                OnPropertyChanged();
                ((Command)SendMessageCommand).ChangeCanExecute();
            }
        }

        public bool IsSending
        {
            get => _isSending;
            set
            {
                _isSending = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(CanBrowse));
                if (!value && _refreshPending)
                {
                    _refreshPending = false;
                    _ = ConfigureAsync(reload: true);
                }
                ((Command)SendMessageCommand).ChangeCanExecute();
            }
        }

        public AiConfiguration AiConfiguration
        {
            get => _aiConfiguration;
            set
            {
                _aiConfiguration = value;
                OnPropertyChanged();
            }
        }

        public bool StreamingEnabled
        {
            get => _streamingEnabled;
            set
            {
                _streamingEnabled = value;
                OnPropertyChanged();
            }
        }

        public string SearchTerm
        {
            get => _searchTerm;
            set
            {
                _searchTerm = value;
                OnPropertyChanged();
                PerformSearch();
            }
        }

        public bool HasSearchResults => _searchService.HasResults;

        public string SearchResultText 
        {
            get
            {
                if (!_searchService.HasResults) return string.Empty;
                return $"{_searchService.CurrentResultIndex + 1}/{_searchService.CurrentResults.Count}";
            }
        }

        public string EncryptionStatus
        {
            get => _encryptionStatus;
            set
            {
                _encryptionStatus = value;
                OnPropertyChanged();
            }
        }

        public string ApplicationInfo
        {
            get => _applicationInfo;
            set
            {
                _applicationInfo = value;
                OnPropertyChanged();
            }
        }

        public string? SelectedImagePath
        {
            get => _selectedImagePath;
            set
            {
                _selectedImagePath = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(HasSelectedImage));
            }
        }

        public string? SelectedImageBase64
        {
            get => _selectedImageBase64;
            set
            {
                _selectedImageBase64 = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(HasSelectedImage));
            }
        }

        public bool HasSelectedImage => !string.IsNullOrEmpty(SelectedImageBase64);

        public bool SupportsImages => AiConfiguration?.SelectedModel?.SupportsImages == true;

        private bool _isLightTheme;
        public bool IsLightTheme
        {
            get => _isLightTheme;
            set
            {
                if (_isLightTheme == value) return;
                _isLightTheme = value;
                OnPropertyChanged();
                Appearance.SetLight(value);
            }
        }

        public ILocalizationService L => _localizationService;

        private LanguageOption? _selectedLanguage;
        public LanguageOption? SelectedLanguage
        {
            get => _selectedLanguage;
            set
            {
                if (_selectedLanguage != value)
                {
                    _selectedLanguage = value;
                    OnPropertyChanged();
                    if (value != null)
                    {
                        _localizationService.SetCulture(value.Code);
                    }
                }
            }
        }

        public bool IsLocalModelBusy
        {
            get => _isLocalModelBusy;
            set
            {
                _isLocalModelBusy = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(ShowPicker));
                OnPropertyChanged(nameof(ChatReady));
                ((Command)SendMessageCommand).ChangeCanExecute();
            }
        }

        public List<LanguageOption> AvailableLanguages => _localizationService.AvailableLanguages;

        public ICommand NewConversationCommand { get; }
        public ICommand SelectConversationCommand { get; }
        public ICommand SendMessageCommand { get; }
        public ICommand OpenModelConfigCommand { get; }
        public ICommand DeleteConversationCommand { get; }
        public ICommand DeleteMessageCommand { get; }
        public ICommand CopyMessageCommand { get; }
        public ICommand NextSearchResultCommand { get; }
        public ICommand PreviousSearchResultCommand { get; }
        public ICommand ClearSearchCommand { get; }
        public ICommand ExportConversationCommand { get; }
        public ICommand PickImageCommand { get; }
        public ICommand ClearImageCommand { get; }
        public ICommand ToggleThemeCommand { get; }
        public ICommand SettingsCommand { get; }
        public ICommand GoToSearchCommand { get; }
        public ICommand GoToMemoryCommand { get; }
        public ICommand SetPassphraseCommand { get; }
        public ICommand ModelSettingsCommand { get; }
        public ICommand GoToRagCommand { get; }
        public ICommand GoToDiagnosticsCommand { get; }

        public bool IsConversationsEmpty => Conversations.Count == 0;

        public MainPageViewModel(IAiService aiService, DatabaseService databaseService,
            IStreamingBatchService streamingBatchService, ISearchService searchService,
            IExportService exportService, ILocalizationService localizationService,
            ILocalModelService localModelService, IMemoryExtractionService? memoryExtractionService = null)
        {
            _aiService = aiService;
            _databaseService = databaseService;
            _streamingBatchService = streamingBatchService;
            _searchService = searchService;
            _exportService = exportService;
            _localizationService = localizationService;
            _localModelService = localModelService;
            _memoryExtractionService = memoryExtractionService;

            _localModelService.StateChanged += OnLocalModelStateChanged;

            NewConversationCommand = new Command(async () => await ChangeThreadAsync(CreateNewConversationAsync));
            SelectConversationCommand = new Command<Conversation>(async thread =>
            {
                if (thread is not null) await ChangeThreadAsync(() => OpenThreadAsync(thread));
            });
            SendMessageCommand = new Command(async () => await SendMessageAsync(), CanSendMessage);
            OpenModelConfigCommand = new Command(async () => await OpenModelConfigurationAsync());
            DeleteConversationCommand = new Command<Conversation>(async conversation =>
                await ChangeThreadAsync(() => DeleteConversationAsync(conversation)));
            DeleteMessageCommand = new Command<Message>(async message =>
                await ChangeThreadAsync(() => DeleteMessageAsync(message)));
            CopyMessageCommand = new Command<Message>(async (message) => await CopyMessageAsync(message));
            NextSearchResultCommand = new Command(NextSearchResult);
            PreviousSearchResultCommand = new Command(PreviousSearchResult);
            ClearSearchCommand = new Command(ClearSearch);
            ExportConversationCommand = new Command(async () => await ExportConversationAsync());
            PickImageCommand = new Command(async () => await PickImageAsync());
            ClearImageCommand = new Command(ClearSelectedImage);
            ToggleThemeCommand = new Command(() => IsLightTheme = !IsLightTheme);
            SettingsCommand = OpenModelConfigCommand;
            GoToSearchCommand = new Command(async () => await OpenPageAsync("//SemanticSearchPage"));
            GoToMemoryCommand = new Command(async () => await OpenPageAsync("//MemoryPage"));
            SetPassphraseCommand = new Command(async () => await SetDatabasePassphraseAsync());
            ModelSettingsCommand = new Command(async () => await OpenPageAsync("//ModelSettingsPage"));
            GoToRagCommand = new Command(async () => await OpenPageAsync("//RagDocumentsPage"));
            GoToDiagnosticsCommand = new Command(async () => await OpenPageAsync("DebugPage"));

            WeakReferenceMessenger.Default.Register<ModelsChangedMessage>(this, (recipient, _) =>
                MainThread.BeginInvokeOnMainThread(async () =>
                    await ((MainPageViewModel)recipient).ConfigureAsync(reload: true)));

            var currentCulture = _localizationService.CurrentCulture;
            _selectedLanguage = _localizationService.AvailableLanguages.FirstOrDefault(l => l.Code == currentCulture);
        }

        // Helper accessors for current Page (MAUI recommendation: use Windows[0].Page instead of obsolete MainPage)
        private readonly SemaphoreSlim _startup = new(1, 1);
        private bool _loaded;

        public async Task InitializeAsync()
        {
            await _startup.WaitAsync();
            try
            {
                if (_loaded) return;
                await LoadDataAsync();
                _loaded = true;
                RefreshIndicators();
                if (_restoringDevice) _ = RestoreDeviceAsync();
            }
            finally
            {
                _startup.Release();
            }
        }

        private Page? CurrentPage => Application.Current?.Windows?.FirstOrDefault()?.Page;

        private Task<bool> DisplayAlertAsync(string title, string message, string accept, string cancel)
            => CurrentPage != null ? CurrentPage.DisplayAlertAsync(title, message, accept, cancel) : Task.FromResult(false);

        private Task DisplayAlertAsync(string title, string message, string cancel)
            => CurrentPage != null ? CurrentPage.DisplayAlertAsync(title, message, cancel) : Task.CompletedTask;

        private Task<string?> DisplayPromptAsync(string title, string message, string accept, string cancel, int maxLength, Keyboard keyboard)
            => CurrentPage != null ? CurrentPage.DisplayPromptAsync(title, message, accept, cancel, maxLength: maxLength, keyboard: keyboard) : Task.FromResult<string?>(null);

        public event PropertyChangedEventHandler? PropertyChanged;

        #region Search Methods

        private void PerformSearch()
        {
            // Cancel previous debounce
            _searchDebounceToken?.Cancel();
            _searchDebounceToken = new CancellationTokenSource();
            var token = _searchDebounceToken.Token;
            
            // Debounce: wait 250ms before searching (avoids regex on every keystroke)
            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(250, token);
                    if (token.IsCancellationRequested) return;
                    
                    await ExecuteSearchAsync(token);
                }
                catch (OperationCanceledException)
                {
                    // Cancelled by new keystroke - expected
                }
            }, token);
        }
        
        private async Task ExecuteSearchAsync(CancellationToken cancellationToken = default)
        {
            if (SelectedConversation == null)
            {
                _searchService.ClearResults();
                await MainThread.InvokeOnMainThreadAsync(() =>
                {
                    OnPropertyChanged(nameof(HasSearchResults));
                    OnPropertyChanged(nameof(SearchResultText));
                    UpdateFilteredMessages();
                });
                return;
            }

            if (string.IsNullOrWhiteSpace(SearchTerm))
            {
                _searchService.ClearResults();
                await MainThread.InvokeOnMainThreadAsync(() =>
                {
                    UpdateFilteredMessages();
                    OnPropertyChanged(nameof(HasSearchResults));
                    OnPropertyChanged(nameof(SearchResultText));
                });
            }
            else
            {
                // Regex search runs on background thread
                await _searchService.SearchInConversationAsync(SelectedConversation, SearchTerm);
                
                if (cancellationToken.IsCancellationRequested) return;
                
                await MainThread.InvokeOnMainThreadAsync(() =>
                {
                    FilterMessagesBySearchResults();
                    OnPropertyChanged(nameof(HasSearchResults));
                    OnPropertyChanged(nameof(SearchResultText));

                    if (_searchService.HasResults)
                    {
                        ScrollToSearchResult();
                    }
                });
            }
        }

        private void UpdateFilteredMessages()
        {
            OnPropertyChanged(nameof(HasMessages));
            OnPropertyChanged(nameof(IsEmpty));
            if (_isUpdatingFilteredMessages)
                return;
            
            _isUpdatingFilteredMessages = true;
            try
            {
                var messages = SelectedConversation?.Messages?.ToList() ?? new List<Message>();
                
                // Optymalizacja: Zamiast Clear+Add w pętli (N notyfikacji), 
                // zastąp całą kolekcję (1 notyfikacja) gdy jest duża różnica
                if (FilteredMessages.Count == 0 && messages.Count == 0)
                    return;
                
                // Jeśli różnica jest mała, użyj inkrementalnej aktualizacji
                if (Math.Abs(FilteredMessages.Count - messages.Count) <= 2 && messages.Count > 0)
                {
                    // Sprawdź czy kolekcje są identyczne (częsty case przy streamingu)
                    bool areEqual = FilteredMessages.Count == messages.Count;
                    if (areEqual)
                    {
                        for (int i = 0; i < FilteredMessages.Count; i++)
                        {
                            if (FilteredMessages[i].Id != messages[i].Id)
                            {
                                areEqual = false;
                                break;
                            }
                        }
                    }
                    
                    if (areEqual)
                        return; // Nic się nie zmieniło
                    
                    // Dodaj tylko nowe wiadomości na końcu (streaming case)
                    if (messages.Count > FilteredMessages.Count)
                    {
                        var lastFilteredId = FilteredMessages.LastOrDefault()?.Id ?? 0;
                        var newMessages = messages.SkipWhile(m => m.Id <= lastFilteredId || FilteredMessages.Any(f => f.Id == m.Id)).ToList();
                        
                        if (newMessages.Count == messages.Count - FilteredMessages.Count && newMessages.Count > 0)
                        {
                            foreach (var msg in newMessages)
                            {
                                FilteredMessages.Add(msg);
                            }
                            return;
                        }
                    }
                }
                
                // Fallback: pełna zamiana kolekcji (jedna notyfikacja Reset)
                FilteredMessages = new ObservableCollection<Message>(messages);
                OnPropertyChanged(nameof(FilteredMessages));
            }
            finally
            {
                _isUpdatingFilteredMessages = false;
            }
        }

        private void FilterMessagesBySearchResults()
        {
            if (_isUpdatingFilteredMessages)
                return;
            
            // Clear previous results before adding new ones
            FilteredMessages.Clear();
            
            if (_searchService.HasResults)
            {
                var searchResults = _searchService.CurrentResults;
                var filteredMessageIds = searchResults.Select(r => r.Message.Id).Distinct().ToHashSet();
                
                if (SelectedConversation?.Messages != null)
                {
                    foreach (var message in SelectedConversation.Messages)
                    {
                        if (filteredMessageIds.Contains(message.Id))
                        {
                            FilteredMessages.Add(message);
                        }
                    }
                }
            }
        }

        private void NextSearchResult()
        {
            if (_searchService.HasResults)
            {
                _searchService.GetNextResult();
                OnPropertyChanged(nameof(SearchResultText));
                ScrollToSearchResult();
            }
        }

        private void PreviousSearchResult()
        {
            if (_searchService.HasResults)
            {
                _searchService.GetPreviousResult();
                OnPropertyChanged(nameof(SearchResultText));
                ScrollToSearchResult();
            }
        }

        private void ClearSearch()
        {
            SearchTerm = string.Empty;
            _searchService.ClearResults();
            OnPropertyChanged(nameof(HasSearchResults));
            OnPropertyChanged(nameof(SearchResultText));
        }

        private void ScrollToSearchResult()
        {
            // Send message to scroll to the current search result
            var currentResult = _searchService.GetCurrentResult();
            if (currentResult != null)
            {
                WeakReferenceMessenger.Default.Send(new ScrollToMessageMessage(currentResult.Message));
            }
        }

        #endregion

        #region Export Methods

        private async Task ExportConversationAsync()
        {
            if (SelectedConversation == null || SelectedConversation.Messages.Count == 0)
            {
                await DisplayAlertAsync("Błąd", "Brak konwersacji do eksportu.", "OK");
                return;
            }

            try
            {
                // Show format selection dialog
                var format = await ShowExportFormatSelectionAsync();
                if (format == null) return;

                // Perform export
                var result = await _exportService.ExportConversationAsync(SelectedConversation, format.Value);

                if (result.Success)
                {
                    await DisplayAlertAsync("Sukces", 
                        $"Konwersacja została wyeksportowana do:\n{result.FilePath}", "OK");
                }
                else
                {
                    await DisplayAlertAsync("Błąd", 
                        $"Nie udało się wyeksportować konwersacji:\n{result.ErrorMessage}", "OK");
                }
            }
            catch (Exception ex)
            {
                await DisplayAlertAsync("Błąd", 
                    $"Wystąpił błąd podczas eksportu: {ex.Message}", "OK");
            }
        }

        private async Task<ExportFormat?> ShowExportFormatSelectionAsync()
        {
            string? action = null;
            if (CurrentPage != null)
            {
                action = await CurrentPage.DisplayActionSheetAsync(
                    "Wybierz format eksportu", "Anuluj", null,
                    "JSON (strukturalne dane)",
                    "Markdown (czytelny format)",
                    "TXT (prosty tekst)");
            }

            return action switch
            {
                "JSON (strukturalne dane)" => ExportFormat.Json,
                "Markdown (czytelny format)" => ExportFormat.Markdown,
                "TXT (prosty tekst)" => ExportFormat.PlainText,
                _ => null
            };
        }

        #endregion

        private void ClearSelectedImage()
        {
            SelectedImagePath = null;
            SelectedImageBase64 = null;
            OnPropertyChanged(nameof(SupportsImages));
        }

        protected virtual void OnPropertyChanged([System.Runtime.CompilerServices.CallerMemberName] string? propertyName = null)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }

        private async Task SetDatabasePassphraseAsync()
        {
            var passphrase = await DisplayPromptAsync("Ustaw hasło bazy", "Podaj nowe hasło (min. 8 znaków):", "OK", "Anuluj", maxLength: 50, keyboard: Keyboard.Text);
            if (string.IsNullOrEmpty(passphrase) || passphrase.Length < 8)
                return;

            var confirm = await DisplayPromptAsync("Potwierdź hasło", "Powtórz hasło:", "OK", "Anuluj", maxLength: 50, keyboard: Keyboard.Text);
            if (passphrase != confirm)
            {
                await DisplayAlertAsync("Błąd", "Hasła nie pasują.", "OK");
                return;
            }

            var success = await _databaseService.SetCustomPassphraseAsync(passphrase);
            if (success)
                await DisplayAlertAsync("Sukces", "Hasło ustawione. Zrestartuj aplikację, by zmiany weszły w życie.", "OK");
            else
                await DisplayAlertAsync("Błąd", "Nie udało się ustawić hasła.", "OK");
        }
    }
}