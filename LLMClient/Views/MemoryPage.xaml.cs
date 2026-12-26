using LLMClient.ViewModels;

namespace LLMClient.Views;

public partial class MemoryPage : ContentPage
{
    private MemoryPageViewModel? _viewModel;
    public MemoryPage() => InitializeComponent();

    public MemoryPage(MemoryPageViewModel viewModel) : this()
    {
        _viewModel = viewModel;
        BindingContext = viewModel;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        if (_viewModel is null)
        {
            _viewModel = Handler?.MauiContext?.Services.GetService<MemoryPageViewModel>();
            BindingContext = _viewModel;
        }
        if (_viewModel is not null) await _viewModel.InitializeAsync();
    }

    private void Edit(object? sender, EventArgs e)
    {
        if (sender is Button { BindingContext: Memory note }) _viewModel?.Edit(note);
    }

    private async void Remove(object? sender, EventArgs e)
    {
        if (_viewModel is not null && sender is Button { BindingContext: Memory note })
            await _viewModel.DeleteAsync(note);
    }

    private async void Apply(object? sender, EventArgs e)
    {
        if (_viewModel is not null && sender is Button { BindingContext: ReviewItem change })
            await _viewModel.ResolveAsync(change, false);
    }

    private async void Dismiss(object? sender, EventArgs e)
    {
        if (_viewModel is not null && sender is Button { BindingContext: ReviewItem change })
            await _viewModel.ResolveAsync(change, true);
    }

    protected override bool OnBackButtonPressed()
    {
        GoBack(this, EventArgs.Empty);
        return true;
    }

    private async void GoBack(object? sender, EventArgs e)
    {
        if (_viewModel is { Busy: true }) return;
        if (_viewModel is { EditorVisible: true } editor)
        {
            editor.CancelCommand.Execute(null);
            return;
        }
        if (_viewModel is { ShowAutomation: true } changes)
        {
            changes.ShowChangesCommand.Execute(null);
            return;
        }
        try { await Shell.Current.GoToAsync("//MainPage"); }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Memory navigation failed ({ex.GetType().Name}).");
        }
    }
}
