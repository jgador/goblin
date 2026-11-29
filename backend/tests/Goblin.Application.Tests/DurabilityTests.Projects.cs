using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Goblin.Application.GitRepositories;
using Goblin.Application.Work;
using Goblin.Contracts;
using Goblin.Contracts.Runtime;
using Goblin.Core.Work;
using Goblin.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Goblin.Application.Tests;

public sealed partial class DurabilityTests
{
    [DatabaseFact]
    public async Task ProjectCreateAndRunPersistsScopeAndDispatchesOnce()
    {
        await using Fixture fixture = await Fixture.CreateAsync();
        await EnableHandoffGitRepository(fixture);
        GitHubStore projects = fixture.Host.Services.GetRequiredService<GitHubStore>();
        await projects.SetProjectBaseBranchAsync(22, "develop", default);
        long id = NextId();
        var command = new WorkCommand(NextId(), id, WorkAction.CreateAndRun)
        {
            Text = "Adjust the docs. Compare https://github.com/owner/other.",
            ProjectId = 22
        };
        WorkView accepted = await fixture.Apply(command);
        WorkView replay = await fixture.Apply(command);
        Assert.Equal(accepted.Version, replay.Version);
        Assert.Equal(22, replay.ProjectId);
        AttemptSnapshot attempt = Assert.Single(replay.Work.Attempts);
        GitRepositoryChange repository = attempt.Target.GitRepository!;
        Assert.Equal("owner/repo", repository.GitRepository);
        Assert.Equal("develop", repository.Grant!.BaseBranch);
        Assert.Equal(GitAuthorizationSource.EnabledRepository, repository.Grant.AuthorizationSource);
        Assert.False(repository.Grant.PublishesChanges());
        await projects.SetGitRepositoryAsync(new(23, "owner/other", "main", true), true, "handoff");
        await fixture.RestartAsync();
        WorkStore store = fixture.Host.Services.GetRequiredService<WorkStore>();
        Assert.Equal(id, Assert.Single(await store.ListAsync(projectId: 22)).Work.Id);
        Assert.Empty(await store.ListAsync(projectId: 23));
        await fixture.Until(id, view => view.Work.Attempts[^1].Status == AttemptStatus.Starting);
        Assert.Equal(1, fixture.Runtime.Starts[attempt.Id]);
    }

    [DatabaseFact]
    public async Task ReviewedProjectCheckpointPublishesOnceAndReconcilesPartialDraft()
    {
        await using Fixture fixture = await Fixture.CreateAsync();
        await EnableHandoffGitRepository(fixture);
        long id = NextId();
        await fixture.Apply(new(NextId(), id, WorkAction.CreateAndRun) { Text = "Update the project", ProjectId = 22 });
        WorkView running = await fixture.Until(id, x => x.Work.Attempts[^1].Status == AttemptStatus.Starting);
        long attempt = running.Work.Attempts[^1].Id;
        WorkspaceCheckpoint checkpoint = await fixture.SaveCheckpoint(running.Work);
        fixture.Runtime.Observations[attempt] = new(ObservationKind.Result, Text: "Saved result") { CheckpointId = checkpoint.Id };
        await fixture.Reconcile(id, attempt);
        WorkView review = await fixture.Until(id, x => x.Work.Attention?.Reason == AttentionReason.ResultReview &&
            !x.Work.Attempts[^1].CleanupPending);
        await Assert.ThrowsAsync<WorkRuleException>(() => fixture.Apply(new(NextId(), id, WorkAction.PublishCheckpoint)
        {
            ExpectedVersion = review.Version,
            AttemptId = attempt,
            CheckpointId = checkpoint.Id + 1
        }));
        Assert.Equal(0, fixture.Remote.Calls);
        fixture.Remote.Execute = _ => fixture.Remote.Calls == 1
            ? Task.FromResult(new GitRepositoryOperationResult(checkpoint.CommitSha, "https://github.com/owner/repo/tree/published"))
            : Task.FromException<GitRepositoryOperationResult>(new IOException("Lost response"));
        var publish = new WorkCommand(NextId(), id, WorkAction.PublishCheckpoint)
        {
            ExpectedVersion = review.Version,
            AttemptId = attempt,
            CheckpointId = checkpoint.Id,
            OpenDraftPullRequest = true
        };
        WorkView submitted = await fixture.Apply(publish);
        try
        {
            await fixture.Publication.Entered.Task.WaitAsync(TimeSpan.FromSeconds(8));
            Assert.Equal(submitted.Version, (await fixture.Apply(publish)).Version);
            ApplicationFailure blocked = await Assert.ThrowsAsync<ApplicationFailure>(() =>
                fixture.Apply(WorkCommands.Approve(NextId(), id, submitted.Version, attempt)));
            Assert.Equal("publication_in_progress", blocked.Code);
        }
        finally { fixture.Publication.Release.TrySetResult(); }

        WorkView uncertain = await fixture.Until(id, x => x.Work.History.Any(e => e.Kind == WorkEventKind.CheckpointPublicationUncertain));
        GitRepositoryOperationStore operations = fixture.Host.Services.GetRequiredService<GitRepositoryOperationStore>();
        GitRepositoryEffect[] effects = await operations.EffectsAsync([id], default);
        Assert.Collection(effects,
            effect => Assert.Equal(GitRepositoryOperationState.Succeeded, effect.State),
            effect => Assert.Equal(GitRepositoryOperationState.Uncertain, effect.State));
        Assert.All(effects, effect => Assert.Equal(checkpoint.Id, effect.CheckpointId));
        fixture.Remote.Reconciled = true;
        await fixture.Apply(new(NextId(), id, WorkAction.ReconcilePublication)
        {
            ExpectedVersion = uncertain.Version,
            AttemptId = attempt,
            CheckpointId = checkpoint.Id
        });
        for (int i = 0; i < 100 && (await operations.EffectsAsync([id], default))[^1].State != GitRepositoryOperationState.Succeeded; i++)
            await Task.Delay(50);
        Assert.All(await operations.EffectsAsync([id], default), effect =>
        {
            Assert.Equal(GitRepositoryOperationState.Succeeded, effect.State);
            Assert.Equal(checkpoint.CommitSha, effect.Commit);
        });
        Assert.Equal(2, fixture.Remote.Calls);
        Assert.Equal(1, fixture.Runtime.Starts[attempt]);
    }

    [DatabaseFact]
    public async Task UnreachableRemoteKeepsPublicationPendingUntilAbsenceIsConfirmed()
    {
        await using Fixture fixture = await Fixture.CreateAsync();
        await EnableHandoffGitRepository(fixture);
        long id = NextId();
        await fixture.Apply(new(NextId(), id, WorkAction.CreateAndRun) { Text = "Update the project", ProjectId = 22 });
        WorkView running = await fixture.Until(id, x => x.Work.Attempts[^1].Status == AttemptStatus.Starting);
        long attempt = running.Work.Attempts[^1].Id;
        WorkspaceCheckpoint checkpoint = await fixture.SaveCheckpoint(running.Work);
        fixture.Runtime.Observations[attempt] = new(ObservationKind.Result, Text: "Saved result") { CheckpointId = checkpoint.Id };
        await fixture.Reconcile(id, attempt);
        WorkView review = await fixture.Until(id, x => x.Work.Attention?.Reason == AttentionReason.ResultReview &&
            !x.Work.Attempts[^1].CleanupPending);
        WorkCommand Publish(long version) => new(NextId(), id, WorkAction.PublishCheckpoint)
        {
            ExpectedVersion = version,
            AttemptId = attempt,
            CheckpointId = checkpoint.Id
        };

        fixture.Publication.Release.SetResult();
        fixture.Remote.Fail = true;
        await fixture.Apply(Publish(review.Version));
        WorkView uncertain = await fixture.Until(id, x => x.Work.History.Any(e => e.Kind == WorkEventKind.CheckpointPublicationUncertain));

        IServiceProvider services = fixture.Host.Services;
        await using GoblinDbContext db = await services.GetRequiredService<IDbContextFactory<GoblinDbContext>>().CreateDbContextAsync();
        long operation = await db.GitRepositoryOperations.Where(x => x.CheckpointId == checkpoint.Id).Select(x => x.Id).SingleAsync();
        string repositoryDirectory = services.GetRequiredService<GitRepositoryBrokerOptions>().Directory;
        string marker = Path.Combine(repositoryDirectory, "publications", operation.ToString(CultureInfo.InvariantCulture) + ".external");
        // Previous-boot evidence proves the local process stopped before either lookup.
        await File.WriteAllLinesAsync(marker, ["previous-fixture-boot", "0"]);
        WorkspaceCheckpointPublisher publisher = services.GetRequiredService<WorkspaceCheckpointPublisher>();
        GitRepositoryOperationStore operations = services.GetRequiredService<GitRepositoryOperationStore>();
        fixture.Remote.Reconcile = _ => Task.FromException<GitRepositoryOperationResult?>(new IOException("GitHub unavailable"));
        await publisher.ReconcileAsync(operation, default);

        Assert.Equal(GitRepositoryOperationState.Uncertain, Assert.Single(await operations.EffectsAsync([id], default)).State);
        ApplicationFailure blocked = await Assert.ThrowsAsync<ApplicationFailure>(() => fixture.Apply(Publish(uncertain.Version)));
        Assert.Equal("publication_in_progress", blocked.Code);

        fixture.Remote.Reconcile = _ => Task.FromResult<GitRepositoryOperationResult?>(null);
        await publisher.ReconcileAsync(operation, default);
        Assert.Equal(GitRepositoryOperationState.Failed, Assert.Single(await operations.EffectsAsync([id], default)).State);
        Assert.Equal(1, fixture.Remote.Calls);

        fixture.Remote.Fail = false;
        await fixture.Apply(Publish((await fixture.Get(id)).Version));
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        GitRepositoryEffect published;
        do
        {
            published = (await operations.EffectsAsync([id], deadline.Token))[^1];
            if (published.State != GitRepositoryOperationState.Succeeded) await Task.Delay(50, deadline.Token);
        } while (published.State != GitRepositoryOperationState.Succeeded);
        Assert.Equal(checkpoint.CommitSha, published.Commit);
        Assert.Equal(2, fixture.Remote.Calls);
        Assert.Equal(1, fixture.Runtime.Starts[attempt]);
    }

    private sealed class PublicationSource : IWorkspaceCheckpointSource
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task CopyBundleAsync(InspectionAllocation allocation, Stream output, CancellationToken token)
        {
            Entered.TrySetResult();
            await Release.Task.WaitAsync(token);
            await output.WriteAsync(new byte[] { 1, 2, 3 }, token);
        }

        public Task StopReaderAsync(InspectionAllocation allocation, CancellationToken token) => Task.CompletedTask;
    }
}
