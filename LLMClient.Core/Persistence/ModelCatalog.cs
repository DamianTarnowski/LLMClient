using LLMClient.Core.Models;

namespace LLMClient.Core.Persistence;

public sealed record StoredModel(int Id);
public sealed record MissingModel;
public sealed record SettingRequired;
public sealed record PendingSetting(int Id);
public union ModelSaveResult(StoredModel, MissingModel, SettingRequired, PendingSetting);

/// <summary>Serialize model metadata changes and the corresponding device-store operations.</summary>
public sealed class ModelCatalog(LocalDatabase store)
{
    private readonly SemaphoreSlim _changes = new(1, 1);

    public async Task<List<AiModel>> ReadAsync(Func<int, Task<string?>> readSetting)
    {
        await _changes.WaitAsync();
        try
        {
            List<AiModel> models;
            using (var lease = await store.AcquireAsync())
                models = await lease.Connection.Table<AiModel>().OrderBy(m => m.Id).ToListAsync();
            foreach (var model in models)
            {
                model.IsPersisted = true;
                if (model.RequiresApiKey && !model.SettingPending)
                    model.ApiKey = await readSetting(model.Id) ?? string.Empty;
            }
            return models;
        }
        finally
        {
            _changes.Release();
        }
    }

    public async Task<ModelSaveResult> SaveAsync(AiModel edited, Func<int, Task>? saveSetting = null,
        Func<int, Task>? removeSetting = null)
    {
        // Capture the form before an await. Never put the device setting in a database row.
        var row = new AiModel
        {
            Id = edited.Id,
            Name = edited.Name,
            Provider = edited.Provider,
            Endpoint = edited.Endpoint,
            ModelId = edited.ModelId,
            IsActive = edited.IsActive,
            SupportsImages = edited.SupportsImages,
            SupportsStreaming = edited.SupportsStreaming
        };

        await _changes.WaitAsync();
        try
        {
            using var lease = await store.AcquireAsync();
            var db = lease.Connection;
            // Another save of the same draft may just have assigned its ID.
            if (row.Id == 0) row.Id = edited.Id;
            // Older releases sometimes stored a real row at zero.
            var known = row.Id != 0 || edited.IsPersisted;
            var previous = known ? await db.FindAsync<AiModel>(row.Id) : null;
            if (known && previous is null) return new MissingModel();

            if (saveSetting is null && row.RequiresApiKey &&
                (previous is null || previous.SettingPending || previous.Provider != row.Provider ||
                 !string.Equals(previous.Endpoint, row.Endpoint, StringComparison.Ordinal)))
                return new SettingRequired();

            if (previous is { RequiresApiKey: true } && !row.RequiresApiKey)
                saveSetting = removeSetting ?? throw new ArgumentNullException(nameof(removeSetting));


            // SQLite and the device store cannot share a transaction. Record an
            // unfinished edit explicitly. Restarting cannot pair a changed
            // endpoint with a previous setting or activate a partial profile.
            row.SettingPending = saveSetting is not null;
            if (previous is null)
                await db.InsertAsync(row);
            else if (await db.UpdateAsync(row) == 0)
                return new MissingModel();

            if (saveSetting is not null)
            {
                try
                {
                    await saveSetting(row.Id);
                }
                catch (Exception original)
                {
                    try
                    {
                        if (previous is null) await db.DeleteAsync(row);
                        else await db.UpdateAsync(previous);
                    }
                    catch (Exception recovery)
                    {
                    // A second insert would strand the partially edited row.
                    // Retry by its allocated ID, even after a failed rollback.
                    edited.Id = row.Id;
                    edited.IsPersisted = true;
                    edited.SettingPending = true;
                    System.Diagnostics.Debug.WriteLine(
                        $"Profile recovery failed ({original.GetType().Name}, {recovery.GetType().Name}).");
                    return new PendingSetting(row.Id);
                    }
                    throw;
                }

                row.SettingPending = false;
                try
                {
                    if (await db.UpdateAsync(row) == 0) return new MissingModel();
                }
                catch (SQLite.SQLiteException)
                {
                    edited.Id = row.Id;
                    edited.IsPersisted = true;
                    edited.SettingPending = true;
                    return new PendingSetting(row.Id);
                }
            }

            edited.Id = row.Id;
            edited.IsPersisted = true;
            edited.SettingPending = false;
            return new StoredModel(row.Id);
        }
        finally
        {
            _changes.Release();
        }
    }

    public async Task DeleteAsync(AiModel model, Func<int, Task> removeSetting)
    {
        await _changes.WaitAsync();
        try
        {
            var id = model.Id;
            if (id < 0 || (id == 0 && !model.IsPersisted)) return;
            using var lease = await store.AcquireAsync();
            var db = lease.Connection;
            // Do not let a failed second step reactivate a half-removed
            // profile. The row stays available for an explicit retry.
            if (await db.ExecuteAsync("UPDATE AiModel SET SettingPending = 1 WHERE Id = ?", id) == 0) return;
            model.SettingPending = true;
            await removeSetting(id);
            await db.DeleteAsync<AiModel>(id);
        }
        finally
        {
            _changes.Release();
        }
    }
}
