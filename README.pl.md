# LLMClient

[English](README.md) · [Android](docs/ANDROID.md#po-polsku) · [Próby bez telefonu](docs/CHECKS.md) · [Architektura](ARCHITECTURE.md)

Zadaj pytanie w trybie samolotowym i porównaj odpowiedź z fragmentem dokumentu na telefonie. LLMClient łączy czat w .NET 11 MAUI, lokalne modele GGUF, tokenizer w Rust i opcjonalne wyszukiwanie z ONNX.

**[Zobacz, co kryje token 138371](https://app.aidamian.uk/portfolio/#pl/tokens?sample=1&chosen=2)**. Wybierz inny token w słowie „Zażółć” i porównaj jego zakres z zapisem UTF-16. Pokaz działa na czterech zapisanych wynikach, bez pobierania modelu.

<p align="center">
  <a href="docs/images/start-pl.png"><img src="docs/images/start-pl.png" width="31%" alt="Wybór modelu lokalnego, profilu API albo laboratorium tokenów." /></a>
  <a href="docs/images/token-pl.png"><img src="docs/images/token-pl.png" width="31%" alt="Polskie zdanie podzielone na 13 tokenów z podświetlonym tekstem źródłowym." /></a>
  <a href="docs/LOCAL_TRIAL.md#florencja-czy-rzym"><img src="docs/images/compare-pl.png" width="31%" alt="Model i lokalna notatka podają inne miasta w odpowiedzi na pytanie o stolicę Włoch." /></a>
</p>

**[Florencja czy Rzym?](docs/LOCAL_TRIAL.md#florencja-czy-rzym)** Dwie rozmowy bez internetu, dwie różne odpowiedzi i te same pasujące słowa. Zobacz, dlaczego samo dopasowanie nie wystarcza do sprawdzenia faktów.

## Trzy próby na początek

### [1. Sprawdź podział polskiego zdania](docs/ANDROID.md#po-polsku)

Otwórz **Laboratorium tokenów** i dotknij `żół` w zdaniu „Zażółć gęślą jaźń.” Podświetlą się znaki od trzeciego do piątego. Słownik jest w aplikacji, więc możesz zacząć bez konta i bez pobierania modelu.

### [2. Odszukaj fragment](docs/SEARCH.md#po-polsku)

W widoku **Dokumenty** wklej notatkę lub wybierz plik. Wyszukaj słowo z tekstu. Ta funkcja działa już przed pobraniem modelu i zbudowaniem indeksu.

### [3. Porozmawiaj bez sieci](docs/ANDROID.md#po-polsku)

Pobierz Qwena i zapytaj o stolicę Polski. Znajdź rozmowę w historii. Po pobraniu modelu wyszukiwania możesz odszukać ją innymi słowami w trybie wektorowym i hybrydowym. Profil w chmurze jest opcjonalny.

Pod zapisaną odpowiedzią dotknij **Porównaj ze źródłami**. Zmień szukane słowa i rozwiń tekst obok trafienia. Do tej próby wystarczą dokument i zapisana rozmowa.

[Przygotowanie Androida](docs/ANDROID.md#po-polsku) · [Wyszukiwanie w dokumentach](docs/images/documents-pl.png)

## Ten sam tokenizer w terminalu

[![Łódź i Gdańsk daje pięć identyfikatorów, w tym dwa znaczniki granic sekwencji.](docs/tokenizer-round-trip.svg)](tools/Tokenizer.Check/Program.cs)

Przygotuj SDK .NET 11, Cargo i kompilator C/C++. Zacznij w katalogu głównym repozytorium.

```sh
cd TokenizerRust
cargo build --release --locked
cd ../tools/Tokenizer.Check
dotnet run -c Release
cd ../..
```

Program porównuje domyślną i nazwaną instancję tokenizera, sprawdza wyniki dekodowania oraz pozycje znaków Unicode na jedenastu tekstach. Model czatu może dzielić ten sam tekst inaczej.

[Interfejs natywny](TokenizerRust/README.md) · [Wywołania w C#](LLMClient/TokenizerNative.cs) · [Implementacja w Rust](TokenizerRust/src/ffi.rs)

## Co się dzieje z tekstem?

- Historia rozmów trafia do lokalnej bazy SQLCipher. Podczas pracy aplikacji każdy wątek zachowuje własną niedokończoną wiadomość.
- Wyszukiwarka korzysta z osobnego tokenizera i zweryfikowanych plików ONNX. Gdy model jest niedostępny, nadal możesz wyszukiwać słowa. Wyszukiwanie pomija wektory starsze lub z innej wersji modelu, dopóki nie odświeżysz indeksu.
- Dostawca chmurowy otrzymuje przesłane wiadomości i dołączony kontekst. Opcja **Dołączaj pamięć do zapytań w chmurze** jest domyślnie włączona. **Wyodrębniaj notatki z rozmów** jest domyślnie wyłączona i może powodować dodatkowe opłaty.
- Profile API zapisują klucze w magazynie urządzenia. **Testuj API** wysyła prawdziwe zapytanie, za które dostawca może naliczyć opłatę. Klucze trzymaj poza repozytorium.

[Historia](LLMClient.Core/Persistence/ConversationArchive.cs) · [ONNX](LLMClient/Services/LocalSearch/OnnxTextEncoder.cs) · [Pamięć i cofanie zmian](docs/MEMORY.md) · [Profile API](LLMClient/Views/ModelConfigurationPage.xaml)

## Weryfikacja

[Powtórzenie prób](docs/CHECKS.md) · [Wyniki i wersje modeli](docs/SEARCH.md) · [Pakowanie bibliotek](docs/LLAMA_CPP_ANDROID.md) · [Testy zapisu](LLMClient.Tests/Storage) · [Współpraca](CONTRIBUTING.md)

Pakiety Debug i Release uruchomiono na emulatorze Androida x86-64 ze stronami pamięci 16 KiB. Dla ARM64 sprawdzono pakiet APK w konfiguracji Release. Próby nie obejmowały telefonów fizycznych, platform Apple, interfejsu Windows ani zdalnych dostawców czatu.

Pierwotny opis wskazuje licencję MIT. W repozytorium nie ma osobnego pliku LICENSE. Warunki korzystania z modeli określają ich wydawcy.

[Pierwotny opis licencji](https://github.com/DamianTarnowski/LLMClient/blob/653ed282db57d82be5af50c055cffb5e69fd128e/README.md#license) · [Wydawcy modeli](docs/SEARCH.md#model-files)
