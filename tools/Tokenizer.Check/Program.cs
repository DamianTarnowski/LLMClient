using System.Runtime.InteropServices;

// Run from the repository root. Bind the actual MAUI wrapper to this checkout's
// Cargo output, even if a different copy of the library is on the search path.
var filename = OperatingSystem.IsWindows() ? "tokenizer_rust.dll" :
    OperatingSystem.IsMacOS() ? "libtokenizer_rust.dylib" : "libtokenizer_rust.so";
var library = Path.GetFullPath(Path.Combine("TokenizerRust", "target", "release", filename));
var model = Path.GetFullPath(Path.Combine("LLMClient", "Models", "tokenizer.json"));
if (!File.Exists(library) || !File.Exists(model))
{
    Console.Error.WriteLine("Run the release build of TokenizerRust first, then run this check from the repository root.");
    return 2;
}

var module = NativeLibrary.Load(library);
if (!NativeLibrary.TryGetExport(module, "tokenizer_free_string", out _) ||
    !NativeLibrary.TryGetExport(module, "tokenizer_inspect_named", out _))
{
    Console.Error.WriteLine("Rebuild tokenizer_rust to include string release and token inspection.");
    return 2;
}
NativeLibrary.SetDllImportResolver(typeof(TokenizerNative).Assembly,
    (name, _, _) => name is "tokenizer_rust" or "tokenizer_rust.dll" ? module : IntPtr.Zero);

const string instance = "polski";
try
{
    Check(await TokenizerNative.InitAsync(model) == 0, "Default tokenizer failed to load.");
    Check(await TokenizerNative.InitNamedAsync(instance, model) == 0, "Named tokenizer failed to load.");
    Check(TokenizerNative.GetTokenizerCount() == 1, "Expected one registered name.");

    string[] samples = ["Ala ma kota.", "Zażółć gęślą jaźń.", "Łódź i Gdańsk"];
    foreach (var text in samples)
    {
        int[] first = new int[128], second = new int[128];
        var length = await TokenizerNative.EncodeAsync(text, first, first.Length);
        var count = await TokenizerNative.EncodeNamedAsync(instance, text, second, second.Length);
        Check(length > 0 && length < first.Length && length == count, "Unexpected number of tokens.");
        Check(first.AsSpan(0, length).SequenceEqual(second.AsSpan(0, count)), "The two encoders disagree.");
        Check(await TokenizerNative.DecodeAsync(first, length) == text, "Default UTF-8 round trip changed the text.");
        Check(await TokenizerNative.DecodeNamedAsync(instance, second, count) == text, "Named UTF-8 round trip changed the text.");
        if (await TokenizerNative.InspectAsync(instance, text) is not InspectedText result)
            throw new InvalidOperationException("The inspection API is not available.");
        Check(!result.Truncated && result.Decoded == text, "The preview lost source content.");
        Check(result.Parts.Select(p => p.Id).SequenceEqual(first[..length]), "The preview IDs are inconsistent.");
        Console.WriteLine($"{length} tokens   {text}   [{string.Join(", ", first[..length])}]");
    }

    foreach (var sample in new[] { "🌿 Łódź i Gdańsk", "  Ala    ma kota.  ", "z\u0307ółć", "東京 • river" })
    {
        if (await TokenizerNative.InspectAsync(instance, sample) is not InspectedText result)
            throw new InvalidOperationException("The inspection API did not accept valid Unicode.");
        var ids = result.Parts.Select(p => p.Id).ToArray();
        Check(await TokenizerNative.DecodeNamedAsync(instance, ids, ids.Length) == result.Decoded,
            "The separately decoded sequence did not match the preview.");
        Check(result.Parts.All(p => p.Start >= 0 && p.Start <= p.End && p.End <= sample.Length),
            "An offset points outside the original text.");
        foreach (var part in result.Parts)
            _ = new System.Text.UTF8Encoding(false, true).GetByteCount(sample[part.Start..part.End]);
        if (sample.StartsWith("🌿", StringComparison.Ordinal))
            Check(result.Parts.Any(p => !p.IsSpecial && p.End == sample.Length),
                "A character outside the BMP shifted later UTF-16 offsets.");
    }

    foreach (var cluster in new[] { "🌿", "e\u0301", "🇵🇱", "👩‍🔬" })
    {
        var sample = cluster + "a";
        var characters = new SourceCharacters(sample);
        Check(characters.Count == 2, "A single character was counted more than once.");
        Check(characters.Cover(new TokenPart(1, cluster, 0, cluster.Length, false))
            == new CharacterSelection(1, 1, 0, cluster.Length), "First character shifted.");
        Check(characters.Cover(new TokenPart(2, "a", cluster.Length, sample.Length, false))
            == new CharacterSelection(2, 2, cluster.Length, sample.Length), "Trailing letter shifted.");
        Check(characters.Cover(new TokenPart(3, "", 0, 0, true)) is null, "A special token has a selection.");
        if (await TokenizerNative.InspectAsync(instance, sample) is not InspectedText result)
            throw new InvalidOperationException("The inspection API did not accept a combined character.");
        foreach (var part in result.Parts.Where(p => !p.IsSpecial && p.Start != p.End))
        {
            var selection = characters.Cover(part);
            Check(selection is { First: >= 1, Last: <= 2 } span &&
                span.Start <= part.Start && span.End >= part.End, "The preview cut through a character.");
        }
    }

    Check(await TokenizerNative.InspectAsync(instance, "a\0b") is InspectionRejected, "NUL input accepted.");
    Check(await TokenizerNative.InspectAsync(instance, "\uD800") is InspectionRejected, "Unpaired surrogate accepted.");
    Check(await TokenizerNative.InspectAsync("unknown", samples[0]) is InspectionRejected, "Unknown instance accepted.");
    Console.WriteLine("Inspection verified eleven inputs, grapheme ranges, source offsets and decoder agreement.");

    int[] scratch = new int[16];
    Check(await TokenizerNative.EncodeNamedAsync(instance, "a\0b", scratch, scratch.Length) == -1,
        "An embedded NUL would truncate the input.");
    Check(await TokenizerNative.DecodeAsync(scratch, 0) == string.Empty, "Empty input failed.");
    Check(await TokenizerNative.EncodeAsync(samples[0], scratch, 0) == 0, "Zero capacity failed.");
    Check(TokenizerNative.tokenizer_cleanup_named(instance) == 0, "Named cleanup failed.");
    Check(TokenizerNative.GetTokenizerCount() == 0, "A tokenizer is still registered.");
    Console.WriteLine("Both tokenizer APIs preserved all three inputs. The named registry is empty.");
    return 0;
}
finally
{
    if (TokenizerNative.GetTokenizerCount() != 0) TokenizerNative.tokenizer_cleanup_named(instance);
    TokenizerNative.Cleanup();
}

static void Check(bool success, string message)
{
    if (!success) throw new InvalidOperationException(message);
}
