using System.Net;
using Octokit;
using Octokit.Internal;
using VcsManager.GitHub.Internal;

namespace VcsManager.GitHub.Tests;

public sealed class OctokitGitHubApiClientHttpTests
{
    private const string RepositoryJson = """
        {
          "id": 1,
          "name": "repo",
          "full_name": "owner/repo",
          "owner": { "login": "owner" },
          "html_url": "https://github.test/owner/repo",
          "private": true,
          "visibility": "private",
          "default_branch": "main"
        }
        """;

    [Fact]
    public async Task ListRepositories_WithoutOwner_RequestsAuthenticatedUserRepositories()
    {
        var http = new OctokitTestHttpClient(_ => OctokitTestHttpClient.Json("[]"));
        await using var client = OctokitTestHttpClient.CreateClient(http);

        await client.ListRepositoriesAsync(
            null,
            new RepositoryQuery { Visibility = VcsVisibility.Private },
            new PaginationOptions { Page = 2, PageSize = 40 },
            CancellationToken.None);

        var request = Assert.Single(http.Requests);
        Assert.Equal("/api/v3/user/repos", OctokitTestHttpClient.PathOf(request));
        Assert.Equal("2", OctokitTestHttpClient.QueryOf(request)["page"]);
        Assert.Equal("40", OctokitTestHttpClient.QueryOf(request)["per_page"]);
        Assert.Equal("owner,collaborator,organization_member", OctokitTestHttpClient.QueryOf(request)["affiliation"]);
        Assert.Equal("private", OctokitTestHttpClient.QueryOf(request)["visibility"]);
        Assert.False(OctokitTestHttpClient.QueryOf(request).ContainsKey("type"));
    }

    [Fact]
    public async Task ListRepositories_WithOwner_RequestsOrganizationRepositories()
    {
        var http = new OctokitTestHttpClient(_ => OctokitTestHttpClient.Json($"[{RepositoryJson}]"));
        await using var client = OctokitTestHttpClient.CreateClient(http);

        var page = await client.ListRepositoriesAsync(
            "my-org",
            new RepositoryQuery { Visibility = VcsVisibility.Public },
            new PaginationOptions(),
            CancellationToken.None);

        var request = Assert.Single(http.Requests);
        Assert.Equal("/api/v3/orgs/my-org/repos", OctokitTestHttpClient.PathOf(request));
        Assert.Equal("public", OctokitTestHttpClient.QueryOf(request)["type"]);
        Assert.Equal("1", OctokitTestHttpClient.QueryOf(request)["page"]);
        Assert.Equal("30", OctokitTestHttpClient.QueryOf(request)["per_page"]);
        Assert.False(OctokitTestHttpClient.QueryOf(request).ContainsKey("affiliation"));
        Assert.Equal("owner/repo", Assert.Single(page.Items).FullName);
    }

    [Theory]
    [InlineData("<https://github.test/api/v3/user/repos?page=2>; rel=\"next\", <https://github.test/api/v3/user/repos?page=5>; rel=\"last\"", true)]
    [InlineData("<https://github.test/api/v3/user/repos?page=1>; rel=\"prev\", <https://github.test/api/v3/user/repos?page=1>; rel=\"first\"", false)]
    [InlineData(null, false)]
    public async Task ListRepositories_ReadsNextPageFromLinkHeader(string? link, bool expectedHasNextPage)
    {
        var headers = link is null ? [] : new[] { ("Link", link) };
        var http = new OctokitTestHttpClient(
            _ => OctokitTestHttpClient.Json("[]", HttpStatusCode.OK, headers));
        await using var client = OctokitTestHttpClient.CreateClient(http);

        var page = await client.ListRepositoriesAsync(
            null,
            new RepositoryQuery(),
            new PaginationOptions(),
            CancellationToken.None);

        Assert.Equal(expectedHasNextPage, page.HasNextPage);
    }

    [Theory]
    [InlineData(null, "all")]
    [InlineData(PullRequestState.Open, "open")]
    [InlineData(PullRequestState.Draft, "open")]
    [InlineData(PullRequestState.Closed, "closed")]
    [InlineData(PullRequestState.Merged, "closed")]
    public async Task ListPullRequests_MapsStateAndTargetBranchParameters(
        PullRequestState? state,
        string expectedState)
    {
        var http = new OctokitTestHttpClient(_ => OctokitTestHttpClient.Json("[]"));
        await using var client = OctokitTestHttpClient.CreateClient(http);

        await client.ListPullRequestsAsync(
            "owner",
            "repo",
            new PullRequestQuery { State = state, TargetBranch = "release" },
            new PaginationOptions { Page = 3, PageSize = 10 },
            CancellationToken.None);

        var request = Assert.Single(http.Requests);
        Assert.Equal("/api/v3/repos/owner/repo/pulls", OctokitTestHttpClient.PathOf(request));
        Assert.Equal(expectedState, OctokitTestHttpClient.QueryOf(request)["state"]);
        Assert.Equal("release", OctokitTestHttpClient.QueryOf(request)["base"]);
        Assert.Equal("3", OctokitTestHttpClient.QueryOf(request)["page"]);
        Assert.Equal("10", OctokitTestHttpClient.QueryOf(request)["per_page"]);
    }

    [Fact]
    public async Task ListPullRequests_MapsOpenDraftClosedAndMergedStates()
    {
        var http = new OctokitTestHttpClient(_ => OctokitTestHttpClient.Json($"[{string.Join(",",
            PullRequestJson(1, "open", draft: false),
            PullRequestJson(2, "open", draft: true),
            PullRequestJson(3, "closed", draft: false),
            PullRequestJson(4, "closed", draft: false, mergedAt: "2026-01-02T03:04:05Z"))}]"));
        await using var client = OctokitTestHttpClient.CreateClient(http);

        var page = await client.ListPullRequestsAsync(
            "owner",
            "repo",
            new PullRequestQuery(),
            new PaginationOptions(),
            CancellationToken.None);

        Assert.Equal(
            [PullRequestState.Open, PullRequestState.Draft, PullRequestState.Closed, PullRequestState.Merged],
            page.Items.Select(item => item.State));
        Assert.All(page.Items, item => Assert.Equal("alice", item.Author));
        Assert.All(page.Items, item => Assert.False(item.SourceBranchIsFromFork));
    }

    [Fact]
    public async Task CreateRepository_WithoutOwner_CreatesForAuthenticatedUser()
    {
        var http = CreateRepositoryHttp("me");
        await using var client = OctokitTestHttpClient.CreateClient(http);

        await client.CreateRepositoryAsync(
            null,
            new CreateRepositoryRequest { Name = "repo" },
            CancellationToken.None);

        var request = Assert.Single(http.Requests);
        Assert.Equal("/api/v3/user/repos", OctokitTestHttpClient.PathOf(request));
    }

    [Theory]
    [InlineData("me")]
    [InlineData("ME")]
    public async Task CreateRepository_WithAuthenticatedUserAsOwner_UsesUserEndpoint(string owner)
    {
        var http = CreateRepositoryHttp("me");
        await using var client = OctokitTestHttpClient.CreateClient(http);

        await client.CreateRepositoryAsync(
            owner,
            new CreateRepositoryRequest { Name = "repo" },
            CancellationToken.None);

        Assert.Equal(
            ["/api/v3/user", "/api/v3/user/repos"],
            http.Requests.Select(OctokitTestHttpClient.PathOf));
    }

    [Fact]
    public async Task CreateRepository_WithOtherOwner_UsesOrganizationEndpoint()
    {
        var http = CreateRepositoryHttp("me");
        await using var client = OctokitTestHttpClient.CreateClient(http);

        await client.CreateRepositoryAsync(
            "my-org",
            new CreateRepositoryRequest { Name = "repo" },
            CancellationToken.None);

        Assert.Equal(
            ["/api/v3/user", "/api/v3/orgs/my-org/repos"],
            http.Requests.Select(OctokitTestHttpClient.PathOf));
    }

    [Fact]
    public async Task DeleteBranch_SendsDeleteToBranchReference()
    {
        var http = new OctokitTestHttpClient(_ => OctokitTestHttpClient.Json(string.Empty, HttpStatusCode.NoContent));
        await using var client = OctokitTestHttpClient.CreateClient(http);

        await client.DeleteBranchAsync("owner", "repo", "feature", CancellationToken.None);

        var request = Assert.Single(http.Requests);
        Assert.Equal(HttpMethod.Delete, request.Method);
        Assert.Equal("/api/v3/repos/owner/repo/git/refs/heads/feature", OctokitTestHttpClient.PathOf(request));
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, "{\"message\":\"Not Found\"}", true)]
    [InlineData(HttpStatusCode.UnprocessableEntity, "{\"message\":\"Reference does not exist\"}", true)]
    [InlineData(HttpStatusCode.UnprocessableEntity, "{\"message\":\"Validation Failed\"}", false)]
    [InlineData(HttpStatusCode.Forbidden, "{\"message\":\"Resource not accessible by personal access token\"}", false)]
    public async Task DeleteBranch_ClassifiesMissingReferenceFromRealOctokitErrors(
        HttpStatusCode status,
        string body,
        bool expectedMissing)
    {
        var http = new OctokitTestHttpClient(_ => OctokitTestHttpClient.Json(body, status));
        await using var client = OctokitTestHttpClient.CreateClient(http);

        var exception = await Assert.ThrowsAnyAsync<Octokit.ApiException>(
            () => client.DeleteBranchAsync("owner", "repo", "feature", CancellationToken.None));

        Assert.Equal(expectedMissing, GitHubExceptionMapper.IsMissingReference(exception));
    }

    [Fact]
    public async Task GetRepository_WhenCallerCancels_ReleasesCallerWithoutWaitingForOctokit()
    {
        var pending = new TaskCompletionSource<IResponse>();
        var http = new OctokitTestHttpClient(_ => pending.Task);
        await using var client = OctokitTestHttpClient.CreateClient(http);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));

        var call = client.GetRepositoryAsync("owner", "repo", cancellation.Token);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => call.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.False(pending.Task.IsCompleted);
    }

    [Fact]
    public async Task DisposeAsync_OnClientCreatedFromOptions_CanBeCalledTwice()
    {
        var client = new OctokitGitHubApiClient(new GitHubOptions { Token = "test-token" });

        await client.DisposeAsync();
        await client.DisposeAsync();
    }

    private static OctokitTestHttpClient CreateRepositoryHttp(string currentUser)
    {
        return new OctokitTestHttpClient(request => OctokitTestHttpClient.PathOf(request) == "/api/v3/user"
            ? OctokitTestHttpClient.Json($"{{\"login\":\"{currentUser}\"}}")
            : OctokitTestHttpClient.Json(RepositoryJson, HttpStatusCode.Created));
    }

    private static string PullRequestJson(int number, string state, bool draft, string? mergedAt = null)
    {
        var merged = mergedAt is null ? "null" : $"\"{mergedAt}\"";
        return $$"""
            {
              "id": {{number}},
              "number": {{number}},
              "title": "PR {{number}}",
              "state": "{{state}}",
              "draft": {{draft.ToString().ToLowerInvariant()}},
              "merged_at": {{merged}},
              "user": { "login": "alice" },
              "html_url": "https://github.test/owner/repo/pull/{{number}}",
              "head": { "ref": "feature", "repo": { "full_name": "owner/repo", "fork": false } },
              "base": { "ref": "main", "repo": { "full_name": "owner/repo", "fork": false } }
            }
            """;
    }
}
