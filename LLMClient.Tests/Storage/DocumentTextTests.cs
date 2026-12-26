using System.Text;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using LLMClient.Services;
using NUnit.Framework;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;

namespace LLMClient.Tests.Storage;

[TestFixture]
public sealed class DocumentTextTests
{
    [Test]
    public async Task WordTablesTabsAndLineBreaksSurviveANonSeekablePickerStream()
    {
        using var bytes = new MemoryStream();
        using (var doc = WordprocessingDocument.Create(bytes, WordprocessingDocumentType.Document))
        {
            var main = doc.AddMainDocumentPart();
            main.Document = new Document(new Body(
                new Paragraph(new Run(new Text("Trasa"), new TabChar(), new Text("12"), new Break(), new Text("Łódź"))),
                new Table(new TableRow(new TableCell(new Paragraph(new Run(new Text("Gdańsk")))))),
                new Paragraph(new Run(new Text("Koniec")))));
            main.Document.Save();
        }
        using var file = new PickerStream(bytes.ToArray());
        var result = await DocumentText.ReadAsync("plan.DOCX", file);
        Assert.That(result, Is.EqualTo("Trasa\t12\nŁódź\nGdańsk\nKoniec"));
        Assert.That(file.CanRead, Is.True);
    }

    [Test]
    public async Task TextLayerOnBothPdfPagesRemainsInOrder()
    {
        using var builder = new PdfDocumentBuilder();
        var font = builder.AddStandard14Font(Standard14Font.Helvetica);
        builder.AddPage(300, 240).AddText("Start", 12, new PdfPoint(30, 190), font);
        builder.AddPage(300, 240).AddText("Finish", 12, new PdfPoint(30, 190), font);
        using var file = new PickerStream(builder.Build());
        var result = await DocumentText.ReadAsync("plan.pdf", file);
        Assert.That(result.Trim(), Is.EqualTo("Start\n\nFinish"));
    }

    [TestCase("md")]
    [TestCase("txt")]
    [TestCase("csv")]
    public async Task FilesKeepWhitespaceAndUnicodeSoExcerptsMatch(string extension)
    {
        const string original = "  Łódź   2\r\n\t„Trasa”\n\n\n";
        using var bytes = new PickerStream(Encoding.UTF8.GetBytes(original));
        Assert.That(await DocumentText.ReadAsync("plan." + extension, bytes), Is.EqualTo(original));
    }

    [Test]
    public async Task OlderPolishCsvRequiresAnExplicitEncodingChoice()
    {
        const string input = "miasto,Łódź\r\n";
        var data = CodePagesEncodingProvider.Instance.GetEncoding(1250)!.GetBytes(input);
        using var first = new PickerStream(data);
        Assert.CatchAsync<DecoderFallbackException>(async () => await DocumentText.ReadAsync("plan.csv", first));
        using var next = new PickerStream(data);
        Assert.That(await DocumentText.ReadAsync("plan.csv", next, windows1250: true), Is.EqualTo(input));
    }

    [Test]
    public async Task CellsOnOneLineAreDistinctAndNonbreakingHyphensRemainVisible()
    {
        using var bytes = new MemoryStream();
        using (var doc = WordprocessingDocument.Create(bytes, WordprocessingDocumentType.Document))
        {
            var main = doc.AddMainDocumentPart();
            main.Document = new Document(new Body(new Table(
                new TableRow(
                    new TableCell(new Paragraph(new Run(new Text("u"), new NoBreakHyphen(), new Text("turn")))),
                    new TableCell(new Paragraph(new Run(new Text("v"))))),
                new TableRow(new TableCell(new Paragraph(new Run(new Text("row"))))))));
            main.Document.Save();
        }
        using var file = new PickerStream(bytes.ToArray());
        var result = await DocumentText.ReadAsync("table.docx", file);
        Assert.That(result, Is.EqualTo("u\u2011turn\tv\nrow"));
    }

    [Test]
    public void UnsupportedOrCancelledImportsStopBeforeReading()
    {
        using var file = new MemoryStream([1, 2, 3]);
        Assert.ThrowsAsync<NotSupportedException>(async () => await DocumentText.ReadAsync("photo.png", file));
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        Assert.CatchAsync<OperationCanceledException>(async () => await DocumentText.ReadAsync("plan.docx", file, stop.Token));
        Assert.That(file.Position, Is.Zero);
    }

    private sealed class PickerStream(byte[] content) : MemoryStream(content, false)
    {
        public override bool CanSeek => false;
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }
    }
}
