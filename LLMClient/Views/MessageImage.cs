using LLMClient.Services;

namespace LLMClient.Views;

/// <summary>Load only the visible cell's image, including messages whose original file moved.</summary>
public sealed class MessageImage : Image
{
    private int _request;

    public MessageImage()
    {
        Loaded += (_, _) => _ = LoadAsync();
        Unloaded += (_, _) => Reset();
    }

    protected override void OnBindingContextChanged()
    {
        base.OnBindingContextChanged();
        Reset();
        if (IsLoaded) _ = LoadAsync();
    }

    private void Reset()
    {
        _request++;
        Source = null;
    }

    private async Task LoadAsync()
    {
        var request = ++_request;
        if (BindingContext is not Message { HasImage: true } item) return;
        try
        {
            var data = item.ImageBase64;
            if (string.IsNullOrEmpty(data) && item.HasStoredImage &&
                Handler?.MauiContext?.Services.GetService<DatabaseService>() is { } db)
                data = await db.GetMessageImageBase64Async(item.Id);

            if (request != _request || BindingContext != item || !IsLoaded) return;
            if (!string.IsNullOrEmpty(data))
            {
                var image = await Task.Run(() => Convert.FromBase64String(data));
                if (request == _request && BindingContext == item && IsLoaded)
                    Source = ImageSource.FromStream(() => new MemoryStream(image, writable: false));
            }
            else if (item.ImagePath is { } path && File.Exists(path))
                Source = ImageSource.FromFile(path);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Image unavailable ({ex.GetType().Name}).");
        }
    }
}
