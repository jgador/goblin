using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Goblin.Application.GitRepositories;
using Goblin.Application.Work;
using Goblin.Application.Workspaces;
using Goblin.Contracts;
using Goblin.Integrations.Codex;
using Goblin.Protocol;
using Goblin.Web;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Env = Goblin.Contracts.Configuration.EnvironmentVariables;

// Test-only executable; never included in the production publish/image.
FixtureOptions config = JsonSerializer.Deserialize<FixtureOptions>(args[0], new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
FakeWorkHost? workHost = config.EnableWork ? new(config.DataDir) : null;
FakeGitHub? fakeGitHub = config.EnableWork ? new() : null;
await using WebApplication app = await GoblinApplication.CreateAsync(new()
{
    DataDirectory = config.DataDir,
    PasswordHashFile = config.PasswordHashFile,
    PublicOrigin = config.PublicOrigin,
    AllowInsecureHttp = config.AllowInsecureHttp,
    ListenUrl = config.ListenUrl,
    AssetDirectory = Path.Combine(config.Root, "frontend/dist"),
    RecoverRuntime = false,
    EnableWork = config.EnableWork,
    GitHubCommand = config.GitHubCommand ?? "gh",
    HeadlampUrl = config.HeadlampUrl,
    VictoriaLogsUrl = config.VictoriaLogsUrl,
    ExecutionHost = workHost,
    GitRepositoryRemote = fakeGitHub,
    PromptTimeout = TimeSpan.FromMilliseconds(config.PromptTimeoutMs),
    ConfigureCodex = options => options with
    {
        Command = config.RealCodex ? config.Command ?? options.Command : config.Node,
        Arguments = config.RealCodex ? [] : [Path.Combine(config.Root, "tests/fixtures/fake-codex.mts"), config.Scenario],
        RequestTimeout = TimeSpan.FromMilliseconds(config.TimeoutMs),
        Environment = new Dictionary<string, string?>
        {
            [Env.Path] = Environment.GetEnvironmentVariable(Env.Path),
            [Env.OpenaiApiKey] = "must-not-inherit",
            [Env.CodexApiKey] = "must-not-inherit",
            [Env.ExternalServiceApiKey] = "must-not-inherit",
            [Env.CodexHome] = "/must-not-use",
            [Env.GoblinSecret] = "must-not-inherit"
        }
    },
    VerifyApiKey = async key =>
    {
        if (config.Verification == "invalid" || key.Contains("invalid"))
            throw new PublicError("invalid_api_key", "OpenAI rejected this API key. Check the key and try again.");
        await File.WriteAllTextAsync(Path.Combine(config.DataDir, "verified-test-key"), key);
        return Goblin.Contracts.ContractValue.Parse<Goblin.Contracts.VerificationState>(config.Verification == "accepted" ? "Accepted" : "Unverified");
    }
});
if (config.EnableWork)
{
    workHost!.BindRepositories(app.Services.GetRequiredService<GitRepositoryBroker>(),
        app.Services.GetRequiredService<WorkspaceCheckpointCoordinator>());
    app.MapGet("/fixture/repository/{workId:long}/operations", (long workId) =>
        Results.Json(fakeGitHub!.Operations(workId)));
    // Explicit browser-test setup, present only in this test executable. The
    // normal Work APIs still bind grants and persist commands through PostgreSQL.
    app.MapPost("/fixture/repository", async (GitHubStore store) =>
    {
        await store.ObserveAsync(new("browser-fixture", "42", "owner"), Goblin.Contracts.GitHubConnectionStatus.Connected);
        await store.SetGitRepositoryAsync(new(22, "owner/repo", "main", true), true, "browser-fixture");
        return Results.Ok();
    });
}
if (config.RealCodex)
{
    CodexClient codex = app.Services.GetRequiredService<CodexClient>();
    Authentication auth = app.Services.GetRequiredService<Authentication>();
    AuthenticationState before = await auth.StatusAsync();
    if (!before.RuntimeReady) throw new Exception("Runtime is not ready.");
    if (config.Scenario == "storage")
    {
        if (before.Account is not null) throw new Exception("Expected isolated empty storage.");
        await codex.RequestAsync<LoginAccountParams, LoginAccountResponse>("account/login/start",
            new ApiKeyLoginAccountParams { ApiKey = "sk-goblin-storage-check-this-is-not-a-real-api-key" });
        if ((await auth.StatusAsync()).Account is not ApiKeyAccountView) throw new Exception("Key was not saved.");
        if (!OperatingSystem.IsWindows() && File.GetUnixFileMode(Path.Combine(config.DataDir, "codex/auth.json")) != (UnixFileMode.UserRead | UnixFileMode.UserWrite))
            throw new Exception("Credential file permissions are incorrect.");
        ThreadStartResponse thread = await codex.RequestAsync<ThreadStartParams, ThreadStartResponse>("thread/start", new()
        {
            Ephemeral = true,
            ApprovalPolicy = AskForApproval.Never,
            Sandbox = SandboxMode.ReadOnly
        });
        if (!thread.Thread.Ephemeral || thread.ModelProvider != "openai" || thread.Sandbox is not ReadOnlySandboxPolicy
            || thread.ApprovalPolicy is not StringAskForApproval { Value: AskForApprovalValue.Never })
            throw new Exception("The pinned runtime did not retain the isolated thread policy.");
        await codex.RequestAsync<ThreadUnsubscribeParams, ThreadUnsubscribeResponse>("thread/unsubscribe", new()
        {
            ThreadId = thread.Thread.Id
        });
    }
    else
    {
        if (before.Account is not ApiKeyAccountView) throw new Exception("Saved credentials did not survive restart.");
        if ((await auth.LogoutAsync()).Account is not null) throw new Exception("Logout did not clear account.");
    }
    await codex.DisposeAsync();
    Console.WriteLine("Codex storage check passed.");
    return;
}
await app.StartAsync();
Console.WriteLine(JsonSerializer.Serialize(new { url = app.Urls.Single() }));
// EOF or a newline from the test harness gracefully stops both server and child process.
await Console.In.ReadLineAsync();
await app.Services.GetRequiredService<CodexClient>().DisposeAsync();
await app.StopAsync();

internal sealed class FixtureOptions
{
    public required string Root { get; init; }
    public required string DataDir { get; init; }
    public string? PasswordHashFile { get; init; }
    public string PublicOrigin { get; init; } = "http://localhost:8787";
    public bool AllowInsecureHttp { get; init; }
    public string ListenUrl { get; init; } = "http://127.0.0.1:0";
    public string Node { get; init; } = "node";
    public string Scenario { get; init; } = "manual";
    public string Verification { get; init; } = "accepted";
    public int TimeoutMs { get; init; } = 2000;
    public int PromptTimeoutMs { get; init; } = 90000;
    public bool RealCodex { get; init; }
    public bool EnableWork { get; init; }
    public string? Command { get; init; }
    public string? GitHubCommand { get; init; }
    public string? HeadlampUrl { get; init; }
    public string? VictoriaLogsUrl { get; init; }
}
