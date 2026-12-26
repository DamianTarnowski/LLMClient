# Android

[LLMClient](../README.md) · [Polski](../README.pl.md) · [Native libraries](LLAMA_CPP_ANDROID.md) · [Checks](CHECKS.md)

Build a **64-bit APK** on a development machine. Model weights stay outside the package. You can try the tokenizer or literal text search before downloading a model.

## Build from source

The verified Linux environment used .NET SDK 11.0.100 with the MAUI Android workload, JDK 21, Android SDK platform and build tools for API 37, NDK 28.2.13676358, PowerShell 7, Rust with Cargo, Git, CMake 3.28, Ninja and Python 3. Use CMake 3.24 or newer and Python 3.10 or newer.

1. Install the Android MAUI workload with `dotnet workload install maui-android` if needed.
2. Set `ANDROID_HOME` to the Android SDK and `ANDROID_NDK_HOME` to the NDK folder containing `build/cmake/android.toolchain.cmake`. Make JDK 21 available to MSBuild.
3. Pick one target. For a 64-bit ARM device run `rustup target add aarch64-linux-android`. For an x64 emulator run `rustup target add x86_64-linux-android`.
4. Start PowerShell 7 at the repository root and use the matching command below.

**ARM64 Release** is the default.

```powershell
./tools/apk.ps1
```

**x86-64 Release** works on the corresponding emulator.

```powershell
./tools/apk.ps1 -Abi x86_64
```

To debug, append `-Configuration Debug`. The optional `-CheckOnly` switch checks tool paths and native prerequisites. A normal run builds the libraries, restores the project and rebuilds the client with warnings treated as errors. It then verifies the APK signature and 16 KiB alignment. Use `-SkipNative` only when reusing the matching locally built libraries.

[PowerShell script](../tools/apk.ps1) · [Rust and llama.cpp](../tools/build-android-native.ps1) · [MAUI project](../LLMClient/LLMClient.csproj)

## Check the package

The last line of a successful run contains the APK path. The default output is in `LLMClient/bin/Release/net11.0-android/android-arm64/`. The x64 build uses `android-x64` in the same location. Debug builds use `bin/Debug`. The signature check verifies the local package. Publishing to a store requires a separate signing and release process.

Run `adb devices` to select a dedicated test device, then use `adb -s SERIAL install -r -t APK_PATH` with its serial and the quoted package path. Retain any existing data before replacing an installation. For 16 KiB checks, `adb -s SERIAL shell getconf PAGESIZE` should report `16384`.

## Offline walkthrough

1. **Start without a provider.** Open **Token lab** and select `żół`. The app highlights characters 3–5 and displays ID `138371`. Select **Next example** twice to inspect “Łódź i Gdańsk”.
2. **Prepare the chat model.** On a connected test device, select LLamaSharp in **Model settings**. Save the setting. Use **Change** on the chat screen to choose **Qwen2.5 0.5B Instruct**. In the app, tap **Download** and then **Load**.
3. **Prepare local search.** In **Model settings** choose **EmbeddingGemma 300M Q4**, tap **Load** and allow the download. The two example models together require about 709 MB for the final files, plus space for the app, temporary files and your data.
4. **Disconnect.** Ask “What is the capital of Poland? Reply with one word.” In the recorded test the device answered “Warsaw”. Generated text may vary. Open a second conversation and come back to check the saved reply.
5. **Find the exchange.** Open **Search messages**. Try the exact answer in **Text**. In **Vector**, load the installed search model if needed, select **Index messages** and search for “Polish capital city”. **Hybrid** blends the two scores. Tap **Open chat** to return to the message.
6. **[Compare the reply with a source](LOCAL_TRIAL.md).** Below the answer, tap **Compare with sources**. Add a short note from an independent reference or search documents already on the device. Edit the search if useful. This step works without the search model in step 3.

The Debug run used previously verified model files in the emulator's private test cache. The Release run used the app to download Qwen, cancel, resume, then load it and generate a reply in airplane mode. The Linux client separately repaired a damaged copy of the Q4 search model.

[HTTP recovery on Linux](CHECKS.md#http-recovery-on-linux) · [Android exercise](CHECKS.md#android-exercise)

## Po polsku

Wybierz jeden cel i zainstaluj odpowiadający mu komponent Rust. Uruchom skrypt w PowerShell 7 z katalogu głównego. Polecenie `./tools/apk.ps1` buduje i sprawdza pakiet Release dla ARM64. Dopisz `-Abi x86_64` dla emulatora x64. Ostatni wiersz wskazuje gotowy plik.

Do prób bez konta wystarczą **Laboratorium tokenów**, **Dokumenty** i wyszukiwanie tekstowe. Żeby porozmawiać bez sieci, wybierz Qwen na ekranie czatu, naciśnij **Pobierz**, a następnie **Uruchom**. W ustawieniach wybierz EmbeddingGemma Q4 i naciśnij **Uruchom**, żeby pobrać również model wyszukiwania. Dopiero wtedy włącz tryb samolotowy. Otwórz **Szukaj wiadomości**, wybierz **Wektor** i naciśnij **Indeksuj wiadomości**.

Na emulatorze w wersji Debug użyto wcześniej zweryfikowanych plików. W wersji Release pobieranie Qwena uruchomiono w aplikacji, przerwano i wznowiono. Po odłączeniu sieci model wygenerował odpowiedź. Naprawę niepełnego zestawu plików modelu wyszukiwania sprawdzono osobno na Linuksie.

Pod zapisaną odpowiedzią wybierz **Porównaj ze źródłami**. Możesz dodać notatkę i odczytać fragment bez modelu wyszukiwania.

[Dwie odpowiedzi na pytanie o stolicę Włoch](LOCAL_TRIAL.md#florencja-czy-rzym)
