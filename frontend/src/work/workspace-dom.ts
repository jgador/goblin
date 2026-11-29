import { ChangesLayout } from "./changes-layout.js";
import type { WorkspaceContext } from "./navigation.js";

type RenderOptions = {
    context: WorkspaceContext;
    authenticated: boolean;
    preserveMounted: boolean;
    forceSelect: boolean;
    changesPanel?: HTMLElement;
    changesPreview?: HTMLElement;
    changesReviewEntry?: HTMLElement;
    draft: string;
    sending: boolean;
    pending: boolean;
    creationUnavailable: boolean;
    title: string;
    markup: () => string;
    settings?: { detach: () => void; attach: () => void };
};

export class WorkspaceDom {
    private renderedContext: WorkspaceContext | undefined;
    private dragging = false;
    private readonly changesLayout: ChangesLayout;

    constructor(private readonly root: HTMLElement) {
        this.changesLayout = new ChangesLayout(root);
        root.addEventListener("pointerdown", (event) => {
            if (
                event.target instanceof HTMLInputElement &&
                event.target.id === "work-effort"
            )
                this.dragging = true;
        });
        const stopDragging = () => {
            this.dragging = false;
        };
        document.addEventListener("pointerup", stopDragging);
        document.addEventListener("pointercancel", stopDragging);
    }

    get context() {
        return this.renderedContext;
    }
    get sliderDragging() {
        return this.dragging;
    }
    reset() {
        this.dragging = false;
    }

    private refreshRegions(html: string, selectors: readonly string[]) {
        const next = document.createElement("template");
        next.innerHTML = html;
        const regions = selectors.map((selector) => ({
            existing: this.root.querySelector(selector),
            updated: next.content.querySelector(selector),
        }));
        if (regions.some(({ existing, updated }) => !existing || !updated))
            return false;
        for (const { existing, updated } of regions)
            if (existing && updated && !existing.isEqualNode(updated))
                existing.replaceWith(updated);
        return true;
    }

    private refreshHome(html: string, options: RenderOptions) {
        const wasOnCodexSettings =
            document.activeElement?.id === "new-work-codex-settings";
        this.refreshRegions(html, [
            ".sidebar-start",
            ".sidebar-history",
            ".workspace-notices",
            ".connection-menu-status",
            ".connection-nudge",
        ]);
        if (
            wasOnCodexSettings &&
            this.root.querySelector(".connection-nudge[hidden]")
        )
            this.root
                .querySelector<HTMLElement>("#codex-connection-trigger")
                ?.focus({ preventScroll: true });
        const reply = this.root.querySelector<HTMLTextAreaElement>("#reply")!;
        if (reply.value !== options.draft) reply.value = options.draft;
        reply.disabled = options.sending;
        const send = this.root.querySelector<HTMLButtonElement>(".send")!;
        const blocked =
            options.sending || options.pending || options.creationUnavailable;
        if (blocked) send.dataset.blocked = "true";
        else delete send.dataset.blocked;
        send.disabled = blocked || !options.draft.trim();
    }

    private refreshBoard(html: string, options: RenderOptions) {
        const project = options.context.startsWith("project:");
        if (
            !this.refreshRegions(html, [
                ".sidebar-start",
                ".sidebar-history",
                ".workspace-notices",
                ".board-attention",
                ".board-count",
                ".board-content",
                ...(project
                    ? [
                          ".workspace-breadcrumb",
                          ".board-heading",
                          ".project-details",
                          ".project-run",
                          ".project-notice",
                      ]
                    : []),
            ])
        )
            return false;
        if (project) {
            const reply =
                this.root.querySelector<HTMLTextAreaElement>("#reply")!;
            if (reply.value !== options.draft) reply.value = options.draft;
            reply.disabled = options.sending;
        }
        return true;
    }

    render(options: RenderOptions) {
        const { root } = this;
        const { changesPanel, changesPreview, changesReviewEntry } = options;
        const {
            context,
            authenticated,
            preserveMounted,
            forceSelect,
            settings,
        } = options;
        const active =
            document.activeElement instanceof HTMLElement &&
            root.contains(document.activeElement)
                ? document.activeElement
                : null;
        const activeButton = active?.closest<HTMLButtonElement>(
            "button[data-action]",
        );
        const buttonData = activeButton ? { ...activeButton.dataset } : null;
        const buttonRegion =
            activeButton?.closest<HTMLElement>("[data-scroll]")?.dataset.scroll;
        const sameContext = context === this.renderedContext;
        const refreshBoard =
            authenticated &&
            preserveMounted &&
            sameContext &&
            (context === "board" || context.startsWith("project:")) &&
            !!root.querySelector(".board-content");
        const activeSelect = active?.closest("select");
        // Board refreshes leave the Status picker mounted while updating the results.
        // Other pickers defer the render so polling cannot interrupt their interaction.
        if (
            ((activeSelect &&
                !(refreshBoard && activeSelect.id === "board-status-filter")) ||
                this.sliderDragging) &&
            sameContext &&
            authenticated &&
            !options.sending &&
            !forceSelect
        )
            return false;
        const preserved = sameContext
            ? Array.from(
                  root.querySelectorAll<HTMLInputElement | HTMLSelectElement>(
                      "input[id],select[id]",
                  ),
              )
                  .filter(
                      (x) =>
                          !(x instanceof HTMLInputElement && x.readOnly) &&
                          ![
                              "work-model",
                              "work-effort",
                              "model-connection",
                              "board-status-filter",
                              "board-search",
                          ].includes(x.id),
                  )
                  .map((x) => [x.id, x.value] as const)
            : [];
        const detailStates = sameContext
            ? Array.from(
                  root.querySelectorAll<HTMLDetailsElement>("details[id]"),
              )
                  .filter(
                      (x) => x.open || x.classList.contains("latest-result"),
                  )
                  .map((x) => [x.id, x.open] as const)
            : [];
        const focus =
            active instanceof HTMLTextAreaElement ||
            active instanceof HTMLInputElement
                ? active
                : null;
        const activeId = active?.id;
        const activeSummary = active?.closest("summary")?.parentElement?.id;
        const cursor = focus?.selectionStart,
            cursorEnd = focus?.selectionEnd;
        const scrolls = Array.from(
            root.querySelectorAll<HTMLElement>("[data-scroll]"),
        ).map((x) => [x.dataset.scroll, x.scrollTop] as const);
        this.renderedContext = context;

        document.title = options.title;
        const html = options.markup();
        if (
            authenticated &&
            preserveMounted &&
            sameContext &&
            context === "new" &&
            root.querySelector(".home")
        )
            this.refreshHome(html, options);
        else if (!(refreshBoard && this.refreshBoard(html, options))) {
            // Keep live settings forms mounted across polling renders.
            settings?.detach();
            root.innerHTML = html;
            settings?.attach();
            if (changesPanel) {
                const host = root.querySelector("#work-changes-host")!;
                changesPanel
                    .querySelector(".work-changes-footer")!
                    .replaceChildren(...host.children);
                host.append(changesPanel);
            }
            this.changesLayout.attach(changesPanel);
            if (changesPreview)
                root.querySelector("#work-changes-preview-host")!.append(
                    changesPreview,
                );
            if (changesReviewEntry)
                root.querySelector("#result-review-actions")!.prepend(
                    changesReviewEntry,
                );
        }
        for (const [id, value] of preserved) {
            const field = document.getElementById(id) as
                HTMLInputElement | HTMLSelectElement | null;
            if (field && !(field instanceof HTMLInputElement && field.readOnly))
                field.value = value;
        }
        for (const [id, open] of detailStates) {
            const detail = document.getElementById(
                id,
            ) as HTMLDetailsElement | null;
            if (detail) detail.open = open;
        }
        if (focus?.id && sameContext && document.activeElement !== focus) {
            const replacement = document.getElementById(focus.id) as
                HTMLInputElement | HTMLTextAreaElement | null;
            if (replacement && !replacement.closest("[inert]")) {
                replacement.focus({ preventScroll: true });
                if (
                    cursor != null &&
                    (replacement instanceof HTMLTextAreaElement ||
                        ["text", "search", "password"].includes(
                            replacement.type,
                        ))
                )
                    replacement.setSelectionRange(cursor, cursorEnd ?? cursor);
            }
        }
        if (buttonData?.action) {
            const replacement = Array.from(
                root.querySelectorAll<HTMLButtonElement>("button[data-action]"),
            ).find(
                (b) =>
                    b.id === (activeId ?? "") &&
                    b.dataset.action === buttonData.action &&
                    b.dataset.id === buttonData.id &&
                    b.dataset.value === buttonData.value &&
                    b.dataset.provider === buttonData.provider &&
                    b.closest<HTMLElement>("[data-scroll]")?.dataset.scroll ===
                        buttonRegion &&
                    !b.closest("[inert]") &&
                    b.getClientRects().length,
            );
            if (replacement) replacement.focus({ preventScroll: true });
            else if (refreshBoard && activeButton?.matches(".board-entry"))
                this.root
                    .querySelector<HTMLElement>(
                        '#board-status-filter, .board-layout [aria-pressed="true"]',
                    )
                    ?.focus({ preventScroll: true });
        }
        if (sameContext && !focus && !buttonData) {
            const replacement = activeSummary
                ? document
                      .getElementById(activeSummary)
                      ?.querySelector<HTMLElement>("summary")
                : activeId
                  ? document.getElementById(activeId)
                  : null;
            if (replacement && !replacement.closest("[inert]"))
                replacement.focus({ preventScroll: true });
        }
        for (const [name, top] of scrolls) {
            const element = root.querySelector<HTMLElement>(
                `[data-scroll="${name}"]`,
            );
            if (
                element &&
                (sameContext || name === "sidebar" || name === "board")
            )
                element.scrollTop = top;
        }
        if (
            active?.isConnected &&
            !active.closest("[inert]") &&
            (active.closest(".settings-page") ||
                changesPanel?.contains(active) ||
                changesPreview?.contains(active))
        )
            active.focus({ preventScroll: true });

        return true;
    }
}
