using LLMClient.ViewModels;

namespace LLMClient.Views;

public partial class RagDocumentsPage : ContentPage
{
    public RagDocumentsPage() => InitializeComponent();

    public RagDocumentsPage(RagViewModel viewModel) : this() => BindingContext = viewModel;

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        BindingContext ??= Handler?.MauiContext?.Services.GetService<RagViewModel>();
        if (BindingContext is RagViewModel vm) await vm.OpenAsync();
    }

    protected override void OnDisappearing()
    {
        if (BindingContext is RagViewModel { CanCancel: true } vm) vm.StopCommand.Execute(null);
        base.OnDisappearing();
    }

    private void Search(object? sender, EventArgs e) => Find.Unfocus();

    private async void Remove(object? sender, EventArgs e)
    {
        if (BindingContext is RagViewModel vm && sender is Button { BindingContext: RagDocument document })
            await vm.DeleteAsync(document);
    }

    protected override bool OnBackButtonPressed()
    {
        GoBack(this, EventArgs.Empty);
        return true;
    }

    private async void GoBack(object? sender, EventArgs e)
    {
        if (BindingContext is RagViewModel vm)
        {
            if (vm.Busy)
            {
                if (vm.CanCancel) vm.StopCommand.Execute(null);
                return;
            }
            if (vm.Editing) { vm.CancelEdit(); return; }
        }
        try { await Shell.Current.GoToAsync("//MainPage"); }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Document navigation failed ({ex.GetType().Name}).");
        }
    }
}
