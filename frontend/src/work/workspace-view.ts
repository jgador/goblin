import {
    AttentionReason,
    ConnectionAvailability,
    FailureKind,
    WorkEventKind,
    WorkTitleLimit,
    WorkStatus,
} from "../api/values.js";
import { renderKnowledge } from "../knowledge/page.js";
import type { GitRepositoryInfo } from "../settings/github.js";
import { settingsHref, settingsSectionName } from "../settings/navigation.js";
import { formatTimestamp as time } from "../settings/timezone.js";
import { renderBoard, renderBoardControls, workStatus } from "./board.js";
import type { BoardPreferences } from "./board.js";
import type { View, Work } from "./contracts.js";
import { renderModelPicker } from "./model-picker.js";
import type { WorkspaceNavigation } from "./navigation.js";
import {
    connectionStatus,
    escapeHtml as e,
    failureLabels,
    icon,
    workTitle,
} from "./presentation.js";
import {
    matchesWork,
    renderActivity,
    renderConversation,
    renderDecisions,
    renderExecutions,
    renderOutputs,
    renderProgress,
    reviewableResult,
    runOutcome,
    runNumber,
    runDuration,
    type RunDiagnostics,
    type WorkCheckpoints,
} from "./surface.js";
import type { WorkspaceController } from "./workspace.js";
import { canGenerateWorkTitle } from "./workspace.js";

type WorkspaceState = WorkspaceController["state"];

function matchingWork(
    workspace: WorkspaceState,
    query: string,
    items = workspace.work,
) {
    const { conversations, agents } = workspace;
    return items
        .filter(
            ({ work }) =>
                !query ||
                matchesWork(
                    work,
                    query,
                    conversations,
                    agents.find((agent) => agent.id === work.agentId)?.name ??
                        "",
                ),
        )
        .toSorted((a, b) => Date.parse(b.updatedAt) - Date.parse(a.updatedAt));
}

export function renderSearch(workspace: WorkspaceState, search: string) {
    const query = search.trim().toLocaleLowerCase();
    if (!query)
        return {
            status: "Search saved descriptions, results, and messages.",
            results: "",
        };
    const work = matchingWork(workspace, query);
    const chats = workspace.conversations.filter(
        ({ workId, title, messages }) =>
            !workId &&
            [title, ...messages.map(({ text }) => text)].some((text) =>
                text.toLocaleLowerCase().includes(query),
            ),
    );
    const unavailable = [
        workspace.workUnavailable ? "Work" : "",
        workspace.conversationsUnavailable ? "Conversations" : "",
    ].filter(Boolean);
    const count = work.length + chats.length;
    const status = unavailable.length
        ? `${unavailable.join(" and ")} could not be refreshed.${count ? ` Showing ${count} available ${count === 1 ? "result" : "results"}.` : ""}`
        : count
          ? `${count} ${count === 1 ? "result" : "results"}`
          : workspace.loaded
            ? "No matching work or conversations."
            : "Loading workspace results…";
    const option = (
        kind: "work" | "chat",
        id: string,
        title: string,
        context: string,
    ) => {
        const key = `search-${kind}-${e(id)}`;
        return `<div id="${key}" class="search-option" role="option" aria-selected="false" aria-labelledby="${key}-title" aria-describedby="${key}-context" data-action="search-${kind}" data-id="${e(id)}">${icon(kind)}
            <span><strong id="${key}-title">${e(title)}</strong><small id="${key}-context">${e(context)}</small></span>
        </div>`;
    };
    const group = (kind: string, title: string, options: string[]) =>
        options.length
            ? `<div class="search-group" role="group" aria-labelledby="search-group-${kind}"><h3 id="search-group-${kind}">${title} <span aria-hidden="true">${options.length}</span></h3>${options.join("")}</div>`
            : "";
    return {
        status,
        results:
            group(
                "work",
                "Work",
                work.map(({ work: item }) =>
                    option(
                        "work",
                        item.id,
                        workTitle(item),
                        `Work ${item.id} · ${workStatus(item)}`,
                    ),
                ),
            ) +
            group(
                "chat",
                "Conversations",
                chats.map((chat) =>
                    option(
                        "chat",
                        chat.id,
                        chat.title,
                        `${chat.messages.length} ${chat.messages.length === 1 ? "saved message" : "saved messages"}`,
                    ),
                ),
            ),
    };
}

type WorkspaceViewInput = {
    navigation: Pick<
        WorkspaceNavigation,
        | "view"
        | "selected"
        | "activeChat"
        | "activeProject"
        | "isDirectory"
        | "settingsSection"
        | "settingsReturn"
    >;
    workspace: WorkspaceState;
    mobile: boolean;
    sidebarCollapsed: boolean;
    activityOpen: boolean;
    showChanges: boolean;
    changesOpen: boolean;
    changesStale: boolean;
    reviewedCheckpointId?: string;
    changesPreviewOpen: boolean;
    conversationsOpen: boolean;
    board: BoardPreferences;
    refreshInterval: number;
    refreshIntervals: readonly number[];
    draft: string;
    trackProject?: string;
    authenticated: boolean;
    sessionChecked: boolean;
    sessionFailures: number;
    timezoneError: string;
    error: string;
    submission: {
        sending: boolean;
        pending: boolean;
        generatingTitle: boolean;
    };
    titleEdit?: { workId: string; original: string | null; value: string };
    model: Parameters<typeof renderModelPicker>[0] | undefined;
    canExecute: boolean;
    diagnostics: ReadonlyMap<string, RunDiagnostics>;
    checkpoints?: WorkCheckpoints;
};

export function renderWorkspace(input: WorkspaceViewInput) {
    const {
        navigation,
        workspace,
        mobile,
        sidebarCollapsed,
        activityOpen,
        showChanges,
        changesOpen,
        changesStale,
        reviewedCheckpointId,
        changesPreviewOpen,
        conversationsOpen,
        board,
        refreshInterval,
        refreshIntervals,
        draft,
        trackProject,
        authenticated,
        sessionChecked,
        sessionFailures,
        timezoneError,
        error,
        submission,
        titleEdit,
        model,
        canExecute,
        diagnostics,
        checkpoints,
    } = input;
    const { view, selected, activeChat, isDirectory } = navigation;
    const inbox = view === "board";
    const boardView = inbox || view === "project";
    const {
        work,
        conversations,
        agents,
        connections,
        runtimes,
        repositories,
        loaded,
        workUnavailable,
        connectionsLoaded,
        connectionsUnavailable,
    } = workspace;
    const item = work.find(({ work }) => work.id === selected);
    const project = repositories.find(
        (entry) => entry.id === navigation.activeProject,
    );
    const projectName = (name: string) => name.slice(name.lastIndexOf("/") + 1);
    const review = view === "work" ? reviewableResult(item?.work) : undefined;
    const workAgent = (work: Work) =>
        agents.find((agent) => agent.id === work.agentId);
    const workConnection = (work: Work) =>
        connections.find(
            (connection) => connection.id === workAgent(work)?.connectionId,
        );
    const codexAvailability =
        connections.find((connection) => connection.runtime === "codex")
            ?.availability ?? ConnectionAvailability.Disconnected;
    const canCreate = canGenerateWorkTitle(workspace);
    const chats = conversations.filter((chat) => !chat.workId);
    const label = (value: string) => value.replace(/([a-z])([A-Z])/g, "$1 $2");
    const attention = (w: Work) => w.status === WorkStatus.NeedsAttention;
    const statusClass = (w: Work) =>
        w.status === WorkStatus.Completed
            ? "done"
            : attention(w)
              ? w.attention?.reason === AttentionReason.ResultReview
                  ? "review"
                  : "waiting"
              : w.status === WorkStatus.InProgress
                ? "working"
                : "paused";
    const status = (w: Work) =>
        `<span class="status-pill ${statusClass(w)}">${icon(attention(w) ? "wait" : w.status === WorkStatus.Completed ? "check" : "activity")}${e(workStatus(w))}</span>`;
    const button = (
        action: string,
        text: string,
        primary = false,
        disabled = false,
        descriptionId?: string,
    ) =>
        `<button class="${primary ? "primary" : "secondary"}" data-action="${action}" ${descriptionId ? `aria-describedby="${e(descriptionId)}"` : ""} ${disabled || submission.sending || ((submission.pending || workUnavailable) && !["resend", "dismiss", "new-work"].includes(action)) ? "disabled" : ""}>${e(text)}</button>`;
    function message(author: string, text: string, at?: string) {
        return `<div class="message"><div class="${author === "Goblin" ? "bot-avatar" : "avatar"}">${author === "Goblin" ? '<img src="/assets/branding/icon.svg" alt="">' : "You"}</div><div><div class="message-name">${e(author)}<time>${at ? e(time(at)) : ""}</time></div><div class="message-text"><p class="preserve-lines">${e(text)}</p></div></div></div>`;
    }
    function connectionMenu() {
        return `<button id="codex-connection-trigger" class="connection-choice" type="button" aria-label="Codex connection" popovertarget="codex-connection-menu"><img src="/assets/providers/codex.png" width="24" height="24" alt=""><span>Codex</span></button>
            <div id="codex-connection-menu" class="connection-menu" popover>
                <p class="connection-menu-status" role="status">${currentConnectionStatus(codexAvailability)}</p>
                <a href="${settingsHref("codex")}" data-action="settings-codex" data-settings-return-focus="codex-connection-trigger">${icon("settings")}Manage Codex connection</a>
            </div>`;
    }
    function currentConnectionStatus(availability?: ConnectionAvailability) {
        if (!connectionsLoaded) return "Checking connection…";
        return connectionStatus(
            connectionsUnavailable ? undefined : availability,
        );
    }
    function composer(
        kind: "new" | "chat" | "work",
        placeholder: string,
        work?: Work,
    ) {
        const prompt = kind !== "work";
        const closed =
            work?.status === WorkStatus.Completed ||
            work?.status === WorkStatus.Cancelled;
        const sendLabel =
            kind === "new"
                ? "Create work"
                : kind === "chat"
                  ? "Save message"
                  : "Send message";
        const help = closed
            ? "This message will be saved as a note."
            : review
              ? canExecute
                  ? "Send to run a follow-up."
                  : "Connect Codex to run a follow-up."
              : work?.attention?.reason === AttentionReason.InputRequired
                ? work.attempts.at(-1)?.status === "Waiting"
                    ? "Send to continue this run."
                    : "Send to save your answer."
                : "Messages are saved as context for the next run.";
        const input = `<label class="sr-only" for="reply">${e(placeholder)}</label><textarea id="reply" name="reply" rows="${prompt ? 1 : 2}" maxlength="4000" placeholder="${e(placeholder)}" required ${prompt || help ? 'aria-describedby="composer-help"' : ""} ${submission.sending ? "disabled" : ""}>${e(draft)}</textarea>`;
        const blocked =
            submission.sending ||
            submission.pending ||
            workUnavailable ||
            (kind === "new" && !canCreate) ||
            (!prompt && !!review && !canExecute);
        const send = `<button class="send${prompt ? "" : " send-message"}" type="submit" ${prompt ? "" : 'aria-label="Send message" title="Send"'} ${blocked ? 'data-blocked="true"' : ""} ${blocked || !draft.trim() ? "disabled" : ""}>${prompt ? sendLabel : ""}${icon(kind === "new" ? "plus" : "up")}</button>`;
        if (prompt)
            return `<div class="composer-wrap"><form class="composer prompt-composer" data-form="${kind}">${input}<div class="composer-footer"><div class="composer-footer-start">${kind === "new" ? connectionMenu() : ""}</div>${send}</div></form><p id="composer-help" class="composer-hint">${kind === "new" ? "Codex writes a title from your description. Start execution from the Ready item." : "Save messages in this conversation. Choose Track this work to turn it into a Work item."}</p></div>`;
        const workTools = `${work && (work.results.length || work.artifacts.length) ? `<button class="composer-chip" type="button" data-action="view-outputs" aria-controls="work-outputs">${icon("file")}Outputs</button>` : ""}<p id="composer-help" class="composer-hint">${help}</p>`;
        return `<div class="composer-wrap">${work && (review || work.attention?.reason === AttentionReason.InputRequired) && work.attempts.at(-1)?.target.repository ? repositoryScope(work) : ""}<form class="composer" data-form="work">${input}<div class="composer-footer"><div class="composer-footer-start">${workTools}</div>${send}</div></form></div>`;
    }
    function renderWorkspaceMenu() {
        return `<details id="workspace-menu" class="workspace-menu">
            <summary id="workspace-menu-trigger" aria-label="Workspace menu" title="Workspace menu">${icon("settings")}<span>Goblin workspace</span>${icon("chevron", "workspace-menu-chevron")}</summary>
            <div class="workspace-menu-items">
                <button data-action="settings">${icon("settings")}Settings</button>
                <button data-action="settings-system">${icon("activity")}System</button>
                <button data-action="lock">${icon("lock")}Lock workspace</button>
            </div>
        </details>`;
    }
    function renderSidebar() {
        const attentionCount = work.filter(({ work: item }) =>
            attention(item),
        ).length;
        return `<aside id="workspace-sidebar" class="sidebar" aria-label="Workspace" ${sidebarCollapsed || activityOpen ? "inert" : ""} ${mobile && !sidebarCollapsed ? 'role="dialog" aria-modal="true"' : ""}>
            <div class="sidebar-heading">
                <a class="brand" href="/" data-action="browse-work"><img src="/assets/branding/icon.svg" alt=""><span>goblin</span></a>
                <button id="hide-sidebar" class="icon-button" data-action="toggle-sidebar" aria-label="Hide sidebar" aria-expanded="true" aria-controls="workspace-sidebar">${icon("sidebar")}</button>
            </div>
            <nav class="sidebar-start" aria-label="Work navigation">
                <button class="nav-button" data-action="new-work">${icon("plus")}New work</button>
                <button id="nav-work-search" class="nav-button" data-action="open-search" aria-haspopup="dialog" aria-keyshortcuts="Control+K Meta+K">${icon("search")}<span>Search</span><kbd aria-hidden="true">Ctrl K</kbd></button>
                <button class="nav-button ${inbox ? "active" : ""}" data-action="browse-work" ${inbox ? 'aria-current="page"' : ""} ${attentionCount ? 'aria-describedby="work-inbox-attention"' : ""}>${icon("inbox")}<span>Work inbox</span>${attentionCount ? `<span class="inbox-nav-count" aria-hidden="true">${attentionCount}</span>` : ""}</button>
                ${attentionCount ? `<span class="sr-only" id="work-inbox-attention">${attentionCount} ${attentionCount === 1 ? "Work item needs" : "Work items need"} attention</span>` : ""}
                <a id="nav-knowledge" class="nav-button ${view === "knowledge" ? "active" : ""}" href="/knowledge" data-action="knowledge" ${view === "knowledge" ? 'aria-current="page"' : ""}>${icon("knowledge")}Knowledge</a>
            </nav>
            <div class="sidebar-history" data-scroll="sidebar">
                <nav class="sidebar-projects" aria-label="Projects">
                    <h2>Projects</h2>
                    ${repositories.map((entry) => `<a class="nav-button project-nav-item ${navigation.activeProject === entry.id ? "active" : ""}" href="/work?project=${encodeURIComponent(entry.id)}" data-action="select-project" data-id="${e(entry.id)}" ${navigation.activeProject === entry.id ? 'aria-current="page"' : ""}>${icon("folder")}<span title="${e(entry.name)}">${e(projectName(entry.name))}</span></a>`).join("")}
                    <button class="nav-button" data-action="add-project" aria-haspopup="dialog">${icon("plus")}Add project</button>
                </nav>
                <button class="history-disclosure" data-action="view-chat" aria-expanded="${conversationsOpen}" aria-controls="conversation-history">Conversations${icon("chevron")}</button>
                <button class="nav-button" data-action="new-chat">${icon("compose")}New chat</button>
                <nav id="conversation-history" class="work-history" aria-label="Saved conversations" ${conversationsOpen ? "" : "hidden"}>${chats.map((chat) => `<button class="work-card ${view === "chat" && activeChat === chat.id ? "selected" : ""}" data-action="select-chat" data-id="${e(chat.id)}" aria-current="${view === "chat" && activeChat === chat.id ? "page" : "false"}">${icon("chat")}<span class="work-title">${e(chat.title)}</span></button>`).join("") || '<p class="sidebar-empty">No saved conversations.</p>'}</nav>
            </div>
            ${sidebarCollapsed ? "" : renderWorkspaceMenu()}
        </aside>`;
    }
    function renderHeader() {
        const intervalLabel = (seconds: number) =>
            seconds ? `${seconds} seconds` : "Off";
        const refresh = `<details id="workspace-refresh" class="workspace-refresh${boardView ? " board-refresh" : ""}">
            <summary id="workspace-refresh-trigger" class="icon-button refresh-trigger" aria-label="Auto-refresh interval, ${intervalLabel(refreshInterval)}" title="Auto-refresh interval">${icon("clock")}<span>${refreshInterval ? `${refreshInterval}s` : "Off"}</span>${icon("chevron", "refresh-chevron")}</summary>
            <div class="refresh-menu">
                <fieldset><legend>Auto-refresh interval</legend>
                    <div class="refresh-options">${refreshIntervals
                        .map(
                            (seconds) =>
                                `<label><input id="workspace-refresh-${seconds}" type="radio" name="workspace-refresh-interval" value="${seconds}" ${seconds === refreshInterval ? "checked" : ""}>${intervalLabel(seconds)}</label>`,
                        )
                        .join("")}</div>
                </fieldset>
                <button type="button" data-action="refresh">${icon("refresh")}Refresh now</button>
            </div>
        </details>`;
        const changes = showChanges
            ? `<button id="show-changes" class="icon-button changes-toggle" type="button" data-action="view-changes" aria-label="Changes" title="${changesPreviewOpen || changesOpen ? "Hide Changes" : "Show Changes"}" aria-expanded="${changesPreviewOpen || changesOpen}" aria-controls="${changesOpen ? "work-changes-host" : "work-changes-preview-host"}">${icon("listControls")}</button>`
            : "";
        const section = {
            settings: "Settings",
            knowledge: "Knowledge",
            board: "Work inbox",
            project: project ? projectName(project.name) : "Project",
            work: "Work",
            new: "New work",
            chat: activeChat ? "Conversation" : "New chat",
        }[view];
        const returnLabel = {
            board: "inbox",
            project: "project",
            new: "New work",
            knowledge: "Knowledge",
            work: "Work",
            chat: navigation.settingsReturn.id ? "conversation" : "New chat",
            settings: "Settings",
        }[navigation.settingsReturn.view];
        const breadcrumb =
            view === "work"
                ? item?.projectId
                    ? `<a class="text-button work-return" href="/work?project=${encodeURIComponent(item.projectId)}" data-action="select-project" data-id="${e(item.projectId)}">${icon("back")}Back to project</a>`
                    : `<button class="text-button work-return" data-action="browse-work">${icon("back")}Back to inbox</button>`
                : `<div class="workspace-breadcrumb"><span>${view === "project" ? "Projects" : "Workspace"}</span>${icon("chevron")}<strong>${e(section)}</strong>${view === "settings" ? `${icon("chevron")}<span>${e(settingsSectionName(navigation.settingsSection))}</span>` : ""}</div>`;
        const actions =
            view === "settings"
                ? `<button class="text-button settings-return" data-action="return-settings">${icon("back")}Back to ${returnLabel}</button>`
                : boardView
                  ? inbox || project
                      ? renderBoardControls(board.layout, board.listStatus)
                      : ""
                  : !isDirectory
                    ? `${refresh}${changes}`
                    : "";
        return `<header class="workspace-header${boardView ? " board-header" : ""}" ${(mobile && !sidebarCollapsed) || activityOpen ? "inert" : ""}>
            ${
                sidebarCollapsed
                    ? `<div class="header-navigation">
                <button id="show-sidebar" class="icon-button" data-action="toggle-sidebar" aria-label="Show sidebar" aria-expanded="false" aria-controls="workspace-sidebar">${icon("sidebar")}</button>
                <button id="show-work-search" class="icon-button" data-action="open-search" aria-label="Search" title="Search" aria-haspopup="dialog" aria-keyshortcuts="Control+K Meta+K">${icon("search")}</button>
                ${renderWorkspaceMenu()}
            </div>`
                    : ""
            }
            ${breadcrumb}
            ${boardView ? refresh : ""}
            <div class="header-actions">${actions}</div>
        </header>`;
    }
    function renderBoardView() {
        if (view === "project" && !project)
            return `<section class="board-workspace" aria-labelledby="board-heading"><div class="board-inner"><h1 id="board-heading" class="board-heading" tabindex="-1">Project</h1><p role="status">${connectionsLoaded ? "Project unavailable." : "Loading project…"}</p></div></section>`;
        const items = project
            ? work.filter((entry) => entry.projectId === project.id)
            : work;
        return renderBoard({
            ...board,
            title: project ? projectName(project.name) : "Work inbox",
            total: items.length,
            matches: matchingWork(
                workspace,
                board.search.trim().toLocaleLowerCase(),
                items,
            ),
            loaded,
            workUnavailable,
            project: project && renderProjectContents(project),
        });
    }
    function renderActivityPanel() {
        return `<aside id="work-activity" class="activity-panel ${activityOpen ? "is-open" : ""}" aria-label="Activity timeline" ${activityOpen ? 'role="dialog" aria-modal="true"' : "inert"}><div class="activity-heading"><h2>${icon("activity")}Activity timeline</h2><button id="close-activity" class="icon-button" data-action="toggle-activity" aria-label="Close activity">${icon("close")}</button></div><div class="activity-body" data-scroll="activity">${renderActivity(view === "work" ? item?.work : undefined)}</div></aside>`;
    }
    function renderHome() {
        return `<section class="home" aria-labelledby="home-title"><div class="home-content"><h1 id="home-title" tabindex="-1">New work</h1>${composer("new", "Describe the work")}${connectionNoticeForTitle("new")}</div></section>`;
    }
    function renderProjectContents(project: GitRepositoryInfo) {
        const canRun =
            project.enabled &&
            canCreate &&
            runtimes.some((runtime) => runtime.repositoryExecution);
        const blocked =
            !canRun ||
            submission.sending ||
            submission.pending ||
            workUnavailable;
        return {
            details: `<div class="project-details">
                <p class="project-repository-details"><span>${icon("github")}${e(project.name)}</span><span>${icon("branch")}${e(project.projectBaseBranch ?? project.defaultBranch)}</span></p>
                <button type="button" class="text-button project-settings" data-action="project-settings" aria-haspopup="dialog">${icon("settings")}Project settings</button>
            </div>`,
            composer: `<div class="composer-wrap project-composer"><form class="composer prompt-composer" data-form="project">
                <label for="reply" class="sr-only">Describe the work</label>
                <textarea id="reply" name="reply" rows="1" maxlength="4000" placeholder="Describe the work…" required aria-describedby="composer-help" ${submission.sending ? "disabled" : ""}>${e(draft)}</textarea>
                <div class="composer-footer">
                    <span class="project-local" id="composer-help">${icon("lock")}Changes stay local</span>
                    <button class="send send-message project-run" type="submit" aria-label="Run" title="Run" ${blocked ? 'data-blocked="true"' : ""} ${blocked || !draft.trim() ? "disabled" : ""}>${icon("up")}</button>
                </div>
            </form>
            <div class="project-notice">${!project.enabled ? '<p role="status">GitHub access needs attention. Add this project again after connecting the account.</p>' : !canRun ? connectionNoticeForTitle("project") : ""}</div></div>`,
        };
    }
    function connectionNoticeForTitle(id: "new" | "chat" | "project") {
        const showNotice =
            connectionsLoaded &&
            (connectionsUnavailable ||
                codexAvailability !== ConnectionAvailability.Available);
        const disconnected =
            !connectionsUnavailable &&
            codexAvailability === ConnectionAvailability.Disconnected;
        const notice = disconnected
            ? "Codex is not connected."
            : `Codex · ${currentConnectionStatus(codexAvailability)}`;
        const linkId = `${id === "project" ? id : `${id}-work`}-codex-settings`;
        return `<div class="connection-nudge" ${showNotice ? "" : "hidden"}>
                <p role="status">${icon("wait")}${notice}</p>
                <a id="${linkId}" href="${settingsHref("codex")}" data-action="settings-codex" data-settings-return-focus="${id === "new" ? "codex-connection-trigger" : linkId}">${disconnected ? "Connect Codex" : "Open Codex settings"}${icon("arrow")}</a>
            </div>`;
    }
    function renderWorkTitle(work: Work) {
        const title = e(workTitle(work));
        if (titleEdit?.workId !== work.id)
            return `<div class="work-title-row"><h1 id="work-title-heading" tabindex="-1">${title}</h1><button id="rename-work" class="icon-button" type="button" data-action="rename-work" aria-label="Rename work" title="Rename work" ${submission.sending || submission.pending || workUnavailable ? "disabled" : ""}>${icon("pencil")}</button></div>`;
        const length = Array.from(titleEdit.value.trim()).length;
        const conflict = titleEdit.original !== (work.title ?? null);
        const blocked =
            submission.sending ||
            submission.pending ||
            workUnavailable ||
            conflict;
        return `<h1 id="work-title-heading" class="sr-only" tabindex="-1">${title}</h1>
            <form class="work-title-edit" data-form="rename-work">
                <label class="sr-only" for="work-title-input">Work title</label>
                <input class="field-control" id="work-title-input" name="title" type="text" autocomplete="off" required value="${e(titleEdit.value)}" aria-describedby="work-title-count${conflict ? " work-title-conflict" : ""}" aria-invalid="${length > WorkTitleLimit}" ${submission.sending ? "readonly" : ""}>
                <div class="work-title-edit-actions">
                    <span id="work-title-count" class="field-hint">${length} / ${WorkTitleLimit}</span>
                    <button class="secondary" type="button" data-action="cancel-rename" ${submission.sending ? "disabled" : ""}>Cancel</button>
                    <button class="primary" type="submit" ${blocked ? 'data-blocked="true"' : ""} ${blocked || !length || length > WorkTitleLimit ? "disabled" : ""}>Save</button>
                </div>
                ${conflict ? '<p id="work-title-conflict" class="field-hint" role="status">The title changed to “' + title + "”. Reopen Rename to edit the latest title.</p>" : ""}
            </form>`;
    }
    function renderWorkReferences(item: View) {
        const w = item.work,
            attempt = w.attempts.at(-1);
        const outputCount = w.results.length + w.artifacts.length;
        return `<details id="work-outputs" class="work-reference"><summary class="work-disclosure"><span>Saved outputs <span class="output-count">${outputCount}</span></span>${icon("chevron", "disclosure-icon")}</summary><section class="work-reference-content" aria-label="Outputs">${renderOutputs(w)}</section></details>
        <details id="work-reference" class="work-reference"><summary class="work-disclosure">Execution details${icon("chevron", "disclosure-icon")}</summary><div class="work-reference-content work-support">
        ${w.decisions.length ? `<section class="work-section" aria-labelledby="decisions-heading"><div class="section-content"><div class="section-heading"><h3 id="decisions-heading">Decisions</h3><span class="section-count">${w.decisions.length}</span></div>${renderDecisions(w)}</div></section>` : ""}
        <section class="work-section progress-section" aria-labelledby="progress-heading"><div class="section-content"><div class="section-heading"><h3 id="progress-heading">Progress</h3></div>${renderProgress(item)}</div></section>
        ${w.attempts.length ? `<section class="work-section executions-section" aria-labelledby="executions-heading"><div class="section-content"><div class="section-heading"><h3 id="executions-heading">Runs</h3></div>${renderExecutions(w, diagnostics, checkpoints)}</div></section>` : ""}
        <section class="work-section work-info" aria-labelledby="work-info-heading"><div class="section-content"><div class="section-heading"><h3 id="work-info-heading">Details</h3></div><dl class="work-properties"><dt>Created</dt><dd>${e(time(item.createdAt))}</dd><dt><button class="text-button" data-action="settings-agents">Agent ${icon("arrow")}</button></dt><dd>${e(workAgent(w)?.name ?? "Goblin")}</dd>${attempt?.target.repository ? `<dt>Repository</dt><dd class="preserve-lines">${e(attempt.target.repository.repository)}${attempt.target.repository.grant ? `<span class="repository-branch">${icon("branch")}${e(attempt.target.repository.grant.branch)}</span>` : ""}</dd>` : ""}</dl><div class="work-info-actions"><button class="text-button" data-action="clarify-request">${icon("chat")}Clarify request</button><button class="text-button" data-action="settings-github">${icon("github")}GitHub</button></div>${review ? cancelWork(w) : ""}</div></section>
        </div></details>`;
    }
    function renderSelectedWork(item: View) {
        const w = item.work;
        const reply = "Message Goblin…";
        const completionNote = w.workspace
            ? "review-completion-note"
            : undefined;
        const checkpoint = w.attempts.at(-1)?.checkpointId;
        const publications =
            item.projectId && checkpoint
                ? (w.gitEffects?.filter(
                      (effect) => effect.checkpointId === checkpoint,
                  ) ?? [])
                : [];
        const pending = publications.find(
            ({ state }) =>
                state === "Queued" ||
                state === "Running" ||
                state === "Uncertain",
        );
        const last = publications.at(-1);
        const draft = publications.findLast(
            ({ operation, state }) =>
                operation === "pull-request" && state === "Succeeded",
        );
        const pushed = publications.some(
            ({ operation, state }) =>
                operation === "publish" && state === "Succeeded",
        );
        const showPublication = !!(
            review &&
            changesOpen &&
            item.projectId &&
            checkpoint &&
            reviewedCheckpointId === checkpoint
        );
        const checkOutcome =
            pending && pending.state !== "Queued"
                ? button("reconcile-publication", "Check publication outcome")
                : "";
        const publishingStatus =
            pending?.state === "Uncertain"
                ? "GitHub publication outcome unconfirmed."
                : "Publishing changes…";
        let publicationStatus = "";
        let publicationActions = "";
        if (pending) {
            publicationStatus = publishingStatus;
            publicationActions = checkOutcome;
        } else if (draft) {
            publicationStatus = "Draft PR opened.";
            if (draft.url && /^https:\/\/github\.com\//.test(draft.url))
                publicationActions = `<a class="secondary" href="${e(draft.url)}" target="_blank" rel="noreferrer">View draft PR ${icon("external")}</a>`;
        } else {
            if (last?.state === "Failed")
                publicationStatus = pushed
                    ? "Branch pushed. Could not open the draft PR."
                    : "Could not publish changes to GitHub.";
            else if (pushed) publicationStatus = "Branch pushed.";
            publicationActions =
                (pushed ? "" : button("publish-branch", "Push branch")) +
                button("publish-draft", "Open draft PR", true);
        }
        const publication = showPublication
            ? `<div class="changes-publication" role="group" aria-label="GitHub publication">
                ${publicationStatus ? `<p class="publication-status" role="status">${e(publicationStatus)}</p>` : ""}
                <div class="publication-actions">${publicationActions}</div>
                </div>`
            : "";
        const staleNotice = changesStale
            ? '<p id="stale-diff-notice" class="changes-review-notice" role="status">This diff is out of date. Close it to continue reviewing.</p>'
            : "";
        const reviewArea = review
            ? `<section class="review-decision" aria-labelledby="review-heading"><h2 id="review-heading">Review result</h2>
                ${completionNote ? `<p id="${completionNote}" class="review-completion-note">Completing this Work deletes its local workspace files.</p>` : ""}
                ${pending && !showPublication ? `<p class="review-completion-note" role="status">${e(publishingStatus)}</p>` : ""}
                <div id="result-review-actions" class="review-actions">
                    ${button("approve", "Approve & complete", !item.projectId, !!pending || changesStale, changesStale ? "stale-diff-notice" : completionNote)}
                    ${showPublication ? "" : checkOutcome}
                </div>
                </section>`
            : "";
        return `<div class="work-selection${changesOpen ? " work-review-layout" : ""}">
            <section class="detail" aria-label="Selected work">
                <div class="selected-work-top">
                    <header class="selected-work-header">
                        <div class="selected-work-identity">${renderWorkTitle(w)}<div class="work-heading-meta">${w.title ? `<span>Work ${e(w.id)}</span>` : ""}${status(w)}</div></div>
                        <div class="selected-work-actions">
                            <button class="icon-button" data-action="share-work" aria-label="Share" title="Share work">${icon("share")}</button>
                            <button id="show-activity" class="text-button activity-trigger" data-action="toggle-activity" aria-label="Activity timeline" aria-expanded="${activityOpen}" aria-controls="work-activity">${icon("activity")}Activity</button>
                        </div>
                    </header>
                    <div id="work-changes-preview-host"></div>
                </div>
                <div class="detail-body work-thread" data-scroll="detail">
                    <div class="work-thread-content">
                        <section id="work-conversation" class="work-conversation" aria-label="Conversation about this Work">
                            <details id="work-description" class="work-description">
                                <summary class="work-disclosure">Description${icon("chevron", "disclosure-icon")}</summary>
                                <p class="work-description-full preserve-lines">${e(w.description)}</p>
                            </details>
                            ${renderConversation(w, workAgent(w)?.name ?? "Goblin", review, reviewArea)}
                        </section>
                        ${controls(w)}
                        <div class="work-references">${renderWorkReferences(item)}</div>
                    </div>
                </div>
                <div class="work-composer">${composer("work", reply, w)}</div>
            </section>
            <div id="work-changes-host" ${changesOpen ? "" : "hidden"}>${staleNotice}${publication}</div>
        </div>`;
    }

    function projectSetup(w: Work) {
        const enabled = repositories.filter((entry) => entry.enabled);
        if (!runtimes.some((runtime) => runtime.repositoryExecution))
            return '<p role="status">Repository execution is unavailable on this Goblin.</p>';
        if (!enabled.length)
            return `<p>Add a project for the repository before running this Work.</p>
                <button type="button" class="secondary" data-action="add-project" aria-haspopup="dialog">${icon("plus")}Add project</button>`;
        const candidates =
            w.repositoryRequest?.repositories ?? w.repositoryCandidates ?? [];
        const suggested = enabled.filter((entry) =>
            candidates.some(
                (name) => name.toLowerCase() === entry.name.toLowerCase(),
            ),
        );
        return `<form class="project-selection" data-form="run-in-project">
            <label for="work-project">Project</label>
            <select id="work-project" name="project" class="field-control" required>
                <option value="">Choose a project</option>
                ${enabled.map((entry) => `<option value="${e(entry.id)}" ${suggested.length === 1 && suggested[0].id === entry.id ? "selected" : ""}>${e(entry.name)}</option>`).join("")}
            </select>
            <button type="submit" class="primary" ${submission.sending || submission.pending || (w.status === WorkStatus.Ready && !canExecute) ? "disabled" : ""}>Run in project</button>
        </form>`;
    }
    function executionSetup(w: Work) {
        const connection = workConnection(w);
        const available =
            connection?.availability === ConnectionAvailability.Available;
        const disconnected =
            connection?.availability === ConnectionAvailability.Disconnected;
        const runtime =
            connection?.runtime === "codex" ? "Codex" : connection?.name;
        const notice = !connectionsLoaded
            ? "Checking the coding agent connection…"
            : disconnected
              ? "Connect Codex so Goblin can start working."
              : !connection
                ? "Goblin’s coding agent connection is unavailable."
                : connection.availability === ConnectionAvailability.Changing
                  ? "The Codex connection is changing. You can start work when it’s ready."
                  : connection.availability === ConnectionAvailability.Verifying
                    ? "Codex is being checked. You can start work when the check finishes."
                    : "Codex needs attention before Goblin can start working.";
        return `<div class="work-executor"><img src="/assets/branding/icon.svg" alt=""><div class="executor-identity"><strong>${e(workAgent(w)?.name ?? "Goblin")}</strong>${runtime ? `<span>Uses ${e(runtime)}</span>` : ""}</div>${available ? (model ? renderModelPicker(model) : "") : ""}</div>${available || w.attention?.reason === AttentionReason.Failure ? "" : `<p role="status">${notice}</p>${connectionsLoaded ? button("settings-codex", disconnected ? "Connect Codex" : "Manage Codex connection", true) : ""}`}`;
    }

    function repositoryScope(w: Work) {
        if (item?.projectId) return "";
        const repository =
            w.workspace?.repository ??
            w.attempts.at(-1)?.target.repository?.repository;
        if (repository)
            return `<p class="repository-scope">${icon("folder")}${e(repository)}</p>`;
        if (w.repositoryCandidates?.length)
            return `<p class="repository-scope">Detected ${e(w.repositoryCandidates.join(", "))}</p>`;
        return '<p class="repository-scope">Codex starts without a repository.</p>';
    }
    function failureRecovery(w: Work) {
        const attempt = w.attempts.at(-1);
        const failure = w.attention?.failure ?? attempt?.failure;
        const related =
            failure === FailureKind.ConnectionUnavailable ||
            failure === FailureKind.RuntimeDisconnected;
        const failedAt =
            attempt?.finishedAt ??
            w.history.findLast(
                (event) =>
                    event.kind === WorkEventKind.ExecutionFailed &&
                    (!attempt || event.attemptId === attempt.id),
            )?.occurredAt;
        const availability = workConnection(w)?.availability;
        const available = availability === ConnectionAvailability.Available;
        const manage = `<a id="recovery-codex" class="${available ? "secondary" : "primary"}" href="${settingsHref("codex")}" data-action="settings-codex">Manage Codex connection</a>`;
        const activity = `<button id="recovery-activity" class="secondary" data-action="toggle-activity" aria-expanded="${activityOpen}" aria-controls="work-activity">View activity</button>`;
        const guidance =
            failure === FailureKind.WorkspaceCapacityReached
                ? "Close Work that still has a workspace or raise the workspace limit before retrying."
                : related
                  ? available
                      ? "Codex is connected now. Review the run before retrying."
                      : availability === ConnectionAvailability.Changing ||
                          availability === ConnectionAvailability.Verifying
                        ? "Wait for the connection check or change to finish before retrying."
                        : "Check the Codex connection before retrying."
                  : "Review the run and its Git effects before retrying.";
        return `<h3>${attempt ? `Run ${runNumber(w, attempt.id)} failed` : "Run failed"}</h3>
            <dl class="execution-properties recovery-facts"><dt>Failure</dt><dd>${failure ? failureLabels[failure] : "Execution failed"}${failedAt ? `<time datetime="${e(failedAt)}">${e(time(failedAt))}</time>` : ""}</dd>
            <dt>Codex now</dt><dd>${currentConnectionStatus(availability)}</dd></dl>
            ${attempt ? runOutcome(w, attempt) : ""}
            <p>${guidance}</p>
            ${available ? executionSetup(w) + repositoryScope(w) : ""}
            <div class="work-state-actions">${!available && connectionsLoaded ? manage : ""}${available ? button("retry", "Retry", true, !canExecute) : ""}${activity}${available && related ? manage : ""}</div>
            `;
    }
    function cancelWork(w: Work) {
        return `<div class="work-state-secondary">${w.workspace ? "<p>Cancelling this Work deletes its local workspace files.</p>" : ""}${button("cancel", "Cancel work")}</div>`;
    }
    function controls(w: Work) {
        const attempt = w.attempts.at(-1);
        if (w.attention?.reason === AttentionReason.CleanupRequired)
            return `<section class="decision work-state" aria-label="Current status"><h3>Needs attention</h3><p>The outcome is saved, but Goblin could not finish cleaning up the execution. Reconcile it before continuing.</p>${button("reconcile", "Reconcile execution", true)}</section>`;
        if (w.attempts.at(-1)?.cleanupPending)
            return `<section class="decision work-state" aria-label="Current status"><p>Saving the outcome and finishing execution cleanup…</p></section>`;
        let content = "";
        if (w.status === WorkStatus.Ready)
            content = `<h3>${attempt ? "Ready for a follow-up" : "Ready to run"}</h3>${executionSetup(w)}${repositoryScope(w)}${workConnection(w)?.availability === ConnectionAvailability.Available ? (!item?.projectId && w.repositoryCandidates?.length ? projectSetup(w) : button("execute", attempt ? "Run follow-up" : "Run", true, !canExecute)) : ""}`;
        if (review) return "";
        if (w.attention?.reason === AttentionReason.InputRequired) {
            const decision = w.decisions.at(-1);
            const inConversation = w.history.some(
                (event) =>
                    event.kind === WorkEventKind.InputRequested &&
                    event.decisionId === decision?.id &&
                    event.text,
            );
            content = `<h3>Needs your input</h3>${decision && !inConversation ? `<p>${e(decision.question)}</p>` : ""}`;
        }
        if (w.attention?.reason === AttentionReason.GitRepositoryRequired)
            content = `<h3>Repository access needed</h3>${projectSetup(w)}`;
        if (w.attention?.reason === AttentionReason.Failure)
            content = failureRecovery(w);
        if (w.attention?.reason === AttentionReason.UncertainExecution)
            content = `<h3>Run ${runNumber(w, attempt?.id)} outcome unconfirmed</h3>${attempt ? runOutcome(w, attempt) : ""}<p>Check the run before retrying.</p>${button("reconcile", "Check run outcome", true)}`;
        if (
            [
                WorkStatus.Queued,
                WorkStatus.InProgress,
                WorkStatus.Cancelling,
            ].some((value) => value === w.status)
        ) {
            const phase =
                attempt?.status === "Starting"
                    ? attempt.target.repository
                        ? "Preparing repository workspace"
                        : "Starting Codex"
                    : attempt?.status === "Running"
                      ? "Codex running"
                      : w.status === WorkStatus.Queued
                        ? "Queued · waiting for an available worker"
                        : label(w.status);
            const elapsed = runDuration(
                attempt?.startedAt ?? attempt?.claimedAt ?? attempt?.queuedAt,
                new Date().toISOString(),
            );
            content = `<div class="progress-title">${icon("activity")} ${e(phase)}${elapsed ? ` · ${e(elapsed)}` : ""}</div>`;
        }
        if (
            ![
                WorkStatus.Completed,
                WorkStatus.Cancelled,
                WorkStatus.Cancelling,
            ].some((value) => value === w.status)
        )
            content += cancelWork(w);
        return content
            ? `<section class="decision work-state${w.attention?.reason === AttentionReason.Failure ? " work-recovery" : ""}" aria-label="Current status">${content}</section>`
            : "";
    }
    function renderChat() {
        const c = conversations.find((x) => x.id === activeChat);
        if (!c)
            return `<section class="home" aria-labelledby="chat-title" data-scroll="chat"><div class="home-content"><h1 id="chat-title" tabindex="-1">New chat</h1>${composer("chat", "Write a message")}</div></section>`;
        const messages = c.messages
            .map((m) =>
                message(
                    m.source
                        ? `${m.source.provider} · ${m.source.userId}`
                        : "You",
                    m.text,
                    m.createdAt,
                ),
            )
            .join("");
        const projects = repositories.filter((entry) => entry.enabled);
        const tracking = c.workId
            ? `<button class="tracked-link" data-action="select-work" data-id="${c.workId}">Open tracked work ${icon("arrow")}</button>`
            : (projects.length
                  ? `<label class="track-project">Project <select id="track-project" class="field-control"><option value="">General Work</option>${projects.map((entry) => `<option value="${e(entry.id)}" ${entry.id === trackProject ? "selected" : ""}>${e(entry.name)}</option>`).join("")}</select></label>`
                  : "") +
              button("track", "Track this work", true, !canCreate) +
              connectionNoticeForTitle("chat");
        return `<section class="chat-workspace" aria-labelledby="chat-title"><div class="detail-body" data-scroll="chat"><div class="thread-content"><h1 id="chat-title" class="conversation-title" tabindex="-1">${e(c.title)}</h1>${messages}${tracking}</div></div>${composer("chat", "Write a message")}</section>`;
    }
    const connectionNotice =
        sessionFailures && (sessionChecked || sessionFailures > 1)
            ? '<p class="command-notice" role="status">Could not reach Goblin. Reconnecting…</p>'
            : "";
    if (!authenticated) {
        return `<main class="unlock-page"><a class="brand" href="/"><img src="/assets/branding/icon.svg" alt=""><span>goblin</span></a><section class="unlock-card"><h1>${sessionChecked ? "Open your workspace" : "Opening your workspace…"}</h1>${sessionChecked ? `<p>Enter the password chosen when this Goblin workspace was set up.</p><form data-form="unlock"><label for="password">Goblin password</label><input class="field-control" id="password" name="password" type="password" autocomplete="current-password" required maxlength="128"><button class="primary" type="submit">Open workspace${icon("arrow")}</button></form>` : ""}${connectionNotice}${error ? `<p class="command-notice" role="alert">${e(error)}</p>` : ""}</section></main>`;
    }
    const modal = (mobile && !sidebarCollapsed) || activityOpen;
    return `<a class="skip-link" href="#main-content">Skip to main content</a><div class="app-shell ${sidebarCollapsed ? "sidebar-collapsed" : ""}">${renderHeader()}${renderSidebar()}${mobile && !sidebarCollapsed ? '<button class="sidebar-backdrop" data-action="toggle-sidebar" aria-label="Close navigation" tabindex="-1"></button>' : ""}<main id="main-content" class="main-shell" tabindex="-1" ${modal ? "inert" : ""}>
            <div class="workspace-notices">${connectionNotice}${timezoneError ? `<div class="command-notice" role="status">${e(timezoneError)}</div>` : ""}${error ? `<div class="command-notice" role="alert">${e(error)}</div>` : ""}${submission.pending ? `<div class="command-notice" role="status">${submission.sending ? (submission.generatingTitle ? "Generating title…" : "Submitting…") : "Command unconfirmed. Inspect the saved state or resend this same command."}${!submission.sending ? button("resend", "Resend command") + button("dismiss", "Keep saved state") : ""}</div>` : ""}</div>
            ${view === "settings" ? '<div id="settings-host"></div>' : view === "knowledge" ? renderKnowledge() : view === "chat" ? renderChat() : view === "work" ? (item ? renderSelectedWork(item) : `<p class="board-empty" role="status">${workUnavailable ? "Work unavailable." : "Loading work…"}</p>`) : view === "new" ? renderHome() : renderBoardView()}</main>${renderActivityPanel()}${activityOpen ? '<button class="activity-backdrop" data-action="toggle-activity" aria-label="Close activity panel" tabindex="-1"></button>' : ""}</div>`;
}
