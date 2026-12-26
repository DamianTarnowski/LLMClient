using Microsoft.SemanticKernel;
using System.ComponentModel;
using LLMClient.Core.Persistence;

namespace LLMClient.Services
{
    public class MemoryFunctionService
    {
        private readonly IMemoryService _memoryService;
        private readonly MemoryJournal _journal;

        public MemoryFunctionService(IMemoryService memoryService, MemoryJournal journal)
        {
            _memoryService = memoryService;
            _journal = journal;
        }

        private async Task<string> RecordAsync(MemoryEdit operation)
        {
            try
            {
                return await _journal.SubmitAsync(operation) switch
                {
                    AppliedChange => "Zmiana zapisana. Możesz ją cofnąć w pamięci AI.",
                    QueuedChange => "Propozycja czeka w pamięci AI. Wpis pozostaje bez zmian.",
                    StaleChange => "Wpis zmienił się w międzyczasie.",
                    UnchangedMemory => "Nie wprowadzono zmiany w pamięci.",
                    ClosedChange => "Zmiana została zamknięta."
                };
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Memory operation failed ({ex.GetType().Name}).");
                return "Nie udało się zapisać zmiany w pamięci.";
            }
        }

        [KernelFunction("remember_information")]
        [Description("Zapamiętuje ważne informacje podane przez użytkownika. Używaj tej funkcji, gdy użytkownik mówi o swoich preferencjach, danych osobowych, celach, czy innych rzeczach, które powinieneś zapamiętać.")]
        public async Task<string> RememberInformationAsync(
            [Description("Klucz identyfikujący informację (np. 'imie_uzytkownika', 'ulubiony_kolor', 'cele_zawodowe')")] string key,
            [Description("Wartość do zapamiętania")] string value,
            [Description("Kategoria informacji (np. 'osobiste', 'preferencje', 'cele', 'techniczne')")] string category = "",
            [Description("Tagi oddzielone przecinkami dla łatwiejszego wyszukiwania")] string tags = "",
            [Description("Czy informacja jest szczególnie ważna")] bool isImportant = false) =>
            await RecordAsync(new AddNote(new MemoryFields(key, value, category, tags, isImportant)));

        [KernelFunction("recall_information")]
        [Description("Wyszukuje zapamiętane informacje na podstawie klucza lub frazy wyszukiwania.")]
        public async Task<string> RecallInformationAsync(
            [Description("Klucz lub fraza do wyszukania w pamięci")] string searchTerm)
        {

            
            try
            {
                if (string.IsNullOrWhiteSpace(searchTerm))
                    return "Błąd: Podaj klucz lub frazę do wyszukania.";

                // Najpierw spróbuj znaleźć dokładnie po kluczu
                var directMatch = await _memoryService.GetMemoryByKeyAsync(searchTerm);

                
                if (directMatch != null)
                {
                    var result = FormatMemoryResult(directMatch);

                    return result;
                }

                // Jeśli nie ma dokładnego dopasowania, wyszukaj
                var searchResults = await _memoryService.SearchMemoriesAsync(searchTerm);

                
                if (!searchResults.Any())
                {
                    return "Nie znaleziono pasujących informacji.";
                }

                if (searchResults.Count == 1)
                {
                    var result = FormatMemoryResult(searchResults.First());

                    return result;
                }

                // Jeśli jest więcej wyników, pokaż listę
                var resultText = $"Znaleziono {searchResults.Count} informacji dla '{searchTerm}':\n\n";
                foreach (var memory in searchResults.Take(5))
                {
                    resultText += FormatMemoryResult(memory) + "\n";
                }

                if (searchResults.Count > 5)
                    resultText += $"\n... i jeszcze {searchResults.Count - 5} innych wyników.";

                return resultText;
            }
            catch (Exception)
            {
                return "Błąd podczas wyszukiwania w pamięci.";
            }
        }

        [KernelFunction("list_memories")]
        [Description("Wyświetla listę wszystkich zapamiętanych informacji, opcjonalnie filtrowaną po kategorii.")]
        public async Task<string> ListMemoriesAsync(
            [Description("Opcjonalna kategoria do filtrowania (pozostaw puste dla wszystkich)")] string category = "")
        {

            
            try
            {
                var memories = string.IsNullOrWhiteSpace(category) 
                    ? await _memoryService.GetAllMemoriesAsync()
                    : await _memoryService.GetMemoriesByCategoryAsync(category);


                if (!memories.Any())
                {
                    return string.IsNullOrWhiteSpace(category) 
                        ? "Nie mam jeszcze żadnych wspomnień."
                        : $"Nie mam wspomnień w kategorii '{category}'.";
                }

                var resultText = string.IsNullOrWhiteSpace(category) 
                    ? $"Wszystkie zapamiętane informacje ({memories.Count}):\n\n"
                    : $"Wspomnienia w kategorii '{category}' ({memories.Count}):\n\n";

                foreach (var memory in memories.Take(10))
                {
                    resultText += FormatMemoryResult(memory, showCategory: string.IsNullOrWhiteSpace(category)) + "\n";
                }

                if (memories.Count > 10)
                    resultText += $"\n... i jeszcze {memories.Count - 10} innych wspomnień.";

                return resultText;
            }
            catch (Exception)
            {
                return "Błąd podczas pobierania listy wspomnień.";
            }
        }

        [KernelFunction("update_memory")]
        [Description("Aktualizuje istniejącą informację w pamięci.")]
        public async Task<string> UpdateMemoryAsync(
            [Description("Klucz informacji do aktualizacji")] string key,
            [Description("Nowa wartość")] string newValue,
            [Description("Nowa kategoria (opcjonalna)")] string category = "",
            [Description("Nowe tagi (opcjonalne)")] string tags = "",
            [Description("Czy informacja jest szczególnie ważna")] bool isImportant = false) =>
            await RecordAsync(new ReviseNote(new MemoryFields(key, newValue, category, tags, isImportant)));

        [KernelFunction("forget_information")]
        [Description("Usuwa informację z pamięci na podstawie klucza.")]
        public async Task<string> ForgetInformationAsync(
            [Description("Klucz informacji do usunięcia")] string key) =>
            await RecordAsync(new RemoveNote(key));

        [KernelFunction("get_memory_categories")]
        [Description("Pobiera listę wszystkich kategorii używanych w pamięci.")]
        public async Task<string> GetMemoryCategoriesAsync()
        {
            try
            {
                var categories = await _memoryService.GetCategoriesAsync();
                
                if (!categories.Any())
                    return "Nie ma jeszcze żadnych kategorii.";

                return $"Dostępne kategorie ({categories.Count}): {string.Join(", ", categories)}";
            }
            catch (Exception)
            {
                return "Błąd podczas pobierania kategorii.";
            }
        }

        [KernelFunction("show_memory_keys")]
        [Description("Pokazuje wszystkie dostępne klucze pamięci - użyteczne gdy nie wiesz jak szukać konkretnej informacji.")]
        public async Task<string> ShowMemoryKeysAsync()
        {

            
            try
            {
                var memories = await _memoryService.GetAllMemoriesAsync();
                
                if (!memories.Any())
                    return "Brak wspomnień w pamięci.";

                var keys = memories.Select(m => m.Key).ToList();
                var result = $"Dostępne klucze pamięci ({keys.Count}):\n\n" + string.Join("\n", keys);

                return result;
            }
            catch (Exception)
            {
                return "Błąd podczas pobierania kluczy pamięci.";
            }
        }

        private string FormatMemoryResult(Memory memory, bool showCategory = true)
        {
            var result = $"**{memory.Key}**: {memory.Value}";
            
            if (showCategory && !string.IsNullOrWhiteSpace(memory.Category))
                result += $"\n   Kategoria: {memory.Category}";
            
            if (!string.IsNullOrWhiteSpace(memory.Tags))
                result += $"\n   Tagi: {memory.Tags}";
            
            if (memory.IsImportant)
                result += $"\n   Ważne";
            
            result += $"\n   Zaktualizowano: {memory.UpdatedAt:yyyy-MM-dd HH:mm}";
            
            return result;
        }
    }
}
