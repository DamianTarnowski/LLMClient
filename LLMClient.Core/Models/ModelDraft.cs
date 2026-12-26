namespace LLMClient.Core.Models;

public sealed record ProfileReady;
public sealed record MissingField(string Resource);
public sealed record BadAddress;
public union ProfileCheck(ProfileReady, MissingField, BadAddress);

/// <summary>Separate the editor from the active model. The saved setting
/// stays out of the bound entry and belongs to one provider and endpoint.</summary>
public sealed class ModelDraft
{
    private readonly AiModel? _original;
    public AiModel Form { get; }

    public ModelDraft(AiModel? original = null)
    {
        _original = original;
        Form = original is null ? new AiModel() : new AiModel
        {
            Id = original.Id,
            IsPersisted = original.IsPersisted,
            SettingPending = original.SettingPending,
            Name = original.Name,
            ModelId = original.ModelId,
            Provider = original.Provider,
            Endpoint = original.Endpoint,
            IsActive = original.IsActive,
            SupportsImages = original.SupportsImages,
            SupportsStreaming = original.SupportsStreaming
        };
        Form.PropertyChanged += (_, change) =>
        {
            if (change.PropertyName is nameof(AiModel.Provider) or nameof(AiModel.Endpoint))
                Form.ApiKey = string.Empty;
        };
    }

    public bool CanKeepSetting =>
        _original is { IsPersisted: true, CanUseForChat: true, RequiresApiKey: true } saved &&
        !Form.SettingPending && saved.Id == Form.Id && saved.Provider == Form.Provider &&
        string.Equals(saved.Endpoint, Form.Endpoint, StringComparison.Ordinal);

    public ProfileCheck Validate()
    {
        if (string.IsNullOrWhiteSpace(Form.Name)) return new MissingField("Name");
        if (string.IsNullOrWhiteSpace(Form.ModelId)) return new MissingField("ModelId");
        if (Form.RequiresEndpoint &&
            (!Uri.TryCreate(Form.Endpoint, UriKind.Absolute, out var address) ||
             address.Scheme is not ("https" or "http") || string.IsNullOrWhiteSpace(address.Host)))
            return new BadAddress();
        if (Form.RequiresApiKey && !CanKeepSetting && string.IsNullOrWhiteSpace(Form.ApiKey))
            return new MissingField("ApiKey");
        return new ProfileReady();
    }

    public AiModel ForConnectionTest() => new()
    {
        Name = Form.Name,
        Provider = Form.Provider,
        Endpoint = Form.Endpoint,
        ModelId = Form.ModelId,
        SupportsImages = false,
        SupportsStreaming = false,
        ApiKey = string.IsNullOrWhiteSpace(Form.ApiKey) && CanKeepSetting
            ? _original!.ApiKey : Form.ApiKey
    };
}
