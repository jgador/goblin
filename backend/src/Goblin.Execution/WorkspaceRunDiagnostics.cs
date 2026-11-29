using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using Goblin.Contracts.Runtime;
using Goblin.Core.Work;

namespace Goblin.Execution;

public enum WorkspaceRunStage
{
    RestoreCheckout,
    ReadSetupMemory,
    RunCodex,
    VerifySetup,
    PrepareCheckpoint,
    VerifyLocalCheckpoint,
    PublishBranch,
    CreateDraftPullRequest,
    RecordCheckpoint,
    SaveSetupMemory
}

public sealed record WorkspaceRunPhase(WorkspaceRunStage Stage, DateTimeOffset StartedAt);

public enum WorkspaceRunEventKind
{
    TurnClaimed,
    RepositoryReady,
    RuntimeStarted,
    RuntimeReturned,
    BranchPublished,
    DraftPullRequestCreated,
    CheckpointSaved
}

public sealed record WorkspaceRunEvent(WorkspaceRunEventKind Kind, DateTimeOffset OccurredAt);

public sealed record WorkspaceRunDiagnostic(int Turn, int Allocation, DateTimeOffset? FinishedAt, ObservationKind? Outcome,
    FailureKind? Failure, WorkspaceRunPhase[] Phases)
{
    public WorkspaceRunEvent[] Events { get; init; } = [];
}

public sealed class WorkspaceRunJournal(string prefix, int turn, int allocation)
{
    private readonly List<WorkspaceRunPhase> _phases = [];
    private readonly List<WorkspaceRunEvent> _events = [];

    public Task EnterAsync(WorkspaceRunStage stage)
    {
        _phases.Add(new(stage, DateTimeOffset.UtcNow));
        return WriteAsync();
    }

    public Task RecordAsync(WorkspaceRunEventKind kind)
    {
        _events.Add(new(kind, DateTimeOffset.UtcNow));
        return WriteAsync();
    }

    public Task FinishAsync(ObservationKind outcome, FailureKind? failure) =>
        WriteAsync(DateTimeOffset.UtcNow, outcome, failure);

    private async Task WriteAsync(DateTimeOffset? finishedAt = null, ObservationKind? outcome = null, FailureKind? failure = null)
    {
        try
        {
            await ExecutionFiles.WriteAsync(prefix + ".diagnostics.json",
                new WorkspaceRunDiagnostic(turn, allocation, finishedAt, outcome, failure, [.. _phases]) { Events = [.. _events] });
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }
}

public static class WorkspaceRunDiagnostics
{
    private const int MaxTurns = 20;

    public static string Prefix(string state, long attemptId, int turn) =>
        Path.Combine(state, FormattableString.Invariant($"attempt-{attemptId}-turn-{turn}"));

    public static WorkspaceRunDiagnostic[] Read(string root, long attemptId, int lastTurn)
    {
        if (attemptId <= 0 || lastTurn <= 0) throw new IOException("Invalid run diagnostics request.");
        var diagnostics = new List<WorkspaceRunDiagnostic>();
        for (long turn = Math.Max(1, lastTurn - MaxTurns + 1); turn <= lastTurn; turn++)
        {
            string relative = Prefix(".goblin", attemptId, (int)turn) + ".diagnostics.json";
            try
            {
                string text = WorkspaceFiles.ReadPrivateFile(root, relative, 16 * 1024).Text!;
                WorkspaceRunDiagnostic? value = JsonSerializer.Deserialize<WorkspaceRunDiagnostic>(text, ExecutionFiles.Json);
                if (value is not null && value.Turn == turn && value.Allocation > 0 &&
                    (value.Outcome is null || Enum.IsDefined(value.Outcome.Value)) &&
                    (value.Failure is null || Enum.IsDefined(value.Failure.Value)) &&
                    (value.FinishedAt is null) == (value.Outcome is null) &&
                    value.Phases is { Length: <= 10 } && Array.TrueForAll(value.Phases, phase => phase is not null && Enum.IsDefined(phase.Stage)) &&
                    value.Events is { Length: <= 7 } && Array.TrueForAll(value.Events, item => item is not null && Enum.IsDefined(item.Kind)) &&
                    value.Phases.Length + value.Events.Length > 0)
                    diagnostics.Add(value);
            }
            catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException) { }
        }
        return [.. diagnostics];
    }

    public static int Run(long attemptId, int lastTurn)
    {
        Console.WriteLine(JsonSerializer.Serialize(Read("/workspace", attemptId, lastTurn), ExecutionFiles.Json));
        return 0;
    }
}
