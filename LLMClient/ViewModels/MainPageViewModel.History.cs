using LLMClient.Messaging;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.Maui.ApplicationModel.DataTransfer;

namespace LLMClient.ViewModels;

public partial class MainPageViewModel
{
    private bool _changingThread;
    private (int Thread, int? Message)? _pendingLink;
    public Message? FocusedHit { get; set; }
    public bool CanBrowse => _loaded && !_refreshing && !IsSending && !_changingThread;
    public bool ChangingThread => _changingThread;

    private void SetChangingThread(bool value)
    {
        _changingThread = value;
        OnPropertyChanged(nameof(ChangingThread));
        OnPropertyChanged(nameof(CanBrowse));
        ((Command)SendMessageCommand).ChangeCanExecute();
    }

    private async Task LoadThreadsAsync()
    {
        Conversations = new(await _databaseService.History.ReadIndexAsync());
        OnPropertyChanged(nameof(IsConversationsEmpty));
        if (Conversations.Count == 0)
            await CreateNewConversationAsync();
        else
            await OpenThreadAsync(Conversations[0]);
    }

    private async Task OpenThreadAsync(Conversation thread, int? messageId = null)
    {
        if (!Conversations.Contains(thread)) return;
        FocusedHit = null;
        if (!ReferenceEquals(thread, SelectedConversation))
        {
            // Complete the read before changing the selection. A failed
            // lookup leaves both the previous timeline and draft intact.
            var messages = await _databaseService.History.ReadTimelineAsync(thread.Id);
            thread.Messages = new(messages);
            SelectThread(thread);
        }

        if (!string.IsNullOrEmpty(SearchTerm))
        {
            ClearSearch();
            UpdateFilteredMessages();
        }
        if (messageId is { } id && thread.Messages.FirstOrDefault(m => m.Id == id) is { } target)
        {
            FocusedHit = target;
            WeakReferenceMessenger.Default.Send(new ScrollToMessageMessage(target));
        }
        else
            WeakReferenceMessenger.Default.Send(new ScrollToBottomMessage());
    }

    private void SelectThread(Conversation next)
    {
        var previous = SelectedConversation;
        if (ReferenceEquals(previous, next)) return;
        // A draft (especially a pending image) belongs to its own thread.
        if (previous is not null)
        {
            if (string.IsNullOrEmpty(NewMessage) && SelectedImagePath is null && SelectedImageBase64 is null)
                _drafts.Remove(previous.Id);
            else
                _drafts[previous.Id] = (NewMessage, SelectedImagePath, SelectedImageBase64);
        }

        _drafts.Remove(next.Id, out var draft);
        FocusedHit = null;
        SelectedConversation = next;
        NewMessage = draft.Text ?? string.Empty;
        SelectedImagePath = draft.Path;
        SelectedImageBase64 = draft.Image;
        if (!string.IsNullOrEmpty(SearchTerm)) ClearSearch();
        previous?.ReleaseTimeline();
    }

    private readonly Dictionary<int, (string Text, string? Path, string? Image)> _drafts = [];

    public async void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        if (!query.TryGetValue("conversationId", out var value) ||
            !int.TryParse(value?.ToString(), out var id)) return;
        int? target = query.TryGetValue("messageId", out var message) &&
            int.TryParse(message?.ToString(), out var mid) ? mid : null;
        try
        {
            _pendingLink = (id, target);
            await InitializeAsync();
            await OpenPendingAsync();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Thread link failed ({ex.GetType().Name}).");
        }
    }

    private Task OpenPendingAsync()
    {
        if (!CanBrowse || _pendingLink is not { } link) return Task.CompletedTask;
        _pendingLink = null;
        return Conversations.FirstOrDefault(row => row.Id == link.Thread) is { } thread
            ? ChangeThreadAsync(() => OpenThreadAsync(thread, link.Message))
            : Task.CompletedTask;
    }

    private async Task ChangeThreadAsync(Func<Task> operation)
    {
        if (!CanBrowse) return;
        var failed = false;
        SetChangingThread(true);
        try { await operation(); }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Thread change failed ({ex.GetType().Name}).");
            failed = true;
        }
        finally { SetChangingThread(false); }
        if (failed) await DisplayAlertAsync(L["Error"], L["HistoryUnavailable"], "OK");
        await OpenPendingAsync();
    }

    private async Task CreateNewConversationAsync()
    {
        var thread = new Conversation
        {
            Title = L["NewConversation"], CreatedAt = DateTime.Now,
            AiModelId = AiConfiguration.SelectedModel?.Id ?? 0
        };
        thread.Id = await _databaseService.SaveConversationAsync(thread);
        Conversations.Insert(0, thread);
        SelectThread(thread);
        OnPropertyChanged(nameof(IsConversationsEmpty));
    }

    private async Task DeleteMessageAsync(Message message)
    {
        if (SelectedConversation is not { } thread || !thread.Messages.Contains(message)) return;
        if (!await DisplayAlertAsync(L["DeleteMessage"], L["RemoveMessagePrompt"], L["Delete"], L["Cancel"])) return;
        await _databaseService.DeleteMessageAsync(message);
        thread.Messages.Remove(message);
        UpdateFilteredMessages();
    }

    private async Task CopyMessageAsync(Message message)
    {
        if (message is null || string.IsNullOrEmpty(message.Content)) return;

        try { await Clipboard.Default.SetTextAsync(message.Content); }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Copy failed ({ex.GetType().Name}).");
            await DisplayAlertAsync(L["Error"], L["CopyFailed"], "OK");
        }
    }

    private async Task DeleteConversationAsync(Conversation conversation)
    {
        if (conversation is null || !Conversations.Contains(conversation)) return;
        if (!await DisplayAlertAsync(L["DeleteConversation"], conversation.Title, L["Delete"], L["Cancel"])) return;

        var active = conversation == SelectedConversation;
        var next = active ? Conversations.FirstOrDefault(row => row != conversation) : null;
        var messages = next is null ? null : await _databaseService.History.ReadTimelineAsync(next.Id);
        var fresh = await _databaseService.History.DeleteThreadAsync(conversation.Id,
            L["NewConversation"], DateTime.Now, AiConfiguration.SelectedModel?.Id ?? 0);
        // Keep the original selection until the transaction has committed.
        if (fresh is not null)
        {
            Conversations.Insert(0, fresh);
            SelectThread(fresh);
        }
        else if (next is not null && messages is not null)
        {
            next.Messages = new(messages);
            SelectThread(next);
            WeakReferenceMessenger.Default.Send(new ScrollToBottomMessage());
        }
        _drafts.Remove(conversation.Id);
        Conversations.Remove(conversation);
        OnPropertyChanged(nameof(IsConversationsEmpty));
    }
}
