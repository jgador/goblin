using System;

namespace Goblin.Core.Work;

public sealed partial class WorkItem
{
    public void RequestReconciliation(DateTimeOffset now)
    {
        ExecutionAttempt? attempt = CurrentAttempt;
        Require(attempt is not null && (attempt.CleanupPending ||
            attempt.Status is AttemptStatus.Uncertain or AttemptStatus.CancellationRequested), WorkRule.ReconciliationRequired);
        Record(WorkEventKind.ReconciliationRequested, now, attempt!.Id);
    }

    public void RecordReconciliationCheck(long attemptId, DateTimeOffset now)
    {
        ExecutionAttempt attempt = RequireCurrent(attemptId);
        if (_history.FindLast(x => x.AttemptId == attemptId && x.Kind is
            WorkEventKind.ReconciliationRequested or WorkEventKind.ReconciliationChecked)?.Kind != WorkEventKind.ReconciliationRequested) return;
        string outcome = attempt.Status is AttemptStatus.Uncertain or AttemptStatus.CancellationRequested
            ? "The execution or Git operation is still unresolved."
            : attempt.CleanupFailed ? "Workspace cleanup still needs attention."
            : attempt.Status == AttemptStatus.Failed ? "The run stopped. Its failure is confirmed."
            : attempt.CleanupPending ? "The outcome is saved. Workspace cleanup is pending."
            : "The check is complete.";
        Record(WorkEventKind.ReconciliationChecked, now, attemptId, text: outcome);
    }

    // Commit cleanup intent with the outcome, before removing runtime evidence
    // or credentials. A failed cleanup blocks replacement execution and approval.
    public void RequireCleanup(long attemptId, long ownerId, DateTimeOffset now)
    {
        ExecutionAttempt attempt = OwnedAttempt(attemptId, ownerId);
        Require(attempt.Status is AttemptStatus.Succeeded or AttemptStatus.Failed or AttemptStatus.Cancelled or AttemptStatus.Waiting,
            WorkRule.InvalidTransition);
        if (attempt.CleanupPending) return;
        attempt.CleanupPending = true;
        Record(WorkEventKind.CleanupRequired, now, attemptId);
    }

    public void ReportCleanupFailure(long attemptId, long ownerId, DateTimeOffset now)
    {
        ExecutionAttempt attempt = OwnedAttempt(attemptId, ownerId);
        Require(attempt.CleanupPending, WorkRule.InvalidTransition);
        if (attempt.CleanupFailed) return;
        attempt.CleanupFailed = true;
        Status = WorkStatus.NeedsAttention;
        Attention = new(AttentionReason.CleanupRequired, FailureKind.CleanupFailed);
        Record(WorkEventKind.CleanupFailed, now, attemptId, failure: FailureKind.CleanupFailed);
    }

    public void ConfirmCleanup(long attemptId, long ownerId, DateTimeOffset now)
    {
        ExecutionAttempt attempt = OwnedAttempt(attemptId, ownerId);
        if (!attempt.CleanupPending) return;
        attempt.CleanupPending = false;
        if (attempt.CleanupFailed)
        {
            attempt.CleanupFailed = false;
            if (attempt.Status == AttemptStatus.Cancelled)
            {
                Status = WorkStatus.Cancelled;
                Attention = null;
            }
            else
            {
                Status = WorkStatus.NeedsAttention;
                Attention = attempt.Status == AttemptStatus.Failed
                    ? new(AttentionReason.Failure, attempt.Failure)
                    : GitRepositoryRequest is not null ? new(AttentionReason.GitRepositoryRequired)
                    : new(_decisions.Exists(x => x.AttemptId == attemptId && x.Answer is null)
                        ? AttentionReason.InputRequired : AttentionReason.ResultReview);
            }
        }
        Record(WorkEventKind.CleanupCompleted, now, attemptId);
        if (attempt.Target.GitRepository is not null && !attempt.ReasoningOnly) Record(WorkEventKind.WorkspaceReleased, now, attemptId);
    }
}
