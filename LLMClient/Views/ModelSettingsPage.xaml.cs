using LLMClient.ViewModels;

namespace LLMClient.Views;

public partial class ModelSettingsPage : ContentPage
{
    public ModelSettingsPage() => InitializeComponent();

    public ModelSettingsPage(ModelSettingsViewModel viewModel) : this() => BindingContext = viewModel;

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        BindingContext ??= Handler?.MauiContext?.Services.GetService<ModelSettingsViewModel>();
        if (BindingContext is ModelSettingsViewModel vm) await vm.OpenAsync();
    }

    protected override void OnDisappearing()
    {
        if (BindingContext is ModelSettingsViewModel vm) vm.Stop();
        base.OnDisappearing();
    }

    protected override bool OnBackButtonPressed()
    {
        GoBack(this, EventArgs.Empty);
        return true;
    }

    private async void GoBack(object? sender, EventArgs e)
    {
        if (BindingContext is ModelSettingsViewModel { Busy: true } vm)
        {
            vm.Stop();
            return;
        }
        try { await Shell.Current.GoToAsync("//MainPage"); }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Settings navigation failed ({ex.GetType().Name}).");
        }
    }
}
