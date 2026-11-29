using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Goblin.Contracts.Runtime;
using Goblin.Core.Work;
using Goblin.Integrations.GitHub;
using Xunit;
using Env = Goblin.Contracts.Configuration.EnvironmentVariables;

namespace Goblin.Tests;

public sealed class GitRepositoryRemoteTests
{
    [Fact]
    public async Task RealBundlesPublishOnlyAssignedBranchAndNeverRunSandboxHooks()
    {
        if (!OperatingSystem.IsLinux()) return;
        string root = Path.Combine(Path.GetTempPath(), "goblin-git-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string source = Path.Combine(root, "source"), origin = Path.Combine(root, "origin.git"), sandbox = Path.Combine(root, "sandbox"), broker = Path.Combine(root, "broker");
            await Git(root, "init", "-b", "main", source);
            await Git(source, "config", "user.name", "Fixture"); await Git(source, "config", "user.email", "fixture@example.test");
            await File.WriteAllTextAsync(Path.Combine(source, "hello.txt"), "original");
            await Git(source, "add", "."); await Git(source, "commit", "-m", "Initial");
            string initial = await Git(source, "rev-parse", "HEAD");
            await Git(root, "clone", "--bare", source, origin);
            string profile = Path.Combine(root, "profile"); Directory.CreateDirectory(Path.Combine(profile, "active"));
            var account = new GitRepositoryAccount("generation", "42", "owner");
            await File.WriteAllTextAsync(Path.Combine(profile, "active", "account.json"), JsonSerializer.Serialize(account, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
            string cli = Path.Combine(root, "fake-gh");
            await File.WriteAllTextAsync(cli, """
                #!/bin/sh
                case "$2" in
                    user) printf '{"id":42,"login":"owner"}';;
                    repos/owner/repo) printf '{"id":22,"full_name":"owner/repo","default_branch":"main","permissions":{"push":true}}';;
                    repos/owner/repo/pulls?state=open*) cat "$GH_CONFIG_DIR/draft-list.json";;
                    --method)
                        [ "$3" = POST ] && [ "$4" = repos/owner/repo/pulls ] && [ "${14}" = draft=true ] || exit 1
                        cat "$GH_CONFIG_DIR/draft-created.json";;
                    *) exit 1;;
                esac
                """);
            File.SetUnixFileMode(cli, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            using var github = new GitHubConnection(profile, cli);
            var remote = new GitHubRepositoryRemote(github, origin);
            var gitRepository = new GitRepositoryChange("owner/repo", "Goblin", "goblin@example.test", new()
            {
                ConnectionId = 1,
                Generation = "generation",
                AccountId = "42",
                Login = "owner",
                GitRepositoryId = 22,
                BaseBranch = "main",
                Branch = "goblin/work-1",
                AttemptId = 2,
                AllowPush = true,
                AllowPullRequest = true,
                AuthorizationSource = GitAuthorizationSource.ExplicitApproval
            });
            await remote.PrepareAsync(gitRepository, broker, null, default);
            await Git(root, "clone", "--branch", "goblin/work-1", Path.Combine(broker, "input.bundle"), sandbox);
            await Git(sandbox, "config", "user.name", "Goblin"); await Git(sandbox, "config", "user.email", "goblin@example.test");
            await File.WriteAllTextAsync(Path.Combine(sandbox, "hello.txt"), "changed");
            await Git(sandbox, "add", "."); await Git(sandbox, "commit", "-m", "Change");
            string changed = await Git(sandbox, "rev-parse", "HEAD");
            string hook = Path.Combine(sandbox, ".git/hooks/pre-push");
            await File.WriteAllTextAsync(hook, "#!/bin/sh\ntouch '" + Path.Combine(root, "hook-ran") + "'\n");
            File.SetUnixFileMode(hook, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            string bundle = Path.Combine(root, "changes.bundle");
            await Git(sandbox, "bundle", "create", bundle, "refs/heads/goblin/work-1");
            string commit = await remote.InspectBundleAsync(gitRepository, broker, bundle, default);
            Assert.Equal(changed, commit);
            Assert.Equal(initial, await remote.ResolveBaseAsync(gitRepository, broker, default));
            Assert.StartsWith("From " + commit + " ", Encoding.UTF8.GetString(await remote.FormatPatchAsync(broker, initial, commit, default)));
            var local = new GitRepositoryChange(gitRepository.GitRepository, gitRepository.GitAuthorName, gitRepository.GitAuthorEmail,
                gitRepository.Grant! with { AllowPush = false, AllowPullRequest = false });
            Assert.Equal(commit, await remote.InspectBundleAsync(local, broker, bundle, default));
            await Assert.ThrowsAsync<GitHubFailure>(() => remote.ExecuteAsync(local, broker, GitRepositoryOperationKind.Publish, commit, default));
            await Assert.ThrowsAsync<GitHubFailure>(() => remote.ExecuteAsync(local, broker, GitRepositoryOperationKind.PullRequest, commit, default));
            Assert.DoesNotContain("goblin/work-1", await Git(origin, "for-each-ref", "--format=%(refname)"));
            Assert.Null(await remote.ReconcileAsync(gitRepository, broker, GitRepositoryOperationKind.Publish, commit, default));
            var unavailable = new GitHubRepositoryRemote(github, Path.Combine(root, "missing-origin.git"));
            await Assert.ThrowsAsync<GitHubFailure>(() => unavailable.ReconcileAsync(gitRepository, broker, GitRepositoryOperationKind.Publish, commit, default));
            // A branch created after the absence check must invalidate the empty lease.
            await Git(origin, "update-ref", "refs/heads/goblin/work-1", initial);
            await Assert.ThrowsAsync<GitHubFailure>(() => remote.ExecuteAsync(gitRepository, broker, GitRepositoryOperationKind.Publish, commit, default));
            Assert.Equal(initial, await Git(origin, "rev-parse", "goblin/work-1"));
            await Git(origin, "update-ref", "-d", "refs/heads/goblin/work-1");
            await remote.ExecuteAsync(gitRepository, broker, GitRepositoryOperationKind.Publish, commit, default);
            Assert.Equal(initial, await Git(origin, "rev-parse", "main"));
            Assert.Equal(changed, await Git(origin, "rev-parse", "goblin/work-1"));
            Assert.False(File.Exists(Path.Combine(root, "hook-ran")));
            Assert.NotNull(await remote.ReconcileAsync(gitRepository, broker, GitRepositoryOperationKind.Publish, commit, default));
            string draftList = Path.Combine(profile, "active", "draft-list.json");
            const string draftUrl = "https://github.com/owner/repo/pull/2";
            await File.WriteAllTextAsync(draftList, $$$"""
                [{"html_url":"https://github.com/owner/repo/pull/1","state":"closed","draft":true,"head":{"sha":"{{{commit}}}"}},
                 {"html_url":"https://github.com/owner/repo/pull/1","state":"open","draft":true,"head":{"sha":"{{{initial}}}"}}]
                """);
            Assert.Null(await remote.ReconcileAsync(gitRepository, broker, GitRepositoryOperationKind.PullRequest, commit, default));
            string draft = $$$"""
                {"html_url":"{{{draftUrl}}}","state":"open","draft":true,"head":{"sha":"{{{commit}}}"}}
                """;
            await File.WriteAllTextAsync(Path.Combine(profile, "active", "draft-created.json"), draft);
            Assert.Equal(draftUrl, (await remote.ExecuteAsync(gitRepository, broker, GitRepositoryOperationKind.PullRequest, commit, default)).Url);
            await File.WriteAllTextAsync(draftList, "[" + draft + "]");
            Assert.Equal(draftUrl, (await remote.ReconcileAsync(gitRepository, broker, GitRepositoryOperationKind.PullRequest, commit, default))?.Url);
            // A resumed published attempt needs its confirmed remote head for the next lease.
            Directory.Delete(broker, true);
            await remote.PrepareAsync(gitRepository, broker, commit, default);
            await remote.InspectBundleAsync(gitRepository, broker, bundle, default);
            await remote.ExecuteAsync(gitRepository, broker, GitRepositoryOperationKind.Publish, commit, default);
            await Assert.ThrowsAsync<GitHubFailure>(() => remote.ExecuteAsync(gitRepository, broker, (GitRepositoryOperationKind)99, commit, default));
            await File.WriteAllBytesAsync(Path.Combine(sandbox, "data.bin"), [0, 7, 9, 0]);
            await Git(sandbox, "add", "data.bin");
            await Git(sandbox, "commit", "-m", "Add binary data");
            await Git(sandbox, "bundle", "create", bundle, "refs/heads/goblin/work-1");
            string latest = await remote.InspectBundleAsync(gitRepository, broker, bundle, default);
            string tree = await Git(sandbox, "rev-parse", "HEAD^{tree}");
            byte[] cumulative = await remote.FormatPatchAsync(broker, initial, latest, default);
            Assert.Contains("Subject: [PATCH] Goblin Work review", Encoding.UTF8.GetString(cumulative));
            Assert.Empty(await remote.FormatPatchAsync(broker, latest, latest, default));
            string patch = Path.Combine(root, "review.patch");
            await File.WriteAllBytesAsync(patch, cumulative);
            await Git(sandbox, "checkout", "--detach", initial);
            await Git(sandbox, "am", patch);
            Assert.Equal(tree, await Git(sandbox, "rev-parse", "HEAD^{tree}"));
            await Git(sandbox, "checkout", "goblin/work-1");
            await Git(sandbox, "checkout", "-b", "wrong-branch");
            await Git(sandbox, "bundle", "create", Path.Combine(root, "wrong.bundle"), "refs/heads/wrong-branch");
            await Assert.ThrowsAsync<GitHubFailure>(() => remote.InspectBundleAsync(gitRepository, broker, Path.Combine(root, "wrong.bundle"), default));
        }
        finally { Directory.Delete(root, true); }
    }

    private static async Task<string> Git(string directory, params string[] arguments)
    {
        var info = new ProcessStartInfo("git") { WorkingDirectory = directory, RedirectStandardOutput = true, RedirectStandardError = true };
        info.Environment[Env.GitConfigGlobal] = "/dev/null"; info.Environment[Env.GitConfigNosystem] = "1";
        foreach (string value in arguments) info.ArgumentList.Add(value);
        using Process process = Process.Start(info)!;
        Task<string> stdout = process.StandardOutput.ReadToEndAsync(), stderr = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync(); await stderr;
        Assert.Equal(0, process.ExitCode);
        return (await stdout).Trim();
    }
}
