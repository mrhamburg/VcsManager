using System.Globalization;
using System.Net;
using Octokit;
using Octokit.Internal;
using OctoPullRequest = Octokit.PullRequest;

namespace VcsManager.GitHub.Internal;

/// <summary>
/// Octokit-backed GitHub client. Octokit does not take a cancellation token on most
/// operations, so each call is wrapped in <c>WaitAsync</c>: a cancelled caller is released
/// promptly while <see cref="GitHubOptions.RequestTimeout"/> bounds the abandoned request.
/// Create one provider and keep it for the lifetime of the application; disposing it
/// releases the underlying HTTP client.
/// </summary>
internal sealed class OctokitGitHubApiClient : IGitHubApiClient
{
    private const string ProductName = "VcsManager";

    private readonly GitHubClient _client;
    private readonly Uri _baseAddress;
    private readonly IDisposable? _httpClient;

    internal Uri BaseAddress => _baseAddress;

    public OctokitGitHubApiClient(GitHubOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        options.Validate();
        _baseAddress = new Uri(options.BaseUrl.TrimEnd('/') + "/", UriKind.Absolute);

        // Own the HTTP client so DisposeAsync can release it.
        var httpClient = new HttpClientAdapter(() => HttpMessageHandlerFactory.CreateDefault());
        _httpClient = httpClient;
        _client = new GitHubClient(
            new Connection(
                new ProductHeaderValue(ProductName),
                _baseAddress,
                new InMemoryCredentialStore(new Credentials(options.Token)),
                httpClient,
                new SimpleJsonSerializer()));
        _client.SetRequestTimeout(options.RequestTimeout);
    }

    internal OctokitGitHubApiClient(GitHubClient client, Uri baseAddress)
    {
        _client = client;
        _baseAddress = baseAddress;
    }

    public async Task<GitHubRepository> CreateRepositoryAsync(
        string? owner,
        CreateRepositoryRequest request,
        CancellationToken cancellationToken)
    {
        var newRepository = new NewRepository(request.Name)
        {
            Description = request.Description,
            AutoInit = request.InitializeWithReadme ? true : null,
            Visibility = MapVisibility(request.Visibility),
        };

        cancellationToken.ThrowIfCancellationRequested();

        // The organization endpoint returns 404 for a personal account, so create under
        // the authenticated user when the owner is that user.
        var createForUser = owner is null || string.Equals(
            owner,
            (await _client.User.Current().WaitAsync(cancellationToken).ConfigureAwait(false)).Login,
            StringComparison.OrdinalIgnoreCase);
        var repository = await (createForUser
            ? _client.Repository.Create(newRepository)
            : _client.Repository.Create(owner!, newRepository)).WaitAsync(cancellationToken).ConfigureAwait(false);

        if (!string.IsNullOrWhiteSpace(request.DefaultBranch) &&
            !string.IsNullOrWhiteSpace(repository.DefaultBranch) &&
            !string.Equals(repository.DefaultBranch, request.DefaultBranch, StringComparison.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            repository = await _client.Repository.Edit(
                owner ?? repository.Owner.Login,
                request.Name,
                new RepositoryUpdate { DefaultBranch = request.DefaultBranch }).WaitAsync(cancellationToken).ConfigureAwait(false);
        }

        return MapRepository(repository);
    }

    public async Task SeedRepositoryAsync(
        string owner,
        string name,
        SeedRepositoryRequest request,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var repository = await _client.Repository.Get(owner, name).WaitAsync(cancellationToken).ConfigureAwait(false);
        await EnsureEmptyRepositoryAsync(owner, name, cancellationToken).ConfigureAwait(false);

        var commitMessage = request.CommitMessage ?? "Initial commit";

        // GitHub rejects the Git data API while the repository has no commits.
        // Create the branch with the first file through the Contents API, then
        // replace its tip with a single root commit that contains every file.
        var firstFile = request.Files[0];
        cancellationToken.ThrowIfCancellationRequested();
        await _client.Repository.Content.CreateFile(
            owner,
            name,
            firstFile.Path,
            new CreateFileRequest(
                commitMessage,
                Convert.ToBase64String(firstFile.Content.Span),
                request.Branch,
                convertContentToBase64: false)).WaitAsync(cancellationToken).ConfigureAwait(false);

        var treeItems = new List<NewTreeItem>(request.Files.Count);
        foreach (var file in request.Files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var blob = await _client.Git.Blob.Create(
                owner,
                name,
                new NewBlob
                {
                    Content = Convert.ToBase64String(file.Content.Span),
                    Encoding = EncodingType.Base64,
                }).WaitAsync(cancellationToken).ConfigureAwait(false);

            treeItems.Add(new NewTreeItem
            {
                Path = file.Path,
                Mode = "100644",
                Type = TreeType.Blob,
                Sha = blob.Sha,
            });
        }

        cancellationToken.ThrowIfCancellationRequested();
        var newTree = new NewTree();
        foreach (var treeItem in treeItems)
        {
            newTree.Tree.Add(treeItem);
        }

        var tree = await _client.Git.Tree.Create(owner, name, newTree).WaitAsync(cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        var commit = await _client.Git.Commit.Create(
            owner,
            name,
            new NewCommit(commitMessage, tree.Sha)).WaitAsync(cancellationToken).ConfigureAwait(false);

        cancellationToken.ThrowIfCancellationRequested();
        await _client.Git.Reference.Update(
            owner,
            name,
            $"heads/{request.Branch}",
            new ReferenceUpdate(commit.Sha, force: true)).WaitAsync(cancellationToken).ConfigureAwait(false);

        if (!string.Equals(repository.DefaultBranch, request.Branch, StringComparison.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            await _client.Repository.Edit(
                owner,
                name,
                new RepositoryUpdate { DefaultBranch = request.Branch }).WaitAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    public async Task<GitHubRepository> GetRepositoryAsync(
        string owner,
        string name,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return MapRepository(await _client.Repository.Get(owner, name).WaitAsync(cancellationToken).ConfigureAwait(false));
    }

    public async Task DeleteRepositoryAsync(
        string owner,
        string name,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await _client.Repository.Delete(owner, name).WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<GitHubPage<GitHubRepository>> ListRepositoriesAsync(
        string? owner,
        RepositoryQuery query,
        PaginationOptions pagination,
        CancellationToken cancellationToken)
    {
        var parameters = CreatePaginationParameters(pagination);

        string path;
        if (owner is null)
        {
            path = "user/repos";
            parameters["affiliation"] = "owner,collaborator,organization_member";

            if (query.Visibility is VcsVisibility.Public or VcsVisibility.Private)
            {
                parameters["visibility"] = MapVisibilityParameter(query.Visibility.Value);
            }
        }
        else
        {
            path = $"orgs/{Uri.EscapeDataString(owner)}/repos";

            if (query.Visibility is VcsVisibility.Public or VcsVisibility.Private)
            {
                parameters["type"] = MapVisibilityParameter(query.Visibility.Value);
            }
        }

        var response = await _client.Connection.Get<List<Repository>>(
            BuildUri(path),
            parameters,
            "application/vnd.github+json",
            cancellationToken).ConfigureAwait(false);
        var items = response.Body.Select(MapRepository).ToArray();

        return new GitHubPage<GitHubRepository>(items, HasNextPage(response.HttpResponse));
    }

    public async Task<GitHubPullRequest> CreatePullRequestAsync(
        string owner,
        string name,
        CreatePullRequestRequest request,
        CancellationToken cancellationToken)
    {
        var newPullRequest = new NewPullRequest(
            request.Title,
            request.SourceBranch,
            request.TargetBranch)
        {
            Body = request.Description,
            Draft = request.Draft ? true : null,
        };

        cancellationToken.ThrowIfCancellationRequested();
        return MapPullRequest(await _client.PullRequest.Create(owner, name, newPullRequest).WaitAsync(cancellationToken).ConfigureAwait(false));
    }

    public async Task<GitHubPullRequest> GetPullRequestAsync(
        string owner,
        string name,
        int number,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return MapPullRequest(await _client.PullRequest.Get(owner, name, number).WaitAsync(cancellationToken).ConfigureAwait(false));
    }

    public async Task<GitHubPage<GitHubPullRequest>> ListPullRequestsAsync(
        string owner,
        string name,
        PullRequestQuery query,
        PaginationOptions pagination,
        CancellationToken cancellationToken)
    {
        var parameters = CreatePaginationParameters(pagination);
        parameters["state"] = MapStateParameter(query.State);

        if (!string.IsNullOrWhiteSpace(query.TargetBranch))
        {
            parameters["base"] = query.TargetBranch;
        }

        var path = $"repos/{Uri.EscapeDataString(owner)}/{Uri.EscapeDataString(name)}/pulls";
        var response = await _client.Connection.Get<List<OctoPullRequest>>(
            BuildUri(path),
            parameters,
            "application/vnd.github+json",
            cancellationToken).ConfigureAwait(false);
        var items = response.Body.Select(MapPullRequest).ToArray();

        return new GitHubPage<GitHubPullRequest>(items, HasNextPage(response.HttpResponse));
    }

    public async Task<GitHubPullRequest> MergePullRequestAsync(
        string owner,
        string name,
        int number,
        MergePullRequestRequest request,
        CancellationToken cancellationToken)
    {
        var merge = new MergePullRequest
        {
            MergeMethod = MapMergeMethod(request.Method),
            CommitTitle = request.CommitTitle,
            CommitMessage = request.CommitMessage,
        };

        cancellationToken.ThrowIfCancellationRequested();
        var result = await _client.PullRequest.Merge(owner, name, number, merge).WaitAsync(cancellationToken).ConfigureAwait(false);
        if (!result.Merged)
        {
            throw new VcsConflictException(
                $"GitHub could not merge pull request #{number} in repository '{owner}/{name}': " +
                (string.IsNullOrWhiteSpace(result.Message) ? "the pull request is not mergeable." : result.Message));
        }

        cancellationToken.ThrowIfCancellationRequested();
        return MapPullRequest(await _client.PullRequest.Get(owner, name, number).WaitAsync(cancellationToken).ConfigureAwait(false));
    }

    public async Task<GitHubPullRequest> ClosePullRequestAsync(
        string owner,
        string name,
        int number,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return MapPullRequest(
            await _client.PullRequest.Update(
                owner,
                name,
                number,
                new PullRequestUpdate { State = ItemState.Closed }).WaitAsync(cancellationToken).ConfigureAwait(false));
    }

    public async Task DeleteBranchAsync(
        string owner,
        string name,
        string branch,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await _client.Git.Reference.Delete(owner, name, $"heads/{branch}").WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    public ValueTask DisposeAsync()
    {
        _httpClient?.Dispose();
        return ValueTask.CompletedTask;
    }

    private async Task EnsureEmptyRepositoryAsync(
        string owner,
        string name,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            var references = await _client.Git.Reference.GetAll(owner, name).WaitAsync(cancellationToken).ConfigureAwait(false);
            if (references.Count > 0)
            {
                throw new VcsConflictException(
                    $"Repository '{owner}/{name}' already has a commit.");
            }
        }
        catch (ApiException exception) when (exception.StatusCode == HttpStatusCode.Conflict)
        {
            // GitHub reports a conflict when the repository has no commits.
        }
    }

    private Uri BuildUri(string path)
    {
        return new Uri(_baseAddress, path);
    }

    private static Dictionary<string, string> CreatePaginationParameters(PaginationOptions pagination)
    {
        return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["page"] = pagination.Page.ToString(CultureInfo.InvariantCulture),
            ["per_page"] = pagination.PageSize.ToString(CultureInfo.InvariantCulture),
        };
    }

    private static bool HasNextPage(IResponse response)
    {
        return response.ApiInfo?.Links.ContainsKey("next") ?? false;
    }

    private static string MapStateParameter(PullRequestState? state)
    {
        return state switch
        {
            null => "all",
            PullRequestState.Open or PullRequestState.Draft => "open",
            PullRequestState.Closed or PullRequestState.Merged => "closed",
            _ => throw new ArgumentOutOfRangeException(nameof(state), state, "Unsupported pull request state."),
        };
    }

    private static string MapVisibilityParameter(VcsVisibility visibility)
    {
        return visibility == VcsVisibility.Public ? "public" : "private";
    }

    private static RepositoryVisibility MapVisibility(VcsVisibility visibility)
    {
        return visibility switch
        {
            VcsVisibility.Internal => RepositoryVisibility.Internal,
            VcsVisibility.Public => RepositoryVisibility.Public,
            VcsVisibility.Private => RepositoryVisibility.Private,
            _ => throw new ArgumentOutOfRangeException(nameof(visibility), visibility, "Unsupported repository visibility."),
        };
    }

    private static PullRequestMergeMethod MapMergeMethod(MergeMethod method)
    {
        return method switch
        {
            MergeMethod.Merge => PullRequestMergeMethod.Merge,
            MergeMethod.Squash => PullRequestMergeMethod.Squash,
            MergeMethod.Rebase => PullRequestMergeMethod.Rebase,
            _ => throw new ArgumentOutOfRangeException(nameof(method), method, "Unsupported merge method."),
        };
    }

    private static GitHubRepository MapRepository(Repository repository)
    {
        return new GitHubRepository
        {
            Id = repository.Id,
            Name = repository.Name,
            Owner = repository.Owner?.Login ?? string.Empty,
            FullName = repository.FullName,
            HtmlUrl = repository.HtmlUrl,
            DefaultBranch = repository.DefaultBranch,
            Visibility = MapVisibility(repository),
            Description = repository.Description,
            IsArchived = repository.Archived,
            CreatedAt = repository.CreatedAt,
            UpdatedAt = repository.UpdatedAt,
        };
    }

    private static VcsVisibility MapVisibility(Repository repository)
    {
        if (repository.Visibility is { } visibility)
        {
            return visibility switch
            {
                RepositoryVisibility.Internal => VcsVisibility.Internal,
                RepositoryVisibility.Public => VcsVisibility.Public,
                _ => VcsVisibility.Private,
            };
        }

        return repository.Private ? VcsVisibility.Private : VcsVisibility.Public;
    }

    private static GitHubPullRequest MapPullRequest(OctoPullRequest pullRequest)
    {
        return new GitHubPullRequest
        {
            Id = pullRequest.Id,
            Number = pullRequest.Number,
            Title = pullRequest.Title,
            Description = pullRequest.Body,
            SourceBranch = pullRequest.Head.Ref,
            TargetBranch = pullRequest.Base.Ref,
            State = MapPullRequestState(pullRequest),
            IsDraft = pullRequest.Draft,
            Author = pullRequest.User?.Login ?? string.Empty,
            HtmlUrl = pullRequest.HtmlUrl,
            CreatedAt = pullRequest.CreatedAt,
            UpdatedAt = pullRequest.UpdatedAt,
            MergedAt = pullRequest.MergedAt,
            ClosedAt = pullRequest.ClosedAt,
            SourceBranchIsFromFork = IsFromFork(pullRequest),
        };
    }

    private static PullRequestState MapPullRequestState(OctoPullRequest pullRequest)
    {
        if (pullRequest.Merged || pullRequest.MergedAt is not null)
        {
            return PullRequestState.Merged;
        }

        if (pullRequest.State == ItemState.Closed)
        {
            return PullRequestState.Closed;
        }

        return pullRequest.Draft ? PullRequestState.Draft : PullRequestState.Open;
    }

    internal static bool IsFromFork(OctoPullRequest pullRequest)
    {
        if (pullRequest.Head?.Repository is not { } headRepository)
        {
            return true;
        }

        if (pullRequest.Base?.Repository is { } baseRepository)
        {
            return !string.Equals(
                headRepository.FullName,
                baseRepository.FullName,
                StringComparison.OrdinalIgnoreCase);
        }

        return headRepository.Fork;
    }
}
