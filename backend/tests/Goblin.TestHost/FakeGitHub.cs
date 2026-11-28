using System;
using System.Collections.Concurrent;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Goblin.Contracts.Runtime;
using Goblin.Core.Work;

internal sealed class FakeGitHub : IGitRepositoryRemote
{
    internal const string Commit = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    private readonly ConcurrentDictionary<string, ConcurrentQueue<string>> _calls = new();

    public string[] Operations(long workId) =>
        _calls.TryGetValue(GitRepositoryGrant.WorkBranch(workId), out ConcurrentQueue<string>? calls) ? [.. calls] : [];

    private void Record(GitRepositoryChange repository, string action) =>
        _calls.GetOrAdd(repository.Grant!.Branch, _ => new()).Enqueue(action);

    public Task PrepareAsync(GitRepositoryChange repository, string directory, string? publishedCommit, CancellationToken token)
    {
        Directory.CreateDirectory(directory);
        return Task.CompletedTask;
    }

    public Task<string> InspectBundleAsync(GitRepositoryChange repository, string directory, string bundle, CancellationToken token)
    {
        Record(repository, "inspect-local-bundle");
        return Task.FromResult(Commit);
    }

    public Task<string> ResolveBaseAsync(GitRepositoryChange repository, string directory, CancellationToken token) =>
        Task.FromResult(Commit);

    public Task<byte[]> FormatPatchAsync(string directory, string baseCommit, string checkpoint, CancellationToken token) =>
        Task.FromResult(Array.Empty<byte>());

    public Task<GitRepositoryOperationResult> ExecuteAsync(GitRepositoryChange repository, string directory,
        GitRepositoryOperationKind operation, string commit, CancellationToken token)
    {
        Record(repository, operation.WireValue());
        return Task.FromResult(new GitRepositoryOperationResult(commit, Url(repository, operation)));
    }

    public Task<GitRepositoryOperationResult?> ReconcileAsync(GitRepositoryChange repository, string directory,
        GitRepositoryOperationKind operation, string commit, CancellationToken token) =>
        Task.FromResult<GitRepositoryOperationResult?>(new(commit, Url(repository, operation)));

    private static string Url(GitRepositoryChange repository, GitRepositoryOperationKind operation) =>
        "https://github.com/" + repository.GitRepository + (operation == GitRepositoryOperationKind.PullRequest
            ? "/pull/1" : "/tree/" + repository.Grant!.Branch);
}
