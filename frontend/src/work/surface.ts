import {
    WorkStatus,
    AttentionReason,
    WorkEventKind,
    GitRepositoryAuthorizationStatus,
} from "../api/values.js";
import type {
    ObservationKind,
    WorkspaceRunEventKind,
    WorkspaceRunStage,
} from "../api/values.js";
import type {
    Work,
    View,
    Conversation,
    Attempt,
    GitRepositoryGrant,
    WorkspaceCheckpoint,
} from "./contracts.js";
import { icon, escapeHtml as e, failureLabels } from "./presentation.js";
import { formatTimestamp } from "../settings/timezone.js";

const label = (value: string) => value.replace(/([a-z])([A-Z])/g, "$1 $2");
const effortLabel = (value: string) =>
    value.slice(0, 1).toUpperCase() + value.slice(1);
const timestamp = (value?: string) =>
    value ? formatTimestamp(value) : "Not recorded";
export function relativeTime(value?: string) {
    if (!value || !Number.isFinite(Date.parse(value)))
        return "Update time unavailable";
    const minutes = Math.max(
        0,
        Math.floor((Date.now() - Date.parse(value)) / 60_000),
    );
    return minutes < 1
        ? "Just now"
        : minutes < 60
          ? `${minutes}m ago`
          : minutes < 1440
            ? `${Math.floor(minutes / 60)}h ago`
            : `${Math.floor(minutes / 1440)}d ago`;
}

// Search existing product content without pretending there is a global index.
export function matchesWork(
    w: Work,
    query: string,
    conversations: readonly Conversation[],
    agent: string,
) {
    return [
        w.title ?? "",
        w.description,
        w.id,
        agent,
        ...w.decisions.flatMap((d) => [d.question, d.answer ?? ""]),
        ...w.results.map((r) => r.text),
        ...w.artifacts.flatMap((a) => [a.name, a.reference]),
        ...w.attempts.map((a) => a.target.repository?.repository ?? ""),
        ...w.history.map((h) => h.text ?? ""),
        ...conversations
            .filter((c) => c.workId === w.id)
            .flatMap((c) => [c.title, ...c.messages.map((m) => m.text)]),
    ].some((value) =>
        value.toLocaleLowerCase().includes(query.toLocaleLowerCase()),
    );
}

export function renderProgress(item: View) {
    const w = item.work,
        attempt = w.attempts.at(-1);
    const result = w.results.find((r) => r.attemptId === attempt?.id);
    const completed = w.status === WorkStatus.Completed;
    const review = w.attention?.reason === AttentionReason.ResultReview;
    const hasResult =
        !!result && !result.requestedChanges && (review || completed);
    const executionText =
        w.status === WorkStatus.Cancelled
            ? "Work cancelled"
            : w.status === WorkStatus.Ready
              ? attempt
                  ? "Ready for a follow-up"
                  : "Ready to start"
              : w.attention
                ? label(w.attention.reason)
                : label(w.status);
    const rows = [
        {
            id: "description",
            title: "Description saved",
            done: true,
            state: "Saved",
            evidence: `Work ${w.id} · Created ${timestamp(item.createdAt)}`,
        },
        {
            id: "execution",
            title: "Work on the outcome",
            done: hasResult,
            state: hasResult ? "Result available" : executionText,
            evidence: attempt
                ? `Run ${runNumber(w, attempt.id)} · ${label(attempt.status)}. ${result?.requestedChanges ? "Changes were requested on this result." : "Execution status does not by itself complete Work."}`
                : "No execution has been started.",
        },
        {
            id: "review",
            title: "Review and complete",
            done: completed,
            state: completed
                ? "Approved"
                : review
                  ? "Needs your review"
                  : "Not complete",
            evidence: completed
                ? `Result approved ${timestamp(w.results.findLast((r) => r.approvedAt)?.approvedAt)}.`
                : "Work completes only when a result is approved.",
        },
    ];
    return `<div class="progress-list">${rows.map((row) => `<details class="progress-row ${row.done ? "is-complete" : ""}" id="progress-${row.id}"><summary><span class="milestone-icon ${row.done ? "complete" : ""}">${icon(row.done ? "check" : "clock")}</span><span class="row-title">${e(row.title)}</span>${icon("chevron", "disclosure-icon")}<span class="row-meta ${row.done ? "sr-only" : ""}">${e(row.state)}</span></summary><div class="inspection"><p>${e(row.evidence)}</p>${row.id === "execution" && attempt ? `<button class="text-button" data-action="inspect-output" data-id="execution-${e(attempt.id)}">Inspect execution ${icon("arrow")}</button>` : ""}</div></details>`).join("")}</div>`;
}

export function reviewableResult(work?: Work) {
    if (
        work?.status !== WorkStatus.NeedsAttention ||
        work.attention?.reason !== AttentionReason.ResultReview
    )
        return;
    const attempt = work.attempts.at(-1);
    const result = work.results.at(-1);
    if (attempt && !attempt.cleanupPending && result?.attemptId === attempt.id)
        return result;
}

export function renderDecisions(w: Work) {
    return (
        w.decisions
            .map(
                (d) =>
                    `<details class="durable-row" id="decision-${e(d.id)}"><summary>${icon(d.answer ? "circleCheck" : "wait")}<span class="row-title">${e(d.question)}</span><span class="row-meta">${d.answer ? "Answered" : "Awaiting input"}</span>${icon("chevron", "disclosure-icon")}</summary><div class="inspection">${d.answer ? `<p class="preserve-lines">${e(d.answer)}</p>` : "<p>This question needs an answer before work can continue.</p>"}<p class="inspection-meta">${d.attemptId ? `Requested in Run ${runNumber(w, d.attemptId)} · ` : ""}${e(timestamp(d.requestedAt))}${d.answeredAt ? `<br>Answer recorded ${e(timestamp(d.answeredAt))}` : ""}</p></div></details>`,
            )
            .join("") || '<p class="section-empty">No decisions yet.</p>'
    );
}

type Output = {
    at?: string;
    id: string;
    icon: string;
    title: string;
    type: string;
    isResult?: boolean;
    description: string;
    body: string;
};

function outputRows(
    outputs: Output[],
    collection: "outputs" | "runs",
    expandResult = false,
) {
    outputs.sort(
        (a, b) => (Date.parse(b.at ?? "") || 0) - (Date.parse(a.at ?? "") || 0),
    );
    const latestResult = expandResult
        ? outputs.find((o) => o.isResult)
        : undefined;
    if (latestResult) {
        outputs.splice(outputs.indexOf(latestResult), 1);
        outputs.unshift(latestResult);
    }
    const row = (o: Output) =>
        `<details class="durable-row output-row ${o === latestResult ? "latest-result" : ""}" id="${e(o.id)}" ${o === latestResult ? "open" : ""}><summary>${icon(o.icon)}<span class="output-copy"><span class="row-title">${e(o.title)}</span><span class="output-description">${e(o.description)}</span></span><span class="row-meta">${o.type}</span>${icon("chevron", "disclosure-icon")}</summary><div class="inspection">${o.body}</div></details>`;
    return (
        outputs.slice(0, 3).map(row).join("") +
        (outputs.length > 3
            ? `<details id="all-${collection}" class="all-outputs"><summary>View all ${outputs.length} ${collection} ${icon("chevron")}</summary>${outputs.slice(3).map(row).join("")}</details>`
            : "")
    );
}

export function renderOutputs(w: Work) {
    const latest = w.attempts.at(-1);
    const missingResult =
        latest &&
        ["Failed", "Uncertain", "Cancelled"].includes(latest.status) &&
        !w.results.some((result) => result.attemptId === latest.id);
    const outputs = [
        ...w.results.toReversed().map((r) => ({
            at: r.approvedAt ?? r.proposedAt,
            id: `result-${r.attemptId}`,
            icon: "file",
            title: r.approvedAt
                ? "Approved result"
                : r.requestedChanges
                  ? "Changes requested"
                  : "Proposed result",
            type: "Result",
            isResult: true,
            description: `Run ${runNumber(w, r.attemptId)}`,
            body: focusLink(
                `answer-${r.attemptId}`,
                "View result in conversation",
            ),
        })),
        ...w.artifacts.toReversed().map((a) => ({
            at: a.createdAt,
            id: `artifact-${a.attemptId ?? "unknown"}-${encodeURIComponent(a.reference)}`,
            icon: "file",
            title: a.name,
            type: "Artifact",
            description: a.reference,
            body: `<p>${/^https:\/\/github\.com\//.test(a.reference) ? `<a href="${e(a.reference)}" rel="noreferrer" target="_blank">Open on GitHub ${icon("arrow")}</a>` : "Preview unavailable for this artifact."}</p><p class="inspection-meta preserve-lines">${e(a.reference)}</p>${a.attemptId ? `<p class="inspection-meta">Run ${runNumber(w, a.attemptId)}</p>` : ""}`,
        })),
    ];
    return (
        (missingResult
            ? `<p class="section-empty">Run ${runNumber(w, latest.id)} · No result saved</p>`
            : "") +
        (outputRows(outputs, "outputs", true) ||
            '<p class="section-empty">No saved outputs yet.</p>')
    );
}

export function runNumber(w: Work, id: string | undefined) {
    return w.attempts.findIndex((attempt) => attempt.id === id) + 1;
}

export function runCheckpoint(attempt: Attempt) {
    return (
        attempt.checkpointId ??
        attempt.priorTurns?.findLast((turn) => turn.checkpointId)?.checkpointId
    );
}

export type WorkCheckpoints = "loading" | "unavailable" | WorkspaceCheckpoint[];

export type RunDiagnostic = {
    turn: number;
    allocation: number;
    outcome?: ObservationKind | null;
    finishedAt?: string | null;
    failure?: keyof typeof failureLabels | null;
    phases: { stage: WorkspaceRunStage; startedAt: string }[];
    events?: { kind: WorkspaceRunEventKind; occurredAt: string }[];
};
export type RunDiagnostics = "loading" | "unavailable" | RunDiagnostic[];

function renderDiagnostics(state?: RunDiagnostics) {
    if (!state) return "";
    if (state === "loading") return "<p>Reading workspace diagnostics…</p>";
    if (state === "unavailable" || !state.length)
        return "<p>Workspace diagnostics unavailable.</p>";
    return state
        .map((turn) => {
            const outcome = turn.failure
                ? failureLabels[turn.failure]
                : turn.outcome
                  ? label(turn.outcome)
                  : "Turn end not recorded";
            const entries = [
                ...turn.phases.map((phase) => ({
                    name: phase.stage,
                    at: phase.startedAt,
                })),
                ...(turn.events ?? []).map((event) => ({
                    name: event.kind,
                    at: event.occurredAt,
                })),
            ].sort((a, b) => Date.parse(a.at) - Date.parse(b.at));
            return `<p>Turn ${turn.turn} · Allocation ${turn.allocation} · ${e(outcome)}${turn.finishedAt ? " · " + e(timestamp(turn.finishedAt)) : ""}</p>
            <ol>${entries.map((event) => `<li>${e(label(event.name))} · <time datetime="${e(event.at)}">${e(timestamp(event.at))}</time></li>`).join("")}</ol>`;
        })
        .join("");
}

export function runDuration(from?: string, to?: string) {
    const seconds = Math.max(
        0,
        Math.floor((Date.parse(to ?? "") - Date.parse(from ?? "")) / 1000),
    );
    if (!Number.isFinite(seconds)) return "";
    return seconds < 60
        ? String(seconds) + "s"
        : Math.floor(seconds / 60) + "m " + (seconds % 60) + "s";
}

function runTrigger(w: Work, a: Attempt) {
    const index = runNumber(w, a.id) - 1;
    const previous = w.attempts[index - 1];
    if (!previous) return { label: "First run" };
    const queued = w.history.find(
        (h) => h.kind === WorkEventKind.ExecutionQueued && h.attemptId === a.id,
    );
    const trigger = w.history.findLast(
        (h) =>
            h.attemptId === previous.id &&
            (!queued || Number(h.sequence) < Number(queued.sequence)) &&
            (h.kind === WorkEventKind.ChangesRequested ||
                h.kind === WorkEventKind.RetryRequested ||
                h.kind === WorkEventKind.InputProvided),
    );
    if (
        trigger?.kind === WorkEventKind.RetryRequested ||
        (!trigger && previous.status === "Failed")
    )
        return {
            label: "Retry",
            ref: "execution-" + previous.id,
            refLabel: "Previous run",
        };
    if (trigger)
        return {
            label:
                trigger.kind === WorkEventKind.InputProvided &&
                workHandoff(previous, a)
                    ? "Repository handoff"
                    : "Follow-up",
            ref: "message-" + trigger.sequence,
            refLabel: "View prompt",
        };
    return {
        label: workHandoff(previous, a) ? "Repository handoff" : "Follow-up",
    };
}

function workHandoff(previous: Attempt, current: Attempt) {
    return !previous.target.repository && !!current.target.repository;
}

function focusLink(id: string, text: string) {
    return (
        '<button type="button" class="text-button" data-action="inspect-output" data-id="' +
        e(id) +
        '">' +
        e(text) +
        "</button>"
    );
}

function runStatus(a: Attempt) {
    if (a.status === "CancellationRequested") return "Stopping";
    if (a.status === "Waiting") return "Waiting for input";
    if (a.status === "Uncertain") return "Outcome unconfirmed";
    if (a.status === "Starting")
        return a.target.repository
            ? "Preparing repository workspace"
            : "Starting Codex";
    if (a.status === "Running") return "Codex running";
    return label(a.status);
}

export function runOutcome(w: Work, a: Attempt) {
    const grant = a.target.repository?.grant;
    const effects = (w.gitEffects ?? []).filter(
        (effect) => effect.attemptId === a.id,
    );
    const lastEffect = effects.at(-1);
    const failure =
        lastEffect?.state === "Failed"
            ? lastEffect.operation === "publish"
                ? "Branch publish failed."
                : "Draft PR creation failed."
            : a.failure && failureLabels[a.failure];
    const lines = effects.map((effect) => {
        const publish = effect.operation === "publish";
        const subject = publish ? "Branch publish" : "Draft PR creation";
        const outcome =
            effect.state === "Succeeded"
                ? publish
                    ? "Published " +
                      (grant?.branch ?? "the Work branch") +
                      (effect.commit ? " at " + effect.commit.slice(0, 7) : "")
                    : "Draft PR confirmed"
                : effect.state === "Failed"
                  ? subject + " failed"
                  : effect.state === "Queued"
                    ? subject + " queued"
                    : publish
                      ? "Checking branch publish outcome"
                      : "Checking draft PR creation outcome";
        const url =
            effect.url && /^https:\/\/github\.com\//.test(effect.url)
                ? effect.url
                : "";
        return (
            "<li>" +
            (url
                ? '<a href="' +
                  e(url) +
                  '" target="_blank" rel="noreferrer">' +
                  e(outcome) +
                  "</a>"
                : e(outcome)) +
            "</li>"
        );
    });
    const hasResult = w.results.some((r) => r.attemptId === a.id);
    const terminal = ["Succeeded", "Failed", "Cancelled", "Uncertain"].includes(
        a.status,
    );
    const checkpoint = runCheckpoint(a);
    const uncertainAt = w.history.findLast(
        (h) =>
            h.attemptId === a.id && h.kind === WorkEventKind.ExecutionUncertain,
    )?.occurredAt;
    const stoppedAt = w.history.findLast(
        (h) =>
            h.attemptId === a.id && h.kind === WorkEventKind.ExecutionStopped,
    )?.occurredAt;
    const requested = w.history.findLast(
        (h) =>
            h.attemptId === a.id &&
            h.kind === WorkEventKind.ReconciliationRequested,
    );
    const checked = w.history.findLast(
        (h) =>
            h.attemptId === a.id &&
            h.kind === WorkEventKind.ReconciliationChecked,
    );
    const checkPending =
        requested &&
        (!checked || BigInt(checked.sequence) < BigInt(requested.sequence));
    const elapsed = runDuration(uncertainAt, stoppedAt);
    const result = hasResult
        ? focusLink("answer-" + a.id, "View result")
        : terminal
          ? "No result saved."
          : "";
    const saved = a.target.repository
        ? checkpoint
            ? focusLink("checkpoint-" + checkpoint, "View checkpoint")
            : terminal
              ? "No checkpoint saved."
              : ""
        : "";
    return (
        (failure && lastEffect?.state !== "Failed"
            ? "<p>" + e(failure) + "</p>"
            : "") +
        (lines.length
            ? '<ul class="run-effects">' + lines.join("") + "</ul>"
            : "") +
        (result || saved
            ? '<p class="run-links">' +
              [result, saved].filter(Boolean).join(" ") +
              "</p>"
            : "") +
        (elapsed
            ? "<p>Stop confirmed after " + e(elapsed) + " of uncertainty.</p>"
            : "") +
        (requested
            ? "<p>Check requested " +
              e(timestamp(requested.occurredAt)) +
              (checkPending ? ". Checking the run outcome.</p>" : ".</p>")
            : "") +
        (checked
            ? "<p>Last requested check " +
              e(timestamp(checked.occurredAt)) +
              ". " +
              e(checked.text) +
              "</p>"
            : "") +
        (a.cleanupFailed ? "<p>Workspace cleanup needs attention.</p>" : "")
    );
}

function runHeading(w: Work, a: Attempt) {
    const stopped =
        a.status === "Failed" &&
        w.history.some(
            (event) =>
                event.attemptId === a.id &&
                event.kind === WorkEventKind.ExecutionStopped,
        );
    return [
        "Run " + runNumber(w, a.id),
        runTrigger(w, a).label,
        runStatus(a),
        ...(stopped ? ["Stop confirmed"] : []),
    ].join(" · ");
}

function previousGitScope(w: Work, attempt: Attempt) {
    const current = attempt.target.repository;
    const previous =
        w.attempts[runNumber(w, attempt.id) - 2]?.target.repository;
    const grant = current?.grant;
    const prior = previous?.grant;
    if (
        grant &&
        prior &&
        (previous.repository !== current.repository ||
            prior.baseBranch !== grant.baseBranch ||
            prior.branch !== grant.branch ||
            prior.allowPush !== grant.allowPush ||
            prior.allowPullRequest !== grant.allowPullRequest ||
            prior.login !== grant.login)
    )
        return prior;
}

function gitDelivery(grant: GitRepositoryGrant) {
    if (!grant.allowPush) return "Keep changes local";
    return grant.allowPullRequest
        ? "Push and open a draft PR"
        : "Push to Work branch";
}

function runSummary(w: Work, a: Attempt) {
    const trigger = runTrigger(w, a);
    const grant = a.target.repository?.grant;
    const prior = previousGitScope(w, a);
    const question =
        a.status === "Waiting" &&
        w.decisions.findLast(
            (decision) => decision.attemptId === a.id && !decision.answeredAt,
        );
    const source =
        grant?.authorizationSource === "ExplicitApproval"
            ? "Explicit approval"
            : grant?.authorizationSource === "PreviousRun"
              ? "Previous run’s scope"
              : grant?.authorizationSource === "EnabledRepository"
                ? "Enabled repository"
                : "Source unrecorded";
    const uncertainAt = w.history.findLast(
        (event) =>
            event.attemptId === a.id &&
            event.kind === WorkEventKind.ExecutionUncertain,
    )?.occurredAt;
    const timing = [
        [runDuration(a.queuedAt, a.claimedAt), "queued"],
        [runDuration(a.claimedAt, a.startedAt), "preparing"],
        [
            runDuration(a.startedAt, uncertainAt ?? a.finishedAt),
            "through execution",
        ],
    ];
    const parts = timing
        .filter(([duration]) => duration)
        .map(([duration, phase]) => `${duration} ${phase}`);
    if ((a.turnNumber ?? 1) > 1) parts.unshift(`${a.turnNumber} turns`);
    const scopeChanges =
        grant && prior
            ? [
                  [prior.baseBranch, grant.baseBranch],
                  [prior.branch, grant.branch],
                  [prior.login, grant.login],
                  [gitDelivery(prior), gitDelivery(grant)],
              ]
                  .filter(([before, after]) => before !== after)
                  .map(([before, after]) => `${before} → ${after}`)
                  .join(" · ")
            : "";
    return (
        runOutcome(w, a) +
        (trigger.ref
            ? "<p>" + focusLink(trigger.ref, trigger.refLabel) + "</p>"
            : "") +
        (question
            ? "<p>" +
              focusLink("decision-" + question.id, "View requested input") +
              "</p>"
            : "") +
        (parts.length
            ? '<p class="inspection-meta">' + e(parts.join(" · ")) + "</p>"
            : "") +
        (grant
            ? "<p>" +
              (prior ? "<strong>Git scope changed</strong><br>" : "") +
              (scopeChanges ? e(scopeChanges) + "<br>" : "") +
              e(a.target.repository?.repository) +
              " · " +
              e(grant.baseBranch) +
              " → " +
              e(grant.branch) +
              "<br>" +
              e(gitDelivery(grant)) +
              " · " +
              e(source) +
              "</p>"
            : "")
    );
}

function renderCheckpoint(
    id: string,
    canReview: boolean,
    checkpoints?: WorkCheckpoints,
) {
    const checkpoint = Array.isArray(checkpoints)
        ? checkpoints.find((entry) => entry.id === id)
        : undefined;
    const metadata = checkpoint
        ? `<dl class="execution-properties">
            <dt>Turn</dt><dd>${checkpoint.turnNumber}</dd>
            <dt>Repository</dt><dd>${e(checkpoint.repository)}</dd>
            <dt>Branch</dt><dd>${e(checkpoint.branch)}</dd>
            <dt>Commit</dt><dd><code>${e(checkpoint.commitSha)}</code></dd>
            <dt>Saved</dt><dd>${e(timestamp(checkpoint.createdAt))}</dd>
        </dl>`
        : checkpoints === "loading"
          ? '<p role="status">Loading checkpoint…</p>'
          : '<p role="status">Checkpoint details unavailable.</p>';
    return `<details class="execution-events" id="checkpoint-${e(id)}"><summary>Checkpoint</summary>
        ${metadata}
        ${canReview ? '<button type="button" class="text-button" data-action="open-saved-changes">View saved changes</button>' : "<p>Saved diff unavailable. Checkpoint metadata is retained.</p>"}
    </details>`;
}

const technicalEvents = new Map<WorkEventKind, string>([
    [WorkEventKind.ExecutionQueued, "Queued"],
    [WorkEventKind.ExecutionClaimed, "Claimed"],
    [WorkEventKind.ExecutionStarted, "Started"],
    [WorkEventKind.ExecutionContinued, "Next turn queued"],
    [WorkEventKind.ExecutionUncertain, "Outcome unconfirmed"],
    [WorkEventKind.ReconciliationRequested, "Check requested"],
    [WorkEventKind.ReconciliationChecked, "Check finished"],
    [WorkEventKind.ExecutionStopped, "Stop confirmed"],
    [WorkEventKind.ExecutionFailed, "Execution failed"],
    [WorkEventKind.InputRequested, "Input requested"],
    [WorkEventKind.InputProvided, "Answer received"],
    [WorkEventKind.WorkspaceSaved, "Checkpoint recorded"],
    [WorkEventKind.CheckpointPublicationRequested, "Publication requested"],
    [WorkEventKind.CheckpointPublicationFailed, "Publication failed"],
    [
        WorkEventKind.CheckpointPublicationUncertain,
        "Publication outcome unconfirmed",
    ],
    [WorkEventKind.ResultProposed, "Result saved"],
    [WorkEventKind.CleanupRequired, "Cleanup scheduled"],
    [WorkEventKind.CleanupCompleted, "Cleanup completed"],
    [WorkEventKind.CleanupFailed, "Cleanup failed"],
    [WorkEventKind.WorkspaceReleased, "Compute released"],
]);

function renderTechnicalEvents(w: Work, attempt: Attempt) {
    const events = w.history.filter(
        (event) =>
            event.attemptId === attempt.id && technicalEvents.has(event.kind),
    );
    return events.length
        ? `<h4>Work lifecycle</h4><ol>${events
              .map(
                  (event) =>
                      `<li>${e(technicalEvents.get(event.kind))} · <time datetime="${e(event.occurredAt)}">${e(timestamp(event.occurredAt))}</time></li>`,
              )
              .join("")}</ol>`
        : "";
}

export function renderExecutions(
    w: Work,
    diagnostics: ReadonlyMap<string, RunDiagnostics>,
    checkpoints?: WorkCheckpoints,
) {
    const latestCheckpoint = w.attempts.findLast(runCheckpoint);
    const outputs = w.attempts.toReversed().map((a) => {
        const closed =
            w.status === WorkStatus.Completed ||
            w.status === WorkStatus.Cancelled;
        const latest = w.attempts.at(-1);
        const checkpoint = runCheckpoint(a);
        const canInspect =
            !!w.workspace &&
            !closed &&
            !latest?.cleanupPending &&
            (latest?.releaseWorkspace ?? true) &&
            ["Succeeded", "Failed", "Waiting"].includes(latest?.status ?? "");
        const technical = a.target.repository
            ? closed || !w.workspace
                ? "<p>Workspace diagnostics unavailable.</p>"
                : canInspect
                  ? `<button type="button" class="secondary" data-action="run-diagnostics" data-id="${e(a.id)}" ${diagnostics.get(a.id) === "loading" ? "disabled" : ""}>Read workspace diagnostics</button><div role="status">${renderDiagnostics(diagnostics.get(a.id))}</div>`
                  : "<p>Workspace diagnostics are available after compute is released.</p>"
            : "<p>No repository workspace for this run.</p>";
        const properties = [
            ["Run ID", a.id],
            ["Agent", a.agentId ?? "Not recorded"],
            ["Runtime", a.target.runtime],
            ["Requested model", a.target.requestedModel ?? "Codex default"],
            [
                "Reasoning effort",
                a.target.requestedEffort
                    ? effortLabel(a.target.requestedEffort)
                    : "Model default",
            ],
            ["Reported model", a.session?.model ?? "Model not reported"],
            ["Workspace", a.environmentReference],
            ["Finished", a.finishedAt && timestamp(a.finishedAt)],
        ]
            .filter(([, value]) => value)
            .map(([name, value]) => `<dt>${e(name)}</dt><dd>${e(value)}</dd>`)
            .join("");
        return {
            at: a.queuedAt,
            id: "execution-" + a.id,
            icon: "activity",
            title: runHeading(w, a),
            type: "Run",
            description: timestamp(a.startedAt ?? a.queuedAt),
            body:
                runSummary(w, a) +
                (checkpoint
                    ? renderCheckpoint(
                          checkpoint,
                          !closed && a === latestCheckpoint,
                          checkpoints,
                      )
                    : "") +
                `<details class="execution-events" id="technical-${e(a.id)}"><summary>Technical details</summary>
                    <dl class="execution-properties">${properties}</dl>${closed ? "" : renderTechnicalEvents(w, a)}${technical}
                </details>`,
        };
    });
    return outputRows(outputs, "runs");
}

const significantEvents = new Map<WorkEventKind, string>([
    [WorkEventKind.Created, "Work created"],
    [WorkEventKind.Renamed, "Work renamed"],
    [WorkEventKind.GitRepositoryDenied, "Git scope declined"],
    [
        WorkEventKind.GitRepositoryAuthorizationInvalidated,
        "Git scope needs review",
    ],
    [WorkEventKind.ResultApproved, "Result approved"],
    [WorkEventKind.CancellationRequested, "Cancellation requested"],
    [WorkEventKind.Cancelled, "Work cancelled"],
    [WorkEventKind.ContextAdded, "Message saved"],
]);

const conversationEvents = new Set<WorkEventKind>([
    WorkEventKind.ContextAdded,
    WorkEventKind.InputProvided,
    WorkEventKind.ChangesRequested,
    WorkEventKind.ResultProposed,
    WorkEventKind.InputRequested,
]);

export function renderActivity(w?: Work) {
    if (!w)
        return (
            '<div class="activity-empty">' +
            icon("activity") +
            "<p>Select Work to see activity.</p></div>"
        );
    const runs = w.attempts.toReversed().map((a) => {
        const effects = (w.gitEffects ?? []).filter(
            (effect) => effect.attemptId === a.id,
        );
        const published = effects.some(
            (effect) =>
                effect.operation === "publish" && effect.state === "Succeeded",
        );
        const pr = effects.findLast(
            (effect) => effect.operation === "pull-request",
        );
        const result = w.results.some((value) => value.attemptId === a.id);
        const preview = [
            previousGitScope(w, a) && "Git scope changed",
            published && "Branch published",
            pr &&
                (pr.state === "Succeeded"
                    ? "Draft PR confirmed"
                    : pr.state === "Failed"
                      ? "Draft PR failed"
                      : "Draft PR outcome pending"),
            result && "Result saved",
            a.cleanupFailed && "Cleanup needs attention",
            runDuration(a.queuedAt, a.finishedAt),
        ]
            .filter(Boolean)
            .join(" · ");
        return {
            at: a.queuedAt ?? a.startedAt ?? "",
            html: `<li class="activity-item"><span class="activity-icon">${icon("activity")}</span><details id="activity-run-${e(a.id)}">
                <summary><span class="activity-title">${e(runHeading(w, a))}</span>${preview ? `<span class="activity-preview">${e(preview)}</span>` : ""}${icon("chevron", "disclosure-icon")}</summary>
                <div class="activity-context">${runSummary(w, a)}${focusLink("execution-" + a.id, "Open run details")}</div>
            </details></li>`,
        };
    });
    const pendingScope =
        w.repositoryAuthorization?.status ===
        GitRepositoryAuthorizationStatus.Pending
            ? w.history.findLast(
                  (event) =>
                      event.kind === WorkEventKind.GitRepositoryRequested,
              )
            : undefined;
    const actions = w.history
        .filter((h) => significantEvents.has(h.kind) || h === pendingScope)
        .map((h) => {
            const at = e(h.occurredAt);
            const exactTime = e(timestamp(h.occurredAt));
            const title =
                h === pendingScope
                    ? "Repository access needed"
                    : significantEvents.get(h.kind);
            const context =
                h === pendingScope
                    ? focusLink("work-project", "Choose project")
                    : h.kind === WorkEventKind.ContextAdded
                      ? focusLink("message-" + h.sequence, "View message")
                      : `<p><time datetime="${at}">${exactTime}</time></p>`;
            return {
                at: h.occurredAt,
                html: `<li class="activity-item"><span class="activity-icon">${icon("chat")}</span><details id="event-${e(h.sequence)}">
                    <summary><span class="activity-label"><span class="activity-title">${e(title)}</span><time datetime="${at}" title="${exactTime}">${e(relativeTime(h.occurredAt))}</time></span>${icon("chevron", "disclosure-icon")}</summary>
                    <div class="activity-context">${context}</div>
                </details></li>`,
            };
        });
    return (
        '<ol class="activity-timeline">' +
        [...runs, ...actions]
            .sort((a, b) => b.at.localeCompare(a.at))
            .map((entry) => entry.html)
            .join("") +
        "</ol>"
    );
}

export function renderConversation(
    w: Work,
    agent: string,
    review: ReturnType<typeof reviewableResult>,
    reviewArea: string,
) {
    const results = new Map(
        w.results.map((result) => [result.attemptId, result]),
    );
    const messages: string[] = [];
    const message = (
        text: string,
        fromAgent: boolean,
        at?: string,
        note = "",
        id = "",
    ) =>
        `<article id="${e(id)}" tabindex="-1" class="context-message ${fromAgent ? "agent-message" : "user-message"}"><p class="message-name">${fromAgent ? '<img src="/assets/branding/icon.svg" alt="">' + e(agent) : "You"}${note ? `<span>${e(note)}</span>` : ""}${at ? `<time datetime="${e(at)}" title="${e(timestamp(at))}">${e(relativeTime(at))}</time>` : ""}</p><p class="message-body preserve-lines">${e(text)}</p></article>`;
    const resultMessage = (result: Work["results"][number], at?: string) => {
        const content = message(
            result.text,
            true,
            at,
            `Run ${runNumber(w, result.attemptId)}${result.approvedAt ? " · Approved" : ""}`,
            `answer-${result.attemptId}`,
        );
        return result === review ? content + reviewArea : content;
    };
    for (const [index, event] of w.history.entries()) {
        if (!conversationEvents.has(event.kind)) continue;
        if (event.kind === WorkEventKind.ResultProposed && event.attemptId) {
            const result = results.get(event.attemptId);
            if (result) {
                results.delete(event.attemptId);
                messages.push(resultMessage(result, event.occurredAt));
                continue;
            }
        }
        if (!event.text) continue;
        const fromAgent =
            event.kind === WorkEventKind.ResultProposed ||
            event.kind === WorkEventKind.InputRequested;
        const note =
            event.kind === WorkEventKind.ChangesRequested
                ? w.history
                      .slice(index + 1)
                      .find(
                          (h) =>
                              h.kind === WorkEventKind.ChangesRequested ||
                              h.kind === WorkEventKind.ExecutionQueued,
                      )?.kind === WorkEventKind.ExecutionQueued
                    ? "Follow-up queued"
                    : w.repositoryAuthorization?.status ===
                        GitRepositoryAuthorizationStatus.Pending
                      ? "Follow-up saved · awaiting Git scope approval"
                      : "Follow-up saved"
                : event.kind === WorkEventKind.InputProvided
                  ? "Answer submitted"
                  : event.kind === WorkEventKind.ContextAdded
                    ? "Saved as context"
                    : "";
        messages.push(
            message(
                event.text,
                fromAgent,
                event.occurredAt,
                note,
                `message-${event.sequence}`,
            ),
        );
    }
    for (const result of results.values())
        messages.push(resultMessage(result, result.proposedAt));
    return messages.join("");
}
