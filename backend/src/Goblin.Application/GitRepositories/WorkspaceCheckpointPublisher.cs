using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Goblin.Application.Work;
using Goblin.Contracts;
using Goblin.Contracts.Runtime;
using Goblin.Core.Work;
using Goblin.Persistence;
using Goblin.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Wolverine.EntityFrameworkCore;
using CoreWork = Goblin.Core.Work.WorkItem;

namespace Goblin.Application.GitRepositories;

// Only an accepted owner command reaches this publisher. Its temporary write
// permission is bound to one verified checkpoint and never enters the run grant.
public sealed class WorkspaceCheckpointPublisher
{
    private readonly IDbContextFactory<GoblinDbContext> _factory;
    private readonly WorkOutboxFactory _outboxes;
    private readonly GitRepositoryOperationStore _operations;
    private readonly IGitRepositoryRemote _remote;
    private readonly IWorkspaceCheckpointSource? _source;
    private readonly string _directory;
    private readonly GitRepositoryOperationEvidence _evidence;
    private readonly SemaphoreSlim _gate = new(1);

    public WorkspaceCheckpointPublisher(IDbContextFactory<GoblinDbContext> factory, WorkOutboxFactory outboxes,
        GitRepositoryOperationStore operations, IGitRepositoryRemote remote, GitRepositoryBrokerOptions options,
        IWorkspaceCheckpointSource? source = null)
    {
        _factory = factory;
        _outboxes = outboxes;
        _operations = operations;
        _remote = remote;
        _source = source;
        _directory = Path.Combine(Path.GetFullPath(options.Directory), "publications");
        Directory.CreateDirectory(_directory);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(_directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        _evidence = new(_directory);
    }

    public async Task PublishAsync(long id, CancellationToken token)
    {
        await _gate.WaitAsync(token);
        try
        {
            if (await _operations.TryStartAsync(id, token) is null) return;
            await PublishClaimedAsync(id, token);
        }
        finally { _gate.Release(); }
    }

    private async Task PublishClaimedAsync(long id, CancellationToken token)
    {
        string directory = DirectoryFor(id);
        bool external = false;
        InspectionAllocation? reader = null;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromMinutes(2));
        try
        {
            Publication publication = await LoadAsync(id, deadline.Token);
            Directory.CreateDirectory(directory);
            if (publication.Kind == GitRepositoryOperationKind.Publish)
            {
                IWorkspaceCheckpointSource source = _source ?? throw new ApplicationFailure("workspace_unavailable");
                string bundle = Path.Combine(directory, "reviewed.bundle");
                reader = publication.Reader!;
                await using (FileStream file = File.Create(bundle))
                    await source.CopyBundleAsync(reader, file, deadline.Token);
                reader = null;
                string? previous = await _operations.LastPublishedAsync(publication.Attempts, deadline.Token);
                await _remote.PrepareAsync(publication.Repository, directory, previous, deadline.Token);
                string actual = await _remote.InspectBundleAsync(publication.Repository, directory, bundle, deadline.Token);
                if (!string.Equals(actual, publication.Commit, StringComparison.Ordinal))
                    throw new ApplicationFailure("workspace_changed");
                File.Delete(bundle);
            }
            else
            {
                await _remote.PrepareAsync(publication.Repository, directory, publication.Commit, deadline.Token);
            }
            await _evidence.RecordExternalLaunchAsync(id, deadline.Token);
            external = true;
            GitRepositoryOperationResult result = await _remote.ExecuteAsync(publication.Repository, directory,
                publication.Kind, publication.Commit, deadline.Token);
            await FinishAsync(id, GitRepositoryOperationState.Succeeded, result.Url, deadline.Token);
        }
        catch
        {
            if (reader is not null)
            {
                try { await _source!.StopReaderAsync(reader, CancellationToken.None); }
                catch { external = true; }
            }
            await FinishAsync(id, external ? GitRepositoryOperationState.Uncertain : GitRepositoryOperationState.Failed, null, CancellationToken.None);
        }
    }

    public async Task ReconcileAsync(long id, CancellationToken token)
    {
        await _gate.WaitAsync(token);
        try
        {
            GitRepositoryOperationSnapshot state = await _operations.ReadAsync(id, token);
            if (state.State is not (GitRepositoryOperationState.Running or GitRepositoryOperationState.Uncertain)) return;
            Publication publication = await LoadAsync(id, token, requireAccess: false);
            if (publication.Reader is { } reader && _source is not null)
            {
                try { await _source.StopReaderAsync(reader, token); }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
                catch
                {
                    await FinishAsync(id, GitRepositoryOperationState.Uncertain, null, token);
                    return;
                }
            }
            string directory = DirectoryFor(id);
            GitRepositoryOperationResult? result = null;
            GitRepositoryOperationState outcome = GitRepositoryOperationState.Uncertain;
            if (!_evidence.HasExternalLaunch(id)) outcome = GitRepositoryOperationState.Failed;
            else if (Directory.Exists(Path.Combine(directory, "repository.git")))
            {
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
                deadline.CancelAfter(TimeSpan.FromSeconds(30));
                try
                {
                    await LoadAsync(id, deadline.Token);
                    result = await _remote.ReconcileAsync(publication.Repository, directory, publication.Kind, publication.Commit, deadline.Token);
                    if (result is not null) outcome = GitRepositoryOperationState.Succeeded;
                    else if (_evidence.ExternalProcessStopped(id)) outcome = GitRepositoryOperationState.Failed;
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
                catch { /* Keep the outcome uncertain when the remote check fails. */ }
            }
            await FinishAsync(id, outcome, result?.Url, token);
        }
        finally { _gate.Release(); }
    }

    private async Task<Publication> LoadAsync(long id, CancellationToken token, bool requireAccess = true)
    {
        await using GoblinDbContext db = await _factory.CreateDbContextAsync(token);
        GitRepositoryOperation operation = await OperationAsync(db, id, token);
        CoreWork work = WorkStatePersistence.Restore(operation.Attempt.Work);
        Persistence.Entities.WorkspaceCheckpoint checkpoint = await WorkspacePublicationStore.RequireCheckpointAsync(db, work,
            operation.AttemptId, operation.CheckpointId!.Value, token, requireAccess);
        if (operation.CommitSha != checkpoint.CommitSha) throw new ApplicationFailure("workspace_changed");
        GitRepositoryOperationKind kind = GitRepositoryOperationNames.Parse(operation.Kind);
        if (kind is not (GitRepositoryOperationKind.Publish or GitRepositoryOperationKind.PullRequest))
            throw new ApplicationFailure("publication_unavailable");
        GitRepositoryChange current = work.CurrentAttempt!.Target.GitRepository!;
        var repository = new GitRepositoryChange(current.GitRepository, current.GitAuthorName, current.GitAuthorEmail,
            current.Grant! with
            {
                AllowPush = true,
                AllowPullRequest = kind == GitRepositoryOperationKind.PullRequest,
                AuthorizationSource = GitAuthorizationSource.ExplicitApproval
            });
        repository.Grant!.Authorize(work.Id, operation.AttemptId, repository.GitRepository, checkpoint.GitRepository, checkpoint.Branch, kind);
        return new(repository, kind, checkpoint.CommitSha, [.. work.Snapshot().Attempts.Select(x => x.Id)],
            operation.InspectionId is { } inspectionId ? new(inspectionId, work.Id, operation.AttemptId, work.Workspace!.EnvironmentReference) : null);
    }

    private async Task FinishAsync(long id, GitRepositoryOperationState state, string? url, CancellationToken token)
    {
        await using GoblinDbContext db = await _factory.CreateDbContextAsync(token);
        await using IDbContextTransaction transaction = await ApplicationTransaction.BeginAsync(db, token);
        GitRepositoryOperation operation = await OperationAsync(db, id, token);
        if (operation.State == state.ToString() ||
            operation.State is nameof(GitRepositoryOperationState.Succeeded) or nameof(GitRepositoryOperationState.Failed)) return;
        DateTimeOffset now = DateTimeOffset.UtcNow;
        operation.State = state.ToString();
        operation.ResultUrl = url;
        operation.UpdatedAt = now.UtcDateTime;
        if (state != GitRepositoryOperationState.Succeeded)
        {
            CoreWork work = WorkStatePersistence.Restore(operation.Attempt.Work);
            work.RecordCheckpointPublicationFailure(operation.AttemptId, operation.CheckpointId!.Value,
                state == GitRepositoryOperationState.Uncertain, now);
            WorkStatePersistence.Update(operation.Attempt.Work, work, now);
        }
        IDbContextOutbox outbox = _outboxes.Create(db);
        await db.SaveChangesAsync(token);
        if (state == GitRepositoryOperationState.Succeeded && operation.OpenDraft)
            await WorkspacePublicationStore.QueueAsync(db, outbox, operation.CheckpointId!.Value, operation.AttemptId,
                operation.CommitSha!, GitRepositoryOperationKind.PullRequest, false, token);
        await outbox.SaveChangesAndFlushMessagesAsync(token);
        if (state != GitRepositoryOperationState.Uncertain)
        {
            try { if (Directory.Exists(DirectoryFor(id))) Directory.Delete(DirectoryFor(id), true); }
            catch (IOException) { /* The operation history has already committed. */ }
        }
    }

    private static Task<GitRepositoryOperation> OperationAsync(GoblinDbContext db, long id, CancellationToken token) =>
        db.GitRepositoryOperations.Include(x => x.Attempt).ThenInclude(x => x.Work)
            .SingleAsync(x => x.Id == id && x.CheckpointId != null, token);

    private string DirectoryFor(long id) => Path.Combine(_directory, id.ToString(CultureInfo.InvariantCulture));

    private sealed record Publication(GitRepositoryChange Repository, GitRepositoryOperationKind Kind,
        string Commit, long[] Attempts, InspectionAllocation? Reader);
}

public static class WorkspaceCheckpointPublisherHandler
{
    public static Task Handle(PublishWorkspaceCheckpoint message, WorkspaceCheckpointPublisher publisher, CancellationToken token) =>
        publisher.PublishAsync(message.OperationId, token);

    public static Task Handle(ReconcileWorkspacePublication message, WorkspaceCheckpointPublisher publisher, CancellationToken token) =>
        publisher.ReconcileAsync(message.OperationId, token);
}
