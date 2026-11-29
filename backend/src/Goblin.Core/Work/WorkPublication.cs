using System;

namespace Goblin.Core.Work;

public sealed partial class WorkItem
{
    public void RequirePublicationCheckpoint(long attemptId, long checkpointId)
    {
        RequireReview(attemptId);
        Require(checkpointId > 0 && CurrentAttempt!.Status == AttemptStatus.Succeeded &&
            CurrentAttempt.CheckpointId == checkpointId &&
            Workspace is { } workspace && workspace.AttemptId == attemptId &&
            workspace.TurnNumber == CurrentAttempt.TurnNumber &&
            workspace.WorkspaceNumber == CurrentAttempt.WorkspaceNumber, WorkRule.OwnershipMismatch);
    }

    public void RequestCheckpointPublication(long attemptId, long checkpointId, bool draft, DateTimeOffset now)
    {
        RequirePublicationCheckpoint(attemptId, checkpointId);
        Record(WorkEventKind.CheckpointPublicationRequested, now, attemptId,
            text: draft ? "Open a draft pull request for the reviewed changes." : "Push the reviewed changes.");
    }

    public void RecordCheckpointPublicationFailure(long attemptId, long checkpointId, bool uncertain, DateTimeOffset now)
    {
        RequirePublicationCheckpoint(attemptId, checkpointId);
        Record(uncertain ? WorkEventKind.CheckpointPublicationUncertain : WorkEventKind.CheckpointPublicationFailed,
            now, attemptId, text: uncertain ? "Check the GitHub publication outcome." : "The GitHub publication failed.");
    }
}
