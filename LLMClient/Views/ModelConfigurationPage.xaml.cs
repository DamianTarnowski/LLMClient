using LLMClient.ViewModels;

namespace LLMClient.Views;

public partial class ModelConfigurationPage : ContentPage
{
    private readonly ModelConfigurationViewModel _vm;
    private bool _leaving;

    public ModelConfigurationPage(ModelConfigurationViewModel viewModel)
    {
        _vm = viewModel;
        InitializeComponent();
        BindingContext = viewModel;
        viewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ModelConfigurationViewModel.IsEditing))
            {
                UpdatePanels();
                if (viewModel.IsEditing) ResetScroll();
            }
            if (e.PropertyName == nameof(ModelConfigurationViewModel.StatusMessage) && viewModel.FeedbackVisible)
                SemanticScreenReader.Default.Announce(viewModel.StatusMessage);
        };
    }

    private async void ResetScroll()
    {
        try { await EditorScroll.ScrollToAsync(0, 0, false); }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Scroll reset unavailable ({ex.GetType().Name}).");
        }
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        _leaving = false;
        UpdatePanels();
        await _vm.OpenAsync();
    }

    protected override void OnSizeAllocated(double width, double height)
    {
        base.OnSizeAllocated(width, height);
        if (Panels is not null) UpdatePanels();
    }

    private void UpdatePanels()
    {
        var both = Width >= 760 && _vm.IsEditing;
        Panels.ColumnDefinitions[0].Width = new GridLength(both ? 2 : 1, GridUnitType.Star);
        Panels.ColumnDefinitions[1].Width = both ? new GridLength(3, GridUnitType.Star) : new GridLength(0);
        Panels.ColumnSpacing = both ? 16 : 0;
        Grid.SetColumn(EditPanel, both ? 1 : 0);
        ListPanel.IsVisible = !_vm.IsEditing || both;
        EditPanel.IsVisible = _vm.IsEditing;
    }

    private void SelectProfile(object? sender, EventArgs e)
    {
        if (sender is Button { BindingContext: AiModel row }) _vm.BeginEdit(row);
    }

    private void ProfileTapped(object? sender, TappedEventArgs e)
    {
        if (sender is Grid { BindingContext: AiModel row }) _vm.BeginEdit(row);
    }

    private async void Retry(object? sender, EventArgs e) => await _vm.OpenAsync();
    private void CancelEdit(object? sender, EventArgs e) => _vm.CancelEdit();

    protected override bool OnBackButtonPressed()
    {
        if (_vm.Working) return true;
        if (!_vm.IsEditing) return base.OnBackButtonPressed();
        _vm.CancelEdit();
        return true;
    }

    private async void GoBack(object? sender, EventArgs e)
    {
        if (_leaving || _vm.Working || Shell.Current is not { } shell) return;
        if (_vm.IsEditing)
        {
            _vm.CancelEdit();
            return;
        }
        try
        {
            _leaving = true;
            await shell.GoToAsync("..");
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Profile navigation failed ({ex.GetType().Name}).");
            _leaving = false;
        }
    }
}
