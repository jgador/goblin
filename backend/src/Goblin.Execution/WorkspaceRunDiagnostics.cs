using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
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

public sealed record WorkspaceRunDiagnostic(int Turn, int Allocation, DateTimeOffset FinishedAt, ObservationKind Outcome,
    FailureKind? Failure, WorkspaceRunPhase[] Phases);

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
                    Enum.IsDefined(value.Outcome) && (value.Failure is null || Enum.IsDefined(value.Failure.Value)) &&
                    value.Phases is { Length: > 0 and <= 10 } && Array.TrueForAll(value.Phases, phase => phase is not null && Enum.IsDefined(phase.Stage)))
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
