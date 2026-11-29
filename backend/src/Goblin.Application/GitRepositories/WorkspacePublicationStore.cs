using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Goblin.Application.Runtime;
using Goblin.Application.Work;
using Goblin.Application.Workspaces;
using Goblin.Contracts;
using Goblin.Contracts.Runtime;
using Goblin.Core.Work;
using Goblin.Persistence;
using Goblin.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Wolverine.EntityFrameworkCore;
using ApplicationCommand = Goblin.Application.Work.WorkCommand;
using CheckpointRow = Goblin.Persistence.Entities.WorkspaceCheckpoint;
using CoreWork = Goblin.Core.Work.WorkItem;

namespace Goblin.Application.GitRepositories;

public sealed class PublishWorkspaceCheckpoint
{
    public PublishWorkspaceCheckpoint(long operationId) => OperationId = operationId;

    public long OperationId { get; init; }
}

public sealed class ReconcileWorkspacePublication
{
    public ReconcileWorkspacePublication(long operationId) => OperationId = operationId;

    public long OperationId { get; init; }
}

internal static class WorkspacePublicationStore
{
    internal static IQueryable<GitRepositoryOperation> Pending(GoblinDbContext db) =>
        db.GitRepositoryOperations.Where(x => x.CheckpointId != null &&
            (x.State == nameof(GitRepositoryOperationState.Queued) || x.State == nameof(GitRepositoryOperationState.Running) ||
                x.State == nameof(GitRepositoryOperationState.Uncertain)));

    internal static async Task<CheckpointRow> RequireCheckpointAsync(GoblinDbContext db, CoreWork work,
        long attemptId, long checkpointId, CancellationToken token, bool requireAccess = true)
    {
        work.RequirePublicationCheckpoint(attemptId, checkpointId);
        if (requireAccess) await GitRepositoryAccess.RequireOperationAsync(db, work.Snapshot(), attemptId, token);
        Core.Work.ExecutionAttempt attempt = work.CurrentAttempt!;
        GitRepositoryChange repository = attempt.Target.GitRepository!;
        string branch = repository.Grant!.Branch;
        return await db.WorkspaceCheckpoints.AsNoTracking().SingleOrDefaultAsync(x => x.Id == checkpointId &&
            x.WorkId == work.Id && x.AttemptId == attemptId && x.TurnNumber == attempt.TurnNumber &&
            x.WorkspaceNumber == attempt.WorkspaceNumber && x.GitRepository == repository.GitRepository && x.Branch == branch, token)
            ?? throw new ApplicationFailure("workspace_changed");
    }

    internal static async Task SubmitAsync(GoblinDbContext db, IDbContextOutbox outbox, CoreWork work,
        ApplicationCommand command, WorkspaceLimits limits, DateTimeOffset now, CancellationToken token)
    {
        CheckpointRow checkpoint = await RequireCheckpointAsync(db, work, command.AttemptId!.Value, command.CheckpointId!.Value, token,
            requireAccess: command.Action == WorkAction.PublishCheckpoint);
        IQueryable<GitRepositoryOperation> operations = db.GitRepositoryOperations.Where(x => x.CheckpointId == checkpoint.Id);
        IQueryable<GitRepositoryOperation> pending = Pending(db).Where(x => x.Attempt.WorkId == work.Id);
        if (command.Action == WorkAction.ReconcilePublication)
        {
            long? operationId = await pending.Where(x => x.CheckpointId == checkpoint.Id &&
                x.State != nameof(GitRepositoryOperationState.Queued)).Select(x => (long?)x.Id).SingleOrDefaultAsync(token) ?? throw new ApplicationFailure("publication_unavailable");
            await outbox.PublishAsync(new ReconcileWorkspacePublication(operationId.Value));
            return;
        }

        if (await pending.AnyAsync(token)) throw new ApplicationFailure("publication_in_progress");
        bool pushed = await SucceededAsync(operations, GitRepositoryOperationKind.Publish, token);
        if (pushed && (!command.OpenDraftPullRequest || await SucceededAsync(operations, GitRepositoryOperationKind.PullRequest, token)))
            return;
        if (!pushed && (await WorkspaceSessionQueries.Active(db.WorkspaceSessions).AnyAsync(x => x.WorkId == work.Id, token) ||
            await ResourceReservations.CountSandboxesAsync(db, ResourceReservations.Attempts(db.ExecutionAttempts), token) >= limits.MaxSandboxes))
            throw new ApplicationFailure("workspace_unavailable");
        work.RequestCheckpointPublication(checkpoint.AttemptId, checkpoint.Id, command.OpenDraftPullRequest, now);
        await QueueAsync(db, outbox, checkpoint.Id, checkpoint.AttemptId, checkpoint.CommitSha,
            pushed ? GitRepositoryOperationKind.PullRequest : GitRepositoryOperationKind.Publish, command.OpenDraftPullRequest, token);
    }

    private static Task<bool> SucceededAsync(IQueryable<GitRepositoryOperation> operations, GitRepositoryOperationKind kind, CancellationToken token) =>
        operations.AnyAsync(x => x.Kind == kind.WireValue() && x.State == nameof(GitRepositoryOperationState.Succeeded), token);

    internal static async Task QueueAsync(GoblinDbContext db, IDbContextOutbox outbox, long checkpointId, long attemptId,
        string commit, GitRepositoryOperationKind kind, bool openDraft, CancellationToken token)
    {
        var operation = new GitRepositoryOperation
        {
            Id = await IdentitySequence.NextAsync(db, IdentityKind.GitRepositoryOperation, token),
            AttemptId = attemptId,
            CheckpointId = checkpointId,
            InspectionId = kind == GitRepositoryOperationKind.Publish ? await IdentitySequence.NextAsync(db, IdentityKind.Inspection, token) : null,
            OpenDraft = kind == GitRepositoryOperationKind.Publish && openDraft,
            Kind = kind.WireValue(),
            State = nameof(GitRepositoryOperationState.Queued),
            Fingerprint = commit,
            CommitSha = commit,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };
        db.GitRepositoryOperations.Add(operation);
        await outbox.PublishAsync(new PublishWorkspaceCheckpoint(operation.Id));
    }
}
