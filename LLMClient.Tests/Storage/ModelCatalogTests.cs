using LLMClient.Core.Models;
using LLMClient.Core.Persistence;
using NUnit.Framework;
using SQLite;

namespace LLMClient.Tests.Storage;

[TestFixture]
public sealed class ModelCatalogTests : StorageFixture
{
    private LocalDatabase CreateStore() => new(DatabasePath, Resolve, db => db.CreateTable<AiModel>());
    private static AiModel Draft(string name) =>
        new() { Name = name, ModelId = name, Provider = AiProvider.LocalModel, IsActive = true };

    [Test]
    public async Task EachNewProfileGetsItsOwnPersistentIdBeforeTheSettingWrite()
    {
        await using var store = CreateStore();
        var catalog = new ModelCatalog(store);
        var ids = new List<int>();
        var first = Draft("First");
        var second = Draft("Second");
        foreach (var item in new[] { first, second })
        {
            var result = await catalog.SaveAsync(item, id =>
            {
                ids.Add(id);
                return Task.CompletedTask;
            });
            Assert.That(result is StoredModel saved && saved.Id == item.Id, Is.True);
        }

        Assert.That(ids, Is.EqualTo(new[] { first.Id, second.Id }));
        Assert.That(ids.All(id => id > 0) && ids.Distinct().Count() == 2, Is.True);
        using var access = await store.AcquireAsync();
        var db = access.Connection;
        Assert.That(await db.Table<AiModel>().CountAsync(), Is.EqualTo(2));
        var schema = await db.GetTableInfoAsync(nameof(AiModel));
        Assert.That(schema.Any(c => c.Name is nameof(AiModel.ApiKey) or nameof(AiModel.IsPersisted)), Is.False);
    }

    [Test]
    public async Task RejectedSettingWriteRestoresPreviousMetadataAndAllowsRetry()
    {
        await using var store = CreateStore();
        var catalog = new ModelCatalog(store);
        var model = Draft("First");
        static Task Refuse(int _) => throw new IOException("Device storage unavailable");

        Assert.ThrowsAsync<IOException>(async () => await catalog.SaveAsync(model, Refuse));
        Assert.That(model.Id, Is.Zero);
        using var access = await store.AcquireAsync();
        var db = access.Connection;
        Assert.That(await db.Table<AiModel>().CountAsync(), Is.Zero);
        await catalog.SaveAsync(model);
        model.Name = "Edited";
        Assert.ThrowsAsync<IOException>(async () => await catalog.SaveAsync(model, Refuse));
        var persisted = await db.FindAsync<AiModel>(model.Id);
        Assert.That(persisted.Name, Is.EqualTo("First"));
        Assert.That(persisted.IsActive, Is.True);
    }

    [Test]
    public async Task OverlappingSaveAndDeleteLeaveNoRowAndNoLateWrite()
    {
        await using var store = CreateStore();
        var catalog = new ModelCatalog(store);
        var model = Draft("First");
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var proceed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var events = new List<string>();
        var saving = catalog.SaveAsync(model, async id =>
        {
            entered.SetResult();
            await proceed.Task;
            events.Add($"stored {id}");
        });
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var deleting = catalog.DeleteAsync(model, id =>
        {
            events.Add($"removed {id}");
            return Task.CompletedTask;
        });
        proceed.SetResult();
        await Task.WhenAll(saving, deleting);

        Assert.That(events, Is.EqualTo(new[] { $"stored {model.Id}", $"removed {model.Id}" }));
        Assert.That(await catalog.SaveAsync(model) is MissingModel, Is.True);
        using var access = await store.AcquireAsync();
        Assert.That(await access.Connection.Table<AiModel>().CountAsync(), Is.Zero);
    }

    [Test]
    public async Task RepeatingDeleteRetriesTheDeviceCleanupOnlyForAStoredProfile()
    {
        await using var store = CreateStore();
        var catalog = new ModelCatalog(store);
        var model = Draft("Draft");
        var attempts = 0;
        Task Remove(int id)
        {
            Assert.That(id, Is.EqualTo(model.Id));
            if (++attempts == 1) throw new IOException("Device storage unavailable");
            return Task.CompletedTask;
        }
        await catalog.DeleteAsync(model, Remove);
        Assert.That(attempts, Is.Zero);
        await catalog.SaveAsync(model);
        Assert.ThrowsAsync<IOException>(async () => await catalog.DeleteAsync(model, Remove));
        var reloaded = new ModelCatalog(store);
        var remaining = (await reloaded.ReadAsync(_ => Task.FromResult<string?>(null))).Single();
        Assert.That(remaining.Id, Is.EqualTo(model.Id));
        await reloaded.DeleteAsync(remaining, Remove);
        Assert.That(attempts, Is.EqualTo(2));
    }

    [Test]
    public async Task LegacyZeroIdIsDistinctFromAnUnsavedDraft()
    {
        await using var store = CreateStore();
        var catalog = new ModelCatalog(store);
        using var access = await store.AcquireAsync();
        await access.Connection.ExecuteAsync("INSERT INTO AiModel (Id, Name, ModelId) VALUES (0, ?, ?)", "Legacy", "First");
        var profile = (await catalog.ReadAsync(_ => Task.FromResult<string?>(null))).Single();
        Assert.That(profile.IsPersisted, Is.True);
        profile.Name = "Renamed";
        var saved = await catalog.SaveAsync(profile);
        Assert.That(saved is StoredModel { Id: 0 }, Is.True);
        Assert.That((await access.Connection.Table<AiModel>().FirstAsync()).Name, Is.EqualTo("Renamed"));
        await catalog.DeleteAsync(profile, _ => Task.CompletedTask);
        Assert.That(await access.Connection.Table<AiModel>().CountAsync(), Is.Zero);
    }

    [Test]
    public async Task AnInterruptedDeviceSaveNeverMakesThePendingProfileAvailableForChat()
    {
        await using var store = CreateStore();
        var catalog = new ModelCatalog(store);
        var draft = Draft("New");
        using var access = await store.AcquireAsync();
        var db = access.Connection;
        await db.ExecuteAsync("""
            CREATE TEMP TRIGGER stop_finish BEFORE UPDATE ON AiModel
            WHEN OLD.SettingPending = 1 AND NEW.SettingPending = 0
            BEGIN SELECT RAISE(ABORT, 'interrupted completion'); END
            """);

        var status = await catalog.SaveAsync(draft, _ => Task.CompletedTask);
        Assert.That(status is PendingSetting pending && pending.Id == draft.Id, Is.True);
        Assert.That(draft.CanUseForChat, Is.False);
        var reopened = new ModelCatalog(store);
        var persisted = (await reopened.ReadAsync(_ => throw new InvalidOperationException("Unexpected lookup"))).Single();
        Assert.That(persisted.SettingPending, Is.True);
        Assert.That(persisted.CanUseForChat, Is.False);

        await db.ExecuteAsync("DROP TRIGGER stop_finish");
        var retried = await reopened.SaveAsync(persisted, _ => Task.CompletedTask);
        Assert.That(retried is StoredModel saved && saved.Id == draft.Id, Is.True);
        Assert.That(await db.Table<AiModel>().CountAsync(), Is.EqualTo(1));
        Assert.That(persisted.CanUseForChat, Is.True);
    }

    [Test]
    public async Task OverlappingSavesOfADraftReuseTheAllocatedRow()
    {
        await using var store = CreateStore();
        var catalog = new ModelCatalog(store);
        var draft = Draft("Draft");
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var wait = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = catalog.SaveAsync(draft, async _ =>
        {
            entered.SetResult();
            await wait.Task;
        });
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var second = catalog.SaveAsync(draft);
        wait.SetResult();
        var results = await Task.WhenAll(first, second);
        Assert.That(results.All(reply => reply is StoredModel stored && stored.Id == draft.Id), Is.True);
        using var check = await store.AcquireAsync();
        Assert.That(await check.Connection.Table<AiModel>().CountAsync(), Is.EqualTo(1));
    }

    [Test]
    public async Task ProviderChangeWithoutADedicatedSettingLeavesTheExistingProfileAlone()
    {
        await using var store = CreateStore();
        var catalog = new ModelCatalog(store);
        var draft = Draft("First");
        await catalog.SaveAsync(draft);
        draft.Provider = AiProvider.OpenAICompatible;
        Assert.That(await catalog.SaveAsync(draft) is SettingRequired, Is.True);
        using var check = await store.AcquireAsync();
        Assert.That((await check.Connection.Table<AiModel>().FirstAsync()).Provider, Is.EqualTo(AiProvider.LocalModel));
    }

    [Test]
    public async Task InterruptedDeletionCannotBeUsedAsASavedProfile()
    {
        await using var store = CreateStore();
        var catalog = new ModelCatalog(store);
        var draft = Draft("Existing");
        draft.Provider = AiProvider.OpenAI;
        await catalog.SaveAsync(draft, _ => Task.CompletedTask);
        using var access = await store.AcquireAsync();
        var db = access.Connection;
        await db.ExecuteAsync("""
            CREATE TEMP TRIGGER stop_delete BEFORE DELETE ON AiModel
            BEGIN SELECT RAISE(ABORT, 'interrupted deletion'); END
            """);
        var removed = false;
        Assert.ThrowsAsync<SQLiteException>(async () => await catalog.DeleteAsync(draft, _ =>
        {
            removed = true;
            return Task.CompletedTask;
        }));
        Assert.That(removed, Is.True);
        Assert.That(draft.SettingPending, Is.True);
        var profile = (await catalog.ReadAsync(_ => throw new InvalidOperationException("Unexpected lookup"))).Single();
        Assert.That(profile.CanUseForChat, Is.False);
        Assert.That(await catalog.SaveAsync(profile) is SettingRequired, Is.True);
        await db.ExecuteAsync("DROP TRIGGER stop_delete");
        await catalog.DeleteAsync(profile, _ => Task.CompletedTask);
        Assert.That(await db.Table<AiModel>().CountAsync(), Is.Zero);
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task FailedCompensationKeepsTheOriginalIdentifierForRetry(bool firstEdit)
    {
        await using var store = CreateStore();
        var catalog = new ModelCatalog(store);
        var draft = Draft("Profile");
        if (!firstEdit) await catalog.SaveAsync(draft);
        draft.Provider = AiProvider.OpenAI;
        using var access = await store.AcquireAsync();
        var db = access.Connection;
        await db.ExecuteAsync(firstEdit
            ? "CREATE TEMP TRIGGER stop_undo BEFORE DELETE ON AiModel BEGIN SELECT RAISE(ABORT, 'blocked'); END"
            : "CREATE TEMP TRIGGER stop_undo BEFORE UPDATE ON AiModel WHEN OLD.SettingPending = 1 BEGIN SELECT RAISE(ABORT, 'blocked'); END");
        var reply = await catalog.SaveAsync(draft, _ => throw new IOException("Device storage unavailable"));
        Assert.That(reply is PendingSetting pending && pending.Id == draft.Id, Is.True);
        var id = draft.Id;
        Assert.That(draft.IsPersisted, Is.True);
        Assert.That(draft.SettingPending, Is.True);
        Assert.That(draft.CanUseForChat, Is.False);
        await db.ExecuteAsync("DROP TRIGGER stop_undo");
        var retry = await catalog.SaveAsync(draft, _ => Task.CompletedTask);
        Assert.That(retry is StoredModel saved && saved.Id == id, Is.True);
        Assert.That(await db.Table<AiModel>().CountAsync(), Is.EqualTo(1));
    }

    [Test]
    public async Task SwitchingFromAProviderToLocalStorageClearsTheOldSetting()
    {
        await using var store = CreateStore();
        var catalog = new ModelCatalog(store);
        var draft = Draft("Profile");
        draft.Provider = AiProvider.OpenAI;
        await catalog.SaveAsync(draft, _ => Task.CompletedTask);
        draft.Provider = AiProvider.LocalModel;
        int? removed = null;
        var reply = await catalog.SaveAsync(draft, removeSetting: id =>
        {
            removed = id;
            return Task.CompletedTask;
        });
        Assert.That(removed, Is.EqualTo(draft.Id));
        Assert.That(reply is StoredModel, Is.True);
        Assert.That((await catalog.ReadAsync(_ => throw new InvalidOperationException("Unexpected lookup"))).Single().IsLocalModel, Is.True);
    }
}
