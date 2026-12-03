using System;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Goblin.Contracts.Conversations;
using Goblin.Core.Work;

namespace Goblin.Application.Work;

internal readonly record struct ExternalLinkAttempt(bool IsLinking, string? CodeHash);

internal readonly record struct ExternalMessageAcceptance(string? Body, ExternalMessageState State);

// Keeps external transport text outside durable Work until local identity policy
// authorizes it, and limits conversational replies to explicit input decisions.
internal static class ExternalConversationPolicy
{
    internal static (string Code, string CodeHash, DateTime ExpiresAt) NewLink(DateTime now)
    {
        string code = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
        return (code, Hash(code), now.AddMinutes(5));
    }

    internal static ExternalLinkAttempt LinkAttempt(ExternalMessage message)
    {
        bool linking = message.Direct && message.Text.StartsWith("link ", StringComparison.Ordinal);
        return new(linking, linking ? Hash(message.Text[5..].Trim()) : null);
    }

    internal static ExternalMessageAcceptance Accept(string text, bool linking, bool validProof, bool authorized) =>
        new(!linking && authorized ? text : null,
            linking && validProof ? ExternalMessageState.PendingLink : ExternalMessageState.Pending);

    internal static WorkCommand Continue(WorkSnapshot snapshot, long commandId, long workId,
        long version, string text, DateTimeOffset? receivedAt = null)
    {
        WorkDecision? decision = snapshot.Decisions.LastOrDefault(value => value.AnsweredAt is null);
        // Repository selection in authenticated input can use an enabled
        // repository. It cannot enable repositories, retry, complete, or cancel Work.
        return snapshot.Attention?.Reason == AttentionReason.InputRequired && decision is not null &&
            (receivedAt is null || decision.RequestedAt <= receivedAt)
            ? WorkCommands.Answer(commandId, workId, version, decision.Id, text)
            : WorkCommands.AddContext(commandId, workId, version, text);
    }

    internal static bool IsStatusRequest(string text) => text.Trim().TrimEnd('?', '.', '!').TrimEnd().ToLowerInvariant() is
        "status" or "work status" or "progress" or "any updates" or "status update" or "what's the status" or
        "what’s the status" or "what is the status" or "what's the status of this" or "what’s the status of this" or
        "what is the status of this" or "how's it going" or "how’s it going" or "how is it going" or
        "can i get a status update" or "can you give me a status update";

    internal static string DescribeStatus(WorkSnapshot work)
    {
        AttemptSnapshot? attempt = work.Attempts.LastOrDefault();
        string state = (work.Status, work.Attention?.Reason, attempt?.Status) switch
        {
            (WorkStatus.Ready, _, _) => "Ready to run",
            (WorkStatus.Queued, _, _) => "Queued",
            (WorkStatus.InProgress, _, AttemptStatus.Starting) => "Starting",
            (WorkStatus.InProgress, _, _) => "Running",
            (WorkStatus.Cancelling, _, _) => "Cancelling",
            (WorkStatus.Completed, _, _) => "Completed",
            (WorkStatus.Cancelled, _, _) => "Cancelled",
            (_, AttentionReason.InputRequired, _) => "Waiting for an answer",
            (_, AttentionReason.ResultReview, _) => "Result ready for review",
            (_, AttentionReason.GitRepositoryRequired, _) => "Waiting for a repository",
            (_, AttentionReason.Failure, _) => "Execution failed",
            (_, AttentionReason.UncertainExecution, _) => "Execution outcome needs confirmation",
            (_, AttentionReason.CleanupRequired, _) => "Execution cleanup needs attention",
            _ => "Needs attention"
        };
        WorkEvent? progress = work.History.LastOrDefault(item => item.AttemptId == attempt?.Id && item.Kind == WorkEventKind.ProgressReported);
        if (progress?.Text is not { } text) return state + ". No agent progress has been recorded for this run.";
        string time = progress.OccurredAt.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss 'UTC'", CultureInfo.InvariantCulture);
        return state + ". Latest agent-reported progress (" + time + "):\n" + text;
    }

    internal static AttemptSnapshot? SteeringTarget(WorkSnapshot work, DateTimeOffset receivedAt)
    {
        AttemptSnapshot? attempt = work.Attempts.LastOrDefault();
        return attempt is { Status: AttemptStatus.Starting or AttemptStatus.Running } &&
            (work.History.LastOrDefault(item => item.AttemptId == attempt.Id && item.Kind == WorkEventKind.ExecutionContinued)?.OccurredAt ??
                attempt.QueuedAt) <= receivedAt ? attempt : null;
    }

    internal static WorkDecision? PendingQuestion(WorkSnapshot snapshot, long? notifiedDecisionId)
    {
        WorkDecision? decision = snapshot.Decisions.LastOrDefault(value => value.AnsweredAt is null);
        return snapshot.Attention?.Reason == AttentionReason.InputRequired && decision?.Id != notifiedDecisionId ? decision : null;
    }

    internal static string? RepositoryNotice(WorkSnapshot work)
    {
        if (work.Attention?.Reason != AttentionReason.GitRepositoryRequired) return null;
        string[] names = work.GitRepositoryRequest?.GitRepositories ?? [];
        return names.Length == 1
            ? $"Repository access is still needed for {names[0]}. Enable it in Goblin’s GitHub integration if needed, then reply here with ‘Use {names[0]}’. Branch and commit identity defaults are automatic."
            : "Reply in this thread with the full owner/repository name of an enabled GitHub repository. Goblin will use its default branch and your connected GitHub commit identity.";
    }

    private static string Hash(string value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
}
