using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Goblin.Contracts.Runtime;

namespace Goblin.Execution;

public sealed class TextSteeringChannel : IExecutionSteeringChannel
{
    private readonly string _directory;

    public TextSteeringChannel(string directory) => _directory = directory;

    internal Task SendAsync(ExecutionSteeringTurn turn, ExecutionSteeringMessage message, CancellationToken token) =>
        ExecutionFiles.WriteAsync(PathFor(message.Id, "request"), new TextSteeringRequest(turn, message), token);

    public async Task<ExecutionSteeringMessage?> TakeAsync(ExecutionSteeringTurn turn, CancellationToken token)
    {
        foreach (string path in Directory.EnumerateFiles(_directory, "steering-*.request").OrderBy(path => path, System.StringComparer.Ordinal))
        {
            TextSteeringRequest? request = await ExecutionFiles.ReadAsync<TextSteeringRequest>(path, token);
            if (request?.Turn != turn) continue;
            // The execution reservation allows only one consumer. Remove the
            // request before the RPC, including if the controller is offline.
            File.Delete(path);
            return request.Message;
        }
        return null;
    }

    public Task RecordAsync(ExecutionSteeringReceipt receipt, CancellationToken token) =>
        ExecutionFiles.WriteAsync(PathFor(receipt.MessageId, "receipt"), receipt, token);

    internal async Task<ExecutionSteeringReceipt[]> ReadReceiptsAsync(CancellationToken token)
    {
        if (!Directory.Exists(_directory)) return [];
        var receipts = new System.Collections.Generic.List<ExecutionSteeringReceipt>();
        foreach (string path in Directory.EnumerateFiles(_directory, "steering-*.receipt"))
            if (await ExecutionFiles.ReadAsync<ExecutionSteeringReceipt>(path, token) is { } receipt) receipts.Add(receipt);
        return [.. receipts];
    }

    internal void RemoveReceipt(long messageId) => File.Delete(PathFor(messageId, "receipt"));

    internal void ClearRequests()
    {
        if (!Directory.Exists(_directory)) return;
        foreach (string path in Directory.EnumerateFiles(_directory, "steering-*.request")) File.Delete(path);
    }

    private string PathFor(long id, string extension) =>
        Path.Combine(_directory, "steering-" + id.ToString("D19", CultureInfo.InvariantCulture) + "." + extension);

    private sealed record TextSteeringRequest(ExecutionSteeringTurn Turn, ExecutionSteeringMessage Message);
}
