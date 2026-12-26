using LLMClient.Core.Persistence;

namespace LLMClient.Services.LocalSearch;

public sealed record EncoderFile(string Name, long Bytes, string Sha256);

/// <summary>Each graph refers to external weights by a relative filename.
/// Keep the three files together and pin both the revision and the bytes.</summary>
public sealed record EncoderFiles(string Id, string Repository, string Revision, int Dimensions,
    string QueryPrefix, string PassagePrefix, EncoderFile Graph, EncoderFile Weights, EncoderFile Tokenizer)
{
    public const string GemmaId = "embeddinggemma-300m";
    public const string GemmaCompactId = "embeddinggemma-300m-q4";
    public const string E5Id = "intfloat-e5-large-multilingual-v1";
    private const string GemmaRepository = "onnx-community/embeddinggemma-300m-ONNX";
    private const string GemmaRevision = "5090578d9565bb06545b4552f76e6bc2c93e4a66";
    private const string GemmaQuery = "task: search result | query: ";
    private const string GemmaDocument = "title: none | text: ";
    private static readonly EncoderFile GemmaVocabulary =
        new("tokenizer.json", 20323312, "4dda02faaf32bc91031dc8c88457ac272b00c1016cc679757d1c441b248b9c47");

    public static readonly EncoderFiles Gemma = new(
        GemmaId, GemmaRepository, GemmaRevision, 768, GemmaQuery, GemmaDocument,
        new("onnx/model.onnx", 479932, "ea91fd315a7c152d427d231746f0f811a1ac93beaba656abfdf2b24e091265e4"),
        new("onnx/model.onnx_data", 1234521088, "ef835ae565d8695236652475903078e8ed794c7c35faf1164d78ec3238e8a88d"),
        GemmaVocabulary);

    public static readonly EncoderFiles GemmaCompact = new(
        GemmaCompactId, GemmaRepository, GemmaRevision, 768, GemmaQuery, GemmaDocument,
        new("onnx/model_q4.onnx", 519322, "ad1dfee81a70f7944b9b9d1cc6e48075b832881cf33fab2f2b248be78f3f0043"),
        new("onnx/model_q4.onnx_data", 196725760, "599962c3143b040de2dd05e5975be3e9091dd067cacc6a8f7186e3203bab9e02"),
        GemmaVocabulary);

    public static readonly EncoderFiles E5 = new(
        E5Id, "intfloat/multilingual-e5-large", "3d7cfbdacd47fdda877c5cd8a79fbcc4f2a574f3", 1024,
        "query: ", "passage: ",
        new("onnx/model.onnx", 545850, "bb5a52503a3ef35247f5b5ae6c473aaae60505dd3ffaef56d7b69e2f84683c05"),
        new("onnx/model.onnx_data", 2235363328, "0cf1883fee81c63819a44e2ba0efa51d4043d9759685a4ebebbde97e0623d15c"),
        new("tokenizer.json", 17082660, "62c24cdc13d4c9952d63718d6c9fa4c287974249e16b7ade6d5a85e7bbb75626"));

    public static EncoderFiles For(string id) => id switch
    {
        GemmaId => Gemma,
        GemmaCompactId => GemmaCompact,
        E5Id => E5,
        _ => throw new ArgumentOutOfRangeException(nameof(id))
    };

    // Rows from older versions could have been generated without a working encoder.
    public string IndexVersion => $"{Id}:{Revision[..12]}:native-v2";
    public long TotalBytes => Graph.Bytes + Weights.Bytes + Tokenizer.Bytes;

    private string LocalPath(string root, EncoderFile file) => Path.Combine(root, Id,
        Id == E5Id ? Path.GetFileName(file.Name) : file.Name);

    public string GraphPath(string root) => LocalPath(root, Graph);
    public string VocabularyPath(string root) => LocalPath(root, Tokenizer);

    public bool HasFiles(string root) => new[] { Graph, Weights, Tokenizer }.All(file =>
        new FileInfo(LocalPath(root, file)) is { Exists: true } info && info.Length == file.Bytes);

    public async Task EnsureAsync(string root, bool download, IProgress<double>? progress = null,
        CancellationToken ct = default)
    {
        long done = 0;
        foreach (var file in new[] { Graph, Tokenizer, Weights })
        {
            var asset = new ModelArtifact(Repository, Revision, file.Name, file.Bytes, file.Sha256);
            await asset.EnsureAsync(LocalPath(root, file), download, progress, ct, done, TotalBytes)
                .ConfigureAwait(false);
            done += file.Bytes;
        }
    }
}
