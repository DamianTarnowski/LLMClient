using LLMClient.Core.Persistence;
using NUnit.Framework;
using SQLite;

namespace LLMClient.Tests.Storage;

[TestFixture]
public sealed class LocalDatabaseTests : StorageFixture
{
    [Table("Notes")]
    public sealed class Note
    {
        [PrimaryKey, AutoIncrement] public int Id { get; set; }
        public string Text { get; set; } = string.Empty;
    }

    private static void Migrate(SQLiteConnection db) => db.CreateTable<Note>();

    [Test]
    public async Task ConcurrentReadersSeeOneFullyInitializedStore()
    {
        var requests = 0;
        var migrations = 0;
        var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var store = new LocalDatabase(DatabasePath, async canCreate =>
        {
            Assert.That(canCreate, Is.True);
            Interlocked.Increment(ref requests);
            await pending.Task;
            return TestKey;
        }, db =>
        {
            Interlocked.Increment(ref migrations);
            Migrate(db);
        });

        var calls = Enumerable.Range(0, 24).Select(async i =>
        {
            using var lease = await store.AcquireAsync();
            await lease.Connection.InsertAsync(new Note { Text = $"Note {i}" });
            return lease.Connection;
        }).ToArray();
        pending.SetResult();
        var clients = await Task.WhenAll(calls);
        Assert.That(requests, Is.EqualTo(1));
        Assert.That(migrations, Is.EqualTo(1));
        Assert.That(clients.All(db => ReferenceEquals(db, clients[0])), Is.True);
        using var check = await store.AcquireAsync();
        Assert.That(await check.Connection.Table<Note>().CountAsync(), Is.EqualTo(clients.Length));
    }

    [Test]
    public async Task MissingDeviceSettingLeavesTheExistingHistoryUntouchedAndAllowsRetry()
    {
        const string text = "Pierwsza rozmowa przy rzece.";
        await using (var first = new LocalDatabase(DatabasePath, Resolve, Migrate))
        {
            using var lease = await first.AcquireAsync();
            await lease.Connection.InsertAsync(new Note { Text = text });
        }

        var bytes = await File.ReadAllBytesAsync(DatabasePath);
        var available = false;
        await using var next = new LocalDatabase(DatabasePath, canCreate =>
        {
            Assert.That(canCreate, Is.False);
            return Task.FromResult<string?>(available ? TestKey : null);
        }, Migrate);
        Assert.ThrowsAsync<InvalidOperationException>(async () => await next.AcquireAsync());
        Assert.That(await File.ReadAllBytesAsync(DatabasePath), Is.EqualTo(bytes));
        available = true;
        using var restored = await next.AcquireAsync();
        Assert.That((await restored.Connection.Table<Note>().FirstAsync()).Text, Is.EqualTo(text));
    }

    [Test]
    public async Task AnUnreadableFileIsNeverDeletedOrRecreated()
    {
        var original = "A deliberately unreadable database fixture."u8.ToArray();
        await File.WriteAllBytesAsync(DatabasePath, original);
        await using var store = new LocalDatabase(DatabasePath, Resolve, Migrate);
        Assert.CatchAsync<SQLiteException>(async () => await store.AcquireAsync());
        Assert.That(await File.ReadAllBytesAsync(DatabasePath), Is.EqualTo(original));
    }

    [Test]
    public async Task FailedSchemaChangeRollsBackAndCanBeRetried()
    {
        var attempt = 0;
        var creation = new List<bool>();
        await using var store = new LocalDatabase(DatabasePath, create =>
        {
            creation.Add(create);
            return Resolve(create);
        }, db =>
        {
            Migrate(db);
            if (++attempt == 1)
            {
                db.Insert(new Note { Text = "Partial" });
                throw new InvalidOperationException("Interrupted schema setup");
            }
        });
        Assert.ThrowsAsync<InvalidOperationException>(async () => await store.AcquireAsync());
        using var reopened = await store.AcquireAsync();
        Assert.That(attempt, Is.EqualTo(2));
        Assert.That(creation, Is.EqualTo(new[] { true, false }));
        Assert.That(await reopened.Connection.Table<Note>().CountAsync(), Is.Zero);
    }

    [Test]
    public async Task ACancelledWaiterDoesNotCloseTheStoreForOtherCallers()
    {
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var store = new LocalDatabase(DatabasePath, async _ =>
        {
            await ready.Task;
            return TestKey;
        }, Migrate);
        var opening = store.AcquireAsync().AsTask();
        using var cts = new CancellationTokenSource();
        var waiting = store.AcquireAsync(cts.Token).AsTask();
        cts.Cancel();
        ready.SetResult();
        Assert.CatchAsync<OperationCanceledException>(async () => await waiting);
        using var original = await opening;
        using var another = await store.AcquireAsync();
        Assert.That(another.Connection, Is.SameAs(original.Connection));
    }

    [Test]
    public async Task DisposalWaitsForOutstandingStatementsAndPreventsReopening()
    {
        var path = Path.Combine(Folder.FullName, "nested", "notes.db3");
        var store = new LocalDatabase(path, Resolve, Migrate);
        using var lease = await store.AcquireAsync();
        var closing = store.DisposeAsync().AsTask();
        Assert.That(closing.IsCompleted, Is.False);
        Assert.ThrowsAsync<ObjectDisposedException>(async () => await store.AcquireAsync());
        await lease.Connection.InsertAsync(new Note { Text = "Final write" });
        lease.Dispose();
        await closing.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Throws<ObjectDisposedException>(() => _ = lease.Connection);
        await store.DisposeAsync();

        await using var reopened = new LocalDatabase(path, Resolve, Migrate);
        using var confirmation = await reopened.AcquireAsync();
        Assert.That((await confirmation.Connection.Table<Note>().FirstAsync()).Text, Is.EqualTo("Final write"));
    }

    [Test]
    public async Task CancellationDuringFirstOpenDoesNotPublishAnIncompleteStore()
    {
        using var cts = new CancellationTokenSource();
        var calls = 0;
        await using var store = new LocalDatabase(DatabasePath, canCreate =>
        {
            Assert.That(canCreate, Is.True);
            if (++calls == 1) cts.Cancel();
            return Resolve(canCreate);
        }, Migrate);
        Assert.CatchAsync<OperationCanceledException>(async () => await store.AcquireAsync(cts.Token));
        Assert.That(File.Exists(DatabasePath), Is.False);
        using var opened = await store.AcquireAsync();
        Assert.That(await opened.Connection.Table<Note>().CountAsync(), Is.Zero);
        Assert.That(calls, Is.EqualTo(2));
    }

    [Test]
    public async Task StoreMovedDuringStartupIsNotSilentlyReplaced()
    {
        await using (var original = new LocalDatabase(DatabasePath, Resolve, Migrate))
        {
            using var access = await original.AcquireAsync();
            await access.Connection.InsertAsync(new Note { Text = "Existing note" });
        }
        var copy = Path.Combine(Folder.FullName, "relocated.db3");
        await using var moving = new LocalDatabase(DatabasePath, create =>
        {
            Assert.That(create, Is.False);
            File.Move(DatabasePath, copy);
            return Resolve(create);
        }, Migrate);
        Assert.CatchAsync<SQLiteException>(async () => await moving.AcquireAsync());
        Assert.That(File.Exists(DatabasePath), Is.False);
        await using var existing = new LocalDatabase(copy, Resolve, Migrate);
        using var check = await existing.AcquireAsync();
        Assert.That((await check.Connection.Table<Note>().FirstAsync()).Text, Is.EqualTo("Existing note"));
    }
}
