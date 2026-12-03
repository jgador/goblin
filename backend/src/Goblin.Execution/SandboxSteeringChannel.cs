using System;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading;
using System.Threading.Tasks;
using Goblin.Contracts.Runtime;

namespace Goblin.Execution;

public sealed class SandboxSteeringChannel : IExecutionSteeringChannel, IDisposable
{
    private HttpClient? _client;

    public async Task<ExecutionSteeringMessage?> TakeAsync(ExecutionSteeringTurn turn, CancellationToken token)
    {
        HttpClient client = await GetClientAsync();
        using HttpResponseMessage response = await client.PostAsJsonAsync($"/internal/repository/{turn.AttemptId}/steering/claim", turn, ExecutionFiles.Json, token);
        response.EnsureSuccessStatusCode();
        return response.StatusCode == HttpStatusCode.NoContent ? null :
            await response.Content.ReadFromJsonAsync<ExecutionSteeringMessage>(ExecutionFiles.Json, token);
    }

    public async Task RecordAsync(ExecutionSteeringReceipt receipt, CancellationToken token)
    {
        HttpClient client = await GetClientAsync();
        using HttpResponseMessage response = await client.PostAsJsonAsync($"/internal/repository/{receipt.Turn.AttemptId}/steering/receipt", receipt, ExecutionFiles.Json, token);
        response.EnsureSuccessStatusCode();
    }

    private async Task<HttpClient> GetClientAsync() => _client ??= await GitRepositoryClient.ClientAsync();

    public void Dispose() => _client?.Dispose();
}
