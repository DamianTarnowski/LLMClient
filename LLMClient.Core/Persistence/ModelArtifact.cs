using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;

namespace LLMClient.Core.Persistence;

/// <summary>A pinned, publicly downloadable asset. The final filename only
/// becomes visible after the complete file matches its size and digest.</summary>
public sealed record ModelArtifact(string Repository, string Revision, string Name, long Bytes, string Sha256)
{
    public string StagingSuffix => "." + Revision[..12] + ".download";

    public bool IsPresent(string path) =>
        new FileInfo(path) is { Exists: true } info && info.Length == Bytes;

    public async Task EnsureAsync(string target, bool download, IProgress<double>? progress = null,
        CancellationToken ct = default, long done = 0, long total = 0)
    {
        if (Revision.Length != 40 || !Revision.All(char.IsAsciiHexDigit) ||
            Sha256.Length != 64 || !Sha256.All(char.IsAsciiHexDigit) || Bytes <= 0 ||
            !string.Equals(Path.GetFileName(Name), Path.GetFileName(target), StringComparison.Ordinal))
            throw new InvalidDataException("Invalid model asset manifest.");
        ct.ThrowIfCancellationRequested();
        if (total <= 0) total = Bytes;
        if (!await IsValidAsync(target, ct).ConfigureAwait(false))
        {
            if (!download) throw new InvalidDataException($"Missing or invalid {Name}.");
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(target))!);
            using var client = new HttpClient { Timeout = TimeSpan.FromMinutes(2) };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("LLMClient/1.0");
            try { await FetchAsync(client, target, done, total, progress, ct).ConfigureAwait(false); }
            catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
            {
                throw new TimeoutException($"The transfer of {Name} stalled.", ex);
            }
        }
        progress?.Report((double)(done + Bytes) / total);
    }

    private async Task<bool> IsValidAsync(string path, CancellationToken ct)
    {
        if (!File.Exists(path) || new FileInfo(path).Length != Bytes) return false;
        await using var stream = OpenSequential(path);
        var digest = await SHA256.HashDataAsync(stream, ct).ConfigureAwait(false);
        return Convert.ToHexStringLower(digest) == Sha256;
    }
    private static FileStream OpenSequential(string path) => new(path, FileMode.Open,
        FileAccess.Read, FileShare.Read, 256 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);


    private async Task FetchAsync(HttpClient client, string target, long done, long total,
        IProgress<double>? progress, CancellationToken ct)
    {
        var staging = target + StagingSuffix;
        if (new FileInfo(staging).LinkTarget is not null)
            throw new IOException("The temporary model file cannot be a symbolic link.");
        var offset = File.Exists(staging) ? new FileInfo(staging).Length : 0;
        if (offset >= Bytes)
        {
            if (await IsValidAsync(staging, ct).ConfigureAwait(false))
            {
                ct.ThrowIfCancellationRequested();
                File.Move(staging, target, overwrite: true);
                return;
            }
            offset = 0;
        }

        using var checksum = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[256 * 1024];
        if (offset > 0)
        {
            progress?.Report((double)(done + offset) / total);
            await using var prefix = OpenSequential(staging);
            if (prefix.Length != offset) throw new IOException("The staged length changed.");
            int read;
            while ((read = await prefix.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                checksum.AppendData(buffer, 0, read);
        }

        using var request = new HttpRequestMessage(HttpMethod.Get,
            $"https://huggingface.co/{Repository}/resolve/{Revision}/{Name}");
        request.Headers.AcceptEncoding.ParseAdd("identity");
        if (offset > 0) request.Headers.Range = new RangeHeaderValue(offset, null);
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct)
            .ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentEncoding.Any(v => !v.Equals("identity", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("A byte range requires an uncompressed file.");
        if (response.StatusCode == HttpStatusCode.OK)
        {
            if (offset > 0)
            {
                _ = checksum.GetHashAndReset();
                offset = 0;
                progress?.Report((double)done / total);
            }
        }
        else if (response.StatusCode != HttpStatusCode.PartialContent ||
                 response.Content.Headers.ContentRange is not { } range ||
                 range.From != offset || range.Length != Bytes || range.To != Bytes - 1)
            throw new InvalidDataException("Unexpected file range.");
        if (response.Content.Headers.ContentLength is { } length && length != Bytes - offset)
            throw new InvalidDataException("Unexpected file length.");

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromMinutes(2));
        await using var input = await response.Content.ReadAsStreamAsync(deadline.Token).ConfigureAwait(false);
        await using (var output = new FileStream(staging, offset == 0 ? FileMode.Create : FileMode.Append,
            FileAccess.Write, FileShare.None, 128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan))
        {
            if (output.Length != offset) throw new IOException("The staged length changed.");
            var reset = System.Diagnostics.Stopwatch.StartNew();
            long reported = offset;
            while (true)
            {
                var count = await input.ReadAsync(buffer, deadline.Token).ConfigureAwait(false);
                if (count == 0) break;
                if (reset.ElapsedMilliseconds > 1000)
                {
                    deadline.CancelAfter(TimeSpan.FromMinutes(2));
                    reset.Restart();
                }
                offset += count;
                if (offset > Bytes) throw new InvalidDataException("File exceeds expected size.");
                checksum.AppendData(buffer, 0, count);
                await output.WriteAsync(buffer.AsMemory(0, count), deadline.Token).ConfigureAwait(false);
                if (offset >= Bytes || offset - reported < 1024 * 1024) continue;
                reported = offset;
                progress?.Report((double)(done + offset) / total);
            }
        }

        if (offset != Bytes || Convert.ToHexStringLower(checksum.GetHashAndReset()) != Sha256)
        {
            if (offset >= Bytes) File.Delete(staging);
            throw new InvalidDataException($"Incomplete or invalid {Name}.");
        }
        ct.ThrowIfCancellationRequested();
        File.Move(staging, target, overwrite: true);
    }
}
