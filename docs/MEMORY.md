# Pamięć rozmów

[LLMClient](../README.pl.md) · [Tryby pracy](../LLMClient.Core/Persistence/MemoryJournal.cs) · [Próby zapisu i cofania](../LLMClient.Tests/Storage/MemoryJournalTests.cs)

## Dwie niezależne decyzje

**Dołączaj pamięć do zapytań w chmurze** w ustawieniach modelu decyduje, czy zapisane wcześniej informacje będą częścią kontekstu wysyłanego z wiadomością. Opcja jest początkowo włączona. Wyłącz ją przed pierwszą rozmową z dostawcą, jeśli chcesz pominąć ten kontekst.

**Wyodrębniaj notatki z rozmów** w widoku **Pamięć AI** jest początkowo wyłączone. Po włączeniu aplikacja może przesłać ostatnie wiadomości użytkownika do tego samego dostawcy jeszcze raz w celu wydobycia informacji. To zapytanie może być płatne. Czat na urządzeniu pomija automatyczne wyodrębnianie.

## Propozycja lub zapis automatyczny

1. Otwórz **Narzędzia**, następnie **Pamięć AI** i **Zmiany AI**.
2. Wybierz ustawienia. Przy wyłączonym **Zapisuj automatycznie** nowe propozycje czekają na **Zastosuj** albo **Odrzuć**. Włącz tę opcję, aby nowe zmiany trafiały od razu do pamięci.
3. Naciśnij **Zapisz**. Wybór obowiązuje dla lokalnej bazy użytkownika. Samo przełączenie trybu pozostawia wcześniejsze propozycje bez zmian.
4. Użyj **Cofnij** przy ostatniej zastosowanej zmianie danego wpisu. Jeśli jest kilka kolejnych zmian, cofaj je od najnowszej. Ręczna edycja zastępuje nieaktualne propozycje i historię cofania tego wpisu.

Żeby sprawdzić formularz bez udziału dostawcy, dodaj ręcznie wpis „Miasto” z wartością „Kraków”, zamknij aplikację i otwórz ją ponownie. Zmień tylko kategorię, zapisz i odszukaj wpis po tej kategorii.

## Jak działa zapis

Aplikacja przechowuje pamięć, oczekujące propozycje, dane potrzebne do cofnięcia i rejestr działań w tej samej lokalnej bazie SQLCipher. Zastosowanie zmiany i zapis jej śladu tworzą jedną transakcję. Przy błędzie rejestru wycofywana jest też zmiana w pamięci. Rejestr zawiera identyfikator operacji, rodzaj zdarzenia, tryb oraz czas. Treść potrzebna do sprawdzenia lub cofnięcia zmiany znajduje się w oddzielnym rekordzie.

Stare duplikaty kluczy pozostają w bazie. Aplikacja odmawia automatycznej zmiany niejednoznacznego wpisu. Możesz otworzyć konkretną notatkę, poprawić ją lub usunąć ręcznie.

## English

**Include memory in cloud requests** and **Extract notes from chats** are separate settings. The first starts on and can send stored context to your chosen provider. The second starts off and can trigger an additional billable analysis request. Local chat skips extraction. Under **AI Memory**, open **AI changes** and choose suggestions or automatic saving. Review pending changes, inspect recent activity and undo the latest action for each entry. Manual changes retire obsolete undo data. The tests use temporary local databases and exercise both modes without a provider call.

[Memory journal tests](../LLMClient.Tests/Storage/MemoryJournalTests.cs)
