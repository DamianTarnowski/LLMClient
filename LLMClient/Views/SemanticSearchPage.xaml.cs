using LLMClient.ViewModels;
using LLMClient.Services;
using Microsoft.Extensions.DependencyInjection;

namespace LLMClient.Views;

public partial class SemanticSearchPage : ContentPage
{
    public SemanticSearchPage()
    {
        InitializeComponent();
    }

    public SemanticSearchPage(SemanticSearchViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = viewModel;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();

        if (BindingContext == null)
        {
            var services = Application.Current?.Handler?.MauiContext?.Services;
            var resolvedVm = services?.GetService<SemanticSearchViewModel>();
            if (resolvedVm != null)
            {
                BindingContext = resolvedVm;
            }
        }

        if (BindingContext is SemanticSearchViewModel vm)
        {
            SelectTab(vm.SelectedSearchMode);
            await vm.OnAppearingAsync();
        }
    }

    protected override void OnDisappearing()
    {
        if (BindingContext is SemanticSearchViewModel vm) vm.Stop();
        base.OnDisappearing();
    }

    private void CancelWork(object? sender, EventArgs e)
    {
        if (BindingContext is SemanticSearchViewModel vm) vm.Stop();
    }

    private void SelectTab(SearchMode mode)
    {
        if (Application.Current is not { } app) return;
        var active = (Style)app.Resources["PanelAction"];
        var idle = (Style)app.Resources["PanelQuiet"];
        TextTab.Style = mode == SearchMode.Text ? active : idle;
        HybridTab.Style = mode == SearchMode.Hybrid ? active : idle;
        VectorTab.Style = mode == SearchMode.Vector ? active : idle;
    }

    private void OnTextModeClicked(object? sender, EventArgs e)
    {
        if (BindingContext is SemanticSearchViewModel vm)
        {
            vm.SelectedSearchMode = SearchMode.Text;
            SelectTab(vm.SelectedSearchMode);
        }
    }

    private void OnHybridModeClicked(object? sender, EventArgs e)
    {
        if (BindingContext is SemanticSearchViewModel vm)
        {
            vm.SelectedSearchMode = SearchMode.Hybrid;
            SelectTab(vm.SelectedSearchMode);
        }
    }

    private void OnVectorModeClicked(object? sender, EventArgs e)
    {
        if (BindingContext is SemanticSearchViewModel vm)
        {
            vm.SelectedSearchMode = SearchMode.Vector;
            SelectTab(vm.SelectedSearchMode);
        }
    }

    private void SearchClicked(object? sender, EventArgs e) => Query.Unfocus();

    private async void ShowMessage(object? sender, EventArgs e)
    {
        if (BindingContext is SemanticSearchViewModel vm && sender is Button { BindingContext: SemanticSearchResult result })
            await vm.OpenAsync(result);
    }

    private async void GoBack(object? sender, EventArgs e)
    {
        if (BindingContext is SemanticSearchViewModel vm) await vm.OpenAsync();
    }

    protected override bool OnBackButtonPressed()
    {
        GoBack(this, EventArgs.Empty);
        return true;
    }
}