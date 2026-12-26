# Local search

[LLMClient](../README.md) · [Run the checks](CHECKS.md) · [Android](ANDROID.md)

## Why did a message match?

**Text** compares normalized Unicode without case distinctions. The query `ŁÓDŹ` can find `Łódź` or the same word stored with combining marks. A percent sign, underscore or apostrophe is literal. Search reads one page at a time and retains the best matches across the archive. For a tie, newer messages sort first, then the higher message ID.

An exact message scores 1. A substring gets 0.44 plus 0.12 per occurrence up to three occurrences, with another 0.16 for a whole-word hit. Use the score to order matches within a single query.

**Vector** compares a query with stored vectors of the same version. The threshold determines which purely semantic matches qualify. **Hybrid** keeps text matches too. Its score is `(1 − weight) × text + weight × max(0, cosine)`. For a query without a literal hit, a cosine of 0.529 and a vector weight of 70% give a score of about 0.370. Try switching between the two modes for “Polish capital city” after a chat about Warsaw.

[Scoring and excerpt selection](../LLMClient.Core/Persistence/ConversationArchive.Search.cs) · [Vector comparison](../LLMClient.Core/Persistence/VectorQuery.cs) · [Search tests](../LLMClient.Tests/Storage/ConversationSearchTests.cs)

## Why did a document match?

Documents are split into passages. **Find a passage** works on local text even before the first index. It compares distinct terms against whole words. A short connecting word such as “w” inside a longer query cannot match every word containing that letter.

When a matching index is loaded, the document view uses 70% cosine and 30% term coverage. A passage must meet the vector threshold or contain at least 30% of the retained terms. The [ranking function](../LLMClient.Core/Persistence/PassageRanking.cs) supplies both the displayed results and the retrieval trace. Open the [example screen](images/documents-pl.png) to compare a match with its document name and passage number.

The workflow accepts text and Markdown, CSV, PDF with a text layer and DOCX. Tables in DOCX retain cell boundaries. For older TXT and CSV files, the user can choose Windows-1250 after a UTF-8 decoding error. Scanned pages require separate text recognition.

### From a chat reply to a passage

**[Compare with sources](LOCAL_TRIAL.md)** starts a separate local keyword search. It shows up to five hits, their document names and one-based passage numbers. The app counts distinct search terms and highlights each matching word in the original spelling. Changing the query clears old hits. A match does not establish that the text is reliable or that the chat model saw the passage.

The [document reader](../LLMClient.Core/Persistence/DocumentLibrary.cs) checks the selected passage before fetching neighbouring text. If both ranges are known, overlapping characters are shown once when the substrings agree. Older passages without offsets can repeat words.

## Model files

Open the model cards before downloading weights. They identify the publisher, intended inputs and applicable terms. The chat exercise uses Qwen, while message and document search use a separate encoder.

[Qwen2.5 0.5B Instruct GGUF](https://huggingface.co/Qwen/Qwen2.5-0.5B-Instruct-GGUF) · [EmbeddingGemma model card](https://huggingface.co/onnx-community/embeddinggemma-300m-ONNX) · [Gemma terms](https://ai.google.dev/gemma/terms) · [E5 model card](https://huggingface.co/intfloat/multilingual-e5-large)

| Search model | Files in MB | Dimensions | Inference |
| --- | ---: | ---: | --- |
| [EmbeddingGemma Q4](https://huggingface.co/onnx-community/embeddinggemma-300m-ONNX/tree/5090578d9565bb06545b4552f76e6bc2c93e4a66/onnx) | 218 | 768 | Sentence output |
| [EmbeddingGemma](https://huggingface.co/onnx-community/embeddinggemma-300m-ONNX) | 1,256 | 768 | Sentence output |
| [Multilingual E5 Large](https://huggingface.co/intfloat/multilingual-e5-large) | 2,253 | 1,024 | Mean of token states |

Sizes include graph, external weights and vocabulary, rounded up to decimal MB. They do not predict memory use. For one CPU run on Linux the three check processes reached 561, 876 and 1,566 MiB respectively. Memory on a phone depends on the runtime and other loaded models. Q4 is the initial mobile choice when no earlier preference exists.

The [file manifest](../LLMClient/Services/LocalSearch/EncoderFiles.cs) specifies revisions, hashes and query and passage prefixes. The [ONNX adapter](../LLMClient/Services/LocalSearch/OnnxTextEncoder.cs) uses a named Rust tokenizer and verifies that the output has the expected shape and finite, nonzero norm. The app associates each stored vector with an encoder identifier, a source revision and a processing version. Two models with equal dimensions can still have incompatible outputs.

Reindex after switching encoders. Unverified legacy vectors and entries made by a different version are excluded. Cancelled or interrupted jobs leave completed entries readable and remaining entries eligible for another pass. A text change invalidates its vector. [Message index](../LLMClient.Core/Persistence/ConversationArchive.cs) · [Document index](../LLMClient.Core/Persistence/DocumentLibrary.cs)

## A small retrieval check

The [recorded inputs and scores](measurements/local-search.json) come from [Embeddings.Check](../tools/Embeddings.Check/Program.cs) on Linux x86-64. In each row, look for the largest number. The three document columns refer to a bicycle, a train and a library in that order.

| EmbeddingGemma Q4 query | Bicycle | Train | Library |
| --- | ---: | ---: | ---: |
| Jak wypożyczyć rower? | **0.7131** | 0.3065 | 0.1364 |
| O której jedzie pociąg do Warszawy? | 0.2360 | **0.6167** | 0.0513 |
| What time does the library close? | 0.1521 | 0.2003 | **0.6989** |

The test exercises the input format, vocabulary, graph, ranking and storage. Three hand-written queries are too few to compare overall model quality. Different models also have different score distributions.

## Po polsku

Przycisk [Porównaj ze źródłami](LOCAL_TRIAL.md#florencja-czy-rzym) uruchamia wyszukiwanie słów z pytania. Licznik pokazuje, ile różnych słów udało się odnaleźć w danym fragmencie. Model mógł nigdy nie widzieć tego dokumentu.

Wiadomości można znaleźć po dosłownej frazie lub po znaczeniu. W trybie hybrydowym ustawiasz udział wektora. Dla dokumentów liczą się trafione słowa oraz podobieństwo do pytania. Po zmianie modelu odśwież indeks osobno dla rozmów i dokumentów. Starsze wpisy pozostają w bazie, ale aplikacja pomija niezgodne wektory.

Wiersze tabeli odpowiadają pytaniom, a kolumny dokumentom. W każdym wierszu właściwy dokument uzyskał największy wynik. Przykład sprawdza poprawność działania na trzech tekstach. Nie pozwala wybrać najlepszego modelu do dowolnej kolekcji.
