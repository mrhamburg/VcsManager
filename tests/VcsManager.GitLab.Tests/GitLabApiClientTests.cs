using System.Net;
using System.Text;
using System.Text.Json;
using VcsManager.GitLab.Internal;

namespace VcsManager.GitLab.Tests;

public sealed class GitLabApiClientTests
{
    [Fact]
    public async Task GetProject_EncodesNestedNamespaceAndSendsToken()
    {
        var handler = new RecordingHandler(_ => JsonResponse("""
            {
              "id": 42,
              "name": "Project",
              "path": "project",
              "path_with_namespace": "group/subgroup/project",
              "web_url": "https://gitlab.test/group/subgroup/project",
              "visibility": "private"
            }
            """));
        await using var client = CreateClient(handler);

        var project = await client.GetProjectAsync("group/subgroup/project", CancellationToken.None);

        Assert.Equal(42, project.Id);
        Assert.Equal("group", project.Owner);
        Assert.Equal("subgroup", project.Project);
        Assert.Equal("group/subgroup/project", project.PathWithNamespace);
        Assert.Equal("test-token", handler.LastRequest?.Headers.GetValues("PRIVATE-TOKEN").Single());
        Assert.Equal(
            "/api/v4/projects/group%2Fsubgroup%2Fproject",
            handler.LastRequest?.RequestUri?.AbsolutePath);
    }

    [Fact]
    public async Task GetProject_FollowsSameOriginRedirectAndMapsDeletion()
    {
        var handler = new RecordingHandler(request =>
            request.RequestUri!.AbsolutePath.Contains("%2F", StringComparison.Ordinal)
                ? RedirectResponse(
                    HttpStatusCode.MovedPermanently,
                    "https://gitlab.test/api/v4/projects/42")
                : JsonResponse("""
                    {
                      "id": 42,
                      "name": "Project",
                      "path": "project",
                      "path_with_namespace": "group/project",
                      "web_url": "https://gitlab.test/group/project",
                      "visibility": "private",
                      "marked_for_deletion_at": "2026-10-26"
                    }
                    """));
        await using var client = CreateClient(handler);

        var project = await client.GetProjectAsync("group/project", CancellationToken.None);

        Assert.True(project.IsDeleted);
        Assert.Equal(42, project.Id);
        Assert.Equal("group/project", project.PathWithNamespace);
        Assert.Equal(2, handler.Requests.Count);
        Assert.Equal(
            "test-token",
            handler.Requests[1].Headers.GetValues("PRIVATE-TOKEN").Single());
    }

    [Fact]
    public async Task GetProject_DoesNotFollowCrossOriginRedirect()
    {
        var handler = new RecordingHandler(_ => RedirectResponse(
            HttpStatusCode.MovedPermanently,
            "https://other.test/api/v4/projects/42"));
        await using var client = CreateClient(handler);

        var exception = await Assert.ThrowsAsync<GitLabApiException>(
            () => client.GetProjectAsync("group/project", CancellationToken.None));

        Assert.Equal(HttpStatusCode.MovedPermanently, exception.StatusCode);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task ListProjects_ForwardsPaginationFiltersAndReadsHeaders()
    {
        var handler = new RecordingHandler(_ => JsonResponse(
            """
            [
              {
                "id": 1,
                "name": "Alpha",
                "path": "alpha",
                "path_with_namespace": "group/alpha",
                "web_url": "https://gitlab.test/group/alpha",
                "visibility": "public",
                "archived": false
              }
            ]
            """,
            ("X-Total", "6"),
            ("X-Next-Page", "2")));
        await using var client = CreateClient(handler);

        var page = await client.ListProjectsAsync(
            "group",
            new RepositoryQuery
            {
                Visibility = VcsVisibility.Public,
                NameContains = "alpha",
            },
            new PaginationOptions { Page = 1, PageSize = 5 },
            CancellationToken.None);

        Assert.Single(page.Items);
        Assert.Equal(6, page.TotalCount);
        Assert.True(page.HasNextPage);

        var uri = handler.LastRequest!.RequestUri!;
        var query = ParseQuery(uri);
        Assert.Equal("/api/v4/groups/group/projects", uri.AbsolutePath);
        Assert.Equal("1", query["page"]);
        Assert.Equal("5", query["per_page"]);
        Assert.Equal("true", query["include_subgroups"]);
        Assert.Equal("false", query["archived"]);
        Assert.Equal("public", query["visibility"]);
        Assert.Equal("alpha", query["search"]);
    }

    [Fact]
    public async Task CreateProject_WithNumericNamespace_SendsNamespaceId()
    {
        string? body = null;
        var handler = new RecordingHandler(request =>
        {
            body = request.Content is null
                ? null
                : new StreamReader(request.Content.ReadAsStream()).ReadToEnd();

            return JsonResponse("""
                {
                  "id": 9,
                  "name": "Project",
                  "path": "project",
                  "path_with_namespace": "123/project",
                  "web_url": "https://gitlab.test/123/project",
                  "visibility": "private"
                }
                """);
        });
        await using var client = CreateClient(handler);

        await client.CreateProjectAsync(
            "123",
            new CreateRepositoryRequest
            {
                Name = "project",
                Description = "Description",
                Visibility = VcsVisibility.Internal,
                InitializeWithReadme = true,
                DefaultBranch = "main",
            },
            CancellationToken.None);

        Assert.NotNull(body);
        using var json = JsonDocument.Parse(body);
        var root = json.RootElement;
        Assert.Equal("project", root.GetProperty("name").GetString());
        Assert.Equal(123, root.GetProperty("namespace_id").GetInt64());
        Assert.Equal("internal", root.GetProperty("visibility").GetString());
        Assert.True(root.GetProperty("initialize_with_readme").GetBoolean());
        Assert.Equal("main", root.GetProperty("default_branch").GetString());
    }


    [Fact]
    public async Task SeedProject_CreatesOneCommitAndSetsDefaultBranch()
    {
        string? commitBody = null;
        string? updateBody = null;
        var handler = new RecordingHandler(request =>
        {
            var path = request.RequestUri!.AbsolutePath;

            if (request.Method == HttpMethod.Get &&
                path == "/api/v4/projects/group%2Fproject")
            {
                return JsonResponse("""
                    {
                      "id": 42,
                      "name": "project",
                      "path": "project",
                      "path_with_namespace": "group/project",
                      "web_url": "https://gitlab.test/group/project",
                      "visibility": "private",
                      "empty_repo": true,
                      "default_branch": null
                    }
                    """);
            }

            if (request.Method == HttpMethod.Post &&
                path == "/api/v4/projects/group%2Fproject/repository/commits")
            {
                commitBody = new StreamReader(request.Content!.ReadAsStream()).ReadToEnd();
                return JsonResponse("""{ "id": "abc" }""");
            }

            if (request.Method == HttpMethod.Put &&
                path == "/api/v4/projects/group%2Fproject")
            {
                updateBody = new StreamReader(request.Content!.ReadAsStream()).ReadToEnd();
                return JsonResponse("""
                    {
                      "id": 42,
                      "name": "project",
                      "path": "project",
                      "path_with_namespace": "group/project",
                      "web_url": "https://gitlab.test/group/project",
                      "visibility": "private",
                      "default_branch": "seeded"
                    }
                    """);
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });
        await using var client = CreateClient(handler);

        await client.SeedProjectAsync(
            "group/project",
            new SeedRepositoryRequest
            {
                Branch = "seeded",
                Files =
                [
                    new RepositorySeedFile
                    {
                        Path = "README.md",
                        Content = "hello"u8.ToArray(),
                    },
                ],
            },
            CancellationToken.None);

        Assert.Equal(3, handler.Requests.Count);
        Assert.NotNull(commitBody);
        using var commitJson = JsonDocument.Parse(commitBody);
        var commit = commitJson.RootElement;
        Assert.Equal("seeded", commit.GetProperty("branch").GetString());
        Assert.Equal("Initial commit", commit.GetProperty("commit_message").GetString());
        var action = commit.GetProperty("actions")[0];
        Assert.Equal("create", action.GetProperty("action").GetString());
        Assert.Equal("README.md", action.GetProperty("file_path").GetString());
        Assert.Equal("base64", action.GetProperty("encoding").GetString());
        Assert.Equal(
            "hello",
            Encoding.UTF8.GetString(Convert.FromBase64String(action.GetProperty("content").GetString()!)));

        Assert.NotNull(updateBody);
        using var updateJson = JsonDocument.Parse(updateBody);
        Assert.Equal("seeded", updateJson.RootElement.GetProperty("default_branch").GetString());
    }

    [Fact]
    public async Task SeedProject_WhenProjectIsNotEmpty_ThrowsConflict()
    {
        var handler = new RecordingHandler(_ => JsonResponse("""
            {
              "id": 42,
              "name": "project",
              "path": "project",
              "path_with_namespace": "group/project",
              "web_url": "https://gitlab.test/group/project",
              "visibility": "private",
              "empty_repo": false
            }
            """));
        await using var client = CreateClient(handler);

        await Assert.ThrowsAsync<VcsConflictException>(
            () => client.SeedProjectAsync(
                "group/project",
                new SeedRepositoryRequest
                {
                    Branch = "seeded",
                    Files =
                    [
                        new RepositorySeedFile
                        {
                            Path = "README.md",
                            Content = "hello"u8.ToArray(),
                        },
                    ],
                },
                CancellationToken.None));

        Assert.Single(handler.Requests);
    }


    [Fact]
    public async Task CreateProject_WithoutReadme_DoesNotSendDefaultBranch()
    {
        string? body = null;
        var handler = new RecordingHandler(request =>
        {
            body = new StreamReader(request.Content!.ReadAsStream()).ReadToEnd();
            return JsonResponse("""
                {
                  "id": 9,
                  "name": "project",
                  "path": "project",
                  "path_with_namespace": "123/project",
                  "web_url": "https://gitlab.test/123/project",
                  "visibility": "private"
                }
                """);
        });
        await using var client = CreateClient(handler);

        await client.CreateProjectAsync(
            "123",
            new CreateRepositoryRequest
            {
                Name = "project",
                InitializeWithReadme = false,
                DefaultBranch = "main",
            },
            CancellationToken.None);

        Assert.NotNull(body);
        using var json = JsonDocument.Parse(body);
        Assert.False(json.RootElement.GetProperty("initialize_with_readme").GetBoolean());
        Assert.False(json.RootElement.TryGetProperty("default_branch", out _));
    }

    [Fact]
    public async Task MergeMergeRequest_SendsSquashAndBranchDeletion()
    {
        string? body = null;
        var handler = new RecordingHandler(request =>
        {
            body = new StreamReader(request.Content!.ReadAsStream()).ReadToEnd();
            return JsonResponse("""
                {
                  "id": 5,
                  "iid": 2,
                  "title": "Change",
                  "source_branch": "feature",
                  "target_branch": "main",
                  "state": "merged",
                  "merged_at": "2024-01-01T00:00:00Z",
                  "author": { "username": "user" },
                  "web_url": "https://gitlab.test/group/project/-/merge_requests/2"
                }
                """);
        });
        await using var client = CreateClient(handler);

        var mergeRequest = await client.MergeMergeRequestAsync(
            "group/project",
            2,
            new MergePullRequestRequest
            {
                Method = MergeMethod.Squash,
                DeleteSourceBranch = true,
                CommitTitle = "Title",
                CommitMessage = "Message",
            },
            CancellationToken.None);

        Assert.Equal(PullRequestState.Merged, mergeRequest.State);

        Assert.NotNull(body);
        using var json = JsonDocument.Parse(body);
        var root = json.RootElement;
        Assert.True(root.GetProperty("squash").GetBoolean());
        Assert.True(root.GetProperty("should_remove_source_branch").GetBoolean());
        Assert.Equal("Title\n\nMessage", root.GetProperty("merge_commit_message").GetString());
    }

    [Fact]
    public async Task DeleteProject_SendsDeleteToEncodedPath()
    {
        var handler = new RecordingHandler(_ => new HttpResponseMessage(HttpStatusCode.NoContent));
        await using var client = CreateClient(handler);

        await client.DeleteProjectAsync("group/subgroup/project", CancellationToken.None);

        Assert.Equal(
            "/api/v4/projects/group%2Fsubgroup%2Fproject",
            handler.LastRequest!.RequestUri!.AbsolutePath);
        Assert.Equal(HttpMethod.Delete, handler.LastRequest.Method);
    }

    [Fact]
    public async Task NonSuccessResponse_ThrowsGitLabApiExceptionWithRetryAfter()
    {
        var handler = new RecordingHandler(_ =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests)
            {
                Content = new StringContent("Rate limit exceeded", Encoding.UTF8, "text/plain"),
            };
            response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(
                TimeSpan.FromSeconds(12));
            return response;
        });
        await using var client = CreateClient(handler);

        var exception = await Assert.ThrowsAsync<GitLabApiException>(
            () => client.GetProjectAsync("group/project", CancellationToken.None));

        Assert.Equal(HttpStatusCode.TooManyRequests, exception.StatusCode);
        Assert.Equal(TimeSpan.FromSeconds(12), exception.RetryAfter);
    }

    [Fact]
    public void CreateHandler_DoesNotFollowRedirectsAndRecyclesConnections()
    {
        using var handler = GitLabApiClient.CreateHandler();

        Assert.False(handler.AllowAutoRedirect);
        Assert.Equal(TimeSpan.FromMinutes(2), handler.PooledConnectionLifetime);
    }

    [Fact]
    public async Task ListProjects_FollowsSameOriginRedirectAndKeepsQuery()
    {
        var handler = new RecordingHandler(request =>
            request.RequestUri!.AbsolutePath.EndsWith("/groups/old/projects", StringComparison.Ordinal)
                ? RedirectResponse(
                    HttpStatusCode.MovedPermanently,
                    "https://gitlab.test/api/v4/groups/new/projects?page=1&per_page=5")
                : JsonResponse("[]", ("X-Next-Page", "2")));
        await using var client = CreateClient(handler);

        var page = await client.ListProjectsAsync(
            "old",
            new RepositoryQuery(),
            new PaginationOptions { Page = 1, PageSize = 5 },
            CancellationToken.None);

        Assert.True(page.HasNextPage);
        Assert.Equal(2, handler.Requests.Count);
        Assert.Equal("/api/v4/groups/new/projects", handler.LastRequest!.RequestUri!.AbsolutePath);
        Assert.Equal("5", ParseQuery(handler.LastRequest.RequestUri)["per_page"]);
        Assert.Equal("test-token", handler.LastRequest.Headers.GetValues("PRIVATE-TOKEN").Single());
    }

    [Fact]
    public async Task ListMergeRequests_FollowsSameOriginRedirect()
    {
        var handler = new RecordingHandler(request =>
            request.RequestUri!.AbsolutePath.Contains("%2F", StringComparison.Ordinal)
                ? RedirectResponse(
                    HttpStatusCode.MovedPermanently,
                    "https://gitlab.test/api/v4/projects/42/merge_requests?state=all&page=1&per_page=30")
                : JsonResponse("[]", ("X-Total", "0")));
        await using var client = CreateClient(handler);

        var page = await client.ListMergeRequestsAsync(
            "group/old-name",
            new PullRequestQuery(),
            new PaginationOptions(),
            CancellationToken.None);

        Assert.Empty(page.Items);
        Assert.Equal(0, page.TotalCount);
        Assert.Equal("/api/v4/projects/42/merge_requests", handler.LastRequest!.RequestUri!.AbsolutePath);
    }

    [Fact]
    public async Task ListProjects_DoesNotFollowCrossOriginRedirect()
    {
        var handler = new RecordingHandler(_ => RedirectResponse(
            HttpStatusCode.MovedPermanently,
            "https://other.test/api/v4/projects"));
        await using var client = CreateClient(handler);

        var exception = await Assert.ThrowsAsync<GitLabApiException>(() => client.ListProjectsAsync(
            null,
            new RepositoryQuery(),
            new PaginationOptions(),
            CancellationToken.None));

        Assert.Equal(HttpStatusCode.MovedPermanently, exception.StatusCode);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task ListProjects_WithRedirectLoop_ThrowsProviderException()
    {
        var handler = new RecordingHandler(_ => RedirectResponse(
            HttpStatusCode.MovedPermanently,
            "https://gitlab.test/api/v4/projects"));
        await using var client = CreateClient(handler);

        await Assert.ThrowsAsync<VcsProviderException>(() => client.ListProjectsAsync(
            null,
            new RepositoryQuery(),
            new PaginationOptions(),
            CancellationToken.None));
    }

    [Fact]
    public async Task Writes_DoNotFollowSameOriginRedirects()
    {
        var handler = new RecordingHandler(_ => RedirectResponse(
            HttpStatusCode.TemporaryRedirect,
            "https://gitlab.test/api/v4/projects/42"));
        await using var client = CreateClient(handler);

        var closeException = await Assert.ThrowsAsync<GitLabApiException>(
            () => client.CloseMergeRequestAsync("group/project", 2, CancellationToken.None));
        var deleteException = await Assert.ThrowsAsync<GitLabApiException>(
            () => client.DeleteProjectAsync("group/project", CancellationToken.None));

        Assert.Equal(HttpStatusCode.TemporaryRedirect, closeException.StatusCode);
        Assert.Equal(HttpStatusCode.TemporaryRedirect, deleteException.StatusCode);
        Assert.Equal(2, handler.Requests.Count);
    }

    [Theory]
    [InlineData("\"marked_for_deletion_on\": \"2026-10-26\"", true)]
    [InlineData("\"marked_for_deletion_at\": \"2026-10-26\"", true)]
    [InlineData("\"marked_for_deletion_on\": \"2026-10-26\", \"marked_for_deletion_at\": \"2026-10-26\"", true)]
    [InlineData("\"marked_for_deletion_on\": null, \"marked_for_deletion_at\": null", false)]
    [InlineData("\"archived\": false", false)]
    public async Task GetProject_ReadsCurrentAndDeprecatedDeletionMarker(string marker, bool expectedDeleted)
    {
        var handler = new RecordingHandler(_ => JsonResponse($$"""
            {
              "id": 42,
              "name": "Project",
              "path": "project",
              "path_with_namespace": "group/project",
              "web_url": "https://gitlab.test/group/project",
              "visibility": "private",
              {{marker}}
            }
            """));
        await using var client = CreateClient(handler);

        var project = await client.GetProjectAsync("group/project", CancellationToken.None);

        Assert.Equal(expectedDeleted, project.IsDeleted);
    }

    [Fact]
    public async Task Request_WhenTimeoutElapses_ThrowsTaskCanceledExceptionMappedAsTransient()
    {
        var handler = new HangingHandler();
        await using var client = new GitLabApiClient(
            new GitLabOptions
            {
                Token = "test-token",
                BaseUrl = "https://gitlab.test",
                RequestTimeout = TimeSpan.FromMilliseconds(50),
            },
            handler);

        var exception = await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => client.GetProjectAsync("group/project", CancellationToken.None));

        var mapped = Assert.IsType<VcsProviderException>(
            GitLabExceptionMapper.MapOperation(exception, "GetRepository"));
        Assert.True(mapped.IsTransient);
    }

    [Fact]
    public async Task NonSuccessResponse_StoresOnlyBoundedBody()
    {
        var handler = new RecordingHandler(_ => new HttpResponseMessage(HttpStatusCode.BadRequest)
        {
            Content = new StringContent(new string('x', 50_000)),
        });
        await using var client = CreateClient(handler);

        var exception = await Assert.ThrowsAsync<GitLabApiException>(
            () => client.GetProjectAsync("group/project", CancellationToken.None));

        Assert.Equal(GitLabApiException.MaxResponseBodyLength, exception.ResponseBody.Length);
    }

    [Fact]
    public async Task NonSuccessResponse_WithHttpDateRetryAfter_ReturnsPositiveDelay()
    {
        var handler = new RecordingHandler(_ =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(
                DateTimeOffset.UtcNow.AddMinutes(5));
            return response;
        });
        await using var client = CreateClient(handler);

        var exception = await Assert.ThrowsAsync<GitLabApiException>(
            () => client.GetProjectAsync("group/project", CancellationToken.None));

        Assert.InRange(exception.RetryAfter!.Value, TimeSpan.FromMinutes(4), TimeSpan.FromMinutes(5));
    }

    [Theory]
    [InlineData(PullRequestState.Draft, "yes")]
    [InlineData(PullRequestState.Open, "no")]
    [InlineData(PullRequestState.Closed, null)]
    [InlineData(null, null)]
    public async Task ListMergeRequests_FiltersDraftStateServerSide(
        PullRequestState? state,
        string? expectedWip)
    {
        var handler = new RecordingHandler(_ => JsonResponse("[]"));
        await using var client = CreateClient(handler);

        await client.ListMergeRequestsAsync(
            "group/project",
            new PullRequestQuery { State = state },
            new PaginationOptions(),
            CancellationToken.None);

        var query = ParseQuery(handler.LastRequest!.RequestUri!);
        Assert.Equal(expectedWip, query.GetValueOrDefault("wip"));
    }

    [Fact]
    public async Task RedirectResponse_ThrowsGitLabApiExceptionAndSendsNoSecondRequest()
    {
        var handler = new RecordingHandler(_ =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.Found)
            {
                Content = new StringContent(string.Empty),
            };
            response.Headers.Location = new Uri("https://other.test/project");
            return response;
        });
        await using var client = CreateClient(handler);

        var exception = await Assert.ThrowsAsync<GitLabApiException>(
            () => client.GetProjectAsync("group/project", CancellationToken.None));

        Assert.Equal(HttpStatusCode.Found, exception.StatusCode);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task CreateMergeRequest_WithDraft_AppliesDraftTitle()
    {
        string? body = null;
        var handler = new RecordingHandler(request =>
        {
            body = new StreamReader(request.Content!.ReadAsStream()).ReadToEnd();
            return JsonResponse("""
                {
                  "id": 5,
                  "iid": 2,
                  "title": "Draft: Change",
                  "draft": true,
                  "source_branch": "feature",
                  "target_branch": "main",
                  "state": "opened",
                  "author": { "username": "user" },
                  "web_url": "https://gitlab.test/group/project/-/merge_requests/2"
                }
                """);
        });
        await using var client = CreateClient(handler);

        var mergeRequest = await client.CreateMergeRequestAsync(
            "group/project",
            new CreatePullRequestRequest
            {
                Title = "Change",
                Description = "Description",
                SourceBranch = "feature",
                TargetBranch = "main",
                Draft = true,
            },
            CancellationToken.None);

        Assert.Equal(PullRequestState.Draft, mergeRequest.State);
        Assert.True(mergeRequest.IsDraft);

        Assert.NotNull(body);
        using var json = JsonDocument.Parse(body);
        Assert.Equal("Draft: Change", json.RootElement.GetProperty("title").GetString());
        Assert.Equal("Description", json.RootElement.GetProperty("description").GetString());
    }

    [Fact]
    public async Task ListMergeRequests_ForwardsFiltersAndReadsPaginationHeaders()
    {
        var handler = new RecordingHandler(_ => JsonResponse(
            """
            [
              {
                "id": 5,
                "iid": 2,
                "title": "Change",
                "source_branch": "feature",
                "target_branch": "main",
                "state": "opened",
                "author": { "username": "user" },
                "web_url": "https://gitlab.test/group/project/-/merge_requests/2"
              }
            ]
            """,
            ("X-Total", "9"),
            ("X-Next-Page", "2")));
        await using var client = CreateClient(handler);

        var page = await client.ListMergeRequestsAsync(
            "group/project",
            new PullRequestQuery
            {
                State = PullRequestState.Open,
                Author = "user",
                SourceBranch = "feature",
                TargetBranch = "main",
            },
            new PaginationOptions { Page = 1, PageSize = 20 },
            CancellationToken.None);

        Assert.Single(page.Items);
        Assert.Equal(9, page.TotalCount);
        Assert.True(page.HasNextPage);

        var query = ParseQuery(handler.LastRequest!.RequestUri!);
        Assert.Equal("opened", query["state"]);
        Assert.Equal("user", query["author_username"]);
        Assert.Equal("feature", query["source_branch"]);
        Assert.Equal("main", query["target_branch"]);
        Assert.Equal("1", query["page"]);
        Assert.Equal("20", query["per_page"]);
    }

    [Fact]
    public async Task CloseMergeRequest_SendsStateEvent()
    {
        string? body = null;
        var handler = new RecordingHandler(request =>
        {
            body = new StreamReader(request.Content!.ReadAsStream()).ReadToEnd();
            return JsonResponse("""
                {
                  "id": 5,
                  "iid": 2,
                  "title": "Change",
                  "source_branch": "feature",
                  "target_branch": "main",
                  "state": "closed",
                  "closed_at": "2024-01-01T00:00:00Z",
                  "author": { "username": "user" },
                  "web_url": "https://gitlab.test/group/project/-/merge_requests/2"
                }
                """);
        });
        await using var client = CreateClient(handler);

        var mergeRequest = await client.CloseMergeRequestAsync(
            "group/project",
            2,
            CancellationToken.None);

        Assert.Equal(PullRequestState.Closed, mergeRequest.State);

        Assert.NotNull(body);
        using var json = JsonDocument.Parse(body);
        Assert.Equal("close", json.RootElement.GetProperty("state_event").GetString());
    }

    [Fact]
    public async Task CreateProject_WithNamespacePath_ResolvesNamespaceId()
    {
        string? body = null;
        var handler = new RecordingHandler(request =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/namespaces/group%2Fsubgroup", StringComparison.Ordinal))
            {
                return JsonResponse("""{ "id": 55, "path": "subgroup", "full_path": "group/subgroup" }""");
            }

            body = new StreamReader(request.Content!.ReadAsStream()).ReadToEnd();
            return JsonResponse("""
                {
                  "id": 9,
                  "name": "project",
                  "path": "project",
                  "path_with_namespace": "group/subgroup/project",
                  "web_url": "https://gitlab.test/group/subgroup/project",
                  "visibility": "private"
                }
                """);
        });
        await using var client = CreateClient(handler);

        var project = await client.CreateProjectAsync(
            "group/subgroup",
            new CreateRepositoryRequest { Name = "project" },
            CancellationToken.None);

        Assert.Equal("group/subgroup/project", project.PathWithNamespace);
        Assert.Equal("/api/v4/namespaces/group%2Fsubgroup", handler.Requests[0].RequestUri!.AbsolutePath);

        Assert.NotNull(body);
        using var json = JsonDocument.Parse(body);
        Assert.Equal(55, json.RootElement.GetProperty("namespace_id").GetInt64());
    }

    [Theory]
    [InlineData("opened", false, null, PullRequestState.Open, false)]
    [InlineData("opened", true, null, PullRequestState.Draft, true)]
    [InlineData("closed", false, null, PullRequestState.Closed, false)]
    [InlineData("merged", false, "2024-01-01T00:00:00Z", PullRequestState.Merged, false)]
    [InlineData("locked", false, null, PullRequestState.Open, false)]
    public async Task GetMergeRequest_MapsStates(
        string state,
        bool draft,
        string? mergedAt,
        PullRequestState expectedState,
        bool expectedDraft)
    {
        var mergedAtProperty = mergedAt is null ? string.Empty : $",\"merged_at\":\"{mergedAt}\"";
        var handler = new RecordingHandler(_ => JsonResponse($$"""
            {
              "id": 5,
              "iid": 2,
              "title": "Change",
              "draft": {{draft.ToString().ToLowerInvariant()}},
              "source_branch": "feature",
              "target_branch": "main",
              "state": "{{state}}",
              "author": { "username": "user" },
              "web_url": "https://gitlab.test/group/project/-/merge_requests/2"{{mergedAtProperty}}
            }
            """));
        await using var client = CreateClient(handler);

        var mergeRequest = await client.GetMergeRequestAsync(
            "group/project",
            2,
            CancellationToken.None);

        Assert.Equal(expectedState, mergeRequest.State);
        Assert.Equal(expectedDraft, mergeRequest.IsDraft);
    }

    private static GitLabApiClient CreateClient(HttpMessageHandler handler)
    {
        return new GitLabApiClient(
            new GitLabOptions
            {
                Token = "test-token",
                BaseUrl = "https://gitlab.test",
            },
            handler);
    }

    private static HttpResponseMessage JsonResponse(string json, params (string Name, string Value)[] headers)
    {
        var response = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };

        foreach (var (name, value) in headers)
        {
            response.Headers.TryAddWithoutValidation(name, value);
        }

        return response;
    }

    private static HttpResponseMessage RedirectResponse(HttpStatusCode status, string location)
    {
        var response = new HttpResponseMessage(status);
        response.Headers.Location = new Uri(location);
        return response;
    }

    private static Dictionary<string, string> ParseQuery(Uri uri)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        var query = uri.Query.TrimStart('?');

        foreach (var part in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var separator = part.IndexOf('=');
            var key = Uri.UnescapeDataString(part[..separator]);
            var value = Uri.UnescapeDataString(part[(separator + 1)..]);
            result[key] = value;
        }

        return result;
    }

    private sealed class HangingHandler : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            throw new InvalidOperationException("unreachable");
        }
    }

    private sealed class RecordingHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _response;

        public RecordingHandler(Func<HttpRequestMessage, HttpResponseMessage> response)
        {
            _response = response;
        }

        public HttpRequestMessage? LastRequest { get; private set; }

        public List<HttpRequestMessage> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            LastRequest = request;
            Requests.Add(request);
            return Task.FromResult(_response(request));
        }
    }
}
