using VcsManager.AzureDevOps.Internal;
using VcsManager.Internal;

namespace VcsManager.AzureDevOps;

/// <summary>
/// Azure DevOps implementation of <see cref="IVcsProvider"/>.
/// </summary>
public sealed class AzureDevOpsProvider : IVcsProvider
{
    private readonly IAzureDevOpsApiClient _client;
    private readonly AzureDevOpsOptions _options;

    /// <summary>
    /// Initializes a new instance of the <see cref="AzureDevOpsProvider"/> class.
    /// </summary>
    /// <param name="options">The Azure DevOps options.</param>
    /// <exception cref="ArgumentNullException"><paramref name="options"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The options are invalid.</exception>
    public AzureDevOpsProvider(AzureDevOpsOptions options)
        : this(CreateClient(options), options)
    {
    }

    internal AzureDevOpsProvider(IAzureDevOpsApiClient client, AzureDevOpsOptions options)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(options);
        _client = client;
        _options = options;
    }

    /// <inheritdoc/>
    public async Task<VcsRepository> CreateRepositoryAsync(
        CreateRepositoryRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ValidateCreateRepositoryRequest(request);

        var owner = ResolveOwner(request.Owner);
        var project = ResolveProject(request.Project);
        var name = AzureDevOpsApiClient.RequireSegment(request.Name, nameof(request));

        return await ProviderOperation.ExecuteAsync(
            async token => AzureDevOpsMapper.ToRepository(
                await _client.CreateRepositoryAsync(
                    project,
                    request with { Name = name },
                    token).ConfigureAwait(false)),
            exception => AzureDevOpsExceptionMapper.MapRepository(
                exception,
                "CreateRepository",
                owner,
                project,
                name),
            cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async Task SeedRepositoryAsync(
        RepositoryRef repository,
        SeedRepositoryRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var normalized = SeedRequestValidator.Normalize(request);
        var (owner, project, name) = ResolveRepository(repository);

        await ProviderOperation.ExecuteAsync(
            token => _client.SeedRepositoryAsync(project, name, normalized, token),
            exception => AzureDevOpsExceptionMapper.MapRepository(
                exception,
                "SeedRepository",
                owner,
                project,
                name),
            cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async Task<VcsRepository> GetRepositoryAsync(
        RepositoryRef repository,
        CancellationToken cancellationToken = default)
    {
        var (owner, project, name) = ResolveRepository(repository);

        return await ProviderOperation.ExecuteAsync(
            async token => AzureDevOpsMapper.ToRepository(
                await _client.GetRepositoryAsync(project, name, token).ConfigureAwait(false)),
            exception => AzureDevOpsExceptionMapper.MapRepository(
                exception,
                "GetRepository",
                owner,
                project,
                name),
            cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async Task<PagedResult<VcsRepository>> ListRepositoriesAsync(
        RepositoryQuery? query = null,
        PaginationOptions? pagination = null,
        CancellationToken cancellationToken = default)
    {
        query = QueryNormalization.Normalize(query ?? new RepositoryQuery());
        pagination ??= new PaginationOptions();

        var owner = ResolveOwner(query.Owner);
        var project = string.IsNullOrWhiteSpace(query.Project)
            ? _options.DefaultProject
            : query.Project;
        project = string.IsNullOrWhiteSpace(project) ? null : project.Trim();

        return await ProviderOperation.ExecuteAsync(
            async token =>
            {
                var page = await _client.ListRepositoriesAsync(
                    project,
                    query,
                    pagination,
                    token).ConfigureAwait(false);

                return new PagedResult<VcsRepository>
                {
                    Items = page.Items
                        .Select(AzureDevOpsMapper.ToRepository)
                        .ToArray(),
                    Page = pagination.Page,
                    PageSize = pagination.PageSize,
                    TotalCount = page.TotalCount,
                    HasNextPage = page.HasNextPage,
                };
            },
            exception => AzureDevOpsExceptionMapper.MapOperation(exception, "ListRepositories"),
            cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async Task DeleteRepositoryAsync(
        RepositoryRef repository,
        CancellationToken cancellationToken = default)
    {
        var (owner, project, name) = ResolveRepository(repository);

        await ProviderOperation.ExecuteAsync(
            token => _client.DeleteRepositoryAsync(project, name, token),
            exception => AzureDevOpsExceptionMapper.MapRepository(
                exception,
                "DeleteRepository",
                owner,
                project,
                name),
            cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async Task<bool> RepositoryExistsAsync(
        RepositoryRef repository,
        CancellationToken cancellationToken = default)
    {
        var (owner, project, name) = ResolveRepository(repository);

        try
        {
            return await ProviderOperation.ExecuteAsync(
                async token =>
                {
                    await _client.GetRepositoryAsync(project, name, token).ConfigureAwait(false);
                    return true;
                },
                exception => AzureDevOpsExceptionMapper.MapRepository(
                    exception,
                    "RepositoryExists",
                    owner,
                    project,
                    name),
                cancellationToken).ConfigureAwait(false);
        }
        catch (RepositoryNotFoundException)
        {
            return false;
        }
    }

    /// <inheritdoc/>
    public async Task<PullRequest> CreatePullRequestAsync(
        RepositoryRef repository,
        CreatePullRequestRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var (owner, project, name) = ResolveRepository(repository);
        ValidateCreatePullRequestRequest(request);
        request = request with { Title = request.Title.Trim() };

        return await ProviderOperation.ExecuteAsync(
            async token => AzureDevOpsMapper.ToPullRequest(
                await _client.CreatePullRequestAsync(project, name, request, token).ConfigureAwait(false)),
            exception => AzureDevOpsExceptionMapper.MapRepository(
                exception,
                "CreatePullRequest",
                owner,
                project,
                name),
            cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async Task<PullRequest> GetPullRequestAsync(
        RepositoryRef repository,
        int number,
        CancellationToken cancellationToken = default)
    {
        var (owner, project, name) = ResolveRepository(repository);
        RequestValidation.ValidatePullRequestNumber(number);
        var resolved = RepositoryRefOf(owner, project, name);

        return await ProviderOperation.ExecuteAsync(
            async token => AzureDevOpsMapper.ToPullRequest(
                await _client.GetPullRequestAsync(project, name, number, token).ConfigureAwait(false)),
            exception => AzureDevOpsExceptionMapper.MapPullRequest(
                exception,
                "GetPullRequest",
                resolved,
                number),
            cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async Task<PagedResult<PullRequest>> ListPullRequestsAsync(
        RepositoryRef repository,
        PullRequestQuery? query = null,
        PaginationOptions? pagination = null,
        CancellationToken cancellationToken = default)
    {
        var (owner, project, name) = ResolveRepository(repository);
        query = QueryNormalization.Normalize(query ?? new PullRequestQuery());
        pagination ??= new PaginationOptions();

        return await ProviderOperation.ExecuteAsync(
            async token =>
            {
                var page = await _client.ListPullRequestsAsync(
                    project,
                    name,
                    query,
                    pagination,
                    token).ConfigureAwait(false);

                return new PagedResult<PullRequest>
                {
                    Items = page.Items
                        .Where(pullRequest => QueryMatcher.Matches(query, pullRequest.State, pullRequest.Author, pullRequest.SourceBranch, pullRequest.TargetBranch))
                        .Select(AzureDevOpsMapper.ToPullRequest)
                        .ToArray(),
                    Page = pagination.Page,
                    PageSize = pagination.PageSize,
                    TotalCount = page.TotalCount,
                    HasNextPage = page.HasNextPage,
                };
            },
            exception => AzureDevOpsExceptionMapper.MapRepository(
                exception,
                "ListPullRequests",
                owner,
                project,
                name),
            cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async Task<PullRequest> MergePullRequestAsync(
        RepositoryRef repository,
        int number,
        MergePullRequestRequest? request = null,
        CancellationToken cancellationToken = default)
    {
        var (owner, project, name) = ResolveRepository(repository);
        RequestValidation.ValidatePullRequestNumber(number);
        request ??= new MergePullRequestRequest();
        RequestValidation.ValidateMergeMethod(request.Method);
        var resolved = RepositoryRefOf(owner, project, name);

        var current = await ProviderOperation.ExecuteAsync(
            token => _client.GetPullRequestAsync(project, name, number, token),
            exception => AzureDevOpsExceptionMapper.MapPullRequest(
                exception,
                "MergePullRequest",
                resolved,
                number),
            cancellationToken).ConfigureAwait(false);

        if (current.State is PullRequestState.Merged or PullRequestState.Closed)
        {
            throw new VcsConflictException(
                $"Pull request #{number} in repository '{resolved.Name}' is not active.");
        }

        if (string.IsNullOrWhiteSpace(current.SourceCommitId))
        {
            throw new VcsConflictException(
                $"Pull request #{number} in repository '{resolved.Name}' has no source commit to complete.");
        }

        return await ProviderOperation.ExecuteAsync(
            async token => AzureDevOpsMapper.ToPullRequest(
                await _client.CompletePullRequestAsync(
                    project,
                    name,
                    number,
                    current.SourceCommitId,
                    request,
                    token).ConfigureAwait(false)),
            exception => AzureDevOpsExceptionMapper.MapMergePullRequest(
                exception,
                "MergePullRequest",
                resolved,
                number),
            cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async Task<PullRequest> ClosePullRequestAsync(
        RepositoryRef repository,
        int number,
        CancellationToken cancellationToken = default)
    {
        var (owner, project, name) = ResolveRepository(repository);
        RequestValidation.ValidatePullRequestNumber(number);
        var resolved = RepositoryRefOf(owner, project, name);

        var current = await ProviderOperation.ExecuteAsync(
            token => _client.GetPullRequestAsync(project, name, number, token),
            exception => AzureDevOpsExceptionMapper.MapPullRequest(
                exception,
                "ClosePullRequest",
                resolved,
                number),
            cancellationToken).ConfigureAwait(false);

        if (current.State is PullRequestState.Closed or PullRequestState.Merged)
        {
            return AzureDevOpsMapper.ToPullRequest(current);
        }

        return await ProviderOperation.ExecuteAsync(
            async token => AzureDevOpsMapper.ToPullRequest(
                await _client.AbandonPullRequestAsync(project, name, number, token).ConfigureAwait(false)),
            exception => AzureDevOpsExceptionMapper.MapPullRequest(
                exception,
                "ClosePullRequest",
                resolved,
                number),
            cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public ValueTask DisposeAsync()
    {
        return _client.DisposeAsync();
    }

    private string ResolveProject(string? project)
    {
        var resolved = string.IsNullOrWhiteSpace(project) ? _options.DefaultProject : project;

        if (string.IsNullOrWhiteSpace(resolved))
        {
            throw new ArgumentException(
                "An Azure DevOps team project is required. Set Project or AzureDevOpsOptions.DefaultProject.",
                nameof(project));
        }

        return AzureDevOpsApiClient.RequireSegment(resolved, nameof(project));
    }

    private string ResolveOwner(string? owner)
    {
        var organization = _options.GetOrganizationName();
        var resolved = string.IsNullOrWhiteSpace(owner) ? organization : owner.Trim();

        if (!string.Equals(resolved, organization, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException(
                $"The repository owner must match the configured Azure DevOps organization '{organization}'.",
                nameof(owner));
        }

        return resolved;
    }

    private (string Owner, string Project, string Name) ResolveRepository(RepositoryRef repository)
    {
        ArgumentNullException.ThrowIfNull(repository);

        var owner = ResolveOwner(repository.Owner);
        var project = ResolveProject(repository.Project);
        var name = AzureDevOpsApiClient.RequireSegment(
            RequestValidation.RequireValue(repository.Name, "A repository name is required.", nameof(repository)),
            nameof(repository));

        return (owner, project, name);
    }

    private static void ValidateCreateRepositoryRequest(CreateRepositoryRequest request)
    {
        RequestValidation.RequireValue(request.Name, "A repository name is required.", nameof(request));

        // Azure DevOps repositories are private to the project, so a public or
        // internal repository cannot be created.
        if (request.Visibility != VcsVisibility.Private)
        {
            throw new VcsUnsupportedOperationException(
                VcsProviderNames.AzureDevOps,
                $"CreateRepository with {request.Visibility} visibility");
        }

        if (request.InitializeWithReadme)
        {
            throw new VcsUnsupportedOperationException(
                VcsProviderNames.AzureDevOps,
                "CreateRepository with InitializeWithReadme");
        }
    }

    private static void ValidateCreatePullRequestRequest(CreatePullRequestRequest request)
    {
        RequestValidation.RequireValue(request.Title, "A pull request title is required.", nameof(request));
        RequestValidation.RequireValue(request.SourceBranch, "A pull request source branch is required.", nameof(request));
        RequestValidation.RequireValue(request.TargetBranch, "A pull request target branch is required.", nameof(request));
    }

    private static IAzureDevOpsApiClient CreateClient(AzureDevOpsOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();
        return new AzureDevOpsApiClient(options);
    }

    private static RepositoryRef RepositoryRefOf(string owner, string project, string name)
    {
        return new RepositoryRef { Owner = owner, Project = project, Name = name };
    }
}
