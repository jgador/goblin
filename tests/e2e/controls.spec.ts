import { test, expect, type Page } from "@playwright/test";

// UI edge cases use fixtures; live Codex and repository journeys are checked separately.
async function setup(
    page: Page,
    { waiting = false, availability = "Available" } = {},
) {
    const commands: unknown[] = [];
    await page.route("**/api/**", (route) => {
        const path = new URL(route.request().url()).pathname;
        if (route.request().resourceType() === "script")
            return route.continue();
        if (route.request().method() === "POST")
            commands.push(route.request().postDataJSON());
        const data: Record<string, unknown> = {
            "/api/session": { authenticated: true },
            "/api/preferences": { timeZone: "Asia/Manila" },
            "/api/agents": [
                { id: "2", name: "Release reviewer", connectionId: "1" },
                { id: "1", name: "Goblin", connectionId: "1", isDefault: true },
            ],
            "/api/runtimes": [{ runtime: "codex", repositoryExecution: true }],
            "/api/identities": { ids: ["900"] },
            "/api/connections": [
                {
                    id: "1",
                    runtime: "codex",
                    name: "Codex",
                    availability,
                },
            ],
            "/api/github": {
                configured: true,
                login: "owner",
                status: "Connected",
            },
            "/api/github/repositories": [
                {
                    id: "1",
                    name: "owner/project",
                    defaultBranch: "main",
                    enabled: true,
                },
                {
                    id: "2",
                    name: "owner/another-project",
                    defaultBranch: "develop",
                    enabled: true,
                },
            ],
            "/api/cluster": { available: true },
            "/api/work": [
                {
                    version: "1",
                    createdAt: "2026-09-22T00:00:00Z",
                    updatedAt: "2026-09-22T00:00:00Z",
                    work: {
                        id: "1",
                        title: "Review the release checklist",
                        description: "Review the release checklist",
                        status: waiting ? "NeedsAttention" : "Ready",
                        attention: waiting
                            ? { reason: "RepositoryRequired" }
                            : null,
                        repositoryRequest: waiting
                            ? {
                                  repositories: ["owner/project"],
                                  target: { runtime: "codex" },
                              }
                            : undefined,
                        agentId: "1",
                        attempts: waiting
                            ? [
                                  {
                                      id: "10",
                                      status: "Waiting",
                                      target: { runtime: "codex" },
                                  },
                              ]
                            : [],
                        history: [],
                        decisions: waiting
                            ? [
                                  {
                                      id: "20",
                                      question:
                                          "Please provide repository contents",
                                  },
                              ]
                            : [],
                        results: [],
                        artifacts: [],
                    },
                },
            ],
        };
        if (path === "/api/connections/1/models") {
            const models = Array.from({ length: 12 }, (_, index) => ({
                id: `model-${index}`,
                model:
                    index === 0
                        ? "gpt-6-sol"
                        : index === 1
                          ? "gpt-6-luna"
                          : `gpt-test-${index}`,
                displayName:
                    index === 0
                        ? "GPT-6 Sol"
                        : index === 1
                          ? "GPT-6 Luna"
                          : `GPT Test ${index}`,
                defaultReasoningEffort: index === 1 ? "high" : "medium",
                supportedReasoningEfforts:
                    index === 1
                        ? ["low", "high"]
                        : ["low", "medium", "high", "xhigh"],
                isDefault: index === 0,
                isNew: false,
            }));
            const limit = Number(
                new URL(route.request().url()).searchParams.get("limit") ?? "3",
            );
            return route.fulfill({
                json: {
                    models: models.slice(0, limit),
                    hasMore: true,
                    defaultModel: "gpt-6-sol",
                    stale: false,
                    refreshing: false,
                    unavailable: false,
                },
            });
        }
        return route.fulfill({ json: data[path] ?? [] });
    });
    await page.goto("/work?item=1");
    await expect(page.locator(".work-description-full")).toHaveText(
        "Review the release checklist",
    );
    return commands;
}

test("execution options preserve model and effort across refresh and stay out of composers", async ({
    page,
}) => {
    const commands = await setup(page);
    const picker = page.locator(".model-picker-trigger");
    await expect(picker).toHaveAttribute(
        "aria-label",
        "Options: GPT-6 Sol, reasoning effort: Medium",
    );
    await picker.click();
    const popover = page.getByRole("dialog", {
        name: "Model and reasoning effort",
    });
    await expect(popover).toBeVisible();
    await expect(popover).toBeInViewport({ ratio: 1 });
    await page.screenshot({
        path: test.info().outputPath("compact-model-picker.png"),
        fullPage: true,
    });
    await expect(popover.locator(".model-row")).toContainText("GPT-6 Sol");
    const slider = popover.getByRole("slider", { name: "Reasoning effort" });
    await expect(slider).toHaveValue("1");
    await expect(popover.locator(".model-effort-visual")).toHaveAttribute(
        "data-level",
        "1",
    );
    await slider.focus();
    await page.keyboard.press("ArrowRight");
    await expect(picker).toHaveAttribute(
        "aria-label",
        "Options: GPT-6 Sol, reasoning effort: High",
    );
    const track = await slider.boundingBox();
    expect(track).not.toBeNull();
    await page.mouse.move(
        track!.x + track!.width / 2,
        track!.y + track!.height / 2,
    );
    await page.mouse.down();
    await page.mouse.move(
        track!.x + track!.width - 8,
        track!.y + track!.height / 2,
        { steps: 5 },
    );
    await page.mouse.up();
    await expect(slider).toHaveValue("3");
    await expect(slider).toHaveAttribute("aria-valuetext", "Extra High");
    await expect(popover.locator(".model-effort-visual")).toHaveAttribute(
        "data-level",
        "3",
    );
    expect(
        await popover
            .locator(".model-effort-fill")
            .evaluate((fill) =>
                Math.round(
                    fill.getBoundingClientRect().width /
                        fill.parentElement!.getBoundingClientRect().width,
                ),
            ),
    ).toBe(1);
    await expect(picker).toHaveAttribute(
        "aria-label",
        "Options: GPT-6 Sol, reasoning effort: Extra High",
    );
    await popover.locator(".model-row").click();
    await expect(
        popover.locator(".model-option[data-action='select-model']"),
    ).toHaveCount(4);
    await popover
        .getByRole("button", { name: "Show more models (up to 10)" })
        .click();
    await expect(
        popover.locator(".model-option[data-action='select-model']"),
    ).toHaveCount(11);
    await popover.getByRole("button", { name: "GPT-6 Luna" }).click();
    await expect(slider).toHaveValue("2");
    await expect(
        popover.getByRole("button", { name: "Extra High" }),
    ).toBeDisabled();
    await popover.getByRole("button", { name: "Low", exact: true }).click();
    await expect(picker).toHaveAttribute(
        "aria-label",
        "Options: GPT-6 Luna, reasoning effort: Low",
    );
    await slider.focus();
    await page.keyboard.press("ArrowRight");
    await expect(slider).toHaveValue("2");
    await expect(picker).toHaveAttribute(
        "aria-label",
        "Options: GPT-6 Luna, reasoning effort: High",
    );
    await popover.getByRole("button", { name: "Low", exact: true }).click();
    await page.keyboard.press("Escape");
    await expect(popover).toHaveCount(0);
    await expect(picker).toBeFocused();
    await page.reload();
    await expect(picker).toHaveAttribute(
        "aria-label",
        "Options: GPT-6 Luna, reasoning effort: Low",
    );
    await page.getByRole("button", { name: "Run", exact: true }).click();
    await expect
        .poll(() =>
            commands.find(
                (command) =>
                    (command as { action?: string }).action === "Execute",
            ),
        )
        .toMatchObject({
            action: "Execute",
            model: "gpt-6-luna",
            reasoningEffort: "low",
            modelSelectionProvided: true,
        });
    await page
        .getByRole("button", { name: "New work", exact: true })
        .first()
        .click();
    await expect(picker).toHaveCount(0);
    await page.getByRole("button", { name: "New chat", exact: true }).click();
    await expect(picker).toHaveCount(0);
    await page.keyboard.press("Control+k");
    await page
        .getByRole("combobox", { name: "Search work and conversations" })
        .fill("Review the release checklist");
    await page
        .getByRole("listbox", { name: "Search results" })
        .getByRole("option", { name: /Review the release checklist/ })
        .click();
    await page.setViewportSize({ width: 390, height: 844 });
    await picker.click();
    await expect(popover).toBeInViewport({ ratio: 1 });
    expect(
        await page.evaluate(
            () => document.documentElement.scrollWidth <= innerWidth,
        ),
    ).toBe(true);
});

test("saved Work uses its assigned Goblin with a single explicit start action", async ({
    page,
}) => {
    const commands = await setup(page);
    await expect(page.getByLabel("Agent", { exact: true })).toHaveCount(0);
    await expect(
        page.getByRole("button", { name: "Assign agent" }),
    ).toHaveCount(0);
    await expect(page.locator(".work-executor")).toContainText("Goblin");
    await expect(page.locator(".work-executor")).toContainText("Uses Codex");
    await expect(page.locator(".work-composer .model-picker")).toHaveCount(0);
    await page.reload();
    await expect(
        page.getByRole("button", { name: "Run", exact: true }),
    ).toBeEnabled();
    expect(commands).toEqual([]);
    await page.getByRole("button", { name: "Run", exact: true }).click();
    await expect
        .poll(() => commands)
        .toContainEqual(
            expect.objectContaining({
                action: "Execute",
                workId: "1",
                expectedVersion: "1",
            }),
        );
    expect(
        commands.some(
            (command) => (command as { action?: string }).action === "Assign",
        ),
    ).toBe(false);
});

test("disconnected Codex leads to connection setup and returns to Start work", async ({
    page,
}) => {
    const commands = await setup(page, { availability: "Disconnected" });
    await page.getByPlaceholder("Message Goblin…").fill("Keep this draft");
    await expect(
        page.getByText("Connect Codex so Goblin can start working."),
    ).toBeVisible();
    await expect(
        page.getByRole("button", { name: "Run", exact: true }),
    ).toHaveCount(0);
    await page
        .getByRole("button", { name: "Connect Codex", exact: true })
        .click();
    await expect(
        page.getByRole("button", { name: "Continue with ChatGPT" }),
    ).toBeVisible();
    await page.route("**/api/connections", (route) =>
        route.fulfill({
            json: [
                {
                    id: "1",
                    name: "Codex",
                    runtime: "codex",
                    availability: "Available",
                },
            ],
        }),
    );
    await page.getByRole("button", { name: "Back to Work" }).click();
    await expect(
        page.getByRole("button", { name: "Run", exact: true }),
    ).toBeEnabled();
    await expect(page.getByPlaceholder("Message Goblin…")).toHaveValue(
        "Keep this draft",
    );
    expect(commands).toEqual([]);
});

test("project settings save a new base branch while keeping the project composer", async ({
    page,
}) => {
    await setup(page);
    const project = {
        id: "2",
        name: "owner/another-project",
        enabled: true,
        defaultBranch: "develop",
    };
    await page.route("**/api/projects/2", async (route) => {
        expect(route.request().postDataJSON()).toEqual({
            baseBranch: "release/docs",
        });
        await route.fulfill({
            json: [{ ...project, projectBaseBranch: "release/docs" }],
        });
    });
    await page
        .getByRole("link", { name: "another-project", exact: true })
        .click();
    await page.getByLabel("Describe the work").fill("Keep this project draft");
    await page.getByRole("button", { name: "Project settings" }).click();
    const settings = page.getByRole("dialog", { name: "Project settings" });
    const branch = settings.getByLabel("Base branch for new Work");
    await expect(branch).toHaveAttribute("placeholder", "develop");
    await branch.fill("release/docs");
    await settings.getByRole("button", { name: "Save" }).click();
    await expect(settings).toBeHidden();
    await expect(page.getByText("release/docs", { exact: true })).toBeVisible();
    await expect(page.getByLabel("Describe the work")).toHaveValue(
        "Keep this project draft",
    );
});

test("project dashboard shares the inbox layouts with its own filters and draft", async ({
    page,
}) => {
    await setup(page);
    const timestamp = "2026-09-22T00:00:00Z";
    const work = (
        id: string,
        title: string,
        status: string,
        projectId?: string,
    ) => ({
        version: "1",
        projectId,
        createdAt: timestamp,
        updatedAt: timestamp,
        work: {
            id,
            title,
            description: title,
            status,
            attempts: [],
            history: [],
            decisions: [],
            results: [],
            artifacts: [],
        },
    });
    const items = [
        work("11", "Check the release notes", "Ready", "1"),
        work("12", "Review the landing page", "NeedsAttention", "1"),
        work("21", "Check another project", "Completed", "2"),
        work("30", "Check the inbox", "Ready"),
    ];
    await page.route("**/api/work", (route) => route.fulfill({ json: items }));
    await page.setViewportSize({ width: 1440, height: 900 });
    await page.goto("/work?project=1");

    const project = page.getByRole("region", { name: "project", exact: true });
    const layout = page.getByRole("group", { name: "Work layout" });
    const board = layout.getByRole("button", { name: "Board" });
    const list = layout.getByRole("button", { name: "List" });
    const search = project.getByRole("searchbox", {
        name: "Filter project work",
    });
    const status = page.getByRole("combobox", { name: "Status", exact: true });
    const draft = project.getByRole("textbox", { name: "Describe the work" });
    await expect(board).toHaveAttribute("aria-pressed", "true");
    await expect(project.locator(".board-lane-count")).toHaveText([
        "1",
        "0",
        "1",
        "0",
    ]);
    await expect(
        project.getByText("2 work items", { exact: true }),
    ).toBeVisible();
    await expect(project.getByText("Check another project")).toHaveCount(0);
    await expect(project.getByText("Check the inbox")).toHaveCount(0);
    await page.screenshot({
        path: test.info().outputPath("project-board.png"),
    });

    await draft.fill("Keep this project draft");
    await project.getByRole("button", { name: /^Needs attention/ }).click();
    await expect(status).toBeFocused();
    await expect(status).toHaveValue("attention");
    await expect(project.getByRole("listitem")).toHaveCount(1);
    await status.selectOption("ready");
    await search.fill("release");
    await expect(
        project.getByRole("button", { name: "Check the release notes" }),
    ).toBeVisible();
    await expect(draft).toHaveValue("Keep this project draft");

    await page
        .getByRole("link", { name: "another-project", exact: true })
        .click();
    await expect(board).toHaveAttribute("aria-pressed", "true");
    await expect(
        page.getByRole("searchbox", { name: "Filter project work" }),
    ).toHaveValue("");
    await expect(
        page
            .getByRole("region", { name: "another-project", exact: true })
            .getByRole("button", { name: "Check another project" }),
    ).toBeVisible();
    await page.getByRole("button", { name: "Work inbox" }).click();
    await expect(board).toHaveAttribute("aria-pressed", "true");
    await expect(
        page.getByRole("searchbox", { name: "Filter inbox" }),
    ).toHaveValue("");

    await page.getByRole("link", { name: "project", exact: true }).click();
    await expect(list).toHaveAttribute("aria-pressed", "true");
    await expect(status).toHaveValue("ready");
    await expect(search).toHaveValue("release");
    await expect(draft).toHaveValue("Keep this project draft");
    const item = project.getByRole("button", {
        name: "Check the release notes",
    });
    await item.click();
    await page.getByRole("link", { name: "Back to project" }).click();
    await expect(item).toBeFocused();

    await page.setViewportSize({ width: 320, height: 844 });
    await expect(list).toHaveAttribute("aria-pressed", "true");
    for (const region of [page.locator(".workspace-header"), project]) {
        expect(
            await region.evaluate((el) => el.scrollWidth - el.clientWidth),
        ).toBeLessThanOrEqual(0);
    }
    await page.screenshot({
        path: test.info().outputPath("project-list-narrow.png"),
    });
});

test("Add project keeps its controls visible and supports keyboard repository selection", async ({
    page,
}) => {
    await setup(page);
    let finish: () => void = () => {};
    const pending = new Promise<void>((resolve) => {
        finish = resolve;
    });
    const selected = {
        id: "40",
        name: "owner/repository-with-a-long-name-29",
        defaultBranch: "main",
        enabled: true,
    };
    await page.route(
        "**/api/github/available-repositories?*",
        async (route) => {
            await pending;
            await route.fulfill({
                json: Array.from({ length: 30 }, (_, i) => ({
                    id: String(i),
                    name: `owner/repository-with-a-long-name-${i}`,
                    defaultBranch: "main",
                })),
            });
        },
    );
    let acceptSave: () => void = () => {};
    const saving = new Promise<void>((resolve) => {
        acceptSave = resolve;
    });
    let savedName = "";
    await page.route("**/api/projects", async (route) => {
        savedName = route.request().postDataJSON().repository;
        await saving;
        await route.fulfill({ json: selected });
    });
    const open = page.getByRole("button", { name: "Add project", exact: true });
    await open.click();
    const dialog = page.getByRole("dialog", { name: "Add project" });
    const input = dialog.getByRole("textbox", { name: "GitHub repository" });
    const submit = dialog.getByRole("button", { name: "Add project" });
    const close = dialog.getByRole("button", { name: "Close", exact: true });
    await expect(input).toBeFocused();
    await expect(submit).toBeDisabled();
    await expect(dialog.getByText("Loading repositories…")).toBeVisible();
    finish();
    const list = dialog.getByRole("list", { name: "Repositories" });
    await expect(
        list
            .getByRole("button", { name: /repository-with-a-long-name/ })
            .first(),
    ).toBeVisible();
    for (const viewport of [
        { width: 1280, height: 720 },
        { width: 390, height: 844 },
        { width: 844, height: 320 },
    ]) {
        await page.setViewportSize(viewport);
        await expect(close).toBeInViewport();
        await expect(submit).toBeInViewport();
        expect(
            await dialog.evaluate(
                (element) => element.scrollWidth <= element.clientWidth,
            ),
        ).toBe(true);
    }
    await page.setViewportSize({ width: 1280, height: 720 });
    await page.keyboard.press("Escape");
    await expect(dialog).toBeHidden();
    await expect(open).toBeFocused();

    await open.press("Enter");
    await input.fill("long-name-29");
    const result = list.getByRole("button", { name: selected.name });
    await expect(result).toBeVisible();
    await expect(submit).toBeDisabled();
    await page.keyboard.press("Tab");
    await expect(result).toBeFocused();
    await result.press("Enter");
    await expect(input).toHaveValue(selected.name);
    await expect(input).toBeFocused();
    await submit.click();
    await expect(
        dialog.getByRole("button", { name: "Adding…" }),
    ).toBeDisabled();
    acceptSave();
    await expect(dialog).toBeHidden();
    expect(savedName).toBe(selected.name);
    await expect(
        page.getByRole("link", { name: "repository-with-a-long-name-29" }),
    ).toBeVisible();
});

test("a waiting conversation can run in an enabled project", async ({
    page,
}) => {
    const commands = await setup(page, { waiting: true });
    await expect(page.getByLabel("Project", { exact: true })).toHaveValue("1");
    await page.getByRole("button", { name: "Run in project" }).click();
    await expect
        .poll(() => commands)
        .toContainEqual({
            action: "RunInProject",
            commandId: "900",
            workId: "1",
            expectedVersion: "1",
            projectId: "1",
        });
});
