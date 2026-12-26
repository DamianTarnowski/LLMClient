using LLMClient.Services.LocalSearch;

namespace LLMClient.Models;

/// <summary>Computed from the exact assets fetched for this model.</summary>
public sealed class EmbeddingModelInfo
{
    internal EmbeddingModelInfo(EncoderFiles files, string displayName)
    {
        Id = files.Id;
        DisplayName = displayName;
        Dimensions = files.Dimensions;
        SizeInMB = (files.TotalBytes + 999_999) / 1_000_000;
        HuggingFaceRepo = files.Repository;
        QueryPrefix = files.QueryPrefix;
        PassagePrefix = files.PassagePrefix;
    }

    public string Id { get; }
    public string DisplayName { get; }
    public int Dimensions { get; }
    public long SizeInMB { get; }
    public string HuggingFaceRepo { get; }
    public string QueryPrefix { get; }
    public string PassagePrefix { get; }
    public string FileSummary => $"{DisplayName} · {SizeInMB} MB";
}

public static class EmbeddingModels
{
    public static readonly EmbeddingModelInfo EmbeddingGemma =
        new(EncoderFiles.Gemma, "EmbeddingGemma 300M");
    public static readonly EmbeddingModelInfo Compact =
        new(EncoderFiles.GemmaCompact, "EmbeddingGemma 300M Q4");
    public static readonly EmbeddingModelInfo E5LargeMultilingual =
        new(EncoderFiles.E5, "Multilingual E5 Large");

    public static readonly IReadOnlyList<EmbeddingModelInfo> All =
        [Compact, EmbeddingGemma, E5LargeMultilingual];

    public static EmbeddingModelInfo GetDefault() => E5LargeMultilingual;
    public static EmbeddingModelInfo GetRecommendedForRAM(long availableRAMBytes) =>
        availableRAMBytes >= 8L * 1024 * 1024 * 1024 ? E5LargeMultilingual : Compact;
}
