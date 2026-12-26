using System.Linq;
using LLMClient.Core.Persistence;
using LLMClient.ViewModels;
using LLMClient.Services;
using CommunityToolkit.Mvvm.Messaging;
using LLMClient.Messaging;
using Microsoft.Extensions.DependencyInjection;

namespace LLMClient;

public partial class MainPage : ContentPage
{
    private bool _initialized;

    public MainPage()
    {
        InitializeComponent();
    }

    public MainPage(MainPageViewModel viewModel, LocalModelStatusViewModel localModelStatusViewModel)
    {
        InitializeComponent();
        InitializePage(viewModel, localModelStatusViewModel);
        _initialized = true;
    }

    private void InitializePage(MainPageViewModel viewModel, LocalModelStatusViewModel localModelStatusViewModel)
    {
        BindingContext = viewModel;
        
        // Set up LocalModelStatusView
        LocalModelStatus.BindingContext = localModelStatusViewModel;

        ToolsLocalStatus.BindingContext = localModelStatusViewModel;
        _modelStatus = localModelStatusViewModel;
    }

    private LocalModelStatusViewModel? _modelStatus;
    private bool _wide;
    private bool _opened;
    private bool _navigating;
    private int _scroll;

    private bool _visible;
    private bool _opening;
    private bool _ready;

    protected override void OnAppearing()
    {
        base.OnAppearing();
        if (!_visible)
        {
            _visible = true;
            WeakReferenceMessenger.Default.Register<ScrollToBottomMessage>(this, (recipient, _) =>
                ((MainPage)recipient).ScrollToBottom());
            WeakReferenceMessenger.Default.Register<ScrollToMessageMessage>(this, (recipient, message) =>
                ((MainPage)recipient).ScrollToMessage(message.Value));
        }
        _ = OpenPageAsync();
    }

    private async void RetryStartup_Clicked(object? sender, EventArgs e) => await OpenPageAsync();

    private async Task OpenPageAsync()
    {
        if (_opening) return;
        _opening = true;
        try
        {
            if (!_initialized)
            {
                var services = Handler?.MauiContext?.Services ?? Application.Current?.Handler?.MauiContext?.Services
                    ?? throw new InvalidOperationException("The view is not attached to an application.");
                InitializePage(services.GetRequiredService<MainPageViewModel>(),
                    services.GetRequiredService<LocalModelStatusViewModel>());
                _initialized = true;
            }

            if (!_ready)
            {
                StartupFailure.IsVisible = false;
                StartupLoading.IsVisible = true;
                StartupSpinner.IsRunning = true;
                await ((MainPageViewModel)BindingContext).InitializeAsync();
                _ready = true;
            }

            MainGrid.IsVisible = true;
            StartupPanel.IsVisible = false;
            if (!_visible) return;
            ((MainPageViewModel)BindingContext).RefreshPreferences();
            if (_modelStatus is not null) await _modelStatus.RefreshModelInfoAsync();
            ApplyLayout();
            if (((MainPageViewModel)BindingContext).FocusedHit is { } target)
                ScrollToMessage(target);
            else ScrollToBottom();
        }
        catch (Exception error)
        {
            // Keep the database in place. A later retry can reopen it after
            // the operating system makes its local settings available.
            System.Diagnostics.Debug.WriteLine($"Startup failed ({error.GetType().Name}).");
            MainGrid.IsVisible = false;
            StartupPanel.IsVisible = true;
            StartupLoading.IsVisible = false;
            StartupFailure.IsVisible = true;
        }
        finally
        {
            StartupSpinner.IsRunning = false;
            _opening = false;
        }
    }

    protected override void OnDisappearing()
    {
        _visible = false;
        base.OnDisappearing();
        WeakReferenceMessenger.Default.Unregister<ScrollToBottomMessage>(this);
        WeakReferenceMessenger.Default.Unregister<ScrollToMessageMessage>(this);
    }

    protected override void OnSizeAllocated(double width, double height)
    {
        base.OnSizeAllocated(width, height);
        if (width > 0 && Drawer is not null) ApplyLayout();
    }

    private void StopReply(object? sender, EventArgs e)
    {
        if (BindingContext is MainPageViewModel vm) vm.StopReply();
    }

    private void ApplyLayout()
    {
        _wide = Width >= 760;
        if (_wide) _opened = false;
        SidebarColumn.Width = new GridLength(_wide ? Math.Clamp(Width * .3, 304, 350) : 0);
        Menu.IsVisible = CloseDrawer.IsVisible = !_wide;
        Grid.SetColumnSpan(Drawer, _wide ? 1 : 2);
        Drawer.IsVisible = _wide || _opened;
        Workspace.IsVisible = _wide || !_opened;
    }

    private void OpenDrawer(object? sender, EventArgs e) => DisplayTab(false);
    private void ShowTools(object? sender, EventArgs e) => DisplayTab(true);
    private void ShowHistory(object? sender, EventArgs e) => DisplayTab(false);

    private void DisplayTab(bool tools)
    {
        MessageEntry.Unfocus();
        _opened = true;
        HistoryView.IsVisible = !tools;
        ToolsView.IsVisible = tools;
        HistoryTab.Style = (Style)Resources[tools ? "Quiet" : "Action"];
        ToolsTab.Style = (Style)Resources[tools ? "Action" : "Quiet"];
        ApplyLayout();
    }

    private void DismissDrawer(object? sender, EventArgs e)
    {
        _opened = false;
        ApplyLayout();
    }

    protected override bool OnBackButtonPressed()
    {
        if (!_opened) return base.OnBackButtonPressed();
        DismissDrawer(null, EventArgs.Empty);
        return true;
    }

    private void ChooseConversation(object? sender, EventArgs e)
    {
        if (sender is not Button { BindingContext: Conversation thread } ||
            BindingContext is not MainPageViewModel vm) return;
        DismissDrawer(sender, e);
        vm.SelectConversationCommand.Execute(thread);
    }

    private async void LanguageClicked(object? sender, EventArgs e)
    {
        if (_navigating || BindingContext is not MainPageViewModel vm) return;
        _navigating = true;
        try
        {
            string[] names = [.. vm.AvailableLanguages.Select(l => l.NativeName)];
            var selected = await DisplayActionSheetAsync(vm.L["SelectLanguage"], vm.L["Cancel"], null, names);
            if (vm.AvailableLanguages.FirstOrDefault(l => l.NativeName == selected) is { } language)
                vm.SelectedLanguage = language;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Language selection failed ({ex.GetType().Name}).");
            await DisplayAlertAsync(vm.L["Error"], vm.L["PageUnavailable"], "OK");
        }
        finally { _navigating = false; }
    }

    private async void OpenLab(object? sender, EventArgs e) => await NavigateAsync(nameof(Views.TokenLabPage));
    private async void ShowHelp(object? sender, EventArgs e) => await NavigateAsync(nameof(Views.HelpPage));

    private async void CheckSources(object? sender, EventArgs e)
    {
        if (_navigating || sender is not Button { BindingContext: Message { CanCheckSources: true } reply } ||
            BindingContext is not MainPageViewModel { CanBrowse: true, SelectedConversation: { } thread } vm ||
            thread.Id != reply.ConversationId || !thread.Messages.Contains(reply)) return;

        vm.FocusedHit = reply;
        await NavigateAsync(nameof(Views.SourceCheckPage), new ShellNavigationQueryParameters
        {
            [nameof(ReplyReference)] = new ReplyReference(thread.Id, reply.Id)
        });
    }

    private async Task NavigateAsync(string route, ShellNavigationQueryParameters? parameters = null)
    {
        if (_navigating || Shell.Current is not { } shell || BindingContext is not MainPageViewModel vm) return;
        _navigating = true;
        DismissDrawer(null, EventArgs.Empty);
        try
        {
            if (parameters is null) await shell.GoToAsync(route);
            else await shell.GoToAsync(route, parameters);
        }
        catch (Exception ex)
        {
            if (parameters is not null) vm.FocusedHit = null;
            System.Diagnostics.Debug.WriteLine($"Navigation failed ({ex.GetType().Name}).");
            await DisplayAlertAsync(vm.L["Error"], vm.L["PageUnavailable"], "OK");
        }
        finally { _navigating = false; }
    }

    private void ScrollToBottom()
    {
        if (BindingContext is MainPageViewModel vm && vm.FilteredMessages.LastOrDefault() is { } last)
            ScrollToMessage(last, ScrollToPosition.End);
    }

    private void ScrollToMessage(object message, ScrollToPosition position = ScrollToPosition.Center)
    {
        var request = ++_scroll;
        Dispatcher.Dispatch(() =>
        {
            if (!_visible || request != _scroll || message is not Message item ||
                BindingContext is not MainPageViewModel vm || !vm.FilteredMessages.Contains(item)) return;
            try
            {
                MessagesCollectionView.ScrollTo(item, position: position, animate: false);
                if (ReferenceEquals(vm.FocusedHit, item)) vm.FocusedHit = null;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Message scroll unavailable ({ex.GetType().Name}).");
            }
        });
    }
}
