using System.Threading;
using System.Threading.Tasks;
using Goblin.Application.GitRepositories;
using Goblin.Application.Work;
using Goblin.Application.Workspaces;
using Goblin.Contracts.Runtime;
using Goblin.Core.Work;
using Goblin.Execution;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace Goblin.Web;

internal static class GitRepositoryEndpoints
{
    public static void Map(WebApplication app)
    {
        app.MapGet("/internal/repository/{attemptId:long}/input", Input);
        app.MapPost("/internal/repository/{attemptId:long}/operation-id", ReserveOperationIdAsync);
        app.MapPost("/internal/repository/{attemptId:long}/{operationId:long}/{kind}", EnqueueAsync);
        app.MapGet("/internal/repository/{attemptId:long}/operations/{operationId:long}", StatusAsync);
        app.MapGet("/internal/repository/{attemptId:long}/current", CurrentAsync);
        app.MapGet("/internal/repository/{attemptId:long}/setup-memory", ReadSetupAsync);
        app.MapPost("/internal/repository/{attemptId:long}/setup-memory", SaveSetupAsync);
        app.MapPost("/internal/repository/{attemptId:long}/checkpoint", CheckpointAsync);
        app.MapPost("/internal/repository/{attemptId:long}/steering/claim", ClaimSteeringAsync);
        app.MapPost("/internal/repository/{attemptId:long}/steering/receipt", RecordSteeringAsync);
    }

    private static IResult Input(long attemptId, GitRepositoryBroker broker) =>
        Results.File(broker.InputPath(attemptId), "application/octet-stream");

    private static async Task<IResult> ReserveOperationIdAsync(long attemptId, GitRepositoryBroker broker, CancellationToken token) =>
        Results.Json(await broker.ReserveOperationIdAsync(attemptId, token));

    private static async Task<IResult> EnqueueAsync(long attemptId, long operationId, string kind, HttpContext context, GitRepositoryBroker broker)
    {
        if (!GitRepositoryOperationNames.TryParse(kind, out GitRepositoryOperationKind operation))
            throw new ApplicationFailure("repository_operation_unavailable");
        return Results.Json(await broker.EnqueueAsync(attemptId, operationId, operation, context.Request.Body, context.RequestAborted));
    }

    private static async Task<IResult> StatusAsync(long attemptId, long operationId, GitRepositoryBroker broker, CancellationToken token) =>
        Results.Json(await broker.StatusAsync(attemptId, operationId, token));

    private static async Task<IResult> CurrentAsync(long attemptId, GitRepositoryBroker broker, CancellationToken token) =>
        Results.Json(await broker.CurrentAsync(attemptId, token), ExecutionFiles.Json);

    private static async Task<IResult> ReadSetupAsync(long attemptId, GitRepositorySetupStore store, CancellationToken token) =>
        Results.Json(await store.ReadAsync(attemptId, token), ExecutionFiles.Json);

    private static async Task<IResult> SaveSetupAsync(long attemptId, HttpContext context, GitRepositorySetupStore store)
    {
        await store.SaveAsync(attemptId, context.Request.Body, context.RequestAborted);
        return Results.NoContent();
    }

    private static async Task<IResult> CheckpointAsync(long attemptId, HttpContext context, WorkspaceCheckpointCoordinator checkpoints)
    {
        WorkspaceCheckpointWrite request = await ApiRequest.ReadBodyAsync<WorkspaceCheckpointWrite>(context.Request, ExecutionFiles.Json);
        return Results.Json(await checkpoints.SaveAsync(attemptId, request.TurnNumber, request.CommitSha, context.RequestAborted), ExecutionFiles.Json);
    }

    private static async Task<IResult> ClaimSteeringAsync(long attemptId, HttpContext context, ExternalSteeringStore steering)
    {
        ExecutionSteeringTurn turn = await ApiRequest.ReadBodyAsync<ExecutionSteeringTurn>(context.Request, ExecutionFiles.Json);
        ValidateSteeringTurn(attemptId, turn);
        return await steering.ClaimAsync(turn, context.RequestAborted) is { } message
            ? Results.Json(message, ExecutionFiles.Json) : Results.NoContent();
    }

    private static async Task<IResult> RecordSteeringAsync(long attemptId, HttpContext context, ExternalSteeringStore steering)
    {
        ExecutionSteeringReceipt receipt = await ApiRequest.ReadBodyAsync<ExecutionSteeringReceipt>(context.Request, ExecutionFiles.Json);
        ValidateSteeringTurn(attemptId, receipt.Turn);
        if (receipt.MessageId <= 0 || !System.Enum.IsDefined(receipt.Outcome))
            throw new ApplicationFailure("repository_operation_unavailable");
        await steering.RecordAsync(receipt, context.RequestAborted);
        return Results.NoContent();
    }

    private static void ValidateSteeringTurn(long attemptId, ExecutionSteeringTurn? turn)
    {
        if (turn is null || turn.AttemptId != attemptId || turn.WorkId <= 0 || turn.TurnNumber <= 0 ||
            turn.SessionReference is not { Length: > 0 and <= 256 } || turn.OperationReference is not { Length: > 0 and <= 256 })
            throw new ApplicationFailure("repository_operation_unavailable");
    }
}
