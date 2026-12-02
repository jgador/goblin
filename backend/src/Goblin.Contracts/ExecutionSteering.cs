using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Goblin.Core.Work;

namespace Goblin.Contracts.Runtime;

public sealed record ExecutionSteeringTurn(long WorkId, long AttemptId, int TurnNumber,
    string SessionReference, string OperationReference);

public sealed class ExecutionSteeringMessage
{
    public ExecutionSteeringMessage(long id, long contextId, string text)
    {
        Id = id;
        ContextId = contextId;
        Text = text;
    }

    [JsonPropertyName("id")]
    public long Id { get; }

    [JsonPropertyName("contextId")]
    public long ContextId { get; }

    [JsonPropertyName("text")]
    public string Text { get; }
}

public enum ExecutionSteeringOutcome
{
    Delivered,
    Unavailable,
    Uncertain
}

public sealed record ExecutionSteeringReceipt(ExecutionSteeringTurn Turn, long MessageId, ExecutionSteeringOutcome Outcome);

public interface IExecutionSteeringChannel
{
    Task<ExecutionSteeringMessage?> TakeAsync(ExecutionSteeringTurn turn, CancellationToken token);

    Task RecordAsync(ExecutionSteeringReceipt receipt, CancellationToken token);
}

// Text workers share a private journal with the controller. Sandboxes instead
// claim messages through the capability-authenticated broker.
public interface ILocalExecutionSteering
{
    bool Supports(WorkSnapshot work);

    Task<ExecutionSteeringReceipt[]> ReadReceiptsAsync(WorkSnapshot work, CancellationToken token);

    void RemoveReceipt(WorkSnapshot work, long messageId);

    Task<bool> TrySendAsync(WorkSnapshot work, ExecutionSteeringTurn turn, ExecutionSteeringMessage message, CancellationToken token);
}
