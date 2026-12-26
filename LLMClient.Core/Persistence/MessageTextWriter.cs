using LLMClient.Core.Models;
using System.Text;

namespace LLMClient.Core.Persistence;

/// <summary>
/// A single writer for a single row. Await each append and the final flush.
/// The UI refreshes independently of the less frequent SQLite checkpoints.
/// </summary>
public sealed class MessageTextWriter
{
    private readonly ConversationArchive _archive;
    private readonly Message _target;
    private readonly TimeProvider _clock;
    private readonly int _conversationId;
    private readonly int _id;
    private readonly StringBuilder _text;
    private string _saved;
    private long _lastWrite;
    private long _lastDisplay;
    private bool _conflict;

    public MessageTextWriter(ConversationArchive archive, Message target, TimeProvider? clock = null)
    {
        _archive = archive;
        _target = target;
        _conversationId = target.ConversationId;
        _id = target.Id;
        _saved = target.Content;
        _text = new StringBuilder(_saved);
        _clock = clock ?? TimeProvider.System;
        _lastWrite = _lastDisplay = _clock.GetTimestamp();
    }

    /// <returns>False if the row was deleted or another editor changed it.</returns>
    public Task<bool> AppendAsync(string text)
    {
        if (_conflict) return Task.FromResult(false);
        if (text.Length == 0) return Task.FromResult(true);
        var first = _text.Length == 0;
        _text.Append(text);
        var now = _clock.GetTimestamp();
        if (_clock.GetElapsedTime(_lastWrite, now).TotalMilliseconds >= 1000)
            return FlushAsync();

        if (first || _clock.GetElapsedTime(_lastDisplay, now).TotalMilliseconds >= 80)
            Display(_text.ToString());
        return Task.FromResult(true);
    }

    public async Task<bool> FlushAsync()
    {
        if (_conflict) return false;
        if (_text.Length == _saved.Length) return true;
        var next = _text.ToString();
        try
        {
            if (!await _archive.ReviseTextAsync(_conversationId, _id, _saved, next))
            {
                _conflict = true;
                _target.Content = _saved;
                return false;
            }
        }
        catch
        {
            // A speculative render cannot be used as committed history.
            // Keep the text buffer intact so the caller may retry the write.
            _target.Content = _saved;
            throw;
        }
        _saved = next;
        _lastWrite = _clock.GetTimestamp();
        Display(next);
        return true;
    }

    private void Display(string text)
    {
        _lastDisplay = _clock.GetTimestamp();
        if (_target.Embedding is not null) _target.Embedding = null;
        if (_target.EmbeddingVersion is not null) _target.EmbeddingVersion = null;
        if (!string.Equals(_target.Content, text, StringComparison.Ordinal)) _target.Content = text;
    }
}
