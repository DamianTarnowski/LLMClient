# LLMClient

[Po polsku](README.pl.md) · [Android build](docs/ANDROID.md) · [Try it without a phone](docs/CHECKS.md) · [Architecture](ARCHITECTURE.md)

Ask a question in airplane mode, then compare the reply with a passage on your phone. LLMClient combines .NET 11 MAUI, local GGUF inference, a Rust tokenizer and optional ONNX search.

**[Inspect token 138371](https://app.aidamian.uk/portfolio/#en/tokens?sample=1&chosen=2)**. Select a different piece of “Zażółć” and compare its UTF-16 offsets. Four recorded examples are available without downloading a model.

<p align="center">
  <a href="docs/images/start-en.png"><img src="docs/images/start-en.png" width="31%" alt="Choose a local chat model, an API profile or the offline token lab." /></a>
  <a href="docs/images/token-en.png"><img src="docs/images/token-en.png" width="31%" alt="A Polish sentence split into 13 tokens with one source range highlighted." /></a>
  <a href="docs/LOCAL_TRIAL.md"><img src="docs/images/compare-en.png" width="31%" alt="A stored reply and a passage from a local document disagree about the capital of Italy." /></a>
</p>

**[Florence or Rome?](docs/LOCAL_TRIAL.md)** Two offline conversations, two different answers, the same five matching words. See why a match cannot settle a factual question.

## Three things to try

### [1. Explore a Polish sentence](docs/ANDROID.md#offline-walkthrough)

Open **Token lab** and select `żół` in “Zażółć gęślą jaźń.” The highlighted text spans characters 3–5. The app includes the vocabulary, so you can start without an account or a model download.

### [2. Find a passage](docs/SEARCH.md#why-did-a-document-match)

In **Documents**, paste a note or import a file. Search for a word from the note. This works before you download a model or build an index.

### [3. Start an offline chat](docs/ANDROID.md#offline-walkthrough)

Download Qwen once. Ask “What is the capital of Poland?” and find the conversation later. With a search model installed, try “Polish capital city” in the vector and hybrid modes. A cloud profile is optional.

Below a saved reply, tap **Compare with sources** to search your documents using the question. Edit the search or expand the text around a match. This step works without an encoder.

[Android setup](docs/ANDROID.md#offline-walkthrough) · [Vector search screen](docs/images/search-en.png)

## The same tokenizer at a terminal

[![Łódź i Gdańsk gives five IDs with the included vocabulary, including two boundary markers.](docs/tokenizer-round-trip.svg)](tools/Tokenizer.Check/Program.cs)

With the .NET 11 SDK, Cargo and a C/C++ toolchain, run these commands from the repository root.

```sh
cd TokenizerRust
cargo build --release --locked
cd ../tools/Tokenizer.Check
dotnet run -c Release
cd ../..
```

The check compares default and named tokenizers, verifies decoder output and exercises Unicode ranges on eleven inputs. Chat models can split the same text differently.

[Native interface and lifetime](TokenizerRust/README.md) · [C# entry points](LLMClient/TokenizerNative.cs) · [Rust implementation](TokenizerRust/src/ffi.rs)

## What happens to your text?

- The conversation archive stores history in a local SQLCipher database. Each draft stays with its conversation while the app is running.
- The search engine uses a named native tokenizer and checked ONNX files. If loading fails, text search stays available. Older or mismatched vectors stay out of the results until reindexed.
- A cloud provider receives the messages and context you send. **Include memory in cloud requests** starts on. **Extract notes from chats** starts off and can make an additional billable request.
- API profiles keep provider keys in device storage. **Test API** sends a real request and may incur a charge. Keep credentials out of tracked files.

[History](LLMClient.Core/Persistence/ConversationArchive.cs) · [ONNX](LLMClient/Services/LocalSearch/OnnxTextEncoder.cs) · [Memory modes and undo](docs/MEMORY.md) · [API profiles](LLMClient/Views/ModelConfigurationPage.xaml)

## Verification

[Reproduce the checks](docs/CHECKS.md) · [Search scores and model versions](docs/SEARCH.md) · [Android packaging](docs/LLAMA_CPP_ANDROID.md) · [Storage tests](LLMClient.Tests/Storage) · [Contributing](CONTRIBUTING.md)

Both Debug and Release ran on an Android x86-64 emulator with 16 KiB pages. The ARM64 Release APK passed package checks. Physical phones, Apple targets, Windows UI and cloud chat providers are outside this run.

The original README lists MIT. This repository has no separate LICENSE file. Model publishers maintain their own terms.

[Original license statement](https://github.com/DamianTarnowski/LLMClient/blob/653ed282db57d82be5af50c055cffb5e69fd128e/README.md#license) · [Model publishers](docs/SEARCH.md#model-files)
