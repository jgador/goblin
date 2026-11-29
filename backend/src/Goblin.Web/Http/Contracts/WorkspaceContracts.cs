using System;
using System.Text.Json.Serialization;
using Goblin.Core.Work;

namespace Goblin.Web.Http.Contracts;

public sealed class RunDiagnostic
{
    [JsonConstructor]
    public RunDiagnostic() { }

    [JsonPropertyName("turn")]
    public int Turn { get; init; }

    [JsonPropertyName("allocation")]
    public int Allocation { get; init; }

    [JsonPropertyName("finishedAt")]
    public DateTimeOffset? FinishedAt { get; init; }

    [JsonPropertyName("outcome")]
    public Goblin.Contracts.Runtime.ObservationKind? Outcome { get; init; }

    [JsonPropertyName("failure")]
    public FailureKind? Failure { get; init; }

    [JsonPropertyName("phases")]
    public RunPhase[] Phases { get; init; } = [];

    [JsonPropertyName("events")]
    public RunDiagnosticEvent[] Events { get; init; } = [];

    public static RunDiagnostic From(Goblin.Execution.WorkspaceRunDiagnostic value) => new()
    {
        Turn = value.Turn,
        Allocation = value.Allocation,
        FinishedAt = value.FinishedAt,
        Outcome = value.Outcome,
        Failure = value.Failure,
        Phases = Array.ConvertAll(value.Phases, RunPhase.From),
        Events = Array.ConvertAll(value.Events, RunDiagnosticEvent.From)
    };
}

public sealed class RunDiagnosticEvent
{
    [JsonConstructor]
    public RunDiagnosticEvent() { }

    [JsonPropertyName("kind")]
    public Goblin.Execution.WorkspaceRunEventKind Kind { get; init; }

    [JsonPropertyName("occurredAt")]
    public DateTimeOffset OccurredAt { get; init; }

    public static RunDiagnosticEvent From(Goblin.Execution.WorkspaceRunEvent value) =>
        new() { Kind = value.Kind, OccurredAt = value.OccurredAt };
}

public sealed class RunPhase
{
    [JsonConstructor]
    public RunPhase() { }

    [JsonPropertyName("stage")]
    public Goblin.Execution.WorkspaceRunStage Stage { get; init; }

    [JsonPropertyName("startedAt")]
    public DateTimeOffset StartedAt { get; init; }

    public static RunPhase From(Goblin.Execution.WorkspaceRunPhase value) => new()
    {
        Stage = value.Stage,
        StartedAt = value.StartedAt
    };
}

public sealed class WorkPatchView
{
    [JsonConstructor]
    public WorkPatchView(WorkspaceCheckpoint checkpoint, string baseCommitSha, string patch)
    {
        Checkpoint = checkpoint;
        BaseCommitSha = baseCommitSha;
        Patch = patch;
    }

    [JsonPropertyName("checkpoint")]
    public WorkspaceCheckpoint Checkpoint { get; }

    [JsonPropertyName("baseCommitSha")]
    public string BaseCommitSha { get; }

    [JsonPropertyName("patch")]
    public string Patch { get; }
}

public sealed class WorkspaceView
{
    [JsonConstructor]
    public WorkspaceView(WorkspaceCheckpoint[] checkpoints, InspectionView[] sessions, bool terminalAvailable)
    {
        Checkpoints = checkpoints;
        Sessions = sessions;
        TerminalAvailable = terminalAvailable;
    }

    [JsonPropertyName("checkpoints")]
    public WorkspaceCheckpoint[] Checkpoints { get; init; }

    [JsonPropertyName("sessions")]
    public InspectionView[] Sessions { get; init; }

    [JsonPropertyName("terminalAvailable")]
    public bool TerminalAvailable { get; init; }
}

public sealed class InspectionView
{
    [JsonConstructor]
    public InspectionView(long id, long workId, long attemptId, InspectionState state)
    {
        Id = id;
        WorkId = workId;
        AttemptId = attemptId;
        State = state;
    }

    [JsonPropertyName("id")]
    public long Id { get; init; }

    [JsonPropertyName("workId")]
    public long WorkId { get; init; }

    [JsonPropertyName("attemptId")]
    public long AttemptId { get; init; }

    [JsonPropertyName("state")]
    public InspectionState State { get; init; }

    public static InspectionView From(Goblin.Application.Workspaces.InspectionView value) =>
        new(value.Id, value.WorkId, value.AttemptId, value.State);
}

public sealed class WorkspaceCheckpoint
{
    [JsonConstructor]
    public WorkspaceCheckpoint()
    {
    }

    [JsonPropertyName("id")]
    public long Id { get; init; }

    [JsonPropertyName("workId")]
    public long WorkId { get; init; }

    [JsonPropertyName("attemptId")]
    public long AttemptId { get; init; }

    [JsonPropertyName("turnNumber")]
    public int TurnNumber { get; init; }

    [JsonPropertyName("workspaceNumber")]
    public int WorkspaceNumber { get; init; }

    [JsonPropertyName("repository")]
    public string GitRepository { get; init; } = null!;

    [JsonPropertyName("branch")]
    public string Branch { get; init; } = null!;

    [JsonPropertyName("commitSha")]
    public string CommitSha { get; init; } = null!;

    [JsonPropertyName("createdAt")]
    public DateTimeOffset CreatedAt { get; init; }

    public static WorkspaceCheckpoint From(Goblin.Contracts.Runtime.WorkspaceCheckpoint value) =>
        new()
        {
            Id = value.Id,
            WorkId = value.WorkId,
            AttemptId = value.AttemptId,
            TurnNumber = value.TurnNumber,
            WorkspaceNumber = value.WorkspaceNumber,
            GitRepository = value.GitRepository,
            Branch = value.Branch,
            CommitSha = value.CommitSha,
            CreatedAt = value.CreatedAt
        };
}
