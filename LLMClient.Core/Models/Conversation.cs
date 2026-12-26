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

        public string LastMessage => _last?.Content ?? _preview ?? "Brak wiadomości";
        public DateTime LastMessageTime => _last?.Timestamp ?? _lastAt ?? CreatedAt;
        public bool HasPreview => _last is not null || _lastAt.HasValue;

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
            _messages.CollectionChanged -= TimelineChanged;
            _messages = [];
            _messages.CollectionChanged += TimelineChanged;
            last.PropertyChanged -= LastChanged;
            _last = null;
            SetPreview(last.Content, last.Timestamp);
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
            if (e.PropertyName == nameof(Message.Content)) OnPropertyChanged(nameof(LastMessage));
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

