using LLMClient.Core.Persistence;
using LLMClient.Services;
using LLMClient.ViewModels;

namespace LLMClient.Views;

public partial class SourceCheckPage : ContentPage, IQueryAttributable
{
    private readonly SourceCheckViewModel _vm;
    private ReplyReference? _reference;
    private bool _visible;
    private Shell? _shell;
    private bool _opening;
    private bool _requested;
    private bool _leaving;

    public SourceCheckPage(DatabaseService database, IRagService library, ILocalizationService language)
    {
        InitializeComponent();
        BindingContext = _vm = new SourceCheckViewModel(database, library, language);
    }

    public void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        if (_reference.HasValue || !query.TryGetValue(nameof(ReplyReference), out var value) ||
            value is not ReplyReference reference) return;
        _reference = reference;
        RequestOpen();
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        _visible = true;
        if (_shell is null && Shell.Current is { } shell)
        {
            _shell = shell;
            shell.Navigating += HandleNavigation;
        }
        RequestOpen();
    }

    private void HandleNavigation(object? sender, ShellNavigatingEventArgs e)
    {
        if (!_visible || !e.CanCancel || _shell?.CurrentPage != this) return;
        if (_vm.Saving) e.Cancel();
        else if (_vm.Editing && e.Source is ShellNavigationSource.Pop or ShellNavigationSource.PopToRoot)
        {
            e.Cancel();
            CancelNote(sender, EventArgs.Empty);
        }
    }

    private void Retry(object? sender, EventArgs e) => RequestOpen();

    // Shell may supply the object parameter before or after OnAppearing.
    // If a second appearance races a cancelled read, retry once it settles.
    private async void RequestOpen()
    {
        if (!_visible || _vm.HasReply || _reference is not { } target) return;
        _requested = true;
        if (_opening) return;
        _opening = true;
        try
        {
            while (_requested && _visible && !_vm.HasReply)
            {
                _requested = false;
                await _vm.OpenAsync(target);
            }
        }
        finally { _opening = false; }
    }

    protected override void OnDisappearing()
    {
        _visible = false;
        if (_shell is not null) _shell.Navigating -= HandleNavigation;
        _shell = null;
        _vm.Stop();
        base.OnDisappearing();
    }

    private async void Search(object? sender, EventArgs e)
    {
        if (!_visible || _vm.Busy) return;
        try
        {
            if (Find.Handler is not null) await Find.HideSoftInputAsync(CancellationToken.None);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Keyboard unavailable ({ex.GetType().Name}).");
        }
        if (!_visible || _vm.Editing) return;
        Find.Unfocus();
        await _vm.SearchAsync();
    }

    private void StartNote(object? sender, EventArgs e)
    {
        if (_vm.Busy) return;
        Find.Unfocus();
        _vm.Edit(true);
        Dispatcher.Dispatch(() => { if (_visible && _vm.Editing) DocName.Focus(); });
    }

    private void CancelNote(object? sender, EventArgs e)
    {
        DocName.Unfocus();
        Body.Unfocus();
        _vm.Edit(false);
    }

    private async void SaveNote(object? sender, EventArgs e)
    {
        DocName.Unfocus();
        Body.Unfocus();
        await _vm.SaveAsync();
    }

    private async void Expand(object? sender, EventArgs e)
    {
        if (sender is Button { BindingContext: SourcePassage passage })
            await _vm.ExpandAsync(passage);
    }

    private void Collapse(object? sender, EventArgs e)
    {
        if (!_vm.Busy && sender is Button { BindingContext: SourcePassage passage }) passage.Collapse();
    }

    private void Stop(object? sender, EventArgs e) => _vm.Stop();

    private async void GoBack(object? sender, EventArgs e)
    {
        if (_leaving || _vm.Saving) return;
        if (_vm.Editing)
        {
            CancelNote(sender, e);
            return;
        }
        if (Shell.Current is not { } shell) return;
        _leaving = true;
        try { await shell.GoToAsync(".."); }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Unable to leave sources ({ex.GetType().Name}).");
        }
        finally { _leaving = false; }
    }

    protected override bool OnBackButtonPressed()
    {
        GoBack(this, EventArgs.Empty);
        return true;
    }
}
