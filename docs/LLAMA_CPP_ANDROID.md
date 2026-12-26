# Native Android libraries

[Build the APK](ANDROID.md) · [Rust interface](../TokenizerRust/README.md) · [Package checks](../tools/verify-android.py)

## What is built

The [native build](../tools/build-android-native.ps1) prepares the two Android ABIs supported by the complete client. The app combines a Rust tokenizer, LLamaSharp, ONNX Runtime, GenAI, SQLCipher and Android platform bindings. Building the tokenizer alone only covers one part of that stack.

| Input | Output or check |
| --- | --- |
| [LLamaSharp 1.1.2](https://github.com/SciSharp/LLamaSharp/blob/v1.1.2/README.md) | [Pinned llama.cpp source](https://github.com/ggml-org/llama.cpp/tree/1579b02545274244eb159d204218d8dfab37baf0) |
| Android NDK, CMake and Ninja | `libllama.so`, `libggml.so`, `libggml-base.so`, `libggml-cpu.so` and `libmtmd.so` |
| [Rust helper](../TokenizerRust/build-android.ps1) | `libtokenizer_rust.so` and the matching `libc++_shared.so` from the NDK |
| [MAUI project](../LLMClient/LLMClient.csproj) | Checks native inputs before compilation, packages libraries and the upstream notice |

## Reproduce the build

Follow [the Android guide](ANDROID.md#build-from-source) for the prerequisites. For both targets together, install `aarch64-linux-android` and `x86_64-linux-android`, set `ANDROID_NDK_HOME`, then run from the root.

```powershell
pwsh -NoProfile -File ./tools/build-android-native.ps1 -Abi all -CheckOnly
pwsh -NoProfile -File ./tools/build-android-native.ps1 -Abi all -Jobs 4
```

The script fetches the pinned public revision into `artifacts/android/source/` when needed. To use an existing checkout, pass `-LlamaSource` followed by its path. The script checks the exact commit, clean status and the license before building. It leaves caller-supplied sources on their existing revision. The device build uses API 24 as the native minimum and targets API 37 in the tested SDK.

## Check the result

Run the [APK checks](ANDROID.md#check-the-package) separately per runtime identifier. The Python check reads the archive's native libraries, the ELF load segments and their alignment. It expects exactly the requested ABI set. The Android tools verify signature and ZIP alignment separately. For a 16 KiB test environment, `adb shell getconf PAGESIZE` reports `16384`.

## Models stay outside the APK

Chat models are user-selected downloads. The [GGUF catalog](../LLMClient.Core/Persistence/GgufCatalog.cs) stores repository, revision, filename, length and SHA-256 for each entry. The app checks the selected file before opening it. A partial transfer can be resumed. The final filename only changes after the transfer passes verification. Deleting a selection targets that file and its own transfer files.

The recorded chat test used [Qwen2.5 0.5B Instruct Q4_K_M](https://huggingface.co/Qwen/Qwen2.5-0.5B-Instruct-GGUF) on CPU. Catalog metadata was checked separately from running individual models. See each publisher's model card for its terms. The [search encoders](SEARCH.md) have their own files and version identifiers.
