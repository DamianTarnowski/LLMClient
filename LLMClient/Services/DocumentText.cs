using System.Text;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;

namespace LLMClient.Services;

/// <summary>Read the selected file through its provider stream. Preserve
/// paragraph and cell boundaries, code indentation and literal punctuation.</summary>
public static class DocumentText
{
    public static async Task<string> ReadAsync(string name, Stream input, CancellationToken ct = default,
        bool windows1250 = false)
    {
        ct.ThrowIfCancellationRequested();
        var extension = Path.GetExtension(name).ToLowerInvariant();
        if (extension is ".txt" or ".md" or ".markdown" or ".csv" or ".json" or ".xml" or ".html" or ".htm")
        {
            Encoding encoding = windows1250
                ? CodePagesEncodingProvider.Instance.GetEncoding(1250, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback)
                    ?? throw new NotSupportedException("Windows-1250 is unavailable.")
                : new UTF8Encoding(false, true);
            using var reader = new StreamReader(input, encoding,
                detectEncodingFromByteOrderMarks: true, leaveOpen: true);
            return await reader.ReadToEndAsync(ct).ConfigureAwait(false);
        }
        if (extension is not (".pdf" or ".docx")) throw new NotSupportedException("Unsupported file format.");

        // Mobile document providers may return a pipe with no FilePath or Seek.
        // Do not buffer the entire binary on the managed heap.
        await using var local = input.CanSeek ? null : new FileStream(
            Path.Combine(Path.GetTempPath(), Path.GetRandomFileName()),
            FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 81920,
            FileOptions.Asynchronous | FileOptions.DeleteOnClose);
        if (local is not null) await input.CopyToAsync(local, ct).ConfigureAwait(false);
        var source = local ?? input;
        source.Position = 0;
        return await Task.Run(() => extension == ".pdf" ? Pdf(source, ct) : Word(source, ct), ct)
            .ConfigureAwait(false);
    }

    private static string Pdf(Stream input, CancellationToken ct)
    {
        using var pdf = PdfDocument.Open(input);
        var text = new StringBuilder();
        foreach (var page in pdf.GetPages())
        {
            ct.ThrowIfCancellationRequested();
            if (text.Length != 0) text.Append("\n\n");
            text.Append(ContentOrderTextExtractor.GetText(page));
        }
        return text.ToString();
    }

    private static string Word(Stream input, CancellationToken ct)
    {
        var settings = new OpenSettings
        {
            MarkupCompatibilityProcessSettings = new MarkupCompatibilityProcessSettings(
                MarkupCompatibilityProcessMode.ProcessAllParts, DocumentFormat.OpenXml.FileFormatVersions.Office2019)
        };
        using var package = WordprocessingDocument.Open(input, false, settings);
        var text = new StringBuilder();
        if (package.MainDocumentPart?.Document?.Body is not { } body) return "";
        TableRow? previousRow = null;
        TableCell? previousCell = null;
        foreach (var paragraph in body.Descendants<Paragraph>())
        {
            ct.ThrowIfCancellationRequested();
            var row = paragraph.Ancestors<TableRow>().FirstOrDefault();
            var cell = paragraph.Ancestors<TableCell>().FirstOrDefault();
            if (previousCell is not null && row == previousRow && cell != previousCell) text.Append('\t');
            else if (text.Length != 0) text.Append('\n');
            previousRow = row;
            previousCell = cell;
            foreach (var part in paragraph.Descendants())
            {
                if (part.Ancestors<Paragraph>().FirstOrDefault() != paragraph) continue;
                switch (part)
                {
                    case Text literal: text.Append(literal.Text); break;
                    case Break or CarriageReturn: text.Append('\n'); break;
                    case TabChar: text.Append('\t'); break;
                    case NoBreakHyphen: text.Append('\u2011'); break;
                }
            }
        }
        return text.ToString();
    }
}
