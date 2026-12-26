# Checks you can reproduce

[Android](ANDROID.md) · [Local search](SEARCH.md) · [Memory](MEMORY.md) · [Polski](../README.pl.md)

Commands start in the repository root. The portable tools use .NET 11. The native examples build and load the repository's Rust library. None of the commands below calls a paid chat endpoint.

## Portable NUnit tests

The fastest check exercises the data models.

```sh
dotnet test LLMClient.Tests/LLMClient.Tests.csproj -c Release --filter "FullyQualifiedName~.Models."
```

The storage tests open temporary SQLCipher databases. Set `LLMCLIENT_TEST_DB_KEY` to a disposable local test value. It is unrelated to your app database or any provider. Bash can read it without putting it on the command line or retaining it after the subshell exits.

```bash
(
  read -rsp 'Temporary database key ' LLMCLIENT_TEST_DB_KEY
  echo
  export LLMCLIENT_TEST_DB_KEY
  dotnet test LLMClient.Tests/LLMClient.Tests.csproj -c Release \
    --filter "FullyQualifiedName~.Models.|FullyQualifiedName~.Storage."
)
```

For PowerShell 7 use a fresh terminal session.

```powershell
$env:LLMCLIENT_TEST_DB_KEY = Read-Host "Temporary database key" -MaskInput
try {
    dotnet test LLMClient.Tests/LLMClient.Tests.csproj -c Release --filter "FullyQualifiedName~.Models.|FullyQualifiedName~.Storage."
} finally {
    Remove-Item -LiteralPath Env:LLMCLIENT_TEST_DB_KEY -ErrorAction SilentlyContinue
}
```

The recorded Linux run passed **273 selected tests** with zero skips. Among them are a failed database open followed by a retry, an upgrade from earlier tables, a 152-message thread, interrupted writes, overlapping profile saves, ordered undo, two-page PDF extraction and DOCX tables on a non-seekable stream. The reply and source tests cover the missing link on older records, a clock rollback, cancelled reads, empty text with an attachment and exact reconstruction of neighbouring passages.

[Reply and source tests](../LLMClient.Tests/Storage/ReplySourceTests.cs) The selection excludes historical integration fixtures and live provider tests.

## Languages

```sh
python3 tools/check-locales.py
```

The script parses ten XAML views, checks localized resource names and compares formatting placeholders. It checked 220 labels across 13 languages. The check covers missing entries and format arguments. It cannot assess translation quality.

## Tokenizer and search models

```sh
cargo build --manifest-path TokenizerRust/Cargo.toml --release --locked
dotnet run --project tools/Tokenizer.Check -c Release
```

The following commands are **optional**. Review the model sizes and publishers’ terms first. The first command transfers about 218 MB for the Q4 encoder on a clean cache. The second runs the same check using only the installed files.

```sh
dotnet run --project tools/Embeddings.Check -c Release -- --download gemma-q4
dotnet run --project tools/Embeddings.Check -c Release -- --offline gemma-q4
```

To run the other variants, replace `gemma-q4` with `gemma` or `e5`. The console app checks three rankings, dimensions, normalized vectors, long input, cancellation and release of the named tokenizer. Set `LLMCLIENT_TEST_DB_KEY` as above while running the command to include the SQLCipher check. It stores 516 messages and three passages using the vectors just computed, checks the oldest match, and rejects data from an unrelated revision.

The cache under `artifacts/encoders/` is ignored by Git. It belongs to the console tool. The phone maintains a separate private cache.

[Model files](SEARCH.md#model-files) · [SQLCipher check](../tools/Embeddings.Check/IndexCheck.cs) · [Model tests](../LLMClient.Tests/Models) · [Storage tests](../LLMClient.Tests/Storage)

## HTTP recovery on Linux

This optional exercise uses the downloaded Q4 model as a read-only source. Working in a temporary directory, it first checks the missing file case, then changes one byte of the vocabulary and stages weights that are 3 MiB short. The offline checks must reject both cases. The HTTP client repairs the temporary copies, verifies all three hashes and runs inference. Allow about 220 MB of additional temporary space. Network traffic depends on whether the server honors the range request.

```sh
cd tools/Embeddings.Check
dotnet run -c Release -- \
  --check-recovery gemma-q4
cd ../..
```

[Recovery exercise](../tools/Embeddings.Check/RecoveryCheck.cs) · [Transfer implementation](../LLMClient.Core/Persistence/ModelArtifact.cs)

## Android exercise

The emulator run covered the x86-64 app in airplane mode, Polish and English, light and dark themes, draft isolation, settings persistence, real on-device Qwen generation, stopping a reply, restart, document indexing and navigation from a search result. The 320 dp exercise used a 1080-pixel-wide emulator at density 540 and a font scale of 1.15. The 864 dp exercise used the same display at density 200 and the usual font scale. Restart the test app after changing the display configuration.

The x86-64 Release build resumed a cancelled download of Qwen2.5 0.5B and loaded the verified model. The subsequent chat and tokenizer exercise ran in airplane mode. In that run the small model answered “Florence” when asked for Italy’s capital. The correct answer is Rome. This checks generation and storage. Generated answers still require independent verification. The Debug build covered chat, indexing and the token lab as well. The ARM64 Release APK was inspected without a device run.

In a later source comparison the updated app reopened the same Italy reply. In a separate conversation after the update the identical question produced “Rome”. Both conversations were accessible after restarting the app. Searching by the question found five of its six words in an independent note. In a separate Debug check a 2,231-character test note was saved from an empty search result. The Android accessibility tree returned 1,498 characters for the first passage and 733 for the surrounding text. Concatenating the two strings reproduced the exact original.

The native package checker covers the ABI set, required libraries, ELF alignment and ZIP placement. The APK script also runs the Android signing and alignment tools.

[Two replies to one question](LOCAL_TRIAL.md) · [EU country profile for Italy](https://european-union.europa.eu/principles-countries-history/eu-countries/italy_en) · [Package checker](../tools/verify-android.py) · [Build script](../tools/apk.ps1)

## Po polsku

Pierwsze polecenie sprawdza same modele danych. Drugi zestaw wymaga tymczasowego klucza do testowych baz SQLCipher. Użyj go tylko w procesie testowym. Własne pliki aplikacji pozostają poza próbą. Polecenia z `--download` pobierają pliki modeli, a `--offline` korzysta z przygotowanej kopii. Wpisy starszego indeksu zachowują treść, lecz wyszukiwarka nie używa wektorów o innej wersji.
