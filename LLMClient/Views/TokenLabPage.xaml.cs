using System.Globalization;
using System.Text;
using LLMClient.Services;

namespace LLMClient.Views;

public partial class TokenLabPage : ContentPage
{
    private static readonly string[] Examples = ["Zażółć gęślą jaźń.", "Ala ma kota.", "Łódź i Gdańsk"];
    private static readonly (string Fill, string Ink)[] Palette =
    [
        ("#E2DEFF", "#35258F"), ("#CDEEE6", "#075948"), ("#FFE8C5", "#80450A"),
        ("#FDDCE7", "#872749"), ("#D8E9FF", "#194B82")
    ];

    private const int PageSize = 24;
    private readonly ILocalizationService _language;
    private TokenLab? _session;
    private CancellationTokenSource? _active;
    private InspectedText? _report;
    private string _source = string.Empty;
    private int _exampleIndex;
    private int _selected;
    private SourceCharacters _characters = new("");
    private bool _busy;
    private bool _leaving;

    public TokenLabPage(ILocalizationService language)
    {
        InitializeComponent();
        _language = language;
        SourceText.Text = Examples[0];
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        if (_session is not null) return;
        _busy = _leaving = false;
        SourceText.IsEnabled = Example.IsEnabled = true;
        Working.IsRunning = Working.IsVisible = false;
        _session = new TokenLab();
        _active = new CancellationTokenSource();
        _ = InspectAsync();
    }

    protected override async void OnDisappearing()
    {
        base.OnDisappearing();
        var session = _session;
        _session = null;
        _active?.Cancel();
        _active?.Dispose();
        _active = null;
        try
        {
            if (session is not null) await session.DisposeAsync();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Token lab cleanup failed ({ex.GetType().Name}).");
        }
    }

    private async void GoBack(object? sender, EventArgs e)
    {
        if (_leaving || _active is null || Shell.Current is not { } shell) return;
        _leaving = true;
        try { await shell.GoToAsync(".."); }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Token lab navigation failed ({ex.GetType().Name}).");
            _leaving = false;
        }
    }

    private void SourceChanged(object? sender, TextChangedEventArgs e)
    {
        if (_active is null) return;
        Results.IsVisible = false;
        Error.IsVisible = false;
        Submit.IsEnabled = !_busy && !string.IsNullOrWhiteSpace(e.NewTextValue);
        _report = null;
    }

    private async void UseExample(object? sender, EventArgs e)
    {
        if (_busy || _active is null) return;
        _exampleIndex = (_exampleIndex + 1) % Examples.Length;
        SourceText.Text = Examples[_exampleIndex];
        await InspectAsync();
    }

    private async void Analyze(object? sender, EventArgs e) => await InspectAsync();

    private async Task InspectAsync()
    {
        if (_busy || _session is not { } session || _active is not { } active) return;
        var ct = active.Token;
        _busy = true;
        try
        {
            SourceText.Unfocus();
            var source = SourceText.Text ?? string.Empty;
            if (string.IsNullOrWhiteSpace(source))
            {
                Results.IsVisible = Error.IsVisible = false;
                return;
            }
            Submit.IsEnabled = Example.IsEnabled = SourceText.IsEnabled = false;
            Working.IsVisible = Working.IsRunning = true;
            Results.IsVisible = Error.IsVisible = false;
            var inspection = await session.InspectAsync(source, ct);
            if (ct.IsCancellationRequested || source != SourceText.Text) return;

            switch (inspection)
            {
                case InspectedText report:
                    ShowReport(source, report);
                    break;
                case InspectionRejected issue:
                    ShowError(issue.Resource);
                    break;
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Token inspection failed ({ex.GetType().Name}).");
            if (!ct.IsCancellationRequested) ShowError("TokenizerUnavailable");
        }
        finally
        {
            if (!ct.IsCancellationRequested)
            {
                Working.IsRunning = Working.IsVisible = false;
                _busy = false;
                SourceText.IsEnabled = Example.IsEnabled = true;
                Submit.IsEnabled = !string.IsNullOrWhiteSpace(SourceText.Text);
            }
        }
    }

    private void ShowError(string key)
    {
        Error.Text = _language[key];
        Error.IsVisible = true;
    }

    private void ShowReport(string source, InspectedText report)
    {
        if (report.Truncated || report.Parts.Count == 0)
        {
            ShowError("TokenInputUnsupported");
            return;
        }
        _report = report;
        _source = source;
        TokenCount.Text = report.Parts.Count.ToString(CultureInfo.CurrentCulture);
        _characters = new SourceCharacters(source);
        CharacterCount.Text = _characters.Count.ToString(CultureInfo.CurrentCulture);
        ByteCount.Text = Encoding.UTF8.GetByteCount(source).ToString(CultureInfo.CurrentCulture);
        var exact = string.Equals(report.Decoded, source, StringComparison.Ordinal);
        Match.Text = _language[exact ? "TokenExact" : "TokenDifferent"];
        Decoded.IsVisible = !exact;
        Decoded.Text = exact ? string.Empty : report.Decoded;
        _selected = Math.Max(0, report.Parts.ToList().FindIndex(part => !part.IsSpecial));
        Pieces.Children.Clear();
        AppendPieces();
        Select(_selected);
        Results.IsVisible = true;
    }

    private void AppendPieces()
    {
        if (_report is not { } report) return;
        var end = Math.Min(Pieces.Children.Count + PageSize, report.Parts.Count);
        for (var i = Pieces.Children.Count; i < end; i++)
        {
            var index = i;
            var part = report.Parts[i];
            var (fill, ink) = part.IsSpecial ? ("#E8EAF0", "#46516A") : Palette[i % Palette.Length];
            var button = new Button
            {
                Text = part.Piece, FontSize = 15, FontAttributes = FontAttributes.Bold,
                AutomationId = $"Piece{index}", MinimumHeightRequest = 46, MinimumWidthRequest = 46,
                MaximumWidthRequest = 220, Padding = new Thickness(11, 6), Margin = new Thickness(0, 0, 6, 6),
                BackgroundColor = Color.FromArgb(fill), TextColor = Color.FromArgb(ink),
                BorderColor = Colors.Transparent, BorderWidth = 2, CornerRadius = 12,
                LineBreakMode = LineBreakMode.TailTruncation
            };
            SemanticProperties.SetDescription(button, $"{part.Piece}, ID {part.Id}");
            FlexLayout.SetShrink(button, 0);
            button.Clicked += (_, _) => Select(index);
            Pieces.Add(button);
        }
        More.IsVisible = end < report.Parts.Count;
    }

    private void ShowMore(object? sender, EventArgs e) => AppendPieces();

    private void Select(int selected)
    {
        if (_report is not { } report || selected < 0 || selected >= report.Parts.Count) return;
        if (_selected < Pieces.Children.Count && Pieces.Children[_selected] is Button previous)
            previous.BorderColor = Colors.Transparent;
        _selected = selected;
        if (_selected < Pieces.Children.Count && Pieces.Children[_selected] is Button current)
            current.BorderColor = current.TextColor;

        var part = report.Parts[selected];
        var selection = _characters.Cover(part);
        var range = selection switch
        {
            null => _language["TokenBoundary"],
            { } span when span.First == span.Last => $"{_language["TokenRange"]} {span.First}",
            { } span => $"{_language["TokenRange"]} {span.First}–{span.Last}"
        };
        PartDetail.Text = $"ID {part.Id}   ·   {range}";

        var text = new FormattedString();
        if (selection is not { } highlight)
        {
            text.Spans.Add(new Span { Text = _source });
        }
        else
        {
            text.Spans.Add(new Span { Text = _source[..highlight.Start] });
            text.Spans.Add(new Span
            {
                Text = _source[highlight.Start..highlight.End], BackgroundColor = Color.FromArgb("#DAD4FF"),
                TextColor = Color.FromArgb("#261D6D"), FontAttributes = FontAttributes.Bold
            });
            text.Spans.Add(new Span { Text = _source[highlight.End..] });
        }
        Highlighted.FormattedText = text;
    }
}
