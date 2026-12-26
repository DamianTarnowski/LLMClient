using LLMClient.ViewModels;

namespace LLMClient.Views;

public partial class LocalModelStatusView : ContentView
{
    public bool ShowSelector
    {
        get => ChooseButton.IsVisible;
        set
        {
            ChooseButton.IsVisible = value;
            Actions.ColumnDefinitions[0].Width = value ? GridLength.Star : new GridLength(0);
            Actions.ColumnSpacing = value ? 10 : 0;
        }
    }

    public LocalModelStatusView()
    {
        InitializeComponent();
    }
    
    public LocalModelStatusView(LocalModelStatusViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = viewModel;
    }
}