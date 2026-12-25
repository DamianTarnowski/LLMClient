# LLMClient

[Po polsku](README.pl.md) · [Rust](TokenizerRust/README.md) · [Tests](LLMClient.Tests/Models) · [MAUI](LLMClient/LLMClient.csproj)

A .NET MAUI chat client with conversation memory, document search and a Rust tokenizer. The UI can use a cloud provider or a supported on-device model. The two paths handle context differently.

## What happens to “Łódź i Gdańsk”?

The C# client passes a UTF-8 string to Rust. With the bundled tokenizer, the three words produce five IDs including the start and end markers. Both native APIs decode them back to the original text.

[![Łódź i Gdańsk produces IDs 0, 240963, 17, 124894, 2 with the bundled tokenizer.](docs/tokenizer-round-trip.svg)](tools/Tokenizer.Check/Program.cs)

[Run it](TokenizerRust/README.md#desktop-check) · [C#](LLMClient/TokenizerNative.cs) · [Rust](TokenizerRust/src/ffi.rs) · [Vocabulary](LLMClient/Models/tokenizer.json)

## Two ways to try the code

Run commands from the root of this checkout. Neither exercise sends prompts to a provider.

### Data models

With a .NET 10 SDK and runtime, run the portable NUnit tests. This project references `LLMClient.Core` directly. You can leave the MAUI workloads and native library uninstalled.

```sh
cd LLMClient.Tests
dotnet test --filter .Models.
cd ..
```

This selection covers conversation and message models, settings, document analysis and retrieval traces. For example, `RagTraceTests` check how much of a context budget a search result uses. The integration directory also contains provider, download and local model scenarios. Read a scenario and its prerequisites before running it.

[Core project](LLMClient.Core/LLMClient.Core.csproj) · [Trace tests](LLMClient.Tests/Models/RagTraceTests.cs) · [Integration scenarios](LLMClient.Tests/Integration)

### Native tokenizer

With the .NET 11 SDK, Rust and a host C/C++ toolchain, build the library and run the standalone check. The check uses the application's C# wrapper, the library built by Cargo and the bundled vocabulary. It runs without a MAUI device or a model server.

```sh
cd TokenizerRust
cargo build --release --locked
cd ../tools/Tokenizer.Check
dotnet run -c Release
cd ../..
```

The check compares token IDs from the default and named APIs, verifies the decoded Polish text and removes the registered tokenizer. For Android, cross-compile all four native libraries before packaging the app.

[Check source](tools/Tokenizer.Check/Program.cs) · [Android build instructions](TokenizerRust/README.md#android)

## Follow a message

1. `MainPage` binds to `MainPageViewModel`, which coordinates the conversation and streaming updates.
2. `AiService` selects the configured cloud or local path. For cloud requests the `IncludeMemoryInSystemPrompt` setting controls whether the generated memory context joins the system prompt. It defaults to on. The local path skips this addition.
3. `MemoryContextService` assembles stored entries with a character budget. `MemoryExtractionService` handles new entries separately and can call the cloud model. The memory switch alone does not turn off cloud processing.
4. `IngestionService` and `RagService` handle documents and retrieval. The trace model describes how candidates contributed to the context.

[Conversation](LLMClient/ViewModels/MainPageViewModel.cs) · [Request](LLMClient/Services/AiService.cs) · [Memory](LLMClient/Services/MemoryContextService.cs) · [Extraction](LLMClient/Services/MemoryExtractionService.cs) · [Documents](LLMClient/Services/IngestionService.cs) · [Retrieval](LLMClient/Services/RagService.cs) · [Trace](LLMClient.Core/Models/RagTrace.cs)

History is stored locally. With a remote provider, selected messages and included context leave the device. Use synthetic text for your first run and review the settings before adding personal documents.

## Running the app

Open `LLMClient.sln` in an environment configured for .NET 10 MAUI. Select **LLMClient/LLMClient.csproj** as the startup project. It declares Android, iOS and Mac Catalyst targets and adds Windows on a Windows host. Native packaging depends on the platform.

Start by configuring a provider or choosing an on-device model. Downloads, inference and provider calls are separate from the exercises above.

[Solution](LLMClient.sln) · [Model configuration](LLMClient/Views/ModelConfigurationPage.xaml) · [Model settings](LLMClient/Views/ModelSettingsPage.xaml) · [Local model manager](LLMClient/Views/GgufModelManagerPage.xaml)

[Conversation memory](LLMClient/Views/MemoryPage.xaml) · [Document library](LLMClient/Views/RagDocumentsPage.xaml) · [Semantic search](LLMClient/Views/SemanticSearchPage.xaml) · [Contributing](CONTRIBUTING.md)

## Project notes

[Architecture in Polish](ARCHITECTURE.md) · [Local model roadmap](ROADMAP.md) · [Embedding notes](docs/EMBEDDING_MODELS_ANALYSIS.md) · [Earlier comparison tables](https://github.com/DamianTarnowski/LLMClient/blob/653ed282db57d82be5af50c055cffb5e69fd128e/README.md#embedding-models-for-semantic-search)

## License

The original project description lists MIT. This checkout has no separate LICENSE file.

[Original license statement](https://github.com/DamianTarnowski/LLMClient/blob/653ed282db57d82be5af50c055cffb5e69fd128e/README.md#license)
