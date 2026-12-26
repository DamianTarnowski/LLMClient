# Florence or Rome?

[Po polsku](#florencja-czy-rzym) · [Android setup](ANDROID.md) · [How search works](SEARCH.md) · [Back to LLMClient](../README.md)

The same question produced **Florence** in one conversation and **Rome** in another. The EU country profile lists Rome as the capital of Italy. Both screens show **5/6** because the app looks up words from the question. It does not grade the answer.

[EU country profile for Italy](https://european-union.europa.eu/principles-countries-history/eu-countries/italy_en) · [Where to tap in chat](images/reply-en.png)

<p align="center">
  <a href="images/compare-en.png"><img src="images/compare-en.png" width="43%" alt="Earlier conversation. The reply says Florence. A separate local note says Rome. Five of six search words match." /></a>
  <a href="images/compare-again-en.png"><img src="images/compare-again-en.png" width="43%" alt="New conversation. The reply says Rome. The note, the question and the five matched words stay the same." /></a>
</p>

## Try it with any saved reply

1. Tap **Compare with sources** under the reply. The app suggests search terms from the question. In this example it stops at the question mark and leaves out `Reply with one word.` You can edit the search.
2. Tap **Add a source**. Give the note a title such as `Italy - EU country profile`. Paste `Rome is the capital of Italy.` and save. This sentence paraphrases the EU profile. You can also import a longer file in **Documents**.
3. Search for `What is the capital of Italy?` and read the first passage of the note. Five words match, **is**, **the**, **capital**, **of** and **Italy**. The sixth, **What**, is missing.
4. Search for `Florence`. That word never appears in the note. For a longer document, tap **Read surrounding text** when available.

**Word matches measure overlap.** A note that names the wrong city could match exactly the same five words. A disagreement is a reason to check the original document. Adding a source saves it to the local library. The comparison uses no chat request or embedding model and never rewrites the conversation.

## What was observed

The recorded chats ran in airplane mode on a 16 KiB x86-64 Android emulator with Qwen2.5 0.5B Instruct Q4_K_M.

- **Debug** · `What is the capital of Poland? Reply with one word.` returned `Warsaw`.
- **Release** · `What is the capital of Italy? Reply with one word.` returned `Florence`. The Rome note was added after the reply.
- **Release after an update** · Reopening the stored exchange still showed `Florence`. Asking the same question in a new conversation returned `Rome`. After a restart the new reply still pointed to its question.

[EU profile for Poland](https://european-union.europa.eu/principles-countries-history/eu-countries/poland_en) · [Model file and revision](../LLMClient.Core/Persistence/GgufCatalog.cs)

These examples show how to read a saved reply. They cannot establish accuracy or explain why the answers differed. A fresh generation may differ again. The storage tests use the observed Italy exchange to check the lookup without running a model.

For new replies the app stores the question ID. If the question was deleted, you can still enter your own terms. Earlier versions lacked the link. For those rows the archive can show the immediately preceding user message in the same conversation, labelled **Previous message**. This may be a different question.

[How replies are saved](../LLMClient/ViewModels/MainPageViewModel.Send.cs) · [How questions are found](../LLMClient.Core/Persistence/ConversationArchive.Replies.cs) · [Storage tests](../LLMClient.Tests/Storage/ReplySourceTests.cs)

[Comparison code](../LLMClient/ViewModels/SourceCheckViewModel.cs) · [Matching words](../LLMClient.Core/Persistence/PassageRanking.cs) · [Adjacent passages](../LLMClient.Core/Persistence/DocumentLibrary.cs)

## Florencja czy Rzym?

W dwóch rozmowach Qwen2.5 0.5B Instruct dostał to samo pytanie o stolicę Włoch. Najpierw odpowiedział **Florence**, a po aktualizacji aplikacji w nowej rozmowie **Rome**. Według profilu Włoch na stronie UE stolicą jest Rzym. W obu wypadkach licznik pokazuje **5/6**, bo wyszukiwarka porównuje słowa z pytania z tekstem notatki.

[Profil Włoch w serwisie UE](https://european-union.europa.eu/principles-countries-history/eu-countries/italy_en) · [Przycisk w rozmowie](images/reply-pl.png)

<p align="center">
  <a href="images/compare-pl.png"><img src="images/compare-pl.png" width="43%" alt="Wcześniejsza rozmowa. Model wskazuje Florencję, a notatka Rzym. Wyróżniono pięć słów z pytania." /></a>
  <a href="images/compare-again-pl.png"><img src="images/compare-again-pl.png" width="43%" alt="Nowa rozmowa. Model wskazuje Rzym. Pytanie, notatka i liczba dopasowanych słów pozostają takie same." /></a>
</p>

1. Pod dowolną zapisaną odpowiedzią naciśnij **Porównaj ze źródłami**.
2. Wybierz **Dodaj źródło**. Wpisz tytuł `Italy - EU country profile` i treść `Rome is the capital of Italy.`. To krótkie streszczenie informacji ze strony UE. Po zapisaniu notatka pojawi się w **Dokumentach**.
3. Wyszukaj `What is the capital of Italy?`. W tej rozmowie aplikacja sama kończy podpowiedź na znaku zapytania, pomijając `Reply with one word.` W notatce znajdziesz pięć z sześciu słów. Brakuje tylko `What`.
4. Zmień zapytanie na `Florence`. W tej notatce słowo nie występuje. Przy dłuższym dokumencie możesz rozwinąć sąsiednie fragmenty.

**Sprawdź treść w oryginalnym źródle.** Zdanie z błędną nazwą miasta mogłoby uzyskać ten sam wynik. Wyszukiwanie działa lokalnie, bez kolejnego pytania do modelu. Historia zachowuje pierwotną odpowiedź.

Obie próby z Włochami przeprowadzono w wersji Release. Notatka powstała po pierwszej odpowiedzi. Po ponownym uruchomieniu aplikacji druga odpowiedź nadal wskazywała właściwe pytanie. W osobnej próbie w wersji Debug na pytanie o stolicę Polski model odpowiedział `Warsaw`, zgodnie z informacją UE. Wszystkie rozmowy odbyły się na emulatorze Androida w trybie samolotowym. Te przykłady nie rozstrzygają, dlaczego odpowiedzi się różniły i jak często model się myli.

[Profil Polski w serwisie UE](https://european-union.europa.eu/principles-countries-history/eu-countries/poland_en)

Dla nowych odpowiedzi aplikacja zapisuje identyfikator pytania. Gdy je usuniesz, możesz wpisać własne słowa. W pierwszej rozmowie na ilustracji etykieta **Poprzednia wiadomość** oznacza, że wpis użytkownika zapisano bezpośrednio przed odpowiedzią. W starszych wersjach aplikacja nie zapisywała powiązania między nimi.

[Uruchomienie na Androidzie](ANDROID.md#po-polsku) · [Test odczytu rozmowy](../LLMClient.Tests/Storage/ReplySourceTests.cs) · [LLMClient po polsku](../README.pl.md)
