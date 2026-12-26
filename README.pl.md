# LLMClient

[English](README.md) · [Android](docs/ANDROID.md) · [Próby bez telefonu](docs/CHECKS.md) · [Architektura](ARCHITECTURE.md)

Włącz tryb samolotowy, zadaj pytanie na telefonie, a potem odszukaj odpowiedź własnymi słowami. LLMClient łączy czat w .NET 11 MAUI, lokalne modele GGUF, tokenizer w Rust i opcjonalny indeks wyszukiwania ONNX.

<p align="center">
  <a href="docs/images/start-pl.png"><img src="docs/images/start-pl.png" width="31%" alt="Wybór modelu lokalnego, profilu API albo laboratorium tokenów." /></a>
  <a href="docs/images/token-pl.png"><img src="docs/images/token-pl.png" width="31%" alt="Polskie zdanie podzielone na 13 tokenów z podświetlonym tekstem źródłowym." /></a>
  <a href="docs/images/documents-pl.png"><img src="docs/images/documents-pl.png" width="31%" alt="Wyszukiwanie fragmentów w dokumentach na telefonie." /></a>
</p>

## Trzy próby na początek

### [1. Sprawdź podział polskiego zdania](docs/ANDROID.md#offline-walkthrough)

Otwórz **Laboratorium tokenów** i dotknij `żół` w zdaniu „Zażółć gęślą jaźń.” Podświetlą się znaki od trzeciego do piątego. Słownik jest w aplikacji, więc możesz zacząć bez konta i bez pobierania modelu.

### [2. Odszukaj fragment](docs/SEARCH.md#why-did-a-document-match)

W widoku **Dokumenty** wklej notatkę lub wybierz plik. Wyszukaj słowo i porównaj fragment z oryginałem. Gdy zechcesz wyszukiwać również po znaczeniu, zbuduj lokalny indeks.

### [3. Porozmawiaj bez sieci](docs/ANDROID.md#offline-walkthrough)

Pobierz wcześniej model Qwen i model wyszukiwania. Zapytaj o stolicę Polski, a potem odszukaj rozmowę innymi słowami. Porównaj tryby tekstowy, wektorowy i hybrydowy. Profil w chmurze jest opcjonalny.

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
- Wyszukiwarka korzysta z osobnego tokenizera i zweryfikowanych plików ONNX. Gdy model jest niedostępny, nadal możesz wyszukiwać słowa. Starsze wektory wymagają ponownego zindeksowania.
- Dostawca chmurowy otrzymuje przesłane wiadomości i dołączony kontekst. Opcja **Dołączaj pamięć do zapytań w chmurze** jest domyślnie włączona. **Wyodrębniaj notatki z rozmów** jest domyślnie wyłączona i może powodować dodatkowe opłaty.
- Profile API zapisują klucze w magazynie urządzenia. **Testuj API** wysyła prawdziwe zapytanie, za które dostawca może naliczyć opłatę. Klucze trzymaj poza repozytorium.

[Historia](LLMClient.Core/Persistence/ConversationArchive.cs) · [ONNX](LLMClient/Services/LocalSearch/OnnxTextEncoder.cs) · [Pamięć i cofanie zmian](docs/MEMORY.md) · [Profile API](LLMClient/Views/ModelConfigurationPage.xaml)

## Weryfikacja

[Powtórzenie prób](docs/CHECKS.md) · [Wyniki i wersje modeli](docs/SEARCH.md) · [Pakowanie bibliotek](docs/LLAMA_CPP_ANDROID.md) · [Testy zapisu](LLMClient.Tests/Storage) · [Współpraca](CONTRIBUTING.md)

Pakiety Debug i Release uruchomiono na emulatorze Androida x86-64 ze stronami pamięci 16 KiB. Dla ARM64 sprawdzono pakiet APK w konfiguracji Release. Próby nie obejmowały telefonów fizycznych, platform Apple, interfejsu Windows ani zdalnych dostawców czatu.

Pierwotny opis wskazuje licencję MIT. W repozytorium nie ma osobnego pliku LICENSE. Warunki korzystania z modeli określają ich wydawcy.

[Pierwotny opis licencji](https://github.com/DamianTarnowski/LLMClient/blob/653ed282db57d82be5af50c055cffb5e69fd128e/README.md#license) · [Wydawcy modeli](docs/SEARCH.md#model-files)
