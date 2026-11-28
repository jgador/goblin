using System;
using Goblin.Application.Work;
using Goblin.Contracts.Runtime;
using Goblin.Core.Work;
using Xunit;

namespace Goblin.Application.Tests;

public sealed class GitRepositoryIntentTests
{
    [Fact]
    public void DefaultCommitIdentityUsesConnectedAccountWithoutReadingPrivateEmail()
    {
        GitRepositoryChange repository = WorkStore.RequestedGitRepository("owner/repo", new("generation", "42", "connected-user"));
        Assert.Equal("connected-user", repository.GitAuthorName);
        Assert.Equal("42+connected-user@users.noreply.github.com", repository.GitAuthorEmail);
        repository = WorkStore.RequestedGitRepository("owner/repo", new("generation", "42", "connected-user"), new("owner/repo", "Reviewer", "reviewer@example.test"));
        Assert.Equal("Reviewer", repository.GitAuthorName);
        Assert.Equal("reviewer@example.test", repository.GitAuthorEmail);
    }
    [Fact]
    public void ShortNamesKeepAllCandidatesIncludingDisabledGitRepositories()
    {
        var work = new WorkItem(1, "Fix goblin", DateTimeOffset.UtcNow, "Test work");
        Assert.Equal(new[] { "owner/goblin" }, GitRepositoryReferences.Find(work.Snapshot(), ["owner/goblin"]));
        Assert.Equal(new[] { "other/goblin", "owner/goblin" }, GitRepositoryReferences.Find(work.Snapshot(), ["owner/goblin", "other/goblin"]));
    }

    [Fact]
    public void BaseBranchNamesAreNotMistakenForGitRepositories()
    {
        var work = new WorkItem(1, "Fix owner/repo and use release/next as the base", DateTimeOffset.UtcNow, "Test work");
        Assert.Equal(new[] { "owner/repo" }, GitRepositoryReferences.Find(work.Snapshot(), ["owner/repo", "someone/next"]));
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData(GitAuthorizationSource.PreviousRun, false)]
    public void PreviousScopeUsesOnlyConfirmedAuthority(GitAuthorizationSource? source, bool proposedPush)
    {
        var prior = new GitRepositoryChange("owner/repo", "Goblin", "reviewer@example.test", new()
        {
            BaseBranch = "develop",
            AllowPush = proposedPush,
            AllowPullRequest = proposedPush,
            AuthorizationSource = source
        });
        Assert.Equal(new GitDeliveryIntent("develop"), WorkStore.DeliveryFor(null, prior, "owner/repo"));
        Assert.Equal(new GitDeliveryIntent("develop", true, true), WorkStore.DeliveryFor(new(Push: true, OpenPullRequest: true), prior, "owner/repo"));
        Assert.Equal(new GitDeliveryIntent(), WorkStore.DeliveryFor(null, prior, "other/repo"));
    }
}
