import { test, expect } from "@playwright/test";

for (const { width, draft } of [
    { width: 1440, draft: false },
    { width: 390, draft: true },
]) {
    test(`Changes owns checkpoint publishing at ${width}px`, async ({
        page,
    }) => {
        await page.setViewportSize({ width, height: 844 });
        const commands: Record<string, unknown>[] = [];
        const work = {
            id: "1",
            title: "Update the project guide",
            description: "Update the project guide",
            agentId: "1",
            status: "NeedsAttention",
            attention: { reason: "ResultReview" },
            workspace: { repository: "owner/project" },
            attempts: [
                {
                    id: "51",
                    status: "Succeeded",
                    checkpointId: "91",
                    target: {
                        runtime: "codex",
                        repository: {
                            repository: "owner/project",
                            grant: {
                                branch: "goblin/work-1",
                                baseBranch: "main",
                                allowPush: false,
                                allowPullRequest: false,
                            },
                        },
                    },
                },
            ],
            history: [],
            decisions: [],
            results: [{ attemptId: "51", text: "The guide is ready." }],
            artifacts: [],
        };
        await page.route("**/api/**", async (route) => {
            if (route.request().resourceType() === "script")
                return route.continue();
            const path = new URL(route.request().url()).pathname;
            if (path === "/api/work/commands")
                commands.push(route.request().postDataJSON());
            const view = {
                version: "4",
                projectId: "22",
                work,
                createdAt: "2026-09-26T00:00:00Z",
                updatedAt: "2026-09-26T00:00:00Z",
            };
            const data: Record<string, unknown> = {
                "/api/session": { authenticated: true },
                "/api/preferences": { timeZone: "Asia/Manila" },
                "/api/work": [view],
                "/api/work/commands": view,
                "/api/work/1/changes": {
                    checkpoint: {
                        id: "91",
                        attemptId: "51",
                        branch: "goblin/work-1",
                        repository: "owner/project",
                        commitSha: "a".repeat(40),
                    },
                    baseCommitSha: "b".repeat(40),
                    patch: "diff --git a/guide.txt b/guide.txt\n--- a/guide.txt\n+++ b/guide.txt\n@@ -1 +1 @@\n-old\n+new\n",
                },
                "/api/agents": [
                    {
                        id: "1",
                        name: "Goblin",
                        connectionId: "1",
                        isDefault: true,
                    },
                ],
                "/api/connections": [
                    {
                        id: "1",
                        runtime: "codex",
                        name: "Codex",
                        availability: "Available",
                    },
                ],
                "/api/runtimes": [
                    { runtime: "codex", repositoryExecution: true },
                ],
                "/api/github/repositories": [
                    {
                        id: "22",
                        name: "owner/project",
                        defaultBranch: "main",
                        enabled: true,
                    },
                ],
                "/api/conversations": [],
                "/api/identities": { ids: ["101"] },
            };
            await route.fulfill({ json: data[path] ?? {} });
        });
        await page.goto("/work?item=1");
        const review = page.getByRole("region", { name: "Review result" });
        const open = review.getByRole("button", { name: "Review changes" });
        const approval = review.getByRole("button", {
            name: "Approve & complete",
        });
        const changes = page.getByRole("region", {
            name: "Changes",
            exact: true,
        });
        const publish = changes.getByRole("group", {
            name: "GitHub publication",
        });
        const pushBranch = publish.getByRole("button", { name: "Push branch" });
        const openDraft = publish.getByRole("button", {
            name: "Open draft PR",
        });
        await expect(open).toBeVisible();
        await expect(approval).toBeEnabled();
        await expect(publish).toHaveCount(0);
        await open.click();
        await expect(changes.getByText("+new", { exact: true })).toBeVisible();
        await expect(open).toBeHidden();
        if (!draft) await expect(approval).toBeVisible();
        await expect(
            review.getByRole("button", { name: "Open draft PR" }),
        ).toHaveCount(0);
        await expect(pushBranch).toBeInViewport();
        await expect(openDraft).toBeInViewport();

        await page.keyboard.press("Escape");
        await expect(open).toBeFocused();
        await expect(publish).toHaveCount(0);
        await open.press("Enter");
        await (draft ? openDraft : pushBranch).click();
        await expect
            .poll(() => commands)
            .toEqual([
                {
                    action: "PublishCheckpoint",
                    workId: "1",
                    expectedVersion: "4",
                    commandId: "101",
                    attemptId: "51",
                    checkpointId: "91",
                    ...(draft ? { openDraftPullRequest: true } : {}),
                },
            ]);
    });
}
