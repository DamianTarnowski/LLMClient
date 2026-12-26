using LLMClient.Core.Persistence;

namespace LLMClient.Services;

/// <summary>Per-response writers keep independent conversations isolated.</summary>
public interface IStreamingBatchService
{
    MessageTextWriter Open(Message message);
}

public sealed class StreamingBatchService(DatabaseService database) : IStreamingBatchService
{
    public MessageTextWriter Open(Message message) => new(database.History, message);
}
