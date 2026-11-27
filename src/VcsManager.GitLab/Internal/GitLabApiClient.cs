using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Serialization.Metadata;
using VcsManager.Internal;

namespace VcsManager.GitLab.Internal;

internal sealed class GitLabApiClient : IGitLabApiClient
{
    private const string ProductName = "VcsManager";
    private const int MaxRedirects = 3;

    private readonly HttpClient _client;
    private readonly bool _disposeClient;

    public GitLabApiClient(GitLabOptions options)
        : this(options, CreateHandler(), disposeHandler: true)
    {
    }

    internal GitLabApiClient(
        GitLabOptions options,
        HttpMessageHandler handler,
        bool disposeHandler = true)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(handler);
        options.Validate();

        _client = CreateClient(options, handler, disposeHandler);
        _disposeClient = true;
        BaseAddress = _client.BaseAddress ?? options.CreateApiBaseAddress();
    }

    internal GitLabApiClient(GitLabOptions options, HttpClient client)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(client);
        options.Validate();

        _client = client;
        _disposeClient = false;
        ConfigureClient(_client, options);
        BaseAddress = _client.BaseAddress ?? options.CreateApiBaseAddress();
    }

    internal Uri BaseAddress { get; }

    // Redirects are not followed: .NET forwards custom headers such as PRIVATE-TOKEN
    // to the redirect target, which could be another host.
    // PooledConnectionLifetime lets a long-lived provider pick up DNS changes.
    internal static SocketsHttpHandler CreateHandler()
    {
        return new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
        };
    }

    public async Task<GitLabProject> CreateProjectAsync(
        string? @namespace,
        CreateRepositoryRequest request,
        CancellationToken cancellationToken)
    {
        var namespaceId = await ResolveNamespaceIdAsync(@namespace, cancellationToken).ConfigureAwait(false);
        var body = new GitLabCreateProjectRequest
        {
            Name = request.Name,
            Path = request.Name,
            Description = request.Description,
            Visibility = MapVisibility(request.Visibility),
            InitializeWithReadme = request.InitializeWithReadme,
            DefaultBranch = request.InitializeWithReadme ? request.DefaultBranch : null,
            NamespaceId = namespaceId,
        };

        var response = await SendAsync<GitLabCreateProjectRequest, GitLabProjectResponse>(
            HttpMethod.Post,
            "projects",
            body,
            cancellationToken).ConfigureAwait(false);

        return MapProject(response);
    }

    public async Task SeedProjectAsync(
        string projectPath,
        SeedRepositoryRequest request,
        CancellationToken cancellationToken)
    {
        var project = await GetProjectAsync(projectPath, cancellationToken).ConfigureAwait(false);
        if (!project.IsEmpty)
        {
            throw new VcsConflictException(
                $"GitLab project '{projectPath}' already has a commit.");
        }

        var body = new GitLabCreateCommitRequest
        {
            Branch = request.Branch,
            CommitMessage = request.CommitMessage ?? "Initial commit",
            Actions = request.Files
                .Select(file => new GitLabCommitAction
                {
                    Action = "create",
                    FilePath = file.Path,
                    Content = Convert.ToBase64String(file.Content.Span),
                    Encoding = "base64",
                })
                .ToArray(),
        };

        var encodedProject = GitLabProjectPath.Encode(projectPath);
        await SendContentAsync(
            HttpMethod.Post,
            $"projects/{encodedProject}/repository/commits",
            body,
            cancellationToken).ConfigureAwait(false);

        if (!string.Equals(project.DefaultBranch, request.Branch, StringComparison.Ordinal))
        {
            await SendAsync<GitLabUpdateProjectRequest, GitLabProjectResponse>(
                HttpMethod.Put,
                $"projects/{encodedProject}",
                new GitLabUpdateProjectRequest { DefaultBranch = request.Branch },
                cancellationToken).ConfigureAwait(false);
        }
    }

    public async Task<GitLabProject> GetProjectAsync(
        string projectPath,
        CancellationToken cancellationToken)
    {
        var response = await GetAsync<GitLabProjectResponse>(
            $"projects/{GitLabProjectPath.Encode(projectPath)}",
            cancellationToken).ConfigureAwait(false);

        return MapProject(response);
    }

    public async Task DeleteProjectAsync(
        string projectPath,
        CancellationToken cancellationToken)
    {
        await SendDeleteAsync(
            $"projects/{GitLabProjectPath.Encode(projectPath)}",
            cancellationToken).ConfigureAwait(false);
    }

    public async Task<GitLabPage<GitLabProject>> ListProjectsAsync(
        string? @namespace,
        RepositoryQuery query,
        PaginationOptions pagination,
        CancellationToken cancellationToken)
    {
        var parameters = CreatePaginationParameters(pagination);
        string path;

        if (!string.IsNullOrWhiteSpace(@namespace))
        {
            path = $"groups/{Uri.EscapeDataString(@namespace.Trim())}/projects";
            parameters["include_subgroups"] = "true";
        }
        else
        {
            path = "projects";
        }

        if (!query.IncludeArchived)
        {
            parameters["archived"] = "false";
        }

        if (query.Visibility is { } visibility)
        {
            parameters["visibility"] = MapVisibility(visibility);
        }

        if (!string.IsNullOrWhiteSpace(query.NameContains))
        {
            parameters["search"] = query.NameContains.Trim();
        }

        var page = await SendPageAsync<GitLabProjectResponse>(
            ProviderHttp.AddQuery(path, parameters),
            cancellationToken).ConfigureAwait(false);

        return new GitLabPage<GitLabProject>(
            page.Items.Select(MapProject).ToArray(),
            page.HasNextPage,
            page.TotalCount);
    }

    public async Task<GitLabMergeRequest> CreateMergeRequestAsync(
        string projectPath,
        CreatePullRequestRequest request,
        CancellationToken cancellationToken)
    {
        var body = new GitLabCreateMergeRequestRequest
        {
            SourceBranch = request.SourceBranch,
            TargetBranch = request.TargetBranch,
            Title = DraftTitle.Apply(request.Title, request.Draft, "Draft:", "WIP:"),
            Description = request.Description,
        };

        var response = await SendAsync<GitLabCreateMergeRequestRequest, GitLabMergeRequestResponse>(
            HttpMethod.Post,
            $"projects/{GitLabProjectPath.Encode(projectPath)}/merge_requests",
            body,
            cancellationToken).ConfigureAwait(false);

        return MapMergeRequest(response);
    }

    public async Task<GitLabMergeRequest> GetMergeRequestAsync(
        string projectPath,
        int iid,
        CancellationToken cancellationToken)
    {
        var response = await GetAsync<GitLabMergeRequestResponse>(
            $"projects/{GitLabProjectPath.Encode(projectPath)}/merge_requests/{iid}",
            cancellationToken).ConfigureAwait(false);

        return MapMergeRequest(response);
    }

    public async Task<GitLabPage<GitLabMergeRequest>> ListMergeRequestsAsync(
        string projectPath,
        PullRequestQuery query,
        PaginationOptions pagination,
        CancellationToken cancellationToken)
    {
        var parameters = CreatePaginationParameters(pagination);
        parameters["state"] = MapStateParameter(query.State);

        // Filter drafts server-side so a page is not emptied by client-side filtering.
        // GitLab matches the draft/WIP title prefix with the wip parameter.
        if (query.State is PullRequestState.Draft or PullRequestState.Open)
        {
            parameters["wip"] = query.State == PullRequestState.Draft ? "yes" : "no";
        }

        if (!string.IsNullOrWhiteSpace(query.Author))
        {
            parameters["author_username"] = query.Author.Trim();
        }

        if (!string.IsNullOrWhiteSpace(query.SourceBranch))
        {
            parameters["source_branch"] = query.SourceBranch.Trim();
        }

        if (!string.IsNullOrWhiteSpace(query.TargetBranch))
        {
            parameters["target_branch"] = query.TargetBranch.Trim();
        }

        var path = ProviderHttp.AddQuery(
            $"projects/{GitLabProjectPath.Encode(projectPath)}/merge_requests",
            parameters);

        var page = await SendPageAsync<GitLabMergeRequestResponse>(path, cancellationToken).ConfigureAwait(false);

        return new GitLabPage<GitLabMergeRequest>(
            page.Items.Select(MapMergeRequest).ToArray(),
            page.HasNextPage,
            page.TotalCount);
    }

    public async Task<GitLabMergeRequest> MergeMergeRequestAsync(
        string projectPath,
        int iid,
        MergePullRequestRequest request,
        CancellationToken cancellationToken)
    {
        var commitMessage = ProviderHttp.BuildCommitMessage(request.CommitTitle, request.CommitMessage);
        var body = new GitLabMergeRequestMergeRequest
        {
            MergeCommitMessage = commitMessage,
            SquashCommitMessage = request.Method == MergeMethod.Squash ? commitMessage : null,
            ShouldRemoveSourceBranch = request.DeleteSourceBranch ? true : null,
            Squash = request.Method == MergeMethod.Squash ? true : null,
        };

        var response = await SendAsync<GitLabMergeRequestMergeRequest, GitLabMergeRequestResponse>(
            HttpMethod.Put,
            $"projects/{GitLabProjectPath.Encode(projectPath)}/merge_requests/{iid}/merge",
            body,
            cancellationToken).ConfigureAwait(false);

        return MapMergeRequest(response);
    }

    public async Task<GitLabMergeRequest> CloseMergeRequestAsync(
        string projectPath,
        int iid,
        CancellationToken cancellationToken)
    {
        var body = new GitLabUpdateMergeRequestRequest { StateEvent = "close" };

        var response = await SendAsync<GitLabUpdateMergeRequestRequest, GitLabMergeRequestResponse>(
            HttpMethod.Put,
            $"projects/{GitLabProjectPath.Encode(projectPath)}/merge_requests/{iid}",
            body,
            cancellationToken).ConfigureAwait(false);

        return MapMergeRequest(response);
    }

    public ValueTask DisposeAsync()
    {
        if (_disposeClient)
        {
            _client.Dispose();
        }

        return ValueTask.CompletedTask;
    }

    private static HttpClient CreateClient(
        GitLabOptions options,
        HttpMessageHandler handler,
        bool disposeHandler)
    {
        var client = new HttpClient(handler, disposeHandler);
        ConfigureClient(client, options);
        return client;
    }

    private static void ConfigureClient(HttpClient client, GitLabOptions options)
    {
        client.BaseAddress = options.CreateApiBaseAddress();
        client.Timeout = options.RequestTimeout;
        client.DefaultRequestHeaders.Remove("PRIVATE-TOKEN");
        client.DefaultRequestHeaders.TryAddWithoutValidation("PRIVATE-TOKEN", options.Token);
        client.DefaultRequestHeaders.UserAgent.Clear();
        client.DefaultRequestHeaders.UserAgent.ParseAdd(ProductName);
    }

    private async Task<long?> ResolveNamespaceIdAsync(
        string? @namespace,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(@namespace))
        {
            return null;
        }

        var value = @namespace.Trim();
        if (long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var id))
        {
            return id;
        }

        var response = await GetAsync<GitLabNamespaceResponse>(
            $"namespaces/{Uri.EscapeDataString(value)}",
            cancellationToken).ConfigureAwait(false);

        if (response.Id <= 0)
        {
            throw new VcsProviderException(
                $"GitLab did not return a namespace id for '{value}'.");
        }

        return response.Id;
    }

    // Only GET requests follow redirects (GitLab answers 301 for renamed or transferred
    // projects). Writes stay strict so a redirect never replays a request body.
    private async Task<T> GetAsync<T>(
        string path,
        Func<HttpResponseMessage, Task<T>> read,
        CancellationToken cancellationToken)
    {
        var currentPath = path;

        for (var redirect = 0; ; redirect++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, currentPath);
            using var response = await _client.SendAsync(request, cancellationToken).ConfigureAwait(false);

            if (!TryGetSameOriginRedirect(response, out var location))
            {
                await EnsureSuccessAsync(response, cancellationToken).ConfigureAwait(false);
                return await read(response).ConfigureAwait(false);
            }

            if (redirect >= MaxRedirects)
            {
                throw new VcsProviderException(
                    "GitLab returned too many redirects.");
            }

            currentPath = location;
        }
    }

    private bool TryGetSameOriginRedirect(HttpResponseMessage response, out string location)
    {
        location = string.Empty;

        if (response.StatusCode is not (
            HttpStatusCode.MovedPermanently or
            HttpStatusCode.Found or
            HttpStatusCode.SeeOther or
            HttpStatusCode.TemporaryRedirect or
            HttpStatusCode.PermanentRedirect))
        {
            return false;
        }

        var header = response.Headers.Location;
        if (header is null)
        {
            return false;
        }

        var target = header.IsAbsoluteUri
            ? header
            : new Uri(_client.BaseAddress!, header);

        var baseAddress = _client.BaseAddress!;
        if (!string.Equals(target.Scheme, baseAddress.Scheme, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(target.Host, baseAddress.Host, StringComparison.OrdinalIgnoreCase) ||
            target.Port != baseAddress.Port)
        {
            return false;
        }

        location = target.ToString();
        return true;
    }

    private async Task<TResponse> SendAsync<TRequest, TResponse>(
        HttpMethod method,
        string path,
        TRequest body,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(method, path)
        {
            Content = JsonContent.Create(body, GetTypeInfo<TRequest>()),
        };
        using var response = await _client.SendAsync(request, cancellationToken).ConfigureAwait(false);
        await EnsureSuccessAsync(response, cancellationToken).ConfigureAwait(false);
        return await ReadAsync<TResponse>(response, cancellationToken).ConfigureAwait(false);
    }

    private async Task SendContentAsync<TRequest>(
        HttpMethod method,
        string path,
        TRequest body,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(method, path)
        {
            Content = JsonContent.Create(body, GetTypeInfo<TRequest>()),
        };
        using var response = await _client.SendAsync(request, cancellationToken).ConfigureAwait(false);
        await EnsureSuccessAsync(response, cancellationToken).ConfigureAwait(false);
    }

    private Task<T> GetAsync<T>(string path, CancellationToken cancellationToken)
    {
        return GetAsync(
            path,
            response => ReadAsync<T>(response, cancellationToken),
            cancellationToken);
    }

    private Task<GitLabPage<T>> SendPageAsync<T>(
        string path,
        CancellationToken cancellationToken)
    {
        return GetAsync(
            path,
            async response => new GitLabPage<T>(
                await ReadAsync<List<T>>(response, cancellationToken).ConfigureAwait(false),
                HasNextPage(response),
                TotalCount(response)),
            cancellationToken);
    }

    private async Task SendDeleteAsync(string path, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Delete, path);
        using var response = await _client.SendAsync(request, cancellationToken).ConfigureAwait(false);
        await EnsureSuccessAsync(response, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<T> ReadAsync<T>(
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        var result = await response.Content.ReadFromJsonAsync(GetTypeInfo<T>(), cancellationToken).ConfigureAwait(false);

        return result ?? throw new VcsProviderException(
            "GitLab returned an empty response body.");
    }

    private static async Task EnsureSuccessAsync(
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        if (response.IsSuccessStatusCode)
        {
            return;
        }

        var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        throw new GitLabApiException(response.StatusCode, body, ProviderHttp.GetRetryAfter(response));
    }

    private static bool HasNextPage(HttpResponseMessage response)
    {
        return response.Headers.TryGetValues("X-Next-Page", out var values) &&
            values.Any(value => !string.IsNullOrWhiteSpace(value));
    }

    private static int? TotalCount(HttpResponseMessage response)
    {
        if (!response.Headers.TryGetValues("X-Total", out var values))
        {
            return null;
        }

        var value = values.FirstOrDefault();
        return int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var total)
            ? total
            : null;
    }

    private static Dictionary<string, string> CreatePaginationParameters(
        PaginationOptions pagination)
    {
        return new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["page"] = pagination.Page.ToString(CultureInfo.InvariantCulture),
            ["per_page"] = pagination.PageSize.ToString(CultureInfo.InvariantCulture),
        };
    }

    private static JsonTypeInfo<T> GetTypeInfo<T>()
    {
        return GitLabJsonContext.Default.GetTypeInfo(typeof(T)) as JsonTypeInfo<T>
            ?? throw new InvalidOperationException(
                $"No JSON serialization metadata is registered for {typeof(T)}.");
    }

    private static string MapVisibility(VcsVisibility visibility)
    {
        return visibility switch
        {
            VcsVisibility.Internal => "internal",
            VcsVisibility.Public => "public",
            VcsVisibility.Private => "private",
            _ => throw new ArgumentOutOfRangeException(nameof(visibility), visibility, "Unsupported repository visibility."),
        };
    }

    private static VcsVisibility MapVisibility(string? visibility)
    {
        return visibility?.ToLowerInvariant() switch
        {
            "internal" => VcsVisibility.Internal,
            "public" => VcsVisibility.Public,
            _ => VcsVisibility.Private,
        };
    }

    private static string MapStateParameter(PullRequestState? state)
    {
        return state switch
        {
            null => "all",
            PullRequestState.Open or PullRequestState.Draft => "opened",
            PullRequestState.Closed => "closed",
            PullRequestState.Merged => "merged",
            _ => throw new ArgumentOutOfRangeException(nameof(state), state, "Unsupported pull request state."),
        };
    }

    private static GitLabProject MapProject(GitLabProjectResponse response)
    {
        var pathWithNamespace = response.PathWithNamespace;
        var segments = pathWithNamespace.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var owner = segments.Length > 1
            ? segments[0]
            : response.Namespace?.Path;
        var project = segments.Length > 2
            ? string.Join("/", segments[1..^1])
            : null;

        return new GitLabProject
        {
            Id = response.Id,
            Name = response.Path,
            Path = response.Path,
            PathWithNamespace = pathWithNamespace,
            WebUrl = response.WebUrl,
            DefaultBranch = response.DefaultBranch,
            Visibility = MapVisibility(response.Visibility),
            Description = response.Description,
            IsArchived = response.Archived,
            IsEmpty = response.EmptyRepo,
            IsDeleted = !string.IsNullOrWhiteSpace(response.MarkedForDeletionOn ?? response.MarkedForDeletionAt),
            CreatedAt = response.CreatedAt,
            UpdatedAt = response.UpdatedAt,
            Owner = owner,
            Project = project,
        };
    }

    private static GitLabMergeRequest MapMergeRequest(GitLabMergeRequestResponse response)
    {
        var isDraft = response.Draft ||
            response.WorkInProgress ||
            DraftTitle.IsDraft(response.Title, "Draft:", "WIP:");

        return new GitLabMergeRequest
        {
            Id = response.Id,
            Iid = response.Iid,
            Title = response.Title,
            Description = response.Description,
            SourceBranch = response.SourceBranch,
            TargetBranch = response.TargetBranch,
            State = MapPullRequestState(response, isDraft),
            IsDraft = isDraft,
            Author = response.Author?.Username ?? string.Empty,
            WebUrl = response.WebUrl,
            CreatedAt = response.CreatedAt,
            UpdatedAt = response.UpdatedAt,
            MergedAt = response.MergedAt,
            ClosedAt = response.ClosedAt,
        };
    }

    private static PullRequestState MapPullRequestState(
        GitLabMergeRequestResponse response,
        bool isDraft)
    {
        if (response.MergedAt is not null ||
            string.Equals(response.State, "merged", StringComparison.OrdinalIgnoreCase))
        {
            return PullRequestState.Merged;
        }

        if (string.Equals(response.State, "closed", StringComparison.OrdinalIgnoreCase))
        {
            return PullRequestState.Closed;
        }

        return isDraft ? PullRequestState.Draft : PullRequestState.Open;
    }
}
