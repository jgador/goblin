import { environmentVariables as Env } from "../../config/environment.mjs";
import { test, expect } from "@playwright/test";
import { refreshWorkspace } from "../support/workspace-refresh.js";

test.describe("durable Work", () => {
    test.skip(
        !process.env[Env.GOBLIN_TEST_POSTGRES_APP.name],
        "Real PostgreSQL is required for the Work browser journey.",
    );
    async function unlock(page: import("@playwright/test").Page) {
        await page.goto("/work");
        await page.getByLabel("Goblin password", { exact: true }).fill("a");
        await page
            .getByRole("button", { name: "Open workspace", exact: true })
            .click();
        await expect(
            page.getByRole("heading", { name: "Work inbox", exact: true }),
        ).toBeVisible();
        const result = await page.request.post("/api/auth/api-key", {
            headers: { Origin: "http://127.0.0.1:8798" },
            data: { apiKey: "sk-work-browser-fixture-not-a-real-secret" },
        });
        expect([200, 409]).toContain(result.status());
        await refreshWorkspace(page);
    }
    async function create(
        page: import("@playwright/test").Page,
        description: string,
    ) {
        await page
            .getByRole("button", { name: "New work", exact: true })
            .first()
            .click();
        await page
            .getByRole("textbox", { name: "Describe the work" })
            .fill(description);
        await page
            .getByRole("button", { name: "Create work", exact: true })
            .click();
        await expect(page.locator(".work-description-full")).toHaveText(
            description,
        );
        await expect(
            page.getByRole("button", { name: "Assign agent", exact: true }),
        ).toHaveCount(0);
        const id = new URL(page.url()).searchParams.get("item");
        const saved = (await (await page.request.get(`/api/work/${id}`)).json())
            .work;
        expect(saved.description).toBe(description);
        expect(saved.agentId).toBe("1");
        expect(saved.status).toBe("Ready");
        expect(saved.attempts).toEqual([]);
    }

    test("local Git scope survives context, follow-up, retry and answer with zero GitHub writes", async ({
        page,
    }) => {
        test.setTimeout(90_000);
        await unlock(page);
        expect(
            (
                await page.request.post("/fixture/repository", {
                    headers: { Origin: "http://127.0.0.1:8798" },
                    data: {},
                })
            ).ok(),
        ).toBe(true);
        await refreshWorkspace(page);
        await create(page, "Inspect the sample checkout (Git scope fixture)");
        const id = new URL(page.url()).searchParams.get("item");
        const work = async () =>
            (await (await page.request.get(`/api/work/${id}`)).json()).work;
        const operations = async () =>
            (
                await page.request.get(`/fixture/repository/${id}/operations`)
            ).json();
        const composer = page.getByRole("textbox", { name: "Message Goblin…" });
        const send = page.getByRole("button", { name: "Send message" });
        const forbidden =
            "Read the checked-out SHA. Do not edit, install, commit, push, open a PR, or merge.";
        await composer.fill(forbidden);
        await send.click();
        await expect(
            page.getByText("Saved as context", { exact: true }),
        ).toBeVisible();
        await page.getByText("Add repository", { exact: true }).click();
        await page.getByLabel("Repository", { exact: true }).fill("owner/repo");
        await page.getByRole("button", { name: "Review Git scope" }).click();
        const scope = page.getByRole("region", {
            name: "GitHub authorization",
        });
        await expect(scope).toContainText("owner/repo");
        await expect(scope).toContainText("main");
        await expect(scope).toContainText(`goblin/work-${id}`);
        await expect(scope).toContainText(
            "Keep changes in this Work without pushing.",
        );
        expect((await work()).attempts).toHaveLength(0);
        await page.getByRole("button", { name: "Activity timeline" }).click();
        const scopeActivity = page.getByRole("dialog", {
            name: "Activity timeline",
        });
        await scopeActivity
            .getByText("Git scope awaiting approval", { exact: true })
            .click();
        await scopeActivity
            .getByRole("button", { name: "View Git scope", exact: true })
            .click();
        await expect(scope).toBeFocused();
        await scope
            .getByRole("button", { name: "Approve & run", exact: true })
            .click();
        const review = page.getByRole("button", { name: "Approve & complete" });
        await expect(review).toBeVisible({ timeout: 15_000 });
        await expect(
            page.locator(".work-composer .repository-scope"),
        ).toContainText("Keep changes local");
        await composer.fill(
            forbidden + " Include the short SHA in the answer.",
        );
        await send.focus();
        await page.keyboard.press("Enter");
        await expect(
            page.getByRole("heading", { name: "Run 2 failed" }),
        ).toBeVisible({ timeout: 15_000 });
        await expect(page.getByText("Run 1 · Empty checkpoint")).toBeVisible();
        await expect(
            page.getByText("Run 2 · No checkpoint saved"),
        ).toBeVisible();
        const retry = page.getByRole("region", { name: "Current status" });
        await expect(retry).toContainText("Keep changes local");
        await retry.getByRole("button", { name: "Retry", exact: true }).click();
        await expect(
            page.getByRole("heading", { name: "Needs your input" }),
        ).toBeVisible({ timeout: 15_000 });
        await composer.fill(forbidden);
        await send.click();
        await expect(review).toBeVisible({ timeout: 15_000 });
        const local = await work();
        expect(local.attempts).toHaveLength(3);
        expect(local.attempts.at(-1).turnNumber).toBe(2);
        expect(
            local.attempts.map(
                (attempt: { target: { repository: { grant: unknown } } }) =>
                    attempt.target.repository.grant,
            ),
        ).toMatchObject(
            ["ExplicitApproval", "PreviousRun", "PreviousRun"].map(
                (authorizationSource) => ({
                    authorizationSource,
                    baseBranch: "main",
                    branch: `goblin/work-${id}`,
                    allowPush: false,
                    allowPullRequest: false,
                }),
            ),
        );
        expect(await operations()).toEqual(
            Array(4).fill("inspect-local-bundle"),
        );
        expect(local.gitEffects).toEqual([]);

        await composer.fill("Prepare a draft after I approve Git scope.");
        await page.getByText("Change Git scope", { exact: true }).click();
        await page
            .getByText("Branch, delivery, and commit identity", { exact: true })
            .click();
        await page.getByLabel("Git actions").selectOption("pr");
        await page.getByRole("button", { name: "Review Git scope" }).click();
        await expect(scope).toContainText("Push changes to the work branch.");
        await expect(scope).toContainText("Open a draft pull request.");
        expect((await work()).attempts).toHaveLength(3);
        expect(await operations()).toEqual(
            Array(4).fill("inspect-local-bundle"),
        );
        await scope
            .getByRole("button", { name: "Approve & run", exact: true })
            .click();
        await expect(review).toBeVisible({ timeout: 15_000 });
        expect(await operations()).toEqual([
            ...Array(5).fill("inspect-local-bundle"),
            "publish",
            "inspect-local-bundle",
            "pull-request",
        ]);
        await page.getByRole("button", { name: "Activity timeline" }).click();
        for (const heading of [
            "Run 1 · First run · Succeeded",
            "Run 2 · Follow-up · Failed",
            "Run 3 · Retry · Succeeded",
            "Run 4 · Follow-up · Succeeded",
        ])
            await expect(
                page
                    .getByText(heading, { exact: true })
                    .filter({ visible: true }),
            ).toBeVisible();
        const activity = page.getByRole("dialog", {
            name: "Activity timeline",
        });
        await expect(
            activity
                .locator("summary")
                .filter({ hasText: "Run 4 · Follow-up" }),
        ).toContainText("Git scope changed");
        await activity
            .getByText("Run 1 · First run · Succeeded", { exact: true })
            .click();
        await activity
            .getByRole("button", { name: "View checkpoint", exact: true })
            .click();
        const checkpoint = page.locator(
            `#checkpoint-${local.attempts[0].checkpointId}`,
        );
        await expect(checkpoint.locator("code")).toHaveText("a".repeat(40));
        await expect(checkpoint).toContainText("Saved diff unavailable");
    });

    for (const fromConversation of [false, true]) {
        test(`enabled repository defaults continue the same Work ${fromConversation ? "after a conversation" : "from its description"}`, async ({
            page,
        }) => {
            await page.route("**/api/github", (route) =>
                route.fulfill({
                    json: {
                        configured: true,
                        login: "owner",
                        status: "Connected",
                    },
                }),
            );
            await unlock(page);
            expect(
                (
                    await page.request.post("/fixture/repository", {
                        headers: { Origin: "http://127.0.0.1:8798" },
                        data: {},
                    })
                ).ok(),
            ).toBe(true);
            await refreshWorkspace(page);
            await create(
                page,
                fromConversation
                    ? "Investigate repository handoff " + Date.now()
                    : "https://github.com/owner/repo convert Python to Rust " +
                          Date.now(),
            );
            const ready = page.getByRole("region", { name: "Current status" });
            if (fromConversation) {
                await expect(ready).toContainText(
                    "Codex starts without a repository.",
                );
            } else {
                await expect(ready).toContainText("Detected repository");
                await expect(ready).toContainText("owner/repo");
                await expect(ready).toContainText("main");
                await expect(ready).toContainText(
                    "Keep changes local · approval required",
                );
                await expect(
                    ready.getByRole("button", { name: "Run", exact: true }),
                ).toHaveCount(0);
            }
            await ready
                .getByRole("button", {
                    name: fromConversation ? "Run" : "Review Git scope",
                    exact: true,
                })
                .click();
            if (fromConversation)
                await expect(
                    page.getByRole("heading", {
                        name: "Repository access needed",
                    }),
                ).toBeVisible();
            else
                await expect(
                    page.getByRole("region", { name: "GitHub authorization" }),
                ).toBeVisible();
            await expect(
                page.getByRole("button", { name: "Resend command" }),
            ).toHaveCount(0);
            const id = new URL(page.url()).searchParams.get("item");
            await expect
                .poll(
                    async () =>
                        (
                            await (
                                await page.request.get(`/api/work/${id}`)
                            ).json()
                        ).work.attempts.length,
                )
                .toBe(fromConversation ? 1 : 0);
            const before = (
                await (await page.request.get(`/api/work/${id}`)).json()
            ).work;
            expect(before.attempts).toHaveLength(fromConversation ? 1 : 0);
            await page.reload();
            if (fromConversation) {
                await expect(
                    page.getByRole("heading", {
                        name: "Repository access needed",
                    }),
                ).toBeVisible();
                await page
                    .getByLabel("Repository", { exact: true })
                    .fill("owner/repo");
                await page
                    .getByRole("button", {
                        name: "Review Git scope",
                        exact: true,
                    })
                    .click();
            }
            const scope = page.getByRole("region", {
                name: "GitHub authorization",
            });
            await expect(scope).toContainText(
                "Keep changes in this Work without pushing",
            );
            await scope
                .getByRole("button", { name: "Approve & run", exact: true })
                .click();
            await expect
                .poll(
                    async () =>
                        (
                            await (
                                await page.request.get(`/api/work/${id}`)
                            ).json()
                        ).work.attempts.at(-1)?.target.repository?.repository,
                )
                .toBe("owner/repo");
            const after = (
                await (await page.request.get(`/api/work/${id}`)).json()
            ).work;
            expect(after.id).toBe(before.id);
            expect(after.attempts).toHaveLength(fromConversation ? 2 : 1);
            if (fromConversation) {
                expect(after.attempts[0].id).toBe(before.attempts[0].id);
                expect(after.attempts[0].target.repository).toBeNull();
                expect(after.attempts[0].session.sessionReference).toBe(
                    "conversation-session",
                );
            }
            await expect(
                page.getByRole("button", {
                    name: "Approve & complete",
                    exact: true,
                }),
            ).toBeVisible({ timeout: 15000 });
            await expect
                .poll(
                    async () =>
                        (
                            await (
                                await page.request.get(`/api/work/${id}`)
                            ).json()
                        ).work.attempts.at(-1)?.cleanupPending,
                )
                .toBe(false);
        });
    }
    test("model and reasoning choices are saved on the execution attempt", async ({
        page,
    }) => {
        await unlock(page);
        const description = "Choose a model " + Date.now();
        await page
            .getByRole("button", { name: "New work", exact: true })
            .first()
            .click();
        await page
            .getByRole("textbox", { name: "Describe the work" })
            .fill(description);
        await page
            .getByRole("button", { name: "Create work", exact: true })
            .click();
        await expect(page.locator(".work-description-full")).toHaveText(
            description,
        );
        await page.locator(".model-picker-trigger").click();
        const popover = page.getByRole("dialog", {
            name: "Model and reasoning effort",
        });
        await popover.locator(".model-row").click();
        await expect(
            popover.locator(".model-option[data-value='gpt-test-0']"),
        ).toHaveCount(1);
        await expect(
            popover.locator(".model-option[data-action='select-model']"),
        ).toHaveCount(4); // Default plus three quick choices.
        await page
            .getByRole("button", { name: "Show more models (up to 10)" })
            .click();
        await expect(
            popover.locator(".model-option[data-value='gpt-test-9']"),
        ).toHaveCount(1);
        await expect(
            popover.locator(".model-option[data-action='select-model']"),
        ).toHaveCount(11);
        await popover.locator(".model-option[data-value='gpt-test-9']").click();
        await popover
            .getByRole("button", { name: "High", exact: true })
            .click();
        await page.screenshot({
            path: test.info().outputPath("new-work-model-picker.png"),
            fullPage: true,
        });

        await expect(page.locator(".model-picker-trigger")).toHaveAttribute(
            "aria-label",
            "Options: GPT-TEST-9, reasoning effort: High",
        );
        await page.reload();
        await expect(page.locator(".model-picker-trigger")).toHaveAttribute(
            "aria-label",
            "Options: GPT-TEST-9, reasoning effort: High",
        );
        await expect(
            page.getByRole("button", { name: "Assign agent", exact: true }),
        ).toHaveCount(0);
        await expect(
            page.getByRole("button", { name: "Run", exact: true }),
        ).toBeVisible();
        await expect(page.locator(".model-picker-trigger")).toHaveAttribute(
            "aria-label",
            "Options: GPT-TEST-9, reasoning effort: High",
        );
        await page.screenshot({
            path: test.info().outputPath("model-picker.png"),
            fullPage: true,
        });
        await page.getByRole("button", { name: "Run", exact: true }).click();
        const id = new URL(page.url()).searchParams.get("item");
        await expect
            .poll(
                async () =>
                    (
                        await (await page.request.get(`/api/work/${id}`)).json()
                    ).work.attempts.at(-1)?.target,
            )
            .toMatchObject({
                requestedModel: "gpt-test-9",
                requestedEffort: "high",
            });
        await page.reload();
        await page.locator("#work-reference > summary").click();
        await page
            .locator("#work-reference .output-row summary")
            .filter({ hasText: "Succeeded" })
            .first()
            .click();
        await page
            .getByText("Technical details", { exact: true })
            .filter({ visible: true })
            .first()
            .click();
        await expect(
            page.locator(".execution-properties:visible").first(),
        ).toContainText("gpt-test-9");
        await expect(
            page.locator(".execution-properties").first(),
        ).toContainText("High");
        await expect(
            page.locator(".work-composer .model-picker-trigger"),
        ).toHaveCount(0);
        await page
            .getByRole("textbox", { name: "Message Goblin…" })
            .fill("Add the validation steps.");
        await page.getByRole("button", { name: "Send message" }).click();
        await expect
            .poll(async () => {
                const saved = (
                    await (await page.request.get(`/api/work/${id}`)).json()
                ).work;
                return {
                    count: saved.attempts.length,
                    target: saved.attempts.at(-1)?.target,
                };
            })
            .toMatchObject({
                count: 2,
                target: {
                    requestedModel: "gpt-test-9",
                    requestedEffort: "high",
                },
            });
    });
    test("tracked conversation belongs to Goblin and selects its model before starting", async ({
        page,
    }) => {
        await unlock(page);
        await page
            .getByRole("button", { name: "New chat", exact: true })
            .click();
        await page.getByRole("textbox").fill("Plan a release " + Date.now());
        await page.getByRole("button", { name: "Save message" }).click();
        await page
            .getByRole("button", { name: "Track this work", exact: true })
            .click();
        await expect(page.locator(".work-description-full")).toContainText(
            "Plan a release",
        );
        await page.locator(".model-picker-trigger").click();
        const popover = page.getByRole("dialog", {
            name: "Model and reasoning effort",
        });
        await popover.locator(".model-row").click();
        await expect(
            popover.locator(".model-option[data-value='gpt-test-0']"),
        ).toHaveCount(1);
        await popover.locator(".model-option[data-value='gpt-test-0']").click();
        await popover
            .getByRole("button", { name: "High", exact: true })
            .click();
        await expect(page.locator(".model-picker-trigger")).toHaveAttribute(
            "aria-label",
            "Options: GPT-TEST-0, reasoning effort: High",
        );
        await page.reload();
        await expect(page.locator(".model-picker-trigger")).toHaveAttribute(
            "aria-label",
            "Options: GPT-TEST-0, reasoning effort: High",
        );
        await expect(
            page.getByRole("button", { name: "Assign agent", exact: true }),
        ).toHaveCount(0);
        await page.getByRole("button", { name: "Run", exact: true }).click();
        const id = new URL(page.url()).searchParams.get("item");
        await expect
            .poll(
                async () =>
                    (
                        await (await page.request.get(`/api/work/${id}`)).json()
                    ).work.attempts.at(-1)?.target,
            )
            .toMatchObject({
                requestedModel: "gpt-test-0",
                requestedEffort: "high",
            });
    });

    for (const { kind, description, title } of [
        {
            kind: "a change request",
            description:
                "Verify the totals in the weekly report. Keep the existing examples.",
            title: "Check weekly report totals",
        },
        {
            kind: "an informational question",
            description:
                "Why is the build slow?\nFocus on the time after compilation.",
            title: "Build time after compilation",
        },
    ]) {
        test(`the description of ${kind} survives renaming and reloading Work`, async ({
            page,
        }) => {
            await unlock(page);
            await create(page, description);
            const workId = new URL(page.url()).searchParams.get("item");
            await page
                .getByRole("button", { name: "Rename work", exact: true })
                .click();
            const editor = page.getByRole("textbox", { name: "Work title" });
            await editor.fill(title);
            await editor.press("Enter");
            const heading = page.getByRole("heading", {
                name: title,
                exact: true,
            });
            await expect(heading).toBeVisible();
            await page.reload();
            await expect(heading).toBeVisible();
            await page.getByText("Description", { exact: true }).click();
            const savedDescription = page.locator(".work-description-full");
            await expect(savedDescription).toBeVisible();
            await expect(savedDescription).toHaveText(description);
            await page
                .getByRole("button", { name: "Back to inbox", exact: true })
                .click();
            await expect(
                page
                    .getByRole("button", { name: title, exact: true })
                    .and(page.locator(`[data-id="${workId}"]`)),
            ).toBeVisible();
        });
    }
    test("decisions, revisions, provenance, and approval survive refresh and another browser", async ({
        page,
        browser,
    }) => {
        const errors: string[] = [];
        page.on("pageerror", (error) => errors.push(error.message));
        await unlock(page);
        const description = "A decision for the release " + Date.now();
        await create(page, description);
        await page.getByRole("button", { name: "Run", exact: true }).click();
        await expect(
            page.getByRole("heading", { name: "Needs your input" }),
        ).toBeVisible({ timeout: 15000 });
        await page.getByRole("textbox").fill("Prioritize a small release.");
        await page.getByRole("button", { name: "Send message" }).click();
        await page
            .getByRole("button", { name: "Run follow-up", exact: true })
            .click();
        await expect(
            page.getByRole("button", { name: "Approve & complete" }),
        ).toBeVisible({ timeout: 15000 });
        await page.getByRole("textbox").fill("Include validation steps.");
        await page.getByRole("button", { name: "Send message" }).click();
        await page
            .getByRole("button", { name: "Approve & complete" })
            .click({ timeout: 15000 });
        await expect(page.locator(".detail .status-pill")).toHaveText(
            "Completed",
        );
        await page.reload();
        await expect(page.locator(".work-description-full")).toHaveText(
            description,
        );
        await page
            .getByRole("button", { name: "Outputs", exact: true })
            .click();
        await expect(
            page
                .locator(".output-row summary")
                .filter({ hasText: "Approved result" }),
        ).toBeVisible();
        await page
            .getByRole("button", { name: "Activity timeline", exact: true })
            .click();
        await expect(
            page
                .locator(".activity-title")
                .filter({ hasText: "Result approved" }),
        ).toBeVisible();
        await page.keyboard.press("Escape");
        await page.locator("#work-reference > summary").click();
        await page
            .locator("#work-reference .output-row summary")
            .filter({ hasText: "Succeeded" })
            .first()
            .click();
        await page
            .getByText("Technical details", { exact: true })
            .filter({ visible: true })
            .first()
            .click();
        await expect(
            page.locator(".execution-properties:visible").first(),
        ).toContainText("fixture-model");
        const context = await browser.newContext({ timezoneId: "Asia/Manila" });
        const other = await context.newPage();
        await unlock(other);
        await other
            .getByRole("button", { name: new RegExp(description) })
            .click();
        await expect(other.locator(".detail .status-pill")).toHaveText(
            "Completed",
        );
        await context.close();
        expect(errors).toEqual([]);
        await expect(page.locator("[style]")).toHaveCount(0);
    });
    test("a failed execution needs attention and is not automatically retried", async ({
        page,
    }) => {
        await unlock(page);
        await create(page, "Test failure " + Date.now());
        await page.getByRole("button", { name: "Run", exact: true }).click();
        await expect(
            page.getByRole("heading", { name: "Run 1 failed", exact: true }),
        ).toBeVisible({ timeout: 15000 });
        const before = (
            await (await page.request.get("/api/work")).json()
        ).find((x: { work: { description: string } }) =>
            x.work.description.startsWith("Test failure"),
        );
        await page.reload();
        await expect(
            page.getByRole("button", { name: "Retry", exact: true }),
        ).toBeVisible();
        const after = await (
            await page.request.get("/api/work/" + before.work.id)
        ).json();
        expect(after.work.attempts).toHaveLength(1);
    });
    test("conversation tracking preserves context and safely renders user text", async ({
        page,
    }) => {
        await unlock(page);
        await page
            .getByRole("button", { name: "Conversations", exact: true })
            .click();
        await page
            .getByRole("button", { name: "New chat", exact: true })
            .click();
        const text =
            "Release context " + Date.now() + ' <img src=x onerror="alert(1)">';
        await page.getByRole("textbox").fill(text);
        await page.getByRole("button", { name: "Save message" }).click();
        await expect(page).toHaveURL(/\?conversation=\d+/);
        await page.reload();
        await expect(page.locator(".message-text").first()).toHaveText(text);
        await page
            .getByRole("button", { name: "Track this work", exact: true })
            .click();
        await expect(page.locator(".work-description-full")).toHaveText(text);
        await page.reload();
        await page.keyboard.press("Control+k");
        await page
            .getByRole("combobox", { name: "Search work and conversations" })
            .fill(text);
        await page
            .getByRole("listbox", { name: "Search results", exact: true })
            .getByRole("option", { name: text, exact: true })
            .click();
        await expect(page.locator(".work-description-full")).toHaveText(text);
        await expect(page.locator('img[src="x"]')).toHaveCount(0);
        await page.screenshot({
            path: test.info().outputPath("desktop-work.png"),
            fullPage: true,
        });
        await page.setViewportSize({ width: 390, height: 844 });
        await expect(page.locator("#work-title-heading")).toBeVisible();
        expect(
            await page.evaluate(
                () => document.documentElement.scrollWidth <= window.innerWidth,
            ),
        ).toBe(true);
        await page.screenshot({
            path: test.info().outputPath("mobile-work.png"),
            fullPage: true,
        });
        await page
            .getByRole("button", { name: "Show sidebar", exact: true })
            .click();
        await expect(
            page.getByRole("navigation", {
                name: "Work navigation",
                exact: true,
            }),
        ).toBeVisible();
    });

    test("a lost response can be resent after refresh without creating duplicate Work", async ({
        page,
    }) => {
        await unlock(page);
        const description = "Lost response " + Date.now();
        await page.route(
            "**/api/work/commands",
            async (route) => {
                await route.fetch(); // The server commits, but the browser loses the response.
                await route.abort("failed");
            },
            { times: 1 },
        );
        await page
            .getByRole("button", { name: "New work", exact: true })
            .click();
        await page.getByRole("textbox").fill(description);
        await page
            .getByRole("button", { name: "Create work", exact: true })
            .click();
        await expect(
            page.getByRole("button", { name: "Resend command" }),
        ).toBeVisible();
        await page.reload();
        await page.getByRole("button", { name: "Resend command" }).click();
        await expect(page.locator(".work-description-full")).toHaveText(
            description,
        );
        const saved = await (await page.request.get("/api/work")).json();
        expect(
            saved.filter(
                (x: { work: { description: string } }) =>
                    x.work.description === description,
            ),
        ).toHaveLength(1);
    });

    test("an ID allocation failure preserves the draft without submitting a command", async ({
        page,
    }) => {
        await unlock(page);
        const description = "Allocation interrupted " + Date.now();
        let submissions = 0;
        page.on("request", (request) => {
            if (request.url().endsWith("/api/work/commands")) submissions++;
        });
        await page.route(
            "**/api/identities",
            (route) => route.abort("failed"),
            { times: 1 },
        );
        await page
            .getByRole("button", { name: "New work", exact: true })
            .first()
            .click();
        await page.getByRole("textbox").fill(description);
        await page
            .getByRole("button", { name: "Create work", exact: true })
            .click();
        await expect(page.getByRole("alert")).toBeVisible();
        await expect(
            page.getByRole("button", { name: "Resend command" }),
        ).toHaveCount(0);
        await expect(page.getByRole("textbox")).toHaveValue(description);
        expect(submissions).toBe(0);
        await page
            .getByRole("button", { name: "Create work", exact: true })
            .click();
        await expect(page.locator(".work-description-full")).toHaveText(
            description,
        );
        expect(submissions).toBe(1);
    });

    test("connection failures leave Work history and controls available", async ({
        page,
    }) => {
        await unlock(page);
        await create(page, "History remains available " + Date.now());
        await page.route("**/api/connections", (route) =>
            route.fulfill({
                status: 503,
                contentType: "application/json",
                body: JSON.stringify({
                    error: { message: "Runtime unavailable" },
                }),
            }),
        );
        await page.route("**/api/github", (route) =>
            route.fulfill({
                status: 502,
                contentType: "application/json",
                body: JSON.stringify({
                    error: { message: "GitHub unavailable" },
                }),
            }),
        );
        await refreshWorkspace(page);
        await expect(
            page.getByRole("button", {
                name: "Manage Codex connection",
                exact: true,
            }),
        ).toBeVisible();
        expect((await page.request.get("/readyz")).status()).toBe(200);
        await page.reload();
        await expect(page.locator(".work-description-full")).toContainText(
            "History remains available",
        );
    });
});
