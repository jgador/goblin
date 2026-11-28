using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Goblin.Application.GitRepositories;
using Goblin.Application.Workspaces;
using Goblin.Contracts;
using Goblin.Contracts.Runtime;
using Goblin.Core.Work;
using Goblin.Execution;

// Durable browser fixture; never compiled into the application image.
internal sealed class FakeWorkHost : IExecutionHost, IWorkspaceVolumeHost
{
    private readonly string _root;
    private GitRepositoryBroker? _broker;
    private WorkspaceCheckpointCoordinator? _checkpoints;

    public FakeWorkHost(string root) => _root = root;

    public void BindRepositories(GitRepositoryBroker broker, WorkspaceCheckpointCoordinator checkpoints)
    {
        _broker = broker;
        _checkpoints = checkpoints;
    }

    public RuntimeCapabilities[] Capabilities => [new("codex", true, true, true, false, false)];

    public string EnvironmentFor(long workId, long attemptId) => "fixture/" + attemptId;

    private string PathFor(WorkSnapshot work) => Path.Combine(_root, work.Attempts[^1].Id + ".work-result");

    public async Task StartAsync(WorkSnapshot work, CancellationToken token)
    {
        AttemptSnapshot attempt = work.Attempts[^1];
        if (work.Description.Contains("Git scope fixture", StringComparison.Ordinal) && attempt.Target.GitRepository?.Grant is { } grant)
        {
            await _broker!.PrepareAsync(work, token);
            await SubmitAsync(attempt.Id, grant.PublishesChanges() ? GitRepositoryOperationKind.Publish : GitRepositoryOperationKind.Checkpoint, token);
            bool failed = work.Attempts.Length == 2;
            bool waiting = work.Attempts.Length == 3 && attempt.TurnNumber == 1;
            if (!failed && !waiting && grant.AllowsOperation(GitRepositoryOperationKind.PullRequest))
                await SubmitAsync(attempt.Id, GitRepositoryOperationKind.PullRequest, token);
            WorkspaceCheckpoint? checkpoint = failed ? null : await _checkpoints!.SaveAsync(attempt.Id, attempt.TurnNumber, FakeGitHub.Commit, token);
            await ExecutionFiles.WriteAsync(PathFor(work), new ExecutionObservation(
                failed ? ObservationKind.Failed : waiting ? ObservationKind.Paused : ObservationKind.Result,
                new("fixture-model"), waiting ? "Which files should I include?" : "The fixture checkout is ready.",
                failed ? FailureKind.ExecutionFailed : null)
            { CheckpointId = checkpoint?.Id, TurnNumber = attempt.TurnNumber, ReleaseWorkspace = !waiting }, token);
            return;
        }
        bool question = work.Description.Contains("decision", StringComparison.OrdinalIgnoreCase) && work.Decisions.Length == 0;
        if (work.Description.Contains("repository handoff", StringComparison.OrdinalIgnoreCase) && attempt.Target.GitRepository is null)
        {
            await ExecutionFiles.WriteAsync(PathFor(work), new ExecutionObservation(ObservationKind.WorkspaceRequired,
                new("fixture-model", "conversation-session", "fixture-operation"), "Inspect the repository files."), token);
            return;
        }
        await ExecutionFiles.WriteAsync(PathFor(work), new ExecutionObservation(
            work.Description.Contains("failure", StringComparison.OrdinalIgnoreCase) ? ObservationKind.Failed : question ? ObservationKind.InputRequired : ObservationKind.Result,
            new("fixture-model", "fixture-session", "fixture-operation"), question ? "Which outcome should I prioritize?" : "Proposed result for: " + work.Description,
            FailureKind.ExecutionFailed), token);
    }

    private async Task SubmitAsync(long attempt, GitRepositoryOperationKind operation, CancellationToken token)
    {
        long id = await _broker!.ReserveOperationIdAsync(attempt, token);
        using var bundle = new MemoryStream();
        await _broker.EnqueueAsync(attempt, id, operation, bundle, token);
        await _broker.ExecuteAsync(id, token);
        for (int count = 0; count < 50; count++)
        {
            if ((await _broker.StatusAsync(attempt, id, token)).State == GitRepositoryOperationState.Succeeded) return;
            await Task.Delay(100, token);
        }
        throw new IOException("Fixture Git operation did not complete.");
    }

    public async Task<ExecutionObservation> ObserveAsync(WorkSnapshot work, bool stop, CancellationToken token) =>
        await ExecutionFiles.ReadAsync<ExecutionObservation>(PathFor(work), token) ?? new(stop ? ObservationKind.Stopped : ObservationKind.Pending);

    public Task CleanupAsync(WorkSnapshot work, CancellationToken token) => Task.CompletedTask;

    public Task DeleteClosedWorkspaceAsync(WorkSnapshot work, CancellationToken token) => Task.CompletedTask;
}
