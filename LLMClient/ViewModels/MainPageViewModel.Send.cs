using CommunityToolkit.Mvvm.Messaging;
using LLMClient.Messaging;

namespace LLMClient.ViewModels;

public partial class MainPageViewModel
{
    private const int MaxMessageLength = 2000;
    private const int MaxImageBytes = 5 * 1024 * 1024;
    private CancellationTokenSource? _activeReply;

    public void StopReply()
    {
        try { _activeReply?.Cancel(); }
        catch (ObjectDisposedException) { }
    }


    private bool CanSendMessage() =>
        CanBrowse && !IsLocalModelBusy && !string.IsNullOrWhiteSpace(NewMessage) && SelectedConversation is not null;

    private async Task SendMessageAsync()
    {
        if (!CanSendMessage() || SelectedConversation is not { } thread) return;
        var text = NewMessage.Trim();
        if (text.Length > MaxMessageLength)
        {
            await DisplayAlertAsync(L["Error"], string.Format(L["MessageLimit"], MaxMessageLength), "OK");
            return;
        }
        if (AiConfiguration.SelectedModel is not { } profile || !_aiService.IsConfigured || !ChatReady)
        {
            if (await DisplayAlertAsync(L["SelectModel"], L["ChooseChatModel"], L["ModelConfiguration"], L["Cancel"]))
                await OpenModelConfigurationAsync();
            return;
        }
        if (HasSelectedImage && !profile.SupportsImages)
        {
            await DisplayAlertAsync(L["Error"], L["ImageUnsupported"], "OK");
            return;
        }

        using var request = new CancellationTokenSource();
        _activeReply = request;
        var ct = request.Token;
        IsSending = true;
        Message? reply = null;
        string? failure = null;
        try
        {
            // The request carries the current turn separately. Capture the
            // previous messages before inserting the question or its reply.
            var prior = thread.Messages.TakeLast(20).ToList();
            var question = new Message
            {
                IsUser = true, Content = text, Timestamp = thread.TimeForAppend(DateTime.Now), ConversationId = thread.Id,
                ImagePath = SelectedImagePath, ImageBase64 = SelectedImageBase64
            };
            question.Id = await _databaseService.SaveMessageAsync(question);
            thread.Messages.Add(question);
            var index = Conversations.IndexOf(thread);
            if (index > 0) Conversations.Move(index, 0);
            NewMessage = string.Empty;
            ClearSelectedImage();
            UpdateFilteredMessages();
            WeakReferenceMessenger.Default.Send(new ScrollToBottomMessage());

            if (prior.Count == 0)
            {
                // A local, predictable title avoids a second provider call
                // racing navigation or overwriting another thread's title.
                var oldTitle = thread.Title;
                thread.Title = Conversation.TitleFrom(text);
                thread.AiModelId = profile.Id;
                try { await _databaseService.SaveConversationAsync(thread); }
                catch (Exception ex)
                {
                    thread.Title = oldTitle;
                    System.Diagnostics.Debug.WriteLine($"Title save failed ({ex.GetType().Name}).");
                }
            }

            reply = new Message
            {
                IsUser = false, Writing = true, Timestamp = thread.TimeForAppend(DateTime.Now),
                ConversationId = thread.Id, ReplyToId = question.Id
            };
            reply.Id = await _databaseService.SaveMessageAsync(reply);
            thread.Messages.Add(reply);
            UpdateFilteredMessages();
            WeakReferenceMessenger.Default.Send(new ScrollToBottomMessage());

            var writer = _streamingBatchService.Open(reply);
            var saved = true;
            try
            {
                ct.ThrowIfCancellationRequested();
                if (StreamingEnabled && profile.SupportsStreaming)
                {
                    // A second request after partial output could append the
                    // same prefix twice. Advance one response and one row.
                    await foreach (var piece in _aiService.GetStreamingResponseAsync(text, question.ImageBase64, prior, ct))
                    {
                        ct.ThrowIfCancellationRequested();
                        if (await writer.AppendAsync(piece)) continue;
                        saved = false;
                        break;
                    }
                }
                else
                {
                    var response = await _aiService.GetResponseAsync(text, question.ImageBase64, prior, ct);
                    ct.ThrowIfCancellationRequested();
                    saved = await writer.AppendAsync(response);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                // Keep only content already received at the user's request to stop.
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Reply interrupted ({ex.GetType().Name}).");
                failure = "MessageInterrupted";
            }

            // Always settle the already-received text, including an
            // interrupted stream. A lost row takes priority over an alert.
            if (saved) saved = await writer.FlushAsync();
            WeakReferenceMessenger.Default.Send(new ScrollToBottomMessage());
            if (!saved)
            {
                thread.Messages = new(await _databaseService.History.ReadTimelineAsync(thread.Id));
                UpdateFilteredMessages();
                failure = "MessageChanged";
            }
            else if (string.IsNullOrWhiteSpace(reply.Content))
            {
                await DiscardEmptyReplyAsync(thread, reply);
                if (!ct.IsCancellationRequested) failure ??= "ReplyMissing";
            }
            else if (!ct.IsCancellationRequested && failure is null && _memoryExtractionService is not null)
            {
                try { await _memoryExtractionService.ExtractAndSaveMemoryFromConversationAsync(thread.Messages.TakeLast(10).ToList(), ct); }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"Memory update failed ({ex.GetType().Name}).");
                }
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Message stopped ({ex.GetType().Name}).");
            if (reply is not null) await DiscardEmptyReplyAsync(thread, reply);
            // Provider failures are not answers and must not enter the next request.
            failure = "MessageInterrupted";
        }
        finally
        {
            if (reply is not null) reply.Writing = false;
            _activeReply = null;
            IsSending = false;
        }

        if (failure is not null) await DisplayAlertAsync(L["Error"], L[failure], "OK");
        await OpenPendingAsync();
    }

    private async Task DiscardEmptyReplyAsync(Conversation thread, Message reply)
    {
        if (reply.Id == 0 || !string.IsNullOrWhiteSpace(reply.Content)) return;
        try
        {
            if (await _databaseService.History.DeleteEmptyAsync(thread.Id, reply.Id))
            {
                thread.Messages.Remove(reply);
                UpdateFilteredMessages();
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Empty reply cleanup failed ({ex.GetType().Name}).");
        }
    }

    private async Task PickImageAsync()
    {
        if (!CanBrowse || !SupportsImages || SelectedConversation is not { } target) return;
        try
        {
            var result = await FilePicker.Default.PickAsync(new PickOptions
            {
                PickerTitle = L["ChooseImage"], FileTypes = FilePickerFileType.Images
            });
            if (result is null) return;
            // Document providers may expose only a stream. Bound the read
            // before encoding so large files cannot exhaust the app's memory.
            await using var input = await result.OpenReadAsync();
            using var output = new MemoryStream();
            var buffer = new byte[64 * 1024];
            int count;
            while ((count = await input.ReadAsync(buffer)) > 0)
            {
                if (output.Length + count > MaxImageBytes)
                {
                    await DisplayAlertAsync(L["Error"], L["ImageLimit"], "OK");
                    return;
                }
                output.Write(buffer, 0, count);
            }
            if (!CanBrowse || target != SelectedConversation || !SupportsImages || output.Length == 0) return;
            SelectedImageBase64 = Convert.ToBase64String(output.GetBuffer(), 0, (int)output.Length);
            SelectedImagePath = result.FullPath;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Image selection failed ({ex.GetType().Name}).");
            await DisplayAlertAsync(L["Error"], L["ImageReadFailed"], "OK");
        }
    }
}
