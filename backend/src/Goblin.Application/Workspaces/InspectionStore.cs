using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Goblin.Application.GitRepositories;
using Goblin.Application.Runtime;
using Goblin.Application.Work;
using Goblin.Contracts;
using Goblin.Contracts.Runtime;
using Goblin.Core.Work;
using Goblin.Persistence;
using Goblin.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Wolverine.EntityFrameworkCore;

namespace Goblin.Application.Workspaces;

public sealed class StartInspection
{
    public StartInspection(long id)
    {
        Id = id;
    }

    public long Id { get; init; }
}

public sealed class StopInspection
{
    public StopInspection(long id)
    {
        Id = id;
    }

    public long Id { get; init; }
}

public sealed class InspectionView
{
    public InspectionView(long id, long workId, long attemptId, InspectionState state)
    {
        Id = id;
        WorkId = workId;
        AttemptId = attemptId;
        State = state;
    }

    public long Id { get; init; }

    public long WorkId { get; init; }

    public long AttemptId { get; init; }

    public InspectionState State { get; init; }
}

public sealed class InspectionStore
{
    private readonly IDbContextFactory<GoblinDbContext> _factory;
    private readonly WorkOutboxFactory _outboxes;
    private readonly WorkspaceLimits _limits;

    public InspectionStore(IDbContextFactory<GoblinDbContext> factory, WorkOutboxFactory outboxes, WorkspaceLimits limits)
    { _factory = factory; _outboxes = outboxes; _limits = limits; }

    public async Task<InspectionView[]> ListAsync(long workId, CancellationToken token)
    {
        await using GoblinDbContext db = await _factory.CreateDbContextAsync(token);
        return await db.WorkspaceSessions.AsNoTracking().Where(x => x.WorkId == workId).OrderByDescending(x => x.CreatedAt)
            .Select(x => new InspectionView(x.Id, x.WorkId, x.AttemptId, ContractValue.Parse<InspectionState>(x.State))).ToArrayAsync(token);
    }

    public async Task<InspectionView> OpenAsync(long workId, long id, long attemptId, CancellationToken token)
    {
        if (id <= 0) throw new ApplicationFailure("invalid_command");
        await using GoblinDbContext db = await _factory.CreateDbContextAsync(token);
        await using IDbContextTransaction tx = await ApplicationTransaction.BeginAsync(db, token);
        WorkspaceSession? row = await db.WorkspaceSessions.SingleOrDefaultAsync(x => x.Id == id, token);
        if (row is not null)
        {
            if (row.WorkId != workId || row.AttemptId != attemptId) throw new ApplicationFailure("command_id_reused");
            return View(row);
        }
        Persistence.Entities.WorkItem workRow = await db.WorkItems.SingleOrDefaultAsync(x => x.Id == workId, token) ?? throw new ApplicationFailure("work_not_found");
        WorkSnapshot work = WorkStatePersistence.Snapshot(workRow);
        if (!WorkWorkspace.RetainsVolume(work.Status))
            throw new ApplicationFailure("workspace_closed");
        if (await WorkspacePublicationStore.Pending(db).AnyAsync(x => x.Attempt.WorkId == workId, token))
            throw new ApplicationFailure("publication_in_progress");
        if (await WorkspaceSessionQueries.Active(db.WorkspaceSessions).AnyAsync(x => x.WorkId == workId, token))
            throw new ApplicationFailure("workspace_session_exists");
        AttemptSnapshot? attempt = work.Attempts.SingleOrDefault(x => x.Id == attemptId && x.Target.GitRepository is not null) ?? throw new ApplicationFailure("workspace_not_found");
        WorkWorkspace workspace = work.Workspace ?? throw new ApplicationFailure("workspace_not_found");
        WorkspaceSessionRules.RequireOpenable(attempt.Status);
        if (workspace.AttemptId != attemptId) throw new ApplicationFailure("workspace_not_found");
        WorkspaceSessionRules.RequireOpenable(work.Attempts[^1].Status);
        if (work.Attempts[^1].CleanupPending ||
            (work.Attempts[^1].Status is AttemptStatus.Waiting or AttemptStatus.Queued && !work.Attempts[^1].ReleaseWorkspace))
            throw new ApplicationFailure("workspace_unavailable");
        row = new()
        {
            Id = id,
            WorkId = workId,
            AttemptId = attemptId,
            SourceVolume = workspace.EnvironmentReference,
            State = nameof(InspectionState.Queued),
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };
        db.WorkspaceSessions.Add(row);
        IDbContextOutbox outbox = _outboxes.Create(db);
        await outbox.PublishAsync(new StartInspection(id));
        await outbox.SaveChangesAndFlushMessagesAsync(token);
        return View(row);
    }

    public async Task StopAsync(long workId, long id, CancellationToken token)
    {
        await using GoblinDbContext db = await _factory.CreateDbContextAsync(token);
        await using IDbContextTransaction tx = await ApplicationTransaction.BeginAsync(db, token);
        WorkspaceSession row = await db.WorkspaceSessions.SingleOrDefaultAsync(x => x.Id == id && x.WorkId == workId, token) ?? throw new ApplicationFailure("workspace_not_found");
        if (row.State == nameof(InspectionState.Stopped)) return;
        row.State = nameof(InspectionState.Stopping); row.UpdatedAt = DateTime.UtcNow;
        IDbContextOutbox outbox = _outboxes.Create(db);
        await outbox.PublishAsync(new StopInspection(id));
        await outbox.SaveChangesAndFlushMessagesAsync(token);
    }

    internal static async Task StopForWorkClosureAsync(GoblinDbContext db, IDbContextOutbox outbox, long workId,
        DateTimeOffset now, CancellationToken token)
    {
        WorkspaceSession? session = await WorkspaceSessionQueries.Active(db.WorkspaceSessions)
            .SingleOrDefaultAsync(x => x.WorkId == workId, token);
        if (session is null || session.State == nameof(InspectionState.Stopping)) return;
        session.State = nameof(InspectionState.Stopping);
        session.UpdatedAt = now.UtcDateTime;
        await outbox.PublishAsync(new StopInspection(session.Id));
    }

    internal async Task<bool> HasActiveAsync(long workId, CancellationToken token)
    {
        await using GoblinDbContext db = await _factory.CreateDbContextAsync(token);
        return await WorkspaceSessionQueries.Active(db.WorkspaceSessions)
            .AnyAsync(x => x.WorkId == workId, token);
    }

    public async Task<InspectionAllocation?> ClaimAsync(long id, CancellationToken token)
    {
        await using GoblinDbContext db = await _factory.CreateDbContextAsync(token);
        await using IDbContextTransaction tx = await ApplicationTransaction.BeginAsync(db, token);
        WorkspaceSession row = await db.WorkspaceSessions.SingleAsync(x => x.Id == id, token);
        if (row.State != nameof(InspectionState.Queued)) return null;
        if (await ResourceReservations.Attempts(db.ExecutionAttempts)
            .AnyAsync(x => x.WorkId == row.WorkId && x.GithubConnectionId != null, token)) return null;
        int occupied = await ResourceReservations.CountSandboxesAsync(db,
            ResourceReservations.Attempts(db.ExecutionAttempts), token);
        if (occupied >= _limits.MaxSandboxes) return null;
        row.State = nameof(InspectionState.Starting); row.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(token); await tx.CommitAsync(token);
        return Allocation(row);
    }

    public async Task<InspectionAllocation> GetAsync(long id, CancellationToken token)
    {
        await using GoblinDbContext db = await _factory.CreateDbContextAsync(token);
        return Allocation(await db.WorkspaceSessions.AsNoTracking().SingleAsync(x => x.Id == id, token));
    }

    public async Task<InspectionView> RequireAvailableAsync(long workId, long id, CancellationToken token)
    {
        await using GoblinDbContext db = await _factory.CreateDbContextAsync(token);
        WorkspaceSession row = await db.WorkspaceSessions.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id && x.WorkId == workId && x.State == nameof(InspectionState.Available), token)
            ?? throw new ApplicationFailure("workspace_unavailable");
        return View(row);
    }

    public async Task ObserveAsync(long id, InspectionObservation observed, CancellationToken token)
    {
        await using GoblinDbContext db = await _factory.CreateDbContextAsync(token);
        await using IDbContextTransaction tx = await ApplicationTransaction.BeginAsync(db, token);
        WorkspaceSession row = await db.WorkspaceSessions.SingleAsync(x => x.Id == id, token);
        row.State = WorkspaceSessionRules.Observe(ContractValue.Parse<InspectionState>(row.State), observed).ToString(); row.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(token); await tx.CommitAsync(token);
    }

    public async Task<InspectionView[]> PendingAsync(CancellationToken token)
    {
        await using GoblinDbContext db = await _factory.CreateDbContextAsync(token);
        return await WorkspaceSessionQueries.RequiringObservation(db.WorkspaceSessions.AsNoTracking())
            .Select(x => new InspectionView(x.Id, x.WorkId, x.AttemptId, ContractValue.Parse<InspectionState>(x.State))).ToArrayAsync(token);
    }

    private static InspectionView View(Persistence.Entities.WorkspaceSession x) => new(x.Id, x.WorkId, x.AttemptId, ContractValue.Parse<InspectionState>(x.State));

    private static InspectionAllocation Allocation(Persistence.Entities.WorkspaceSession x) => new(x.Id, x.WorkId, x.AttemptId, x.SourceVolume);
}
