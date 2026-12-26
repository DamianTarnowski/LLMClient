# LLMClient roadmap

[Android build](docs/ANDROID.md) · [Recorded checks](docs/CHECKS.md) · [Earlier roadmap](https://github.com/DamianTarnowski/LLMClient/blob/653ed282db57d82be5af50c055cffb5e69fd128e/ROADMAP.md)

## Working paths

- Use the offline tokenizer, local chat and a separate search model on Android.
- Browse conversations, search the archive, stop a reply and reopen the saved text.
- Inspect findings in documents and rebuild the index when the encoder changes.
- Choose suggestions or automatic saving for AI memory changes and undo the latest action per entry.

## What still needs evidence

- Run generation, cancellation and repeated switching on a physical ARM64 device. Track memory under pressure and during long conversations.
- Check Windows and Apple builds independently, including packaging, native loading and file pickers.
- Measure retrieval on a larger set of Polish questions with independently judged matches.
- Verify individual cloud providers with opt-in live tests and report the model and cost separately.

## Po polsku

Na Androidzie działają podgląd tokenów, rozmowy lokalne, przeszukiwanie archiwum, dokumenty i zarządzanie pamięcią. Następne próby dotyczą telefonu ARM64, platform Windows i Apple, szerszego zestawu pytań po polsku i osobnych testów dostawców chmurowych. Wyniki z emulatora i małej próby wyszukiwania dotyczą tylko opisanych warunków.
