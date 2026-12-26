# Współpraca przy LLMClient

[Opis projektu](README.pl.md) · [Testy](docs/CHECKS.md) · [Kodeks postępowania](CODE_OF_CONDUCT.md)

## Zgłoszenie problemu

Przejrzyj [otwarte zgłoszenia](https://github.com/DamianTarnowski/LLMClient/issues). W nowym zgłoszeniu opisz zachowanie po kolei, oczekiwany wynik i to, co udało się zaobserwować. Dodaj wersję systemu, architekturę urządzenia i wersję aplikacji. Jeśli problem dotyczy wyszukiwania, przydadzą się tryb, wersja modelu i krótki neutralny przykład.

Do odtworzenia błędu użyj tekstów testowych. Usuń z opisu prywatne rozmowy, dane użytkowników, klucze i adresy prywatnych usług. Bazy z telefonu i raporty awarii mogą zawierać dane osobiste.

## Praca ze zmianami

1. Utwórz osobną gałąź w swojej kopii projektu.
2. Przy zmianach w logice danych dodaj test w [LLMClient.Tests](LLMClient.Tests). Uruchom odpowiednie [testy przenośne](docs/CHECKS.md).
3. Zmiany w bibliotekach natywnych sprawdź za pomocą [próby tokenizera](TokenizerRust/README.md#desktop-check) i kontroli [pakietu Androida](docs/ANDROID.md#check-the-package).
4. Dodając tekst do ekranu, użyj zasobów `Strings*.resx` i wykonaj `python3 tools/check-locales.py`. Przy zmianach widoku sprawdź jasny i ciemny motyw oraz wąski ekran.
5. W opisie zmian podaj problem, sposób sprawdzenia i ograniczenia prób. Wymień platformy, na których udało się uruchomić kod.

Kod C# korzysta z .NET 11 i asynchronicznego dostępu do danych. Wspólne style MAUI znajdziesz w [słowniku zasobów](LLMClient/Resources/Styles/Styles.xaml). Kod Rust formatuj narzędziem `cargo fmt`. W repozytorium pozostaw kod, dokumentację i małe materiały demonstracyjne. Pliki modeli i wyniki budowania powstają lokalnie.
