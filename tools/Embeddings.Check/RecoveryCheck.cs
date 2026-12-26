using LLMClient.Services.LocalSearch;

/// <summary>Exercise the production HTTP client on disposable copies.
/// A verified Q4 cache must exist. Never modify a user's working model.</summary>
internal static class RecoveryCheck
{
    internal static async Task PrepareAsync(EncoderFiles files, string source, string trial, CancellationToken ct)
    {
        if (files.Id != EncoderFiles.GemmaCompactId) throw new ArgumentOutOfRangeException(nameof(files));
        await files.EnsureAsync(source, false, ct: ct);
        await CheckRefusalAsync(files, trial, ct);

        var graph = files.GraphPath(trial);
        Directory.CreateDirectory(Path.GetDirectoryName(graph)!);
        File.Copy(files.GraphPath(source), graph);
        var vocabulary = files.VocabularyPath(trial);
        File.Copy(files.VocabularyPath(source), vocabulary);
        await using (var damaged = new FileStream(vocabulary, FileMode.Open, FileAccess.ReadWrite))
        {
            var first = damaged.ReadByte();
            damaged.Position = 0;
            damaged.WriteByte((byte)(first ^ 1));
        }

        string path = graph + "_data";
        string partial = path + "." + files.Revision[..12] + ".download";
        File.Copy(files.GraphPath(source) + "_data", partial);
        var keep = files.Weights.Bytes - 3 * 1024 * 1024;
        await using (var stream = File.OpenWrite(partial))
            stream.SetLength(keep);
        await CheckRefusalAsync(files, trial, ct);
        var report = new TransferReport(path);
        await files.EnsureAsync(trial, true, report, ct);
        await files.EnsureAsync(trial, false, ct: ct);
        if (!report.Complete || File.Exists(partial)) throw new InvalidDataException("Staging did not complete.");
        Console.WriteLine("Recovered Q4 vocabulary and interrupted weights in an isolated test directory.");
    }

    private static async Task CheckRefusalAsync(EncoderFiles files, string trial, CancellationToken ct)
    {
        try { await files.EnsureAsync(trial, false, ct: ct); }
        catch (InvalidDataException) { return; }
        throw new InvalidOperationException("The offline check accepted damaged files.");
    }

    private sealed class TransferReport(string finalPath) : IProgress<double>
    {
        public bool Complete { get; private set; }

        public void Report(double value)
        {
            if (value is < 0 or > 1 || !double.IsFinite(value)) throw new InvalidDataException("Invalid progress.");
            if (value != 1) return;
            if (Complete || !File.Exists(finalPath)) throw new InvalidDataException("Premature completion signal.");
            Complete = true;
        }
    }
}
