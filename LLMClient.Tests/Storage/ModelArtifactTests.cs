using LLMClient.Core.Persistence;
using NUnit.Framework;

namespace LLMClient.Tests.Storage;

[TestFixture]
public sealed class ModelArtifactTests : StorageFixture
{
    [Test]
    public void DeleteTouchesOnlyTheSelectedModelAndItsSidecars()
    {
        const string id = "qwen2.5-0.5b-it";
        var first = GgufCatalog.For(id);
        var second = GgufCatalog.For("gemma-3-1b-it");
        string[] selected = [first.Name, first.Name + ".partial", first.Name + ".complete", first.Name + first.StagingSuffix];
        string[] preserved = [second.Name, second.Name + ".complete", second.Name + second.StagingSuffix,
            "notes.txt", "custom.gguf", first.Name + ".info"];
        foreach (var name in selected.Concat(preserved)) File.WriteAllText(Path.Combine(Folder.FullName, name), name);

        GgufCatalog.Remove(Folder.FullName, id);
        GgufCatalog.Remove(Folder.FullName, id);
        Assert.That(Folder.Exists, Is.True);
        Assert.That(selected.All(name => !File.Exists(Path.Combine(Folder.FullName, name))), Is.True);
        foreach (var name in preserved)
            Assert.That(File.ReadAllText(Path.Combine(Folder.FullName, name)), Is.EqualTo(name));
        Assert.Throws<ArgumentOutOfRangeException>(() => GgufCatalog.Remove(Folder.FullName, "custom.gguf"));
    }

    [Test]
    public void NeitherAPartialFileNorAnOldMarkerCountsAsACompleteModel()
    {
        var file = GgufCatalog.For("qwen2.5-0.5b-it");
        var target = Path.Combine(Folder.FullName, file.Name);
        File.WriteAllText(target, "partial");
        File.WriteAllText(target + ".complete", "ok");
        Assert.That(file.IsPresent(target), Is.False);
        Assert.ThrowsAsync<InvalidDataException>(() => file.EnsureAsync(target, download: false));
        Assert.That(File.ReadAllText(target), Is.EqualTo("partial"));
    }

    [Test]
    public void WrongChecksumAndCancellationLeaveExistingBytesUntouched()
    {
        var file = GgufCatalog.For("qwen2.5-0.5b-it") with { Bytes = 4 };
        var target = Path.Combine(Folder.FullName, file.Name);
        File.WriteAllBytes(target, "GGUF"u8.ToArray());
        Assert.ThrowsAsync<InvalidDataException>(() => file.EnsureAsync(target, download: false));
        using var source = new CancellationTokenSource();
        source.Cancel();
        Assert.CatchAsync<OperationCanceledException>(() => file.EnsureAsync(target, download: true, ct: source.Token));
        Assert.That(File.ReadAllBytes(target), Is.EqualTo("GGUF"u8.ToArray()));
        Assert.That(File.Exists(target + file.StagingSuffix), Is.False);
    }
}
