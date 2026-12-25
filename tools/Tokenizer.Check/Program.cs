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
if (!NativeLibrary.TryGetExport(module, "tokenizer_free_string", out _))
{
    Console.Error.WriteLine("This copy of tokenizer_rust predates the string release function. Rebuild the native library.");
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
        Console.WriteLine($"{length} tokens   {text}   [{string.Join(", ", first[..length])}]");
    }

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
    TokenizerNative.Cleanup();
}

static void Check(bool success, string message)
{
    if (!success) throw new InvalidOperationException(message);
}
