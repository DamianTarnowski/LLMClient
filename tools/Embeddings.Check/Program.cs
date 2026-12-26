using System.Runtime.InteropServices;
using LLMClient.Services.LocalSearch;

if (args.Length != 2 || args[0] is not ("--download" or "--offline" or "--check-recovery") ||
    args[1] is not ("gemma" or "gemma-q4" or "e5") || (args[0] == "--check-recovery" && args[1] != "gemma-q4"))
{
    Console.Error.WriteLine("Choose --download or --offline and one of gemma-q4, gemma, e5.");
    Console.Error.WriteLine("Or use --check-recovery gemma-q4 after downloading the files.");
    return 2;
}

var model = args[1] switch
{
    "gemma" => EncoderFiles.Gemma,
    "gemma-q4" => EncoderFiles.GemmaCompact,
    _ => EncoderFiles.E5
};
var directory = Path.GetFullPath(Path.Combine("artifacts", "encoders"));
DirectoryInfo? trial = null;
using var cancel = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; cancel.Cancel(); };
try
{
    Console.WriteLine($"Checking {model.Id}, {model.TotalBytes} bytes.");
    var filename = OperatingSystem.IsWindows() ? "tokenizer_rust.dll" :
        OperatingSystem.IsMacOS() ? "libtokenizer_rust.dylib" : "libtokenizer_rust.so";
    var library = Path.GetFullPath(Path.Combine("TokenizerRust", "target", "release", filename));
    if (!File.Exists(library))
    {
        Console.Error.WriteLine("Build TokenizerRust in release mode before testing.");
        return 2;
    }
    var module = NativeLibrary.Load(library);
    NativeLibrary.SetDllImportResolver(typeof(TokenizerNative).Assembly,
        (name, _, _) => name is "tokenizer_rust" or "tokenizer_rust.dll" ? module : IntPtr.Zero);

    if (args[0] == "--check-recovery")
    {
        trial = Directory.CreateTempSubdirectory("llmclient-encoder-retry-");
        await RecoveryCheck.PrepareAsync(model, directory, trial.FullName, cancel.Token);
        directory = trial.FullName;
    }
    await using var encoder = await OnnxTextEncoder.OpenAsync(model, directory, args[0] == "--download", ct: cancel.Token);
    Console.WriteLine($"Verified three pinned files for {model.IndexVersion}.");
    var questions = new[]
    {
        "Jak wypożyczyć rower?",
        "O której jedzie pociąg do Warszawy?",
        "What time does the library close?"
    };
    var documents = new[]
    {
        "Rower można zarezerwować w wypożyczalni, wybrać termin i wpłacić kaucję.",
        "Pociąg z Łodzi do Warszawy odjeżdża z peronu drugiego o godzinie siódmej.",
        "The library closes at nine in the evening, except on Sundays."
    };
    List<float[]> stored = [];
    List<float[]> queries = [];
    foreach (var document in documents)
        stored.Add(await encoder.EncodeAsync(document, ct: cancel.Token));

    for (var i = 0; i < questions.Length; i++)
    {
        var query = await encoder.EncodeAsync(questions[i], true, cancel.Token);
        queries.Add(query);
        var scores = stored.Select(vector => vector.Zip(query, (a, b) => a * b).Sum()).ToArray();
        Console.WriteLine(FormattableString.Invariant(
            $"Scores {i + 1}  {scores[0]:F4}  {scores[1]:F4}  {scores[2]:F4}"));
        if (query.Length != model.Dimensions || stored.Any(v => v.Length != model.Dimensions ||
            v.Any(value => !float.IsFinite(value)) || Math.Abs(v.Sum(x => x * x) - 1) > .0001) ||
            Math.Abs(query.Sum(x => x * x) - 1) > 0.0001 || scores.Any(s => !float.IsFinite(s)) ||
            scores[i] <= scores.Where((_, j) => i != j).Max())
            throw new InvalidDataException("The retrieval check failed.");
    }

    var longInput = string.Concat(Enumerable.Repeat("Rower, Łódź i Gdańsk. ", 200));
    var longVector = await encoder.EncodeAsync(longInput, ct: cancel.Token);
    if (longVector.Length != model.Dimensions || longVector.Any(v => !float.IsFinite(v)) ||
        Math.Abs(longVector.Sum(x => x * x) - 1) > .0001)
        throw new InvalidDataException("Invalid long input.");

    if (Environment.GetEnvironmentVariable("LLMCLIENT_TEST_DB_KEY") is { Length: > 0 } key)
        await IndexCheck.RunAsync(model, documents, stored, queries, key);

    using var interrupted = new CancellationTokenSource();
    interrupted.Cancel();
    try
    {
        await encoder.EncodeAsync("test", ct: interrupted.Token);
        throw new InvalidOperationException("Cancellation was ignored.");
    }
    catch (OperationCanceledException) when (interrupted.IsCancellationRequested) { }
    await encoder.DisposeAsync();
    try
    {
        await encoder.EncodeAsync("test");
        throw new InvalidOperationException("A closed encoder accepted new work.");
    }
    catch (ObjectDisposedException) { }
    Console.WriteLine($"Runtime peak working set {System.Diagnostics.Process.GetCurrentProcess().PeakWorkingSet64 / (1024 * 1024)} MiB.");
    if (TokenizerNative.GetTokenizerCount() != 0)
        throw new InvalidOperationException("The encoder was not released.");
    Console.WriteLine($"Dimensions {model.Dimensions}. Verified three rankings, long input and cleanup.");
    return 0;
}
catch (Exception error)
{
    Console.Error.WriteLine($"Encoder check failed ({error.GetType().Name}).");
    Console.Error.WriteLine($"Location {error.TargetSite?.Name ?? "unknown"}.");
    return 1;
}
finally
{
    if (trial is not null && trial.Exists && trial.LinkTarget is null &&
        trial.Parent?.FullName == Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath())) &&
        trial.Name.StartsWith("llmclient-encoder-retry-", StringComparison.Ordinal))
        trial.Delete(recursive: true);
}
