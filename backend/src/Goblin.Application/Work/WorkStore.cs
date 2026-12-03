using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Goblin.Application.GitRepositories;
using Goblin.Application.Runtime;
using Goblin.Application.Workspaces;
using Goblin.Contracts;
using Goblin.Contracts.Runtime;
using Goblin.Core.Work;
using Goblin.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Wolverine.EntityFrameworkCore;
using AttemptRow = Goblin.Persistence.Entities.ExecutionAttempt;
using Receipt = Goblin.Persistence.Entities.WorkCommand;
using Row = Goblin.Persistence.Entities.WorkItem;

namespace Goblin.Application.Work;

// Each operation owns its context; commands also own their outbox. The database
// lock serializes short product transactions, including connection reservations.
// No runtime/network operation may run under it. PostgreSQL also enforces capacity.
public sealed partial class WorkStore
{
    private readonly IDbContextFactory<GoblinDbContext> _dbFactory;
    private readonly WorkOutboxFactory _outboxes;
    private readonly IWorkTitleGenerator _titles;
    private readonly WorkspaceLimits _limits;
    private readonly IGitRepositoryCatalog? _gitRepositoryCatalog;

    public WorkStore(IDbContextFactory<GoblinDbContext> dbFactory, WorkOutboxFactory outboxes,
        IWorkTitleGenerator titles, WorkspaceLimits? limits = null, IGitRepositoryCatalog? gitRepositoryCatalog = null)
    {
        _dbFactory = dbFactory;
        _outboxes = outboxes;
        _titles = titles;
        _limits = limits ?? new();
        _gitRepositoryCatalog = gitRepositoryCatalog;
    }

    public static readonly long DefaultAgentId = 1;

    public async Task<WorkView[]> ListAsync(CancellationToken token = default, long? projectId = null)
    {
        await using GoblinDbContext db = await _dbFactory.CreateDbContextAsync(token);
        IQueryable<Row> query = db.WorkItems.AsNoTracking();
        if (projectId is { } id) query = query.Where(x => x.GitRepositoryId == id);
        Row[] rows = await query.OrderByDescending(x => x.UpdatedAt)
            .ThenBy(x => x.Id).ToArrayAsync(token);
        return [.. rows.Select(View)];
    }

    public async Task<WorkView[]> ListPageAsync(long afterWorkId, int limit, CancellationToken token = default)
    {
        if (afterWorkId < 0 || limit is < 1 or > 100) throw new ApplicationFailure("invalid_command");
        await using GoblinDbContext db = await _dbFactory.CreateDbContextAsync(token);
        Row[] rows = await db.WorkItems.AsNoTracking().Where(x => x.Id > afterWorkId)
            .OrderBy(x => x.Id).Take(limit).ToArrayAsync(token);
        return [.. rows.Select(View)];
    }

    public async Task<WorkView> GetAsync(long id, CancellationToken token = default)
    {
        await using GoblinDbContext db = await _dbFactory.CreateDbContextAsync(token);
        return View(await db.WorkItems.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, token)
            ?? throw new ApplicationFailure("work_not_found"));
    }

    public async Task<AgentView[]> AgentsAsync(CancellationToken token = default)
    {
        await using GoblinDbContext db = await _dbFactory.CreateDbContextAsync(token);
        return await db.Agents.AsNoTracking().OrderBy(x => x.Name)
            .Select(x => new AgentView(x.Id, x.Name, x.ConnectionId, x.Model)).ToArrayAsync(token);
    }

    public async Task<string[]> GitRepositorySuggestionsAsync(WorkSnapshot work, CancellationToken token = default)
    {
        await using GoblinDbContext db = await _dbFactory.CreateDbContextAsync(token);
        return await GitRepositorySuggestionsAsync(db, work, null, token);
    }

    private static async Task<string[]> GitRepositorySuggestionsAsync(GoblinDbContext db, WorkSnapshot work,
        string? answer, CancellationToken token) => GitRepositoryReferences.Find(work,
            await db.GithubRepositories.Select(x => x.Name).ToArrayAsync(token), answer);

    public async Task<WorkView> ApplyAsync(WorkCommand command, CancellationToken token = default)
    {
        WorkCommandPolicy.Validate(command);
        WorkView? replay = await ReplayAsync(command, token);
        if (replay is not null) return replay;
        string? title = CreatesWork(command.Action) ? await GenerateTitleAsync(command.Text, token) : null;
        GitRepositoryProposal? proposal = await ProposalAsync(command, token);
        await using GoblinDbContext db = await _dbFactory.CreateDbContextAsync(token);
        await using IDbContextTransaction transaction = await ApplicationTransaction.BeginAsync(db, token);
        IDbContextOutbox outbox = _outboxes.Create(db);
        WorkView view = await ApplyInTransactionAsync(db, outbox, command, proposal, title, token);
        await outbox.SaveChangesAndFlushMessagesAsync(token);
        return view;
    }

    internal async Task<string> GenerateTitleAsync(string? description, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(description)) throw new ApplicationFailure("invalid_command");
        string? title;
        try { title = await _titles.GenerateAsync(description, token); }
        catch (ConnectionFailure)
        {
            token.ThrowIfCancellationRequested();
            throw new ApplicationFailure("work_title_failed");
        }
        if (title is null) throw new ApplicationFailure("work_title_connection_required");
        return WorkTitle.Normalize(title) ?? throw new ApplicationFailure("work_title_failed");
    }

    // Conversation adapters share these exact commands and product checks.
    // Their actor authorization, source receipt and commands use one transaction.
    internal Task<WorkView> ApplyConversationCommandAsync(GoblinDbContext db, IDbContextOutbox outbox,
        WorkCommand command, CancellationToken token, string? title = null)
    {
        WorkCommandPolicy.ValidateConversation(command);
        return ApplyInTransactionAsync(db, outbox, command, null, title, token, externalConversation: true);
    }

    private async Task<WorkView> ApplyInTransactionAsync(GoblinDbContext db, IDbContextOutbox outbox,
        WorkCommand command, GitRepositoryProposal? proposal, string? title, CancellationToken token, bool externalConversation = false)
    {
        string fingerprint = WorkCommandPolicy.Fingerprint(command);
        Receipt? receipt = await db.WorkCommands.SingleOrDefaultAsync(x => x.Id == command.CommandId, token);
        if (receipt is not null)
        {
            if (receipt.Fingerprint != fingerprint) throw new ApplicationFailure("command_id_reused");
            return JsonSerializer.Deserialize<WorkView>(receipt.Response, ContractJson.Options)!;
        }

        DateTimeOffset now = DateTimeOffset.UtcNow;
        Row? row = await db.WorkItems.SingleOrDefaultAsync(x => x.Id == command.WorkId, token);
        WorkItem work;
        if (CreatesWork(command.Action))
        {
            if (row is not null) throw new ApplicationFailure("work_already_exists");
            work = new(command.WorkId, command.Text ?? "", now,
                title ?? throw new InvalidOperationException("Work creation requires a prepared title."));
            work.Assign(DefaultAgentId, now);
            if (command.ProjectId is { } id && !await db.GithubRepositories.AnyAsync(x => x.Id == id && x.Enabled, token))
                throw new ApplicationFailure("project_unavailable");
            row = new() { Id = work.Id, GitRepositoryId = command.ProjectId, CreatedAt = now.UtcDateTime, Version = 0 };
            db.WorkItems.Add(row);
        }
        else
        {
            if (row is null) throw new ApplicationFailure("work_not_found");
            if (command.ExpectedVersion != row.Version) throw new ApplicationFailure("work_changed");
            work = WorkStatePersistence.Restore(row);
            if (command.Action is not (WorkAction.PublishCheckpoint or WorkAction.ReconcilePublication or WorkAction.Rename or WorkAction.AddContext) &&
                await WorkspacePublicationStore.Pending(db).AnyAsync(x => x.Attempt.WorkId == work.Id, token))
                throw new ApplicationFailure("publication_in_progress");
        }

        switch (command.Action)
        {
            case WorkAction.Create: break;
            case WorkAction.PublishCheckpoint:
            case WorkAction.ReconcilePublication:
                if (row.GitRepositoryId is null) throw new ApplicationFailure("publication_unavailable");
                await WorkspacePublicationStore.SubmitAsync(db, outbox, work, command, _limits, now, token);
                break;
            case WorkAction.Rename:
                work.Rename(command.Text, now);
                break;
            case WorkAction.Assign:
                long agentId = command.AgentId ?? throw new ApplicationFailure("agent_required");
                if (!await db.Agents.AnyAsync(x => x.Id == agentId, token)) throw new ApplicationFailure("agent_not_found");
                work.Assign(agentId, now);
                break;
            case WorkAction.RunInProject:
                if (row.GitRepositoryId is not null || LastRepository(work.Snapshot()) is not null)
                    throw new ApplicationFailure("repository_requires_new_work");
                row.GitRepositoryId = command.ProjectId!.Value;
                ExecutionTarget? handoff = work.GitRepositoryRequest?.Target ??
                    (work.Attention?.Reason == AttentionReason.InputRequired ? work.CurrentAttempt?.Target : null);
                if (handoff is null) goto case WorkAction.Execute;
                if (command.ModelSelectionProvided || command.Model is not null || command.ReasoningEffort is not null)
                    throw new ApplicationFailure("invalid_model_selection");
                await QueueProjectAsync(db, outbox, work, row.GitRepositoryId.Value,
                    await IdentitySequence.NextAsync(db, IdentityKind.Attempt, token), handoff, false, now, token);
                break;
            case WorkAction.FollowUp:
                work.RequestChanges(command.AttemptId ?? 0, command.Text ?? "", now);
                goto case WorkAction.Execute;
            case WorkAction.Execute:
            case WorkAction.Retry:
            case WorkAction.CreateAndRun:
                Persistence.Entities.Agent agent = await db.Agents.SingleOrDefaultAsync(x => x.Id == work.AgentId, token)
                    ?? throw new ApplicationFailure("agent_required");
                Persistence.Entities.Connection connection = await db.Connections.SingleAsync(x => x.Id == agent.ConnectionId, token);
                long attemptId = await IdentitySequence.NextAsync(db, IdentityKind.Attempt, token);
                bool inheritExecutionTarget = command.Action is WorkAction.Retry or WorkAction.FollowUp;
                string? model = command.ModelSelectionProvided ? command.Model :
                    command.Model ?? (inheritExecutionTarget ? work.CurrentAttempt?.Target.RequestedModel : agent.Model);
                string? effort = command.ModelSelectionProvided ? command.ReasoningEffort :
                    command.ReasoningEffort ?? (inheritExecutionTarget && command.Model is null
                        ? work.CurrentAttempt?.Target.RequestedEffort : null);
                if (command.ModelSelectionProvided || command.Model is not null || command.ReasoningEffort is not null)
                    await ModelCatalogStore.ValidateSelectionAsync(db, connection, model, effort, token);
                var target = new ExecutionTarget(connection.Runtime, connection.Id, model, requestedEffort: effort);
                if (row.GitRepositoryId is { } projectId)
                {
                    if (command.GitRepository is not null || command.Delivery is not null)
                        throw new ApplicationFailure("invalid_command");
                    await QueueProjectAsync(db, outbox, work, projectId, attemptId, target, command.Action == WorkAction.Retry, now, token);
                    break;
                }
                proposal ??= await EnabledProposalAsync(db, work.Snapshot(), command, token);
                if (proposal is not null)
                {
                    await SaveProposalAsync(db, work, attemptId, target, proposal, command.Action == WorkAction.Retry, now, token);
                    if (command.GitRepository is null && command.Delivery is null)
                        await AuthorizeEnabledProposalAsync(db, outbox, work, externalConversation, now, token);
                    break;
                }
                if (command.Action is WorkAction.Execute or WorkAction.FollowUp)
                {
                    string[] suggestions = await GitRepositorySuggestionsAsync(db, work.Snapshot(), null, token);
                    if (suggestions.Length > 0)
                    {
                        work.RequestGitRepositorySetup(target, suggestions, now);
                        break;
                    }
                }
                if (command.Action == WorkAction.Retry) work.RetryExecution(attemptId, target, now);
                else work.QueueExecution(attemptId, target, now);
                await outbox.PublishAsync(new DispatchWork(work.Id, attemptId));
                break;
            case WorkAction.PrepareGitRepository:
                if (row.GitRepositoryId is not null) throw new ApplicationFailure("invalid_command");
                ExecutionTarget previous = work.GitRepositoryRequest?.Target ?? work.CurrentAttempt?.Target
                    ?? throw new ApplicationFailure("invalid_command");
                await SaveProposalAsync(db, work, await IdentitySequence.NextAsync(db, IdentityKind.Attempt, token), previous,
                    proposal ?? throw new ApplicationFailure("repository_ambiguous"), work.CurrentAttempt?.Status == AttemptStatus.Failed && work.GitRepositoryAuthorization?.Retry == true, now, token);
                break;
            case WorkAction.AuthorizeGitRepository:
                GitRepositoryAuthorization approval = work.GitRepositoryAuthorization
                    ?? throw new ApplicationFailure("repository_authorization_changed");
                if (approval.Id != command.AuthorizationId || approval.Status != GitRepositoryAuthorizationStatus.Pending)
                    throw new ApplicationFailure("repository_authorization_changed");
                await GitHubStore.AcceptAsync(db, approval, token);
                work.AuthorizeGitRepository(approval.Id, approval.Target, now);
                await outbox.PublishAsync(new DispatchWork(work.Id, approval.Id));
                break;
            case WorkAction.DenyGitRepository:
                work.DenyGitRepositoryAuthorization(command.AuthorizationId ?? 0, now);
                break;
            case WorkAction.Cancel:
                work.RequestCancellation(now);
                if (work.CurrentAttempt is { Status: AttemptStatus.CancellationRequested } cancelled)
                    await outbox.PublishAsync(new ReconcileWork(work.Id, cancelled.Id));
                break;
            case WorkAction.Answer:
                if (work.CurrentAttempt?.Target.GitRepository is { } existingGitRepository)
                {
                    string[] referenced = GitRepositoryReferences.FindText(command.Text ?? "",
                        await db.GithubRepositories.Select(x => x.Name).ToArrayAsync(token));
                    if (referenced.Any(x => !x.Equals(existingGitRepository.GitRepository, StringComparison.OrdinalIgnoreCase)))
                        throw new ApplicationFailure("repository_requires_new_work");
                }
                if (work.CurrentAttempt?.Target.GitRepository is null)
                {
                    string[] suggestions = await GitRepositorySuggestionsAsync(db, work.Snapshot(), command.Text, token);
                    if (suggestions.Length > 0)
                    {
                        work.RequestGitRepositorySetupForAnswer(command.DecisionId ?? 0, command.Text ?? "", suggestions, now);
                        await ContinueEnabledGitRepositoryAsync(db, outbox, row, work, command, externalConversation, now, token);
                        break;
                    }
                }
                work.AnswerDecision(command.DecisionId ?? 0, command.Text ?? "", now);
                if (work.CurrentAttempt is { Status: AttemptStatus.Queued } continuation)
                    await outbox.PublishAsync(new DispatchWork(work.Id, continuation.Id, continuation.TurnNumber));
                break;
            case WorkAction.RequestChanges:
                work.RequestChanges(command.AttemptId ?? 0, command.Text ?? "", now);
                break;
            case WorkAction.Approve:
                work.ApproveResult(command.AttemptId ?? 0, now);
                break;
            case WorkAction.AddContext:
                work.AddContext(await IdentitySequence.NextAsync(db, IdentityKind.Event, token), command.Text ?? "", now);
                await ContinueEnabledGitRepositoryAsync(db, outbox, row, work, command, externalConversation, now, token);
                break;
            case WorkAction.Reconcile:
                ExecutionAttempt? uncertain = work.CurrentAttempt;
                if (uncertain is null || (!uncertain.CleanupPending && uncertain.Status is not (AttemptStatus.Uncertain or AttemptStatus.CancellationRequested)))
                    throw new ApplicationFailure("reconciliation_not_required");
                work.RequestReconciliation(now);
                await outbox.PublishAsync(new ReconcileWork(work.Id, uncertain.Id, uncertain.TurnNumber));
                break;
        }
        await SaveAsync(db, outbox, row, work, now, token);
        WorkView view = View(row);
        db.WorkCommands.Add(new()
        {
            Id = command.CommandId,
            WorkId = work.Id,
            Fingerprint = fingerprint,
            Response = JsonSerializer.Serialize(view, ContractJson.Options),
            CreatedAt = now.UtcDateTime
        });
        await db.SaveChangesAsync(token);
        return view;
    }

    // A successful claim is committed before the caller can contact the host.
    // Returning null means this delivery has no permission to start execution.
    public Task<WorkSnapshot?> ClaimAsync(DispatchWork command, string environment,
        Func<ExecutionTarget, bool> supportsRuntime, CancellationToken token = default) =>
        ClaimAsync(command, _ => environment, supportsRuntime, token);

    public async Task<WorkSnapshot?> ClaimAsync(DispatchWork command, Func<WorkSnapshot, string> environmentFor,
        Func<ExecutionTarget, bool> supportsRuntime, CancellationToken token = default)
    {
        await using GoblinDbContext db = await _dbFactory.CreateDbContextAsync(token);
        await using IDbContextTransaction transaction = await ApplicationTransaction.BeginAsync(db, token);
        IDbContextOutbox outbox = _outboxes.Create(db);
        Row? row = await db.WorkItems.SingleOrDefaultAsync(x => x.Id == command.WorkId, token);
        if (row is null) return null;
        WorkItem work = WorkStatePersistence.Restore(row);
        if (work.CurrentAttempt is not { Status: AttemptStatus.Queued } attempt || attempt.Id != command.AttemptId || attempt.TurnNumber != command.TurnNumber) return null;
        DateTimeOffset now = DateTimeOffset.UtcNow;
        Persistence.Entities.Connection connection = await db.Connections.SingleAsync(x => x.Id == attempt.Target.ConnectionId, token);
        if (connection.Availability is nameof(ConnectionAvailability.Changing) or nameof(ConnectionAvailability.Verifying)) return null;
        FailureKind? failure = !supportsRuntime(attempt.Target) ? FailureKind.CapabilityUnavailable :
            connection.Availability != nameof(ConnectionAvailability.Available) ? FailureKind.ConnectionUnavailable : null;
        if (attempt.Target.GitRepository?.Grant is { } policy && (!policy.HasSupportedPolicy() || policy.AttemptId != attempt.Id))
            failure = FailureKind.CapabilityUnavailable;
        if (attempt.Target.GitRepository?.Grant is { } grant && !await db.GithubConnections.AnyAsync(x =>
            x.Id == grant.ConnectionId && x.Generation == grant.Generation && x.AccountId == grant.AccountId && x.Availability == nameof(GitHubConnectionStatus.Connected), token))
            failure = FailureKind.ConnectionUnavailable;
        if (attempt.Target.GitRepository?.Grant is { } gitRepositoryGrant && !await db.GithubRepositories.AnyAsync(x =>
            x.Id == gitRepositoryGrant.GitRepositoryId && x.ConnectionId == gitRepositoryGrant.ConnectionId && x.Enabled &&
            x.Name == attempt.Target.GitRepository.GitRepository, token)) failure = FailureKind.ConnectionUnavailable;
        if (failure is null && attempt.Target.GitRepository is not null && !attempt.ReasoningOnly)
        {
            if (await WorkspaceSessionQueries.Active(db.WorkspaceSessions)
                .AnyAsync(x => x.WorkId == work.Id, token)) return null;
            int occupied = await ResourceReservations.CountSandboxesAsync(db,
                ResourceReservations.Attempts(db.ExecutionAttempts).Where(x => x.Id != attempt.Id), token);
            if (occupied >= _limits.MaxSandboxes) return null;
        }
        if (failure is null && await ResourceReservations.Attempts(db.ExecutionAttempts)
            .AnyAsync(x => x.Id != attempt.Id && x.ConnectionId == connection.Id, token))
        {
            // Capacity waiting is not a failed runtime operation. A periodic
            // queue scan will deliver this same unclaimed attempt when free.
            return null;
        }
        if (failure is not null) work.DispatchFailed(attempt.Id, failure.Value, now);
        else if (!work.TryClaimExecution(attempt.Id, await IdentitySequence.NextAsync(db, IdentityKind.Event, token), environmentFor(work.Snapshot()), now)) return null;
        await SaveAsync(db, outbox, row, work, now, token);
        await outbox.SaveChangesAndFlushMessagesAsync(token);
        return failure is null ? work.Snapshot() : null;
    }

    public async Task MutateAsync(long workId, Action<WorkItem> transition, CancellationToken token = default)
    {
        await using GoblinDbContext db = await _dbFactory.CreateDbContextAsync(token);
        await using IDbContextTransaction transaction = await ApplicationTransaction.BeginAsync(db, token);
        IDbContextOutbox outbox = _outboxes.Create(db);
        Row row = await db.WorkItems.SingleAsync(x => x.Id == workId, token);
        WorkItem work = WorkStatePersistence.Restore(row);
        long before = work.History.Count;
        int turnBefore = work.CurrentAttempt?.TurnNumber ?? 0;
        transition(work);
        if (before == work.History.Count) return;
        await SaveAsync(db, outbox, row, work, DateTimeOffset.UtcNow, token);
        if (work.CurrentAttempt is { Status: AttemptStatus.Queued } queued && queued.TurnNumber != turnBefore)
            await outbox.PublishAsync(new DispatchWork(work.Id, queued.Id, queued.TurnNumber));
        await outbox.SaveChangesAndFlushMessagesAsync(token);
    }

    internal async Task<ExecutionRecoveryRequest[]> RecoverableAsync(CancellationToken token = default)
    {
        await using GoblinDbContext db = await _dbFactory.CreateDbContextAsync(token);
        return await ExecutionRecoveryQuery.Select(db.ExecutionAttempts.AsNoTracking()).ToArrayAsync(token);
    }

    private static async Task SaveAsync(GoblinDbContext db, IDbContextOutbox outbox, Row row, WorkItem work, DateTimeOffset now, CancellationToken token)
    {
        if (row.Status is nameof(WorkStatus.InProgress) or nameof(WorkStatus.Cancelling) && row.Status != work.Status.ToString())
            await ExternalSteeringStore.SettleEndedTurnAsync(db, work.Id, work.Status == WorkStatus.Cancelling, token);
        if (!WorkWorkspace.RetainsVolume(work.Status))
        {
            bool closing = WorkspaceCheckpoints.RetainsPatches(row.Status);
            if (closing) await outbox.PublishAsync(new ReconcileWorkPatches(work.Id));
            if (work.Workspace is not null && work.CurrentAttempt?.CleanupPending != true &&
                (closing || WorkStatePersistence.Snapshot(row).Attempts.LastOrDefault()?.CleanupPending == true))
            {
                await InspectionStore.StopForWorkClosureAsync(db, outbox, work.Id, now, token);
                await outbox.PublishAsync(new DeleteClosedWorkspace(work.Id));
            }
        }
        WorkStatePersistence.Update(row, work, now);
        foreach (ExecutionAttempt attempt in work.Attempts)
        {
            AttemptRow? saved = await db.ExecutionAttempts.SingleOrDefaultAsync(x => x.Id == attempt.Id, token);
            if (saved is null)
            {
                saved = new()
                {
                    Id = attempt.Id,
                    WorkId = work.Id,
                    AgentId = attempt.AgentId,
                    ConnectionId = attempt.Target.ConnectionId,
                    GithubConnectionId = attempt.Target.GitRepository?.Grant?.ConnectionId,
                    Runtime = attempt.Target.Runtime,
                    QueuedAt = attempt.QueuedAt.UtcDateTime
                };
                db.ExecutionAttempts.Add(saved);
            }
            saved.Status = attempt.Status.ToString();
            saved.TurnNumber = attempt.TurnNumber;
            saved.WorkspaceRetained = (attempt.Status is AttemptStatus.Waiting or AttemptStatus.Queued) && !attempt.ReleaseWorkspace;
            saved.OwnerId = attempt.OwnerId;
            saved.EnvironmentReference = attempt.EnvironmentReference;
            saved.CleanupPending = attempt.CleanupPending;
            saved.CleanupFailed = attempt.CleanupFailed;
            saved.UpdatedAt = now.UtcDateTime;
        }
    }

    private static WorkView View(Row row) => new(row.Version, new(row.CreatedAt, TimeSpan.Zero),
        new(row.UpdatedAt, TimeSpan.Zero), WorkStatePersistence.Snapshot(row))
    { ProjectId = row.GitRepositoryId };

    private static bool CreatesWork(WorkAction action) => action is WorkAction.Create or WorkAction.CreateAndRun;

}
