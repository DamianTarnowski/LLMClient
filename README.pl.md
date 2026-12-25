# LLMClient

[English](README.md) · [Rust](TokenizerRust/README.md) · [Testy](LLMClient.Tests/Models) · [MAUI](LLMClient/LLMClient.csproj)

Klient czatu w .NET MAUI z pamięcią rozmów, wyszukiwaniem w dokumentach i tokenizatorem w Rust. Można wybrać dostawcę w chmurze lub obsługiwany model na urządzeniu. Te dwie ścieżki różnią się sposobem budowania kontekstu.

## Co się dzieje ze zdaniem „Łódź i Gdańsk”?

C# przekazuje do biblioteki Rust tekst zakodowany w UTF-8. Dołączony tokenizator zamienia te trzy słowa na pięć identyfikatorów, wliczając początek i koniec sekwencji. Oba interfejsy biblioteki odtwarzają oryginalny tekst.

[![Łódź i Gdańsk daje identyfikatory 0, 240963, 17, 124894 i 2.](docs/tokenizer-round-trip.svg)](tools/Tokenizer.Check/Program.cs)

[Uruchom](TokenizerRust/README.md#desktop-check) · [C#](LLMClient/TokenizerNative.cs) · [Rust](TokenizerRust/src/ffi.rs) · [Słownik](LLMClient/Models/tokenizer.json)

## Dwie próby bez usług AI

Uruchom polecenia z katalogu głównego tej kopii projektu. Po pobraniu zależności żadna z prób nie wymaga połączenia z modelem.

### Modele danych

Do testów NUnit wystarczą SDK i środowisko uruchomieniowe .NET 10. Projekt odwołuje się bezpośrednio do `LLMClient.Core`. Instalację MAUI i kompilację biblioteki natywnej możesz zostawić na później.

```sh
cd LLMClient.Tests
dotnet test --filter .Models.
cd ..
```

Ten wybór obejmuje modele rozmów, wiadomości, ustawień, analizy dokumentów i wyników wyszukiwania. Na przykład zestaw `RagTraceTests` sprawdza, jaką część dostępnego kontekstu zajmują znalezione fragmenty. Testy integracyjne zawierają też scenariusze z dostawcami, pobieraniem plików i modelami lokalnymi. Przed ich uruchomieniem sprawdź wymagania konkretnego scenariusza.

[Projekt Core](LLMClient.Core/LLMClient.Core.csproj) · [Testy wyników wyszukiwania](LLMClient.Tests/Models/RagTraceTests.cs) · [Testy integracyjne](LLMClient.Tests/Integration)

### Tokenizator

Potrzebujesz SDK .NET 11, Rusta i kompilatora C/C++ dla swojego systemu. Program kontrolny używa kodu C# z aplikacji, biblioteki zbudowanej przez Cargo i dołączonego słownika. Można go uruchomić bez urządzenia z MAUI.

```sh
cd TokenizerRust
cargo build --release --locked
cd ../tools/Tokenizer.Check
dotnet run -c Release
cd ../..
```

Program porównuje identyfikatory z obu interfejsów, sprawdza odtworzenie polskiego tekstu i usuwa tokenizator z rejestru. Aby przygotować paczkę na Androida, zbuduj biblioteki dla czterech architektur.

[Kod próby](tools/Tokenizer.Check/Program.cs) · [Instrukcja budowania na Androida](TokenizerRust/README.md#android)

## Droga wiadomości

1. Widok rozmowy korzysta z `MainPageViewModel`, który prowadzi rozmowę i wyświetla kolejne fragmenty odpowiedzi.
2. `AiService` wybiera model lokalny albo usługę w chmurze. Dla usługi zdalnej ustawienie `IncludeMemoryInSystemPrompt` decyduje, czy do instrukcji systemowej dołączyć kontekst pamięci. Domyślnie jest włączone. Ścieżka lokalna pomija ten dodatek.
3. `MemoryContextService` dobiera zapisane wpisy do limitu znaków. `MemoryExtractionService` zajmuje się osobno nowymi wpisami i może odpytać model w chmurze. Samo wyłączenie dodawania pamięci do instrukcji nie odłącza usług zdalnych.
4. `IngestionService` i `RagService` przetwarzają dokumenty i wyszukują fragmenty. `RagTrace` opisuje dobór kontekstu.

[Rozmowa](LLMClient/ViewModels/MainPageViewModel.cs) · [Żądanie](LLMClient/Services/AiService.cs) · [Kontekst](LLMClient/Services/MemoryContextService.cs) · [Ekstrakcja](LLMClient/Services/MemoryExtractionService.cs) · [Dokumenty](LLMClient/Services/IngestionService.cs) · [Wyszukiwanie](LLMClient/Services/RagService.cs) · [Ślad](LLMClient.Core/Models/RagTrace.cs)

Historia jest przechowywana lokalnie. Gdy wybierasz usługę w chmurze, dostawca otrzymuje przesyłane wiadomości i dołączony kontekst. Zacznij od przykładowego tekstu i sprawdź ustawienia przed dodaniem osobistych dokumentów.

## Uruchomienie aplikacji

Otwórz `LLMClient.sln` w środowisku z .NET 10 MAUI. Wybierz **LLMClient/LLMClient.csproj** jako projekt startowy. Definiuje cele dla Androida, iOS i Mac Catalyst. W systemie Windows dodaje także cel dla Windows.

W aplikacji skonfiguruj dostawcę lub wybierz model lokalny. Pobieranie i generowanie odpowiedzi możesz wypróbować oddzielnie od dwóch powyższych ćwiczeń.

[Rozwiązanie](LLMClient.sln) · [Konfiguracja](LLMClient/Views/ModelConfigurationPage.xaml) · [Ustawienia](LLMClient/Views/ModelSettingsPage.xaml) · [Modele lokalne](LLMClient/Views/GgufModelManagerPage.xaml)

[Pamięć](LLMClient/Views/MemoryPage.xaml) · [Biblioteka dokumentów](LLMClient/Views/RagDocumentsPage.xaml) · [Wyszukiwanie](LLMClient/Views/SemanticSearchPage.xaml) · [Współpraca](CONTRIBUTING.md)

## Materiały projektowe

[Architektura](ARCHITECTURE.md) · [Plan rozwoju](ROADMAP.md) · [Modele do wyszukiwania](docs/EMBEDDING_MODELS_ANALYSIS.md) · [Wcześniejsze porównanie](https://github.com/DamianTarnowski/LLMClient/blob/653ed282db57d82be5af50c055cffb5e69fd128e/README.md#modele-embeddingowe-dla-wyszukiwania-semantycznego)

## Licencja

Pierwotny opis projektu wskazuje licencję MIT. W repozytorium nie ma osobnego pliku LICENSE.

[Informacja w poprzednim README](https://github.com/DamianTarnowski/LLMClient/blob/653ed282db57d82be5af50c055cffb5e69fd128e/README.md#licencja)
