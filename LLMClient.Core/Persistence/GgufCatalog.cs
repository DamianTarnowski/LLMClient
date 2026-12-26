namespace LLMClient.Core.Persistence;

/// <summary>Exact upstream files. Selecting a model does not download it.</summary>
public static class GgufCatalog
{
    public static ModelArtifact For(string id) => id switch
    {
        "gemma-3-1b-it" => new("ggml-org/gemma-3-1b-it-GGUF",
            "f9c28bcd85737ffc5aef028638d3341d49869c27", "gemma-3-1b-it-Q4_K_M.gguf", 806058240,
            "8ccc5cd1f1b3602548715ae25a66ed73fd5dc68a210412eea643eb20eb75a135"),
        "gemma-3-1b-it-q8" => new("ggml-org/gemma-3-1b-it-GGUF",
            "f9c28bcd85737ffc5aef028638d3341d49869c27", "gemma-3-1b-it-Q8_0.gguf", 1069306368,
            "b205840c5dcef55078e37d344677869a714ffd42a4ae448c48dcfb52e4bb10d5"),
        "qwen2.5-0.5b-it" => new("Qwen/Qwen2.5-0.5B-Instruct-GGUF",
            "9217f5db79a29953eb74d5343926648285ec7e67", "qwen2.5-0.5b-instruct-q4_k_m.gguf", 491400032,
            "74a4da8c9fdbcd15bd1f6d01d621410d31c6fc00986f5eb687824e7b93d7a9db"),
        "qwen2-0.5b-it" => new("Qwen/Qwen2-0.5B-Instruct-GGUF",
            "198f08841147e5196a6a69bd0053690fb1fd3857", "qwen2-0_5b-instruct-q4_k_m.gguf", 397805248,
            "f0a42bb979ca62b5e61f3bf924ab4b6a40aa091825ee7dcb4039949980ab81a8"),
        "gemma-3-4b-it" => new("ggml-org/gemma-3-4b-it-GGUF",
            "d0976223747697cb51e056d85c532013931fe52e", "gemma-3-4b-it-Q4_K_M.gguf", 2489757856,
            "882e8d2db44dc554fb0ea5077cb7e4bc49e7342a1f0da57901c0802ea21a0863"),
        "gemma-3-4b-it-q8" => new("ggml-org/gemma-3-4b-it-GGUF",
            "d0976223747697cb51e056d85c532013931fe52e", "gemma-3-4b-it-Q8_0.gguf", 4130226336,
            "97b06383df48336e7d2f9b56b6ce545e0fa476407a62c0bd081b53447a58e644"),
        "gemma-3-12b-it" => new("bartowski/google_gemma-3-12b-it-GGUF",
            "648e3a36a77c8a9f12d86e741f9dcb9089c769c4", "google_gemma-3-12b-it-Q4_K_M.gguf", 7300575264,
            "fc57f67efa46d711c346e587cbef7d049e95f3df8db2eb2271153343ef0acc7b"),
        "gemma-3n-4b-it" => new("unsloth/gemma-3n-E4B-it-GGUF",
            "90fa8b0e431faeae50c305828bc260d6f71720e1", "gemma-3n-E4B-it-Q4_K_M.gguf", 4539054208,
            "43b489bb77a81bda85180e7c490d40ad7f1d5c2ce654c9b05e15e104bd3c777e"),
        "gemma-3n-2b-it" => new("unsloth/gemma-3n-E2B-it-GGUF",
            "d7bd20d510eff26f3f95260c50f032fee8931a35", "gemma-3n-E2B-it-Q4_K_M.gguf", 3026881888,
            "189d42b4303cb1078ea8d00963f437cd6d884069b7ba2ba80b38cd09585dc415"),
        "smollm2-1.7b-it" => new("HuggingFaceTB/SmolLM2-1.7B-Instruct-GGUF",
            "2d4a76a30b4af41ecd395c35725ac11688d4cfe4", "smollm2-1.7b-instruct-q4_k_m.gguf", 1055609536,
            "decd2598bc2c8ed08c19adc3c8fdd461ee19ed5708679d1c54ef54a5a30d4f33"),
        "tinyllama-1.1b-chat" => new("TheBloke/TinyLlama-1.1B-Chat-v1.0-GGUF",
            "52e7645ba7c309695bec7ac98f4f005b139cf465", "tinyllama-1.1b-chat-v1.0.Q4_K_M.gguf", 668788096,
            "9fecc3b3cd76bba89d504f29b616eedf7da85b96540e490ca5824d3f7d2776a0"),
        "qwen3-1.7b-it" => new("ggml-org/Qwen3-1.7B-GGUF",
            "daeb8e2d528a760970442092f6bf1e55c3b659eb", "Qwen3-1.7B-Q4_K_M.gguf", 1282439264,
            "d2387ca2dbfee2ffabce7120d3770dadca0b293052bc2f0e138fdc940d9bc7b5"),
        "qwen3-4b-it" => new("unsloth/Qwen3-4B-Instruct-2507-GGUF",
            "a06e946bb6b655725eafa393f4a9745d460374c9", "Qwen3-4B-Instruct-2507-Q4_K_M.gguf", 2497281120,
            "3605803b982cb64aead44f6c1b2ae36e3acdb41d8e46c8a94c6533bc4c67e597"),
        "phi-3-mini" => new("microsoft/Phi-3-mini-4k-instruct-gguf",
            "a64113399c2f6b8ad3e11c394733a2ddadaa7f33", "Phi-3-mini-4k-instruct-q4.gguf", 2393231072,
            "8a83c7fb9049a9b2e92266fa7ad04933bb53aa1e85136b7b30f1b8000ff2edef"),
        _ => throw new ArgumentOutOfRangeException(nameof(id))
    };

    public static void Remove(string directory, string id)
    {
        var file = For(id);
        var root = Path.GetFullPath(directory);
        if (!Directory.Exists(root)) return;
        if (new DirectoryInfo(root).LinkTarget is not null)
            throw new IOException("Cannot remove files through a linked model directory.");
        var selected = Path.Combine(root, file.Name);
        // The staging names include both the new revision and the single
        // legacy partial transfer for this filename. Never remove the directory.
        foreach (var suffix in new[] { ".complete", ".partial", file.StagingSuffix, "" })
            File.Delete(selected + suffix);
    }
}
