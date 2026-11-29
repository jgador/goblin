import { test, expect } from "@playwright/test";
import { environmentVariables as Env } from "../../config/environment.mjs";
import { refreshWorkspace } from "../support/workspace-refresh.js";

test("project setup starts local Work and restores the project board", async ({
    page,
}) => {
    test.skip(
        !process.env[Env.GOBLIN_TEST_POSTGRES_APP.name],
        "Requires real PostgreSQL.",
    );
    await page.goto("/work");
    await page.getByLabel("Goblin password", { exact: true }).fill("a");
    await page.getByRole("button", { name: "Open workspace" }).click();
    await expect(
        page.getByRole("heading", { name: "Work inbox" }),
    ).toBeVisible();

    const headers = { Origin: "http://127.0.0.1:8798" };
    const key = await page.request.post("/api/auth/api-key", {
        headers,
        data: { apiKey: "sk-project-browser-fixture-not-a-real-secret" },
    });
    expect([200, 409]).toContain(key.status());
    expect(
        (
            await page.request.post("/fixture/repository", {
                headers,
                data: {},
            })
        ).ok(),
    ).toBe(true);
    await refreshWorkspace(page);

    await page.getByRole("button", { name: "Add project" }).click();
    const addProject = page.getByRole("dialog", { name: "Add project" });
    await addProject.getByLabel("GitHub repository").fill("owner/repo");
    await addProject.getByRole("button", { name: "Add project" }).click();
    await expect(
        page.getByRole("heading", { level: 1, name: "repo" }),
    ).toBeVisible();
    for (const lane of ["Ready", "In progress", "Needs attention", "Closed"])
        await expect(
            page.getByRole("heading", { name: lane, exact: true }),
        ).toBeVisible();
    const button = page.getByRole("button", { name: "Run", exact: true });
    await expect(button).toHaveText("");
    await expect(button).toHaveCSS("border-radius", "50%");
    await page
        .getByRole("textbox", { name: "Describe the work" })
        .fill("Inspect the project (Git scope fixture)");
    await button.click();
    await expect(
        page.getByRole("heading", { name: "Review result" }),
    ).toBeVisible({ timeout: 20_000 });
    await expect(
        page.getByRole("button", { name: "Review Git scope" }),
    ).toHaveCount(0);

    const workId = new URL(page.url()).searchParams.get("item");
    const saved = await (await page.request.get(`/api/work/${workId}`)).json();
    expect(saved.projectId).toBe("22");
    expect(saved.work.attempts).toHaveLength(1);
    expect(saved.work.attempts[0].target.repository.grant.allowPush).toBe(
        false,
    );
    const oldApproval = await page.request.post("/api/work/commands", {
        headers,
        data: {
            commandId: "9007199254740993",
            workId,
            expectedVersion: saved.version,
            action: "AuthorizeRepository",
            authorizationId: "1",
        },
    });
    expect(oldApproval.status()).toBe(409);
    expect((await oldApproval.json()).error.code).toBe("project_required");
    const effects = await (
        await page.request.get(`/fixture/repository/${workId}/operations`)
    ).json();
    expect(effects).not.toContain("publish");

    await page.getByRole("link", { name: "Back to project" }).click();
    await page.reload();
    await expect(
        page.getByRole("heading", { level: 1, name: "repo" }),
    ).toBeVisible();
    await expect(
        page
            .locator(`[data-lane="attention"] .board-card[data-id="${workId}"]`)
            .filter({ hasText: "Inspect the project" }),
    ).toBeVisible();
});
