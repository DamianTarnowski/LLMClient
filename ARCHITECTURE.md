# Architektura LLMClient

[Wprowadzenie](README.pl.md) · [Android](docs/ANDROID.md) · [Testy](docs/CHECKS.md) · [Wcześniejszy projekt](https://github.com/DamianTarnowski/LLMClient/blob/653ed282db57d82be5af50c055cffb5e69fd128e/ARCHITECTURE.md)

## Co otwiera się razem z aplikacją

[AppShell](LLMClient/AppShell.xaml) prowadzi do widoków MAUI, a [MauiProgram](LLMClient/MauiProgram.cs) składa usługi. Przy starcie aplikacja otwiera lokalną bazę SQLCipher, pobiera nagłówki rozmów i ostatni fragment każdej z nich. Tekst całej osi czasu odczytuje dla wybranego wątku. Obrazy wczytuje po identyfikatorze, gdy pojawią się na ekranie. Po zmianie rozmowy poprzedni wątek zachowuje krótki podgląd. Każdy szkic należy do swojej rozmowy do zamknięcia procesu.

| Odpowiedzialność | Kod |
| --- | --- |
| Otwarcie bazy, migracje i czas życia połączenia | [LocalDatabase](LLMClient.Core/Persistence/LocalDatabase.cs) |
| Indeks i treść rozmowy | [ConversationArchive](LLMClient.Core/Persistence/ConversationArchive.cs) |
| Nawigacja do wiadomości oraz szkice | [MainPageViewModel.History](LLMClient/ViewModels/MainPageViewModel.History.cs) |
| Wybór aktywnego modelu | [MainPageViewModel.Models](LLMClient/ViewModels/MainPageViewModel.Models.cs) |
| Zapis oraz odbiór odpowiedzi | [MainPageViewModel.Send](LLMClient/ViewModels/MainPageViewModel.Send.cs) |
| Powiązanie odpowiedzi z pytaniem | [ConversationArchive.Replies](LLMClient.Core/Persistence/ConversationArchive.Replies.cs) |

Błąd otwarcia istniejącego pliku pozostawia go na miejscu. Widok pozwala ponowić próbę, gdy systemowy magazyn ustawień znów będzie dostępny. Nową wartość do otwarcia bazy można utworzyć przy zakładaniu pliku.

## Rozmowa

1. Aplikacja zapamiętuje wcześniejsze wiadomości i zapisuje bieżące pytanie. [AiService](LLMClient/Services/AiService.cs) przekazuje je oddzielnie od historii. Tytuł powstaje lokalnie z pierwszych słów.
2. Dla aktywnego modelu GGUF [LLamaSharp](LLMClient/Services/LlamaSharpLocalModelService.cs) uruchamia lokalny silnik. Dla profilu zdalnego dostawca otrzymuje bieżącą wiadomość i wybrany kontekst. Ustawienia [pamięci](docs/MEMORY.md) rozdzielają dołączenie kontekstu i analizę po odpowiedzi.
3. [MessageTextWriter](LLMClient.Core/Persistence/MessageTextWriter.cs) aktualizuje widok podczas generowania. Jeśli tekst nadal napływa, zapisuje go okresowo do bazy. Po zakończeniu albo przerwaniu odbioru czeka na ostatni zapis. Porównanie poprzedniej treści z bieżącą chroni późniejsze edycje przed nadpisaniem.
4. Informację o nieudanym żądaniu widzi użytkownik. Aplikacja nie dołącza jej jako wypowiedzi modelu do kolejnego pytania.

## Profile i ustawienia

[ModelDraft](LLMClient.Core/Models/ModelDraft.cs) oddziela formularz od aktywnej konfiguracji. Zapisany klucz można zachować przy niezmienionym dostawcy i adresie. Test połączenia korzysta z osobnej instancji klienta bez historii i pamięci rozmów.

Metadane profilu i klucz są w dwóch różnych magazynach. [ModelCatalog](LLMClient.Core/Persistence/ModelCatalog.cs) oznacza niedokończoną operację flagą `SettingPending`. Aplikacja pomija taki profil przy wyborze modelu do rozmowy. Odróżnia też rzeczywiste wpisy z historycznym identyfikatorem zero od nowego formularza.

## Wyszukiwanie i dokumenty

[Wyszukiwanie wiadomości](LLMClient.Core/Persistence/ConversationArchive.Search.cs) czyta bazę stronami i przechowuje najlepsze trafienia. Wyszukiwanie tekstowe nie wymaga modelu. Po włączeniu wektorów aplikacja porównuje tylko dane z pasującą wersją enkodera. [Przewodnik](docs/SEARCH.md) zawiera wzór punktacji oraz rzeczywiste wyniki.

[DocumentText](LLMClient/Services/DocumentText.cs) czyta strumienie plików. [DocumentLibrary](LLMClient.Core/Persistence/DocumentLibrary.cs) zapisuje tekst i jego fragmenty w jednej transakcji. Pozycje w bazie to półotwarte zakresy jednostek UTF-16 w tekście po ekstrakcji. [PassageRanking](LLMClient.Core/Persistence/PassageRanking.cs) służy do wyboru źródeł i budowy śladu tego samego wyszukiwania. Widok dokumentów pozwala przeczytać zwrócony fragment bez wysyłania go do dostawcy czatu.

### Porównanie odpowiedzi ze źródłami

[Widok porównania](LLMClient/Views/SourceCheckPage.xaml) dostaje identyfikatory rozmowy i odpowiedzi. Odczyt uwzględnia rolę autora i granice wątku. Nowsze wpisy wskazują pytanie przez `ReplyToId`. Gdy go brakuje w starszych danych, poprzedni wpis użytkownika według kolejności zapisu jest oznaczony jako „Poprzednia wiadomość”. Jeśli zapisane powiązanie prowadzi do usuniętego pytania, pole wyszukiwania pozostaje puste.

[SourceCheckViewModel](LLMClient/ViewModels/SourceCheckViewModel.cs) proponuje do 200 jednostek UTF-16 i uruchamia wyszukiwanie słów. [Próba na Androidzie](docs/LOCAL_TRIAL.md#florencja-czy-rzym) pokazuje wynik dla błędnej odpowiedzi. Dodanie źródła przez użytkownika zapisuje dokument w bibliotece i powtarza wyszukiwanie. Nie zmienia rozmowy.

## Biblioteki natywne

[TokenizerRust](TokenizerRust/README.md) udostępnia interfejs C wywoływany z [C#](LLMClient/TokenizerNative.cs). Laboratorium tokenów korzysta z własnej nazwanej instancji. Enkoder ONNX ładuje osobny słownik odpowiedni dla modelu. Silnik GGUF ma osobny mechanizm tokenizacji. Liczb z laboratorium nie należy używać do szacowania kosztów odpowiedzi u dostawcy.

Wersje bibliotek, wagi modeli i obie architektury Androida są opisane w [instrukcji pakowania](docs/LLAMA_CPP_ANDROID.md).
