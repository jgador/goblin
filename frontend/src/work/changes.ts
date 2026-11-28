import { ApiError } from "../api/client.js";
import { hunkRange, parseDiff, type DiffFile } from "./diff.js";
import { escapeHtml as e, icon } from "./presentation.js";

type SavedPatch = {
    checkpoint: {
        repository: string;
        branch: string;
        commitSha: string;
        attemptId?: string;
    };
    baseCommitSha: string;
    patch: string;
};

type DiffPosition = { offset: number; oldLine: number; newLine: number };
const linesPerPage = 400;
const initialLineBudget = 8_000;
const number = new Intl.NumberFormat();

export class WorkChangesPanel {
    readonly preview = document.createElement("section");
    readonly element = document.createElement("section");
    private readonly previewBody: HTMLElement;
    private readonly meta: HTMLElement;
    private readonly toolbar: HTMLElement;
    private readonly totals: HTMLElement;
    private readonly body: HTMLElement;
    private readonly positions = new WeakMap<
        HTMLDetailsElement,
        DiffPosition
    >();
    private workId?: string;
    private checkpointId?: string;
    private forReview = false;
    private runs: readonly string[] = [];
    private savedBy?: string;
    private displayedRun?: string;
    private latestWithoutCheckpoint = false;
    private readonly latestNotice: HTMLElement;
    private selected?: { review: boolean; previewCheckpointId?: string };
    private files: DiffFile[] = [];
    private fileIndex = 0;
    private byFile = false;
    private restoreReviewFocus = false;

    constructor(private readonly request: <T>(path: string) => Promise<T>) {
        this.preview.className = "changes-preview";
        this.preview.setAttribute("aria-labelledby", "changes-preview-title");
        this.preview.innerHTML = `
            <header class="changes-preview-header">
                <h2 id="changes-preview-title" tabindex="-1">Changes</h2>
            </header>
            <p class="changes-preview-status" data-latest-checkpoint hidden></p>
            <div class="changes-preview-body"></div>`;
        this.latestNotice = this.preview.querySelector(
            "[data-latest-checkpoint]",
        )!;
        this.previewBody = this.preview.querySelector(".changes-preview-body")!;
        this.element.className = "work-changes";
        this.element.id = "work-changes";
        this.element.setAttribute("aria-labelledby", "work-changes-title");
        this.element.innerHTML = `
            <header class="work-changes-header">
                <div class="work-changes-heading">
                    <h2 id="work-changes-title" tabindex="-1">Changes</h2>
                    <div class="work-changes-meta"></div>
                </div>
                <div class="work-changes-resizer" role="separator" tabindex="0" aria-label="Resize Changes panel" aria-controls="work-changes" aria-orientation="vertical"></div>
                <div class="work-changes-actions">
                    <button class="text-button reset-changes-width" type="button">Reset width</button>
                    <button class="icon-button changes-close" type="button" data-action="close-diff" aria-label="Close diff" title="Close diff">${icon("close")}</button>
                </div>
            </header>
            <div class="work-changes-toolbar" hidden>
                <div class="work-changes-modes" role="group" aria-label="Diff view">
                    <button data-view="all" aria-pressed="true">All files</button>
                    <button data-view="file" aria-pressed="false">By file</button>
                </div>
                <label class="diff-wrap"><input type="checkbox">Wrap lines</label>
                <div class="work-changes-totals"></div>
            </div>
            <div class="work-changes-body"></div>`;
        this.meta = this.element.querySelector(".work-changes-meta")!;
        this.toolbar = this.element.querySelector(".work-changes-toolbar")!;
        this.totals = this.toolbar.querySelector(".work-changes-totals")!;
        this.body = this.element.querySelector(".work-changes-body")!;
        this.toolbar
            .querySelector("input")!
            .addEventListener("change", (event) => {
                const input = event.target as HTMLInputElement;
                this.element.toggleAttribute("data-wrap-lines", input.checked);
            });

        this.element.addEventListener("click", (event) => {
            if (!(event.target instanceof Element)) return;
            const button = event.target.closest<HTMLButtonElement>("button");
            if (!button) return;
            if (button.dataset.view) {
                const byFile = button.dataset.view === "file";
                if (this.byFile !== byFile) {
                    this.byFile = byFile;
                    this.renderFiles();
                }
            } else if (button.dataset.file !== undefined) {
                this.selectFile(Number(button.dataset.file));
            } else if (button.hasAttribute("data-more-lines")) {
                this.showLines(
                    button.closest<HTMLDetailsElement>(".diff-file")!,
                );
            }
        });
        this.body.addEventListener("change", (event) => {
            if (event.target instanceof HTMLSelectElement)
                this.selectFile(Number(event.target.value));
        });
        this.body.addEventListener(
            "toggle",
            (event) => {
                const file = event.target;
                if (
                    file instanceof HTMLDetailsElement &&
                    file.open &&
                    !this.positions.has(file)
                )
                    this.showLines(file);
            },
            true,
        );
    }

    get isOpen() {
        return this.selected?.review === true;
    }

    get isPreviewing() {
        return this.selected?.review === false;
    }

    focus() {
        (this.isOpen ? this.element : this.preview)
            .querySelector("h2")
            ?.focus();
    }

    focusReviewEntry() {
        const entry = this.previewBody.querySelector("button");
        if (entry) entry.focus({ preventScroll: true });
        else {
            this.restoreReviewFocus = true;
            this.focus();
        }
    }

    async openPreview() {
        const workId = this.workId;
        if (!workId) return;
        const checkpointId = this.checkpointId;
        const selection = {
            review: false,
            previewCheckpointId: this.selected?.previewCheckpointId,
        };
        this.selected = selection;
        this.files = [];
        this.previewStatus("Loading changes…");
        try {
            const saved = await this.request<SavedPatch>(
                `/api/work/${encodeURIComponent(workId)}/changes`,
            );
            if (this.selected !== selection || selection.review) return;
            const { checkpoint, baseCommitSha, patch } = saved;
            this.displayedRun = checkpoint.attemptId ?? this.savedBy;
            this.updateLatestNotice();
            const origin = this.runs.indexOf(this.displayedRun ?? "") + 1;
            const run = origin ? `Run ${origin} · ` : "";
            this.files = parseDiff(patch);
            selection.previewCheckpointId = checkpointId;
            if (!this.files.length) {
                this.previewStatus(
                    patch
                        ? "Could not display the saved diff."
                        : run
                          ? run + "Empty checkpoint"
                          : "No changes at this checkpoint.",
                );
                return;
            }
            const totals = { added: 0, removed: 0 };
            for (const file of this.files) {
                totals.added += file.added;
                totals.removed += file.removed;
            }
            const label = `${number.format(this.files.length)} ${this.files.length === 1 ? "file" : "files"} changed`;
            const totalsMarkup = counts(totals);
            const restoreFocus =
                this.previewBody.contains(document.activeElement) ||
                (this.restoreReviewFocus &&
                    this.preview.contains(document.activeElement));
            this.restoreReviewFocus = false;
            this.previewBody.innerHTML = `
                <div id="changes-preview-scope" class="changes-preview-scope">
                    <span class="changes-preview-reference">${icon("branch")}<span>${e(checkpoint.repository)}<span class="changes-branch">${e(checkpoint.branch)}</span></span></span>
                    <span class="changes-preview-stats">${e(run)}${label}${totalsMarkup}</span>
                </div>
                <button type="button" class="secondary changes-preview-entry" data-action="review-diff" aria-describedby="changes-preview-scope">Review changes${icon("chevron")}</button>`;
            if (restoreFocus) this.previewBody.querySelector("button")?.focus();
            this.meta.innerHTML = `<span class="work-changes-branch">${icon("branch")}<code>${e(checkpoint.branch)}</code></span><code title="${e(baseCommitSha)} → ${e(checkpoint.commitSha)}">${e(baseCommitSha.slice(0, 7))} → ${e(checkpoint.commitSha.slice(0, 7))}</code>`;
            this.totals.innerHTML = `<span>${label}</span>${totalsMarkup}`;
        } catch (failure) {
            if (this.selected !== selection || selection.review) return;
            const missing =
                failure instanceof ApiError && failure.status === 404;
            this.previewStatus(
                missing
                    ? "No changes have been saved for review."
                    : "Could not load changes.",
                !missing,
            );
        }
    }

    openReview() {
        if (!this.selected || this.selected.review || !this.files.length)
            return false;
        this.selected.review = true;
        this.fileIndex = 0;
        this.byFile = false;
        this.toolbar.hidden = false;
        this.renderFiles();
        return true;
    }

    closeReview() {
        if (!this.selected?.review) return false;
        this.selected.review = false;
        this.body.replaceChildren();
        if (this.selected.previewCheckpointId !== this.checkpointId)
            void this.openPreview();
        return true;
    }

    setWork(
        workId?: string,
        checkpointId?: string,
        forReview = false,
        runs: readonly string[] = [],
        savedBy?: string,
        latestWithoutCheckpoint = false,
    ) {
        const newWork = this.workId !== workId;
        const newCheckpoint = this.checkpointId !== checkpointId;
        const newReview = forReview && !this.forReview;
        if (newWork) {
            this.close();
            this.toolbar.querySelector("input")!.checked = false;
            this.element.removeAttribute("data-wrap-lines");
        }
        this.workId = workId;
        this.checkpointId = checkpointId;
        this.forReview = forReview;
        this.runs = runs;
        this.savedBy = savedBy;
        this.latestWithoutCheckpoint = latestWithoutCheckpoint;
        this.updateLatestNotice();
        if (
            workId &&
            (newWork ||
                (newCheckpoint && this.isPreviewing) ||
                (newReview && !this.selected))
        )
            void this.openPreview();
    }

    close() {
        this.displayedRun = undefined;
        this.selected = undefined;
        this.restoreReviewFocus = false;
        this.files = [];
        this.preview.remove();
        this.previewBody.replaceChildren();
        this.meta.replaceChildren();
        this.toolbar.hidden = true;
        this.totals.replaceChildren();
        this.body.replaceChildren();
    }

    private updateLatestNotice() {
        const missing =
            this.latestWithoutCheckpoint &&
            this.displayedRun !== this.runs.at(-1);
        this.latestNotice.hidden = !missing;
        this.latestNotice.textContent = missing
            ? `Run ${this.runs.length} · No checkpoint saved`
            : "";
    }

    private previewStatus(message: string, canReload = false) {
        const restoreFocus = this.previewBody.contains(document.activeElement);
        this.previewBody.innerHTML = `<p class="changes-preview-status" role="status">${e(message)}</p>${canReload ? '<button type="button" class="secondary changes-preview-entry" data-action="reload-changes">Reload saved changes</button>' : ""}`;
        if (restoreFocus) this.focus();
    }

    private renderFiles() {
        this.toolbar
            .querySelector('[data-view="all"]')!
            .setAttribute("aria-pressed", String(!this.byFile));
        this.toolbar
            .querySelector('[data-view="file"]')!
            .setAttribute("aria-pressed", String(this.byFile));
        if (this.byFile) {
            const entries = this.files
                .map(({ path }, index) => ({ path, index }))
                .sort((a, b) => a.path.localeCompare(b.path));
            this.body.innerHTML = `
                <div class="diff-by-file">
                    <nav class="diff-file-nav" aria-label="Changed files">
                        <ul>${entries.map(({ path, index }) => fileButton(path, index)).join("")}</ul>
                    </nav>
                    <label class="diff-file-picker"><span>Changed file</span>
                        <select class="field-control">${entries
                            .map(
                                ({ path, index }) =>
                                    `<option value="${index}">${e(path)}</option>`,
                            )
                            .join("")}</select>
                    </label>
                    <div class="diff-files"></div>
                </div>`;
            this.selectFile(this.fileIndex);
        } else {
            let remaining = initialLineBudget;
            this.body.innerHTML = `<div class="diff-files">${this.files
                .map((file, index) => {
                    const open = remaining > 0;
                    remaining -= Math.max(
                        1,
                        Math.min(file.lines.length, linesPerPage),
                    );
                    return fileCard(file, index, open);
                })
                .join("")}</div>`;
            for (const file of this.body.querySelectorAll<HTMLDetailsElement>(
                ".diff-file[open]",
            ))
                this.showLines(file);
        }
    }

    private selectFile(index: number) {
        const selected = this.body.querySelector<HTMLElement>(".diff-files")!;
        if (selected.querySelector(`[data-diff-file="${index}"]`)) return;
        this.fileIndex = index;
        this.body
            .querySelector("[aria-current]")
            ?.removeAttribute("aria-current");
        this.body
            .querySelector(`[data-file="${index}"]`)!
            .setAttribute("aria-current", "true");
        this.body.querySelector("select")!.value = String(index);
        selected.innerHTML = fileCard(this.files[index], index, true);
        selected.scrollTop = 0;
        this.showLines(
            selected.querySelector<HTMLDetailsElement>(".diff-file")!,
        );
    }

    private showLines(card: HTMLDetailsElement) {
        const file = this.files[Number(card.dataset.diffFile)];
        const body = card.querySelector<HTMLElement>(".diff-file-body")!;
        let position = this.positions.get(card);
        if (!position) {
            position = { offset: 0, oldLine: 0, newLine: 0 };
            this.positions.set(card, position);
            if (!file.lines.length) {
                if (!file.status)
                    body.innerHTML =
                        '<p class="diff-note">No textual changes.</p>';
                return;
            }
            body.innerHTML = `<div class="diff-scroll" role="region" aria-label="Diff for ${e(file.path)}" tabindex="0"><pre></pre></div>`;
        }
        const pre = body.querySelector("pre")!;
        const previous = pre.lastElementChild;
        const end = Math.min(position.offset + linesPerPage, file.lines.length);
        pre.insertAdjacentHTML(
            "beforeend",
            file.lines
                .slice(position.offset, end)
                .map((line) => renderLine(line, position))
                .join("\n") + "\n",
        );
        position.offset = end;
        const more = body.querySelector<HTMLButtonElement>("[data-more-lines]");
        if (end < file.lines.length) {
            const label = `Show next ${number.format(Math.min(linesPerPage, file.lines.length - end))} lines`;
            if (more) more.textContent = label;
            else
                body.insertAdjacentHTML(
                    "beforeend",
                    `<button class="text-button diff-more" data-more-lines>${label}</button>`,
                );
        } else more?.remove();
        if (previous) {
            const next = previous.nextElementSibling as HTMLElement;
            next.tabIndex = -1;
            next.focus({ preventScroll: true });
        }
    }
}

function counts({ added, removed }: { added: number; removed: number }) {
    return `<span class="diff-counts"><span class="diff-additions" aria-hidden="true">+${number.format(added)}</span><span class="diff-deletions" aria-hidden="true">−${number.format(removed)}</span><span class="sr-only">${number.format(added)} added, ${number.format(removed)} removed</span></span>`;
}

function fileButton(path: string, index: number) {
    const slash = path.lastIndexOf("/");
    return `<li><button data-file="${index}" title="${e(path)}">${icon("file")}<span>
        <span class="diff-filename">${e(path.slice(slash + 1))}</span>
        ${slash > 0 ? `<span class="diff-directory">${e(path.slice(0, slash))}</span>` : ""}
    </span></button></li>`;
}

function fileCard(file: DiffFile, index: number, open: boolean) {
    const path = e(file.path);
    return `<details class="diff-file" data-diff-file="${index}" ${open ? "open" : ""}>
        <summary>
            ${icon("chevron")}<code title="${path}">${path}</code>
            ${file.status ? `<span class="diff-file-status">${file.status}</span>` : ""}
            ${file.added || file.removed ? counts(file) : ""}
        </summary>
        ${file.previousPath ? `<p class="diff-note">From <code>${e(file.previousPath)}</code></p>` : ""}
        <div class="diff-file-body"></div>
    </details>`;
}

function renderLine(line: string, position: DiffPosition) {
    const hunk = hunkRange.exec(line);
    if (hunk) {
        position.oldLine = Number(hunk[1]);
        position.newLine = Number(hunk[2]);
        return `<span class="diff-line diff-hunk">${e(line)}</span>`;
    }
    const marker = line[0];
    const kind = marker === "+" ? "added" : marker === "-" ? "removed" : "";
    const oldLine = marker === "-" || marker === " " ? position.oldLine++ : "";
    const newLine = marker === "+" || marker === " " ? position.newLine++ : "";
    if (oldLine === "" && newLine === "")
        return `<span class="diff-line diff-note-line">${e(line) || " "}</span>`;
    return `<span class="diff-line ${kind ? "diff-" + kind : ""}"><span class="diff-line-number" aria-hidden="true">${oldLine}</span><span class="diff-line-number" aria-hidden="true">${newLine}</span><span class="diff-code">${e(line)}</span></span>`;
}
