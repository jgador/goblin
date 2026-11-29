using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using Goblin.Contracts.Runtime;
using Goblin.Core.Work;
using Goblin.Execution;
using Xunit;
using Env = Goblin.Contracts.Configuration.EnvironmentVariables;

namespace Goblin.Application.Tests;

public sealed class WorkspaceContinuationTests
{
    [Fact]
    public async Task RetainedRunDiagnosticsUseOnlySafeFieldsAndRejectLinkedFiles()
    {
        string? repository = Environment.CurrentDirectory;
        while (repository is not null && !Directory.Exists(Path.Combine(repository, ".git")))
            repository = Path.GetDirectoryName(repository);
        Assert.NotNull(repository);
        string root = Path.Combine(repository, ".artifacts", "workspace-diagnostics", Guid.NewGuid().ToString("N"));
        string state = Path.Combine(root, ".goblin");
        Directory.CreateDirectory(state);
        try
        {
            string previous = SandboxWorker.ClaimPrefix(state, 1, 1);
            var published = new WorkspaceRunJournal(previous, 1, 1);
            await published.RecordAsync(WorkspaceRunEventKind.TurnClaimed);
            await published.EnterAsync(WorkspaceRunStage.PublishBranch);
            await published.RecordAsync(WorkspaceRunEventKind.BranchPublished);
            await published.EnterAsync(WorkspaceRunStage.CreateDraftPullRequest);

            var replacement = new WorkspaceRunJournal(SandboxWorker.ClaimPrefix(state, 2, 1), 1, 2);
            await replacement.RecordAsync(WorkspaceRunEventKind.TurnClaimed);
            await replacement.EnterAsync(WorkspaceRunStage.VerifyLocalCheckpoint);
            await replacement.FinishAsync(ObservationKind.Result, null);
            File.CreateSymbolicLink(SandboxWorker.ClaimPrefix(state, 3, 1) + ".diagnostics.json", previous + ".diagnostics.json");
            WorkspaceRunDiagnostic first = Assert.Single(WorkspaceRunDiagnostics.Read(root, 1, 1));
            Assert.Equal(WorkspaceRunStage.CreateDraftPullRequest, first.Phases[^1].Stage);
            Assert.Equal(WorkspaceRunEventKind.BranchPublished, first.Events[^1].Kind);
            Assert.Null(first.FinishedAt);
            Assert.Null(first.Outcome);
            WorkspaceRunDiagnostic next = Assert.Single(WorkspaceRunDiagnostics.Read(root, 2, 1));
            Assert.Equal(2, next.Allocation);
            Assert.Equal(ObservationKind.Result, next.Outcome);
            Assert.Empty(WorkspaceRunDiagnostics.Read(root, 3, 1));
            Assert.Throws<IOException>(() => WorkspaceFiles.Read(root, ".goblin/attempt-1-turn-1.diagnostics.json"));
            Directory.Delete(state, true);
            Assert.Empty(WorkspaceRunDiagnostics.Read(root, 1, 1));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task FreshAttemptPreservesUnpublishedCommitsIndexDirtyAndIgnoredFiles()
    {
        string root = Path.Combine(Path.GetTempPath(), "goblin-continuation-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            async Task<string> Git(params string[] args)
            {
                var info = new ProcessStartInfo("git") { WorkingDirectory = root, RedirectStandardOutput = true, RedirectStandardError = true };
                foreach (string arg in args) info.ArgumentList.Add(arg);
                using Process process = Process.Start(info)!;
                Task<string> output = process.StandardOutput.ReadToEndAsync(), error = process.StandardError.ReadToEndAsync();
                await process.WaitForExitAsync(); Assert.Equal(0, process.ExitCode); await error; return (await output).Trim();
            }
            await Git("init", "--quiet"); await Git("config", "user.name", "Goblin"); await Git("config", "user.email", "goblin@example.test");
            await Git("remote", "add", "origin", "https://github.com/owner/repo.git");
            await File.WriteAllTextAsync(Path.Combine(root, "tracked.txt"), "original\n");
            await File.WriteAllTextAsync(Path.Combine(root, ".gitignore"), "output.log\n");
            await Git("add", "."); await Git("commit", "--quiet", "-m", "baseline");
            await Git("checkout", "-b", "goblin/work-1");
            await File.WriteAllTextAsync(Path.Combine(root, "local.txt"), "unpublished commit\n");
            await Git("add", "local.txt"); await Git("commit", "--quiet", "-m", "unpublished");
            string head = await Git("rev-parse", "HEAD");
            await File.WriteAllTextAsync(Path.Combine(root, "tracked.txt"), "staged edit\n"); await Git("add", "tracked.txt");
            await File.AppendAllTextAsync(Path.Combine(root, "tracked.txt"), "unstaged edit\n");
            await File.WriteAllTextAsync(Path.Combine(root, "untracked.txt"), "unfinished\n");
            await File.WriteAllTextAsync(Path.Combine(root, "output.log"), "ignored output\n");
            string status = await Git("status", "--porcelain"), staged = await Git("diff", "--cached"), dirty = await Git("diff");
            var gitRepository = new GitRepositoryChange("owner/repo", "Goblin", "goblin@example.test",
                new()
                {
                    ConnectionId = 1,
                    Generation = "generation",
                    AccountId = "account",
                    Login = "owner",
                    GitRepositoryId = 1,
                    BaseBranch = "main",
                    Branch = "goblin/work-1",
                    AttemptId = 2
                });
            await SandboxWorker.PrepareCheckoutAsync(root, new Dictionary<string, string>
            { [Env.Path] = Environment.GetEnvironmentVariable(Env.Path)!, [Env.GitConfigGlobal] = "/dev/null" }, gitRepository);
            Assert.Equal("goblin/work-1", await Git("branch", "--show-current"));
            Assert.Equal(head, await Git("rev-parse", "HEAD"));
            Assert.Equal(status, await Git("status", "--porcelain"));
            Assert.Equal(staged, await Git("diff", "--cached")); Assert.Equal(dirty, await Git("diff"));
            Assert.Equal("ignored output\n", await File.ReadAllTextAsync(Path.Combine(root, "output.log")));
            var attributed = new GitRepositoryChange("owner/repo", "connected-user", "42+connected-user@users.noreply.github.com", gitRepository.Grant)
            {
                RequestedBy = "slack:T123/U456"
            };
            await SandboxWorker.PrepareCheckoutAsync(root, GitRepositoryProcess.CreateEnvironment(root), attributed);
            await Git("add", "--all");
            await Git("commit", "-m", SandboxWorker.CommitMessage(1, attributed));
            Assert.Equal("connected-user", await Git("log", "-1", "--format=%an"));
            Assert.Equal("42+connected-user@users.noreply.github.com", await Git("log", "-1", "--format=%ae"));
            Assert.Contains("Requested-by: slack:T123/U456", await Git("log", "-1", "--format=%B"));
            Assert.DoesNotContain("Co-authored-by:", await Git("log", "-1", "--format=%B"));
            string first = SandboxWorker.ClaimPrefix(root, 1, 1), next = SandboxWorker.ClaimPrefix(root, 2, 1);
            using (File.Open(first + ".claimed", FileMode.CreateNew)) { }
            using (File.Open(next + ".claimed", FileMode.CreateNew)) { }
            Assert.Throws<IOException>(() => File.Open(next + ".claimed", FileMode.CreateNew));
        }
        finally { Directory.Delete(root, true); }
    }
}
