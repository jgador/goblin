using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Goblin.Contracts.Runtime;
using Goblin.Core.Work;
using Goblin.Persistence;
using Goblin.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Goblin.Application.Work;

internal enum ExternalSteeringState
{
    Pending,
    Claimed,
    Delivered,
    Unavailable,
    Uncertain
}

public sealed class ExternalSteeringStore
{
    private readonly IDbContextFactory<GoblinDbContext> _factory;

    public ExternalSteeringStore(IDbContextFactory<GoblinDbContext> factory) => _factory = factory;

    public async Task<ExecutionSteeringMessage?> ClaimAsync(ExecutionSteeringTurn turn, CancellationToken token)
    {
        await using GoblinDbContext db = await _factory.CreateDbContextAsync(token);
        IQueryable<ExternalMessage> pending = AuthorizedMessages(db).Where(message => message.WorkId == turn.WorkId &&
            message.SteeringAttemptId == turn.AttemptId && message.SteeringTurnNumber == turn.TurnNumber &&
            message.SteeringState == nameof(ExternalSteeringState.Pending));
        if (!await pending.AnyAsync(token)) return null;

        await using IDbContextTransaction transaction = await ApplicationTransaction.BeginAsync(db, token);
        Persistence.Entities.WorkItem? row = await db.WorkItems.AsNoTracking().SingleOrDefaultAsync(item => item.Id == turn.WorkId, token);
        if (row is null || !IsRunning(WorkStatePersistence.Snapshot(row), turn)) return null;
        ExternalMessage? message = await pending.OrderBy(item => item.Id).FirstOrDefaultAsync(token);
        if (message is null) return null;
        message.SteeringState = nameof(ExternalSteeringState.Claimed);
        message.SteeringSessionReference = turn.SessionReference;
        message.SteeringOperationReference = turn.OperationReference;
        await db.SaveChangesAsync(token);
        // A lost claim response leaves an uncertain delivery. It cannot issue another permission to send.
        await transaction.CommitAsync(token);
        return new(message.Id, message.SteeringContextId!.Value, message.Body!);
    }

    public async Task RecordAsync(ExecutionSteeringReceipt receipt, CancellationToken token)
    {
        if (!Enum.IsDefined(receipt.Outcome)) return;
        ExecutionSteeringTurn turn = receipt.Turn;
        await using GoblinDbContext db = await _factory.CreateDbContextAsync(token);
        await db.ExternalMessages.Where(message => message.Id == receipt.MessageId && message.WorkId == turn.WorkId &&
            message.SteeringAttemptId == turn.AttemptId && message.SteeringTurnNumber == turn.TurnNumber &&
            message.SteeringSessionReference == turn.SessionReference && message.SteeringOperationReference == turn.OperationReference &&
            message.SteeringState == nameof(ExternalSteeringState.Claimed))
            .ExecuteUpdateAsync(setters => setters.SetProperty(message => message.SteeringState, receipt.Outcome.ToString()), token);
    }

    internal static Task<int> SettleEndedTurnAsync(GoblinDbContext db, long workId, bool cancelling, CancellationToken token) =>
        db.ExternalMessages.Where(message => message.WorkId == workId &&
            (message.SteeringState == nameof(ExternalSteeringState.Pending) ||
             !cancelling && message.SteeringState == nameof(ExternalSteeringState.Claimed)))
            .ExecuteUpdateAsync(setters => setters.SetProperty(message => message.SteeringState,
                message => message.SteeringState == nameof(ExternalSteeringState.Pending)
                    ? nameof(ExternalSteeringState.Unavailable) : nameof(ExternalSteeringState.Uncertain)), token);

    internal static IQueryable<ExternalMessage> AuthorizedMessages(GoblinDbContext db) =>
        db.ExternalMessages.Where(message => db.ExternalIdentities.Any(identity => identity.InstallationId == message.InstallationId &&
            identity.WorkspaceId == message.WorkspaceId && identity.UserId == message.UserId && identity.Enabled &&
            identity.LocalActor == nameof(LocalActor.Owner)));

    internal static ExecutionSteeringTurn? RunningTurn(WorkSnapshot work) =>
        work.Attempts.LastOrDefault() is
        {
            Status: AttemptStatus.Running, Session:
            {
                SessionReference: { Length: > 0 } session,
                OperationReference: { Length: > 0 } operation
            }
        } attempt
            ? new(work.Id, attempt.Id, attempt.TurnNumber, session, operation) : null;

    private static bool IsRunning(WorkSnapshot work, ExecutionSteeringTurn turn) => RunningTurn(work) == turn;
}
