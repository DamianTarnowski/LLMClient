using SQLite;
using System.Collections.ObjectModel;
using System.ComponentModel;


namespace LLMClient.Core.Models
{
    public class Conversation : INotifyPropertyChanged
    {
        [PrimaryKey, AutoIncrement]
        public int Id { get; set; }

        private string _title = string.Empty;
        private DateTime _createdAt;
        private ObservableCollection<Message> _messages = new();

        public int AiModelId { get; set; }

        public string Title
        {
            get => _title;
            set
            {
                _title = value;
                OnPropertyChanged();
            }
        }

        public DateTime CreatedAt
        {
            get => _createdAt;
            set
            {
                _createdAt = value;
                OnPropertyChanged();
            }
        }

        private string? _preview;
        private DateTime? _lastAt;
        private Message? _last;

        [Ignore]
        public ObservableCollection<Message> Messages
        {
            get => _messages;
            set
            {
                if (ReferenceEquals(value, _messages)) return;
                _messages.CollectionChanged -= TimelineChanged;
                _messages = value;
                _messages.CollectionChanged += TimelineChanged;
                TimelineChanged(null, null);
                OnPropertyChanged();
            }
        }

        public string LastMessage
        {
            get
            {
                if (!HasPreview) return "Brak wiadomości";
                var text = _last?.Content ?? _preview;
                if (!string.IsNullOrWhiteSpace(text)) return text;
                // Keep the question visible while the reply is only a spinner.
                if (_last is { IsBot: true, HasImage: false } && _messages.Count > 1 &&
                    !string.IsNullOrWhiteSpace(_messages[^2].Content)) return _messages[^2].Content;
                return string.IsNullOrWhiteSpace(Title) ? "…" : Title;
            }
        }
        public DateTime LastMessageTime => _last?.Timestamp ?? _lastAt ?? CreatedAt;
        public bool HasPreview => _last is not null || _lastAt.HasValue;

        // A thread's local timeline must not put an answer before its question
        // if the clock moves back. Equal timestamps sort by insertion ID.
        public DateTime TimeForAppend(DateTime observed) =>
            HasPreview && LastMessageTime > observed ? LastMessageTime : observed;

        [Ignore]
        public bool IsSelected
        {
            get;
            set
            {
                if (field == value) return;
                field = value;
                OnPropertyChanged();
            }
        }

        public Conversation() => _messages.CollectionChanged += TimelineChanged;

        internal void SetPreview(string? text, DateTime? time)
        {
            if (text is { Length: > 120 })
            {
                var length = char.IsHighSurrogate(text[119]) ? 119 : 120;
                text = text[..length];
            }
            _preview = text;
            _lastAt = time;
            NotifyPreview();
        }

        public void ReleaseTimeline()
        {
            if (_last is not { } last) return;
            var preview = LastMessage;
            _messages.CollectionChanged -= TimelineChanged;
            _messages = [];
            _messages.CollectionChanged += TimelineChanged;
            last.PropertyChanged -= LastChanged;
            _last = null;
            SetPreview(preview, last.Timestamp);
            OnPropertyChanged(nameof(Messages));
        }

        private void TimelineChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs? e)
        {
            _preview = null;
            _lastAt = null;
            if (_last is not null) _last.PropertyChanged -= LastChanged;
            _last = _messages.LastOrDefault();
            if (_last is not null) _last.PropertyChanged += LastChanged;
            NotifyPreview();
        }

        private void LastChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName is nameof(Message.Content) or nameof(Message.HasImage))
                OnPropertyChanged(nameof(LastMessage));
            if (e.PropertyName == nameof(Message.Timestamp)) OnPropertyChanged(nameof(LastMessageTime));
        }

        private void NotifyPreview()
        {
            OnPropertyChanged(nameof(LastMessage));
            OnPropertyChanged(nameof(LastMessageTime));
            OnPropertyChanged(nameof(HasPreview));
        }

        public static string TitleFrom(string message)
        {
            var words = message.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            var line = string.Join(' ', words.Take(6));
            var starts = System.Globalization.StringInfo.ParseCombiningCharacters(line);
            if (starts.Length > 48) return line[..starts[48]] + "…";
            return words.Length > 6 ? line + "…" : line;
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        protected virtual void OnPropertyChanged([System.Runtime.CompilerServices.CallerMemberName] string? propertyName = null)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }
    }
}

