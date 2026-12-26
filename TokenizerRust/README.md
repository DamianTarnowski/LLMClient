# TokenizerRust

[LLMClient](../README.md) · [Polski](../README.pl.md) · [Rust exports](src/ffi.rs) · [C# entry points](../LLMClient/TokenizerNative.cs)

The library builds as a `cdylib` and a `staticlib`. The app uses the C ABI. Two interfaces live side by side. The original interface holds a single tokenizer. The named interface keeps a registry, so different embedding models can use their own tokenizers.

## Desktop check

Run from the repository root with the .NET 11 SDK, a Rust toolchain installed with rustup and a C/C++ compiler. The first build needs access to the package registries. If you have configured a custom Cargo target directory, add `--target-dir target` to the build command in `TokenizerRust`.

```sh
cd TokenizerRust
cargo build --release --locked
cd ../tools/Tokenizer.Check
dotnet run -c Release
cd ../..
```

[Tokenizer.Check](../tools/Tokenizer.Check/Program.cs) loads the library from this checkout’s release directory, uses the [bundled vocabulary](../LLMClient/Models/tokenizer.json) and checks three texts through both interfaces. It reports the IDs, checks both decoders and confirms the named entry can be removed.

| Input | Tokens with this vocabulary |
| --- | ---: |
| Ala ma kota. | 6 |
| Zażółć gęślą jaźń. | 13 |
| Łódź i Gdańsk | 5 |

The five IDs in the [diagram](../docs/tokenizer-round-trip.svg) are `0`, `240963`, `17`, `124894`, `2`. The outer two are sequence markers. These counts describe the checked-in tokenizer only. Different models can segment the same text differently.

## Android

For a complete 64-bit app use [the Android guide](../docs/ANDROID.md). It builds the Rust library, the C++ runtime and the native LLamaSharp backend for your chosen target. The lower-level tokenizer script can also compile the standalone Rust library for 32-bit Android.

Install the four Rust targets and an Android NDK that includes API 24 compiler wrappers. Point `ANDROID_NDK_HOME` at the NDK installation itself. You can also pass `-NdkPath`. The script reads `ANDROID_NDK_ROOT` and `NDK_PATH` as fallbacks. It does not install toolchains or modify shell profiles.

```sh
rustup target add aarch64-linux-android armv7-linux-androideabi i686-linux-android x86_64-linux-android
pwsh -NoProfile -File ./TokenizerRust/build-android.ps1 -CheckOnly
pwsh -NoProfile -File ./TokenizerRust/build-android.ps1
```

On Windows, [build-android.bat](build-android.bat) forwards arguments to the [PowerShell script](build-android.ps1). Use `-Abi arm64-v8a` or `-Abi x86_64` for one target. The default `all` in this script selects the four Rust targets.

| Android ABI | Cargo target | Clang wrapper prefix |
| --- | --- | --- |
| arm64-v8a | aarch64-linux-android | aarch64-linux-android |
| armeabi-v7a | armv7-linux-androideabi | armv7a-linux-androideabi |
| x86 | i686-linux-android | i686-linux-android |
| x86_64 | x86_64-linux-android | x86_64-linux-android |

The output is `TokenizerRust/target/<target>/release/libtokenizer_rust.so`. The script copies the matching `libc++_shared.so` from the NDK if absent. A different existing runtime stops the build, leaving the file intact. Check the NDK selection before resolving the mismatch. Generated libraries stay outside Git.

The [Android NDK guide](https://developer.android.com/ndk/guides/other_build_systems) describes the target-specific compiler names. The script selects the linker for each target through [Cargo’s target configuration](https://doc.rust-lang.org/cargo/reference/config.html#targettriplelinker) and restores the previous environment after each build.

## Text and lifetime

- Pass UTF-8 strings without embedded NUL characters. The async C# wrappers reject inputs that a C string would truncate.
- A successful `tokenizer_decode` or `tokenizer_decode_named` returns a Rust-owned string. Copy its contents, then return that same pointer to `tokenizer_free_string` exactly once. The C# async wrappers do this for you. The raw pointer must stay unmodified until release.
- `tokenizer_cleanup` and `tokenizer_cleanup_named` remove tokenizer instances. They do not release previously returned strings.
- `tokenizer_inspect_named` returns JSON with the token IDs, pieces, special-token flags, decoded text and source offsets. Release it with `tokenizer_free_string`. Its source ranges are zero-based, half-open UTF-16 offsets. The [token lab](../LLMClient/Views/TokenLabPage.xaml.cs) converts them to one-based positions of visible characters for display.
- Rebuild older native libraries before using the wrapper. The desktop check verifies that both the string release export and token inspection are available.

## Verification scope

The [desktop check](../tools/Tokenizer.Check/Program.cs) ran on Linux x86-64. In addition to the three inputs in the table it exercises whitespace, accented text, characters outside the BMP, combined characters and invalid input. The [Android app](../docs/ANDROID.md) loaded the real library on an x86-64 emulator with 16 KiB pages. The ARM64 APK was inspected separately. Windows, macOS and the optional SentencePiece path need separate runtime checks.
