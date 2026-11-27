using Microsoft.TeamFoundation.SourceControl.WebApi;
using Microsoft.VisualStudio.Services.Common;
using NSubstitute;
using VcsManager.AzureDevOps.Internal;

namespace VcsManager.AzureDevOps.Tests;

/// <summary>
/// Covers the SDK path of <see cref="AzureDevOpsApiClient"/> by substituting
/// <see cref="GitHttpClient"/>, whose operations are virtual.
/// </summary>
public sealed class AzureDevOpsSdkApiClientTests
{
    private const string Repository = "test-repository";
    private const string SourceCommit = "2222222222222222222222222222222222222222";

    [Theory]
    [InlineData(MergeMethod.Merge, GitPullRequestMergeStrategy.NoFastForward, false)]
    [InlineData(MergeMethod.Squash, GitPullRequestMergeStrategy.Squash, true)]
    [InlineData(MergeMethod.Rebase, GitPullRequestMergeStrategy.Rebase, false)]
    public async Task CompletePullRequest_SendsCompletionOptions(
        MergeMethod method,
        GitPullRequestMergeStrategy strategy,
        bool squash)
    {
        var (client, git) = CreateClient();
        GitPullRequest? sent = null;
        git.UpdatePullRequestAsync(
                Arg.Do<GitPullRequest>(value => sent = value),
                TestData.Project,
                Repository,
                7,
                Arg.Any<object>(),
                Arg.Any<CancellationToken>())
            .Returns(SdkPullRequest(PullRequestStatus.Completed));

        var result = await client.CompletePullRequestAsync(
            TestData.Project,
            Repository,
            7,
            SourceCommit,
            new MergePullRequestRequest
            {
                Method = method,
                DeleteSourceBranch = true,
                CommitTitle = "Title",
                CommitMessage = "Message",
            },
            CancellationToken.None);

        Assert.NotNull(sent);
        Assert.Equal(PullRequestStatus.Completed, sent.Status);
        Assert.Equal(SourceCommit, sent.LastMergeSourceCommit.CommitId);
        Assert.Equal(strategy, sent.CompletionOptions.MergeStrategy);
        Assert.Equal(squash, sent.CompletionOptions.SquashMerge);
        Assert.True(sent.CompletionOptions.DeleteSourceBranch);
        Assert.Equal("Title\n\nMessage", sent.CompletionOptions.MergeCommitMessage);
        Assert.Equal(PullRequestState.Merged, result.State);
        await git.DidNotReceiveWithAnyArgs().GetPullRequestAsync(
            default(string)!,
            default(string)!,
            default,
            default,
            default,
            default,
            default,
            default,
            default,
            default);
    }

    [Fact]
    public async Task CompletePullRequest_WhenResponseIsStillActive_ReReadsUntilCompleted()
    {
        var (client, git) = CreateClient();
        git.UpdatePullRequestAsync(
                Arg.Any<GitPullRequest>(),
                TestData.Project,
                Repository,
                7,
                Arg.Any<object>(),
                Arg.Any<CancellationToken>())
            .Returns(SdkPullRequest(PullRequestStatus.Active));
        git.GetPullRequestAsync(
                TestData.Project,
                Repository,
                7,
                Arg.Any<int?>(),
                Arg.Any<int?>(),
                Arg.Any<int?>(),
                Arg.Any<bool?>(),
                Arg.Any<bool?>(),
                Arg.Any<object>(),
                Arg.Any<CancellationToken>())
            .Returns(
                SdkPullRequest(PullRequestStatus.Active),
                SdkPullRequest(PullRequestStatus.Completed));

        var result = await client.CompletePullRequestAsync(
            TestData.Project,
            Repository,
            7,
            SourceCommit,
            new MergePullRequestRequest(),
            CancellationToken.None);

        Assert.Equal(PullRequestState.Merged, result.State);
        await git.ReceivedWithAnyArgs(2).GetPullRequestAsync(
            default(string)!,
            default(string)!,
            default,
            default,
            default,
            default,
            default,
            default,
            default,
            default);
    }

    [Fact]
    public async Task CompletePullRequest_WhenNeverCompleted_ReturnsLastReadAfterBoundedAttempts()
    {
        var (client, git) = CreateClient();
        git.UpdatePullRequestAsync(
                Arg.Any<GitPullRequest>(),
                TestData.Project,
                Repository,
                7,
                Arg.Any<object>(),
                Arg.Any<CancellationToken>())
            .Returns(SdkPullRequest(PullRequestStatus.Active));
        git.GetPullRequestAsync(
                TestData.Project,
                Repository,
                7,
                Arg.Any<int?>(),
                Arg.Any<int?>(),
                Arg.Any<int?>(),
                Arg.Any<bool?>(),
                Arg.Any<bool?>(),
                Arg.Any<object>(),
                Arg.Any<CancellationToken>())
            .Returns(SdkPullRequest(PullRequestStatus.Active));

        var result = await client.CompletePullRequestAsync(
            TestData.Project,
            Repository,
            7,
            SourceCommit,
            new MergePullRequestRequest(),
            CancellationToken.None);

        Assert.Equal(PullRequestState.Open, result.State);
        await git.ReceivedWithAnyArgs(5).GetPullRequestAsync(
            default(string)!,
            default(string)!,
            default,
            default,
            default,
            default,
            default,
            default,
            default,
            default);
    }

    [Fact]
    public async Task AbandonPullRequest_SendsAbandonedStatus()
    {
        var (client, git) = CreateClient();
        GitPullRequest? sent = null;
        git.UpdatePullRequestAsync(
                Arg.Do<GitPullRequest>(value => sent = value),
                TestData.Project,
                Repository,
                7,
                Arg.Any<object>(),
                Arg.Any<CancellationToken>())
            .Returns(SdkPullRequest(PullRequestStatus.Abandoned));

        var result = await client.AbandonPullRequestAsync(
            TestData.Project,
            Repository,
            7,
            CancellationToken.None);

        Assert.NotNull(sent);
        Assert.Equal(PullRequestStatus.Abandoned, sent.Status);
        Assert.Null(sent.CompletionOptions);
        Assert.Equal(PullRequestState.Closed, result.State);
    }

    [Fact]
    public async Task ListPullRequests_RequestsOneExtraItemAndSkipsPreviousPages()
    {
        var (client, git) = CreateClient();
        int? skip = null;
        int? top = null;
        git.GetPullRequestsAsync(
                TestData.Project,
                Repository,
                Arg.Any<GitPullRequestSearchCriteria>(),
                Arg.Any<int?>(),
                Arg.Do<int?>(value => skip = value),
                Arg.Do<int?>(value => top = value),
                Arg.Any<object>(),
                Arg.Any<CancellationToken>())
            .Returns(
            [
                SdkPullRequest(PullRequestStatus.Active, 1),
                SdkPullRequest(PullRequestStatus.Active, 2),
                SdkPullRequest(PullRequestStatus.Active, 3),
            ]);

        var page = await client.ListPullRequestsAsync(
            TestData.Project,
            Repository,
            new PullRequestQuery(),
            new PaginationOptions { Page = 3, PageSize = 2 },
            CancellationToken.None);

        Assert.Equal(4, skip);
        Assert.Equal(3, top);
        Assert.Equal(2, page.Items.Count);
        Assert.True(page.HasNextPage);
        Assert.Null(page.TotalCount);
    }

    [Fact]
    public async Task ListPullRequests_OnLastPage_HasNoNextPage()
    {
        var (client, git) = CreateClient();
        git.GetPullRequestsAsync(
                TestData.Project,
                Repository,
                Arg.Any<GitPullRequestSearchCriteria>(),
                Arg.Any<int?>(),
                Arg.Any<int?>(),
                Arg.Any<int?>(),
                Arg.Any<object>(),
                Arg.Any<CancellationToken>())
            .Returns([SdkPullRequest(PullRequestStatus.Active, 1)]);

        var page = await client.ListPullRequestsAsync(
            TestData.Project,
            Repository,
            new PullRequestQuery(),
            new PaginationOptions { PageSize = 2 },
            CancellationToken.None);

        Assert.Single(page.Items);
        Assert.False(page.HasNextPage);
    }

    [Theory]
    [InlineData(null, PullRequestStatus.All)]
    [InlineData(PullRequestState.Open, PullRequestStatus.Active)]
    [InlineData(PullRequestState.Draft, PullRequestStatus.Active)]
    [InlineData(PullRequestState.Closed, PullRequestStatus.Abandoned)]
    [InlineData(PullRequestState.Merged, PullRequestStatus.Completed)]
    public async Task ListPullRequests_MapsStateAndBranchesToSearchCriteria(
        PullRequestState? state,
        PullRequestStatus expected)
    {
        var (client, git) = CreateClient();
        GitPullRequestSearchCriteria? criteria = null;
        git.GetPullRequestsAsync(
                TestData.Project,
                Repository,
                Arg.Do<GitPullRequestSearchCriteria>(value => criteria = value),
                Arg.Any<int?>(),
                Arg.Any<int?>(),
                Arg.Any<int?>(),
                Arg.Any<object>(),
                Arg.Any<CancellationToken>())
            .Returns([]);

        await client.ListPullRequestsAsync(
            TestData.Project,
            Repository,
            new PullRequestQuery
            {
                State = state,
                SourceBranch = "feature",
                TargetBranch = "refs/heads/main",
            },
            new PaginationOptions(),
            CancellationToken.None);

        Assert.NotNull(criteria);
        Assert.Equal(expected, criteria.Status);
        Assert.Equal("refs/heads/feature", criteria.SourceRefName);
        Assert.Equal("refs/heads/main", criteria.TargetRefName);
    }

    private static (AzureDevOpsApiClient Client, GitHttpClient Git) CreateClient()
    {
        var options = new AzureDevOpsOptions
        {
            OrganizationUrl = $"https://dev.azure.com/{TestData.Organization}",
            PersonalAccessToken = "test-token",
        };

        VssCredentials credentials = new VssBasicCredential(string.Empty, options.PersonalAccessToken);
        var git = Substitute.For<GitHttpClient>(options.CreateOrganizationUri(), credentials);

        var client = new AzureDevOpsApiClient(
            options,
            git,
            new HttpClient { BaseAddress = options.CreateOrganizationUri() },
            completionPollDelay: TimeSpan.Zero);

        return (client, git);
    }

    private static GitPullRequest SdkPullRequest(PullRequestStatus status, int id = 7)
    {
        return new GitPullRequest
        {
            PullRequestId = id,
            Title = "Test pull request",
            Status = status,
            SourceRefName = "refs/heads/feature",
            TargetRefName = "refs/heads/main",
            LastMergeSourceCommit = new GitCommitRef { CommitId = SourceCommit },
        };
    }
}
