using SQLite;

namespace LLMClient.Core.Persistence;

/// <summary>
/// One published connection per application database. A failed open leaves the
/// original file in place and the next request can retry initialization.
/// </summary>
public sealed class LocalDatabase : IAsyncDisposable
{
    private readonly string _path;
    private readonly Func<bool, Task<string?>> _resolveKey;
    private readonly Action<SQLiteConnection> _migrate;
    private readonly SemaphoreSlim _opening = new(1, 1);
    private SQLiteAsyncConnection? _ready;
    private readonly Lock _lifetime = new();
    private int _users;
    private TaskCompletionSource? _drained;
    private Task? _shutdown;

    public LocalDatabase(string path, Func<bool, Task<string?>> resolveKey, Action<SQLiteConnection> migrate)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        _path = Path.GetFullPath(path);
        _resolveKey = resolveKey;
        _migrate = migrate;
    }

    /// <summary>Keep the lease alive until every asynchronous statement has finished.</summary>
    public sealed class Lease : IDisposable
    {
        private LocalDatabase? _owner;
        private readonly SQLiteAsyncConnection _connection;

        internal Lease(LocalDatabase owner, SQLiteAsyncConnection connection)
        {
            _owner = owner;
            _connection = connection;
        }

        public SQLiteAsyncConnection Connection => Volatile.Read(ref _owner) is not null
            ? _connection : throw new ObjectDisposedException(nameof(Lease));

        public void Dispose() => Interlocked.Exchange(ref _owner, null)?.Release();
    }

    public async ValueTask<Lease> AcquireAsync(CancellationToken ct = default)
    {
        lock (_lifetime)
        {
            ObjectDisposedException.ThrowIf(_shutdown is not null, this);
            _users++;
        }
        try
        {
            var connection = await OpenAsync(ct).ConfigureAwait(false);
            return new Lease(this, connection);
        }
        catch
        {
            Release();
            throw;
        }
    }

    private void Release()
    {
        lock (_lifetime)
        {
            if (--_users == 0) _drained?.TrySetResult();
        }
    }

    private async ValueTask<SQLiteAsyncConnection> OpenAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (Volatile.Read(ref _ready) is { } ready) return ready;

        await _opening.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_ready is not null) return _ready;

            // File.Exists can also return false for an inaccessible file.
            // Only a missing file permits initial key creation.
            var parent = Path.GetDirectoryName(_path) ?? throw new IOException("Missing database directory.");
            Directory.CreateDirectory(parent);
            var missing = false;
            try { File.GetAttributes(_path); }
            catch (FileNotFoundException) { missing = true; }

            var key = await _resolveKey(missing).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(key))
                throw new InvalidOperationException("The local database key is unavailable.");

            ct.ThrowIfCancellationRequested();
            var flags = SQLiteOpenFlags.ReadWrite | SQLiteOpenFlags.FullMutex;
            if (missing) flags |= SQLiteOpenFlags.Create;
            var options = new SQLiteConnectionString(_path, flags, storeDateTimeAsTicks: true, key: key);
            var connection = new SQLiteAsyncConnection(options);
            try
            {
                await connection.RunInTransactionAsync(db =>
                {
                    if (string.IsNullOrWhiteSpace(db.ExecuteScalar<string>("PRAGMA cipher_version")))
                        throw new InvalidOperationException("The SQLCipher provider is unavailable.");
                    _ = db.ExecuteScalar<int>("SELECT count(*) FROM sqlite_master");
                    _migrate(db);
                }).ConfigureAwait(false);
                Volatile.Write(ref _ready, connection);
                return connection;
            }
            catch
            {
                await connection.CloseAsync().ConfigureAwait(false);
                throw;
            }
        }
        finally
        {
            _opening.Release();
        }
    }

    public ValueTask DisposeAsync()
    {
        lock (_lifetime)
        {
            if (_shutdown is not null) return new ValueTask(_shutdown);
            if (_users > 0) _drained = new(TaskCreationOptions.RunContinuationsAsynchronously);
            _shutdown = CloseAfterUseAsync(_drained?.Task ?? Task.CompletedTask);
            return new ValueTask(_shutdown);
        }
    }

    private async Task CloseAfterUseAsync(Task drained)
    {
        await drained.ConfigureAwait(false);
        if (Interlocked.Exchange(ref _ready, null) is { } db)
            await db.CloseAsync().ConfigureAwait(false);
        _opening.Dispose();
    }
}
