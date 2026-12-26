using NUnit.Framework;

namespace LLMClient.Tests.Storage;

[SetUpFixture]
public sealed class StorageEnvironment
{
    [OneTimeSetUp]
    public void StartProvider() => SQLitePCL.Batteries_V2.Init();
}

public abstract class StorageFixture
{
    protected DirectoryInfo Folder = null!;
    protected string DatabasePath => Path.Combine(Folder.FullName, "history.db3");

    protected static string TestKey =>
        Environment.GetEnvironmentVariable("LLMCLIENT_TEST_DB_KEY") is { Length: > 0 } key
            ? key : throw new InvalidOperationException("Set LLMCLIENT_TEST_DB_KEY for the temporary database tests.");

    [SetUp]
    public void AllocateStore() => Folder = Directory.CreateTempSubdirectory("llmclient-history-");

    [TearDown]
    public void RemoveStore()
    {
        if (Folder.Exists && Folder.LinkTarget is null &&
            Folder.Parent?.FullName == Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath())) &&
            Folder.Name.StartsWith("llmclient-history-", StringComparison.Ordinal))
            Folder.Delete(recursive: true);
    }

    protected static Task<string?> Resolve(bool _) => Task.FromResult<string?>(TestKey);
}
