using System.ComponentModel;
using System.Globalization;
using System.Resources;
using System.Reflection;

namespace LLMClient.Services
{
    public interface ILocalizationService : INotifyPropertyChanged
    {
        string this[string key] { get; }
        string GetString(string key);
        void SetCulture(string cultureName);
        string CurrentCulture { get; }
        List<LanguageOption> AvailableLanguages { get; }
    }

    public class LanguageOption
    {
        public string Code { get; set; } = string.Empty;
        public string DisplayName { get; set; } = string.Empty;
        public string NativeName { get; set; } = string.Empty;
    }

    public class LocalizationService : ILocalizationService
    {
        private readonly ResourceManager _resourceManager;
        private CultureInfo _currentCulture;

        public event PropertyChangedEventHandler? PropertyChanged;

        public LocalizationService()
        {
            _resourceManager = new ResourceManager("LLMClient.Resources.Strings", Assembly.GetExecutingAssembly());
            
            // The picker lists only locales for which a satellite is packaged.
            var saved = Preferences.Get("AppLanguage", "");
            var language = AvailableLanguages.FirstOrDefault(l =>
                string.Equals(l.Code, saved, StringComparison.OrdinalIgnoreCase));
            if (language is null && string.IsNullOrEmpty(saved))
            {
                var system = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
                language = AvailableLanguages.FirstOrDefault(l =>
                    l.Code.StartsWith(system + "-", StringComparison.OrdinalIgnoreCase));
            }
            _currentCulture = CultureInfo.GetCultureInfo(language?.Code ?? "en-US");
        }

        public string CurrentCulture => _currentCulture.Name;

        public List<LanguageOption> AvailableLanguages { get; } = new List<LanguageOption>
        {
            new() { Code = "en-US", DisplayName = "English", NativeName = "English" },
            new() { Code = "zh-CN", DisplayName = "Chinese (Simplified)", NativeName = "中文 (简体)" },
            new() { Code = "es-ES", DisplayName = "Spanish", NativeName = "Español" },
            new() { Code = "pt-BR", DisplayName = "Portuguese", NativeName = "Português" },
            new() { Code = "ru-RU", DisplayName = "Russian", NativeName = "Русский" },
            new() { Code = "ja-JP", DisplayName = "Japanese", NativeName = "日本語" },
            new() { Code = "de-DE", DisplayName = "German", NativeName = "Deutsch" },
            new() { Code = "ko-KR", DisplayName = "Korean", NativeName = "한국어" },
            new() { Code = "fr-FR", DisplayName = "French", NativeName = "Français" },
            new() { Code = "tr-TR", DisplayName = "Turkish", NativeName = "Türkçe" },
            new() { Code = "it-IT", DisplayName = "Italian", NativeName = "Italiano" },
            new() { Code = "pl-PL", DisplayName = "Polish", NativeName = "Polski" },
            new() { Code = "nl-NL", DisplayName = "Dutch", NativeName = "Nederlands" },
        };

        public string this[string key] => GetString(key);

        public string GetString(string key)
        {
            try
            {
                return _resourceManager.GetString(key, _currentCulture) ?? key;
            }
            catch
            {
                return key; // Return key if resource not found
            }
        }

        public void SetCulture(string cultureName)
        {
            if (_currentCulture.Name == cultureName || !AvailableLanguages.Any(l => l.Code == cultureName))
                return;
            var language = CultureInfo.GetCultureInfo(cultureName);
            Preferences.Set("AppLanguage", language.Name);
            _currentCulture = language;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CurrentCulture)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
        }
    }
}