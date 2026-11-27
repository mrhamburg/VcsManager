using System.Net;
using Octokit;
using VcsManager.GitHub.Internal;

namespace VcsManager.GitHub.Tests;

public sealed class GitHubExceptionMapperTests
{
    [Fact]
    public void MapRepository_NotFound_MapsToRepositoryNotFoundException()
    {
        var exception = new ApiException("Not Found", HttpStatusCode.NotFound);

        var mapped = GitHubExceptionMapper.MapRepository(
            exception,
            "GetRepository",
            "test-owner",
            "test-repo");

        var notFound = Assert.IsType<RepositoryNotFoundException>(mapped);
        Assert.Equal("test-owner", notFound.Owner);
        Assert.Equal("test-repo", notFound.Name);
        Assert.Same(exception, notFound.InnerException);
    }

    [Fact]
    public void MapPullRequest_NotFound_MapsToPullRequestNotFoundException()
    {
        var exception = new ApiException("Not Found", HttpStatusCode.NotFound);
        var repository = new RepositoryRef { Owner = "test-owner", Name = "test-repo" };

        var mapped = GitHubExceptionMapper.MapPullRequest(
            exception,
            "GetPullRequest",
            repository,
            7);

        var notFound = Assert.IsType<PullRequestNotFoundException>(mapped);
        Assert.Equal(7, notFound.Number);
        Assert.Same(exception, notFound.InnerException);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, typeof(VcsAuthenticationException))]
    [InlineData(HttpStatusCode.Forbidden, typeof(VcsAuthorizationException))]
    [InlineData(HttpStatusCode.MethodNotAllowed, typeof(VcsUnsupportedOperationException))]
    [InlineData(HttpStatusCode.Conflict, typeof(VcsConflictException))]
    [InlineData(HttpStatusCode.TooManyRequests, typeof(VcsRateLimitException))]
    [InlineData(HttpStatusCode.InternalServerError, typeof(VcsProviderException))]
    public void MapRepository_MapsStatusCodes(HttpStatusCode statusCode, Type expectedType)
    {
        var exception = new ApiException("Failure", statusCode);

        var mapped = GitHubExceptionMapper.MapRepository(
            exception,
            "GetRepository",
            "test-owner",
            "test-repo");

        Assert.IsType(expectedType, mapped);
        Assert.Same(exception, mapped.InnerException);

        if (expectedType == typeof(VcsProviderException) && (int)statusCode >= 500)
        {
            Assert.True(((VcsProviderException)mapped).IsTransient);
        }
    }

    [Fact]
    public void MapRepository_UnprocessableEntityValidation_MapsToNonTransientProviderException()
    {
        var exception = new ApiException("Validation Failed", HttpStatusCode.UnprocessableEntity);

        var mapped = GitHubExceptionMapper.MapRepository(exception, "CreatePullRequest", "owner", "repo");

        var providerException = Assert.IsType<VcsProviderException>(mapped);
        Assert.False(providerException.IsTransient);
        Assert.Same(exception, providerException.InnerException);
    }

    [Theory]
    [InlineData("""{"message":"Repository creation failed.","errors":[{"resource":"Repository","code":"custom","field":"name","message":"name already exists on this account"}]}""")]
    [InlineData("""{"message":"Validation Failed","errors":[{"resource":"Issue","code":"already_exists","field":"head"}]}""")]
    [InlineData("""{"message":"Validation Failed","errors":[{"resource":"PullRequest","code":"custom","message":"A pull request already exists for owner:feature."}]}""")]
    [InlineData("""{"message":"Reference already exists"}""")]
    public void MapRepository_UnprocessableEntityAlreadyExists_MapsToConflict(string body)
    {
        var exception = new ApiValidationException(new TestResponse(
            HttpStatusCode.UnprocessableEntity,
            body,
            new Dictionary<string, string>()));

        var mapped = GitHubExceptionMapper.MapRepository(exception, "CreateRepository", "owner", "repo");

        Assert.IsType<VcsConflictException>(mapped);
    }

    [Fact]
    public void MapRepository_UnprocessableEntityWithOtherValidationErrors_MapsToProviderException()
    {
        var exception = new ApiValidationException(new TestResponse(
            HttpStatusCode.UnprocessableEntity,
            """{"message":"Validation Failed","errors":[{"resource":"PullRequest","code":"invalid","field":"base"}]}""",
            new Dictionary<string, string>()));

        var mapped = GitHubExceptionMapper.MapRepository(exception, "CreatePullRequest", "owner", "repo");

        Assert.IsNotType<VcsConflictException>(Assert.IsType<VcsProviderException>(mapped));
    }

    [Fact]
    public void MapRepository_PrimaryRateLimit_UsesResetWhenRetryAfterIsMissing()
    {
        var reset = DateTimeOffset.UtcNow.AddSeconds(120).ToUnixTimeSeconds();
        var exception = new RateLimitExceededException(RateLimitResponse(
            ("X-RateLimit-Limit", "60"),
            ("X-RateLimit-Remaining", "0"),
            ("X-RateLimit-Reset", reset.ToString(System.Globalization.CultureInfo.InvariantCulture))));

        var mapped = GitHubExceptionMapper.MapRepository(exception, "GetRepository", "owner", "repo");

        var rateLimit = Assert.IsType<VcsRateLimitException>(mapped);
        Assert.InRange(rateLimit.RetryAfter!.Value, TimeSpan.FromSeconds(100), TimeSpan.FromSeconds(120));
    }

    [Fact]
    public void MapRepository_PrimaryRateLimit_PrefersRetryAfterHeader()
    {
        var reset = DateTimeOffset.UtcNow.AddSeconds(3600).ToUnixTimeSeconds();
        var exception = new RateLimitExceededException(RateLimitResponse(
            ("Retry-After", "7"),
            ("X-RateLimit-Limit", "60"),
            ("X-RateLimit-Remaining", "0"),
            ("X-RateLimit-Reset", reset.ToString(System.Globalization.CultureInfo.InvariantCulture))));

        var mapped = GitHubExceptionMapper.MapRepository(exception, "GetRepository", "owner", "repo");

        Assert.Equal(TimeSpan.FromSeconds(7), Assert.IsType<VcsRateLimitException>(mapped).RetryAfter);
    }

    [Fact]
    public void MapRepository_SecondaryRateLimit_UsesRetryAfterHeader()
    {
        var exception = new SecondaryRateLimitExceededException(RateLimitResponse(("retry-after", "30")));

        var mapped = GitHubExceptionMapper.MapRepository(exception, "GetRepository", "owner", "repo");

        var rateLimit = Assert.IsType<VcsRateLimitException>(mapped);
        Assert.Equal(TimeSpan.FromSeconds(30), rateLimit.RetryAfter);
        Assert.Same(exception, rateLimit.InnerException);
    }

    [Fact]
    public void MapRepository_SecondaryRateLimit_SupportsHttpDateRetryAfter()
    {
        var date = DateTimeOffset.UtcNow.AddMinutes(5).ToString("R");
        var exception = new SecondaryRateLimitExceededException(RateLimitResponse(("Retry-After", date)));

        var mapped = GitHubExceptionMapper.MapRepository(exception, "GetRepository", "owner", "repo");

        var rateLimit = Assert.IsType<VcsRateLimitException>(mapped);
        Assert.InRange(rateLimit.RetryAfter!.Value, TimeSpan.FromMinutes(4), TimeSpan.FromMinutes(5));
    }

    [Fact]
    public void MapRepository_SecondaryRateLimitWithoutHeaders_HasNoRetryAfter()
    {
        var exception = new SecondaryRateLimitExceededException(RateLimitResponse());

        var mapped = GitHubExceptionMapper.MapRepository(exception, "GetRepository", "owner", "repo");

        Assert.Null(Assert.IsType<VcsRateLimitException>(mapped).RetryAfter);
    }

    [Fact]
    public void MapRepository_TooManyRequestsWithRetryAfter_UsesHeader()
    {
        var exception = new ApiException(new TestResponse(
            HttpStatusCode.TooManyRequests,
            """{"message":"Too many requests"}""",
            new Dictionary<string, string> { ["Retry-After"] = "12" }));

        var mapped = GitHubExceptionMapper.MapRepository(exception, "GetRepository", "owner", "repo");

        Assert.Equal(TimeSpan.FromSeconds(12), Assert.IsType<VcsRateLimitException>(mapped).RetryAfter);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, "Not Found", true)]
    [InlineData(HttpStatusCode.UnprocessableEntity, "Reference does not exist", true)]
    [InlineData(HttpStatusCode.UnprocessableEntity, "Validation Failed", false)]
    [InlineData(HttpStatusCode.Forbidden, "Forbidden", false)]
    [InlineData(HttpStatusCode.InternalServerError, "Reference does not exist", false)]
    public void IsMissingReference_ClassifiesStatusAndMessage(
        HttpStatusCode status,
        string message,
        bool expected)
    {
        Assert.Equal(
            expected,
            GitHubExceptionMapper.IsMissingReference(new ApiException(message, status)));
    }

    [Fact]
    public void MapOperation_NetworkFailure_MapsToProviderException()
    {
        var exception = new HttpRequestException("Network failure");

        var mapped = GitHubExceptionMapper.MapOperation(exception, "ListRepositories");

        var providerException = Assert.IsType<VcsProviderException>(mapped);
        Assert.True(providerException.IsTransient);
        Assert.Same(exception, mapped.InnerException);
    }

    [Theory]
    [InlineData(typeof(TaskCanceledException))]
    [InlineData(typeof(OperationCanceledException))]
    public void MapOperation_RequestTimeout_MapsToTransientProviderException(Type exceptionType)
    {
        var exception = (Exception)Activator.CreateInstance(exceptionType, "A timeout occurred")!;

        var mapped = GitHubExceptionMapper.MapOperation(exception, "ListRepositories");

        var providerException = Assert.IsType<VcsProviderException>(mapped);
        Assert.True(providerException.IsTransient);
        Assert.Contains("timed out", providerException.Message);
        Assert.Same(exception, providerException.InnerException);
    }

    [Fact]
    public void MapOperation_VcsException_IsNotRewrapped()
    {
        var exception = new VcsConflictException("Already mapped");

        var mapped = GitHubExceptionMapper.MapOperation(exception, "MergePullRequest");

        Assert.Same(exception, mapped);
    }

    private static TestResponse RateLimitResponse(params (string Name, string Value)[] headers)
    {
        return new TestResponse(
            HttpStatusCode.Forbidden,
            """{"message":"rate limit"}""",
            headers.ToDictionary(header => header.Name, header => header.Value, StringComparer.OrdinalIgnoreCase));
    }

    [Fact]
    public void MapBranch_NotFound_MapsToBranchNotFoundException()
    {
        var exception = new ApiException("Not Found", HttpStatusCode.NotFound);

        var mapped = GitHubExceptionMapper.MapBranch(
            exception,
            "DeleteSourceBranch",
            "test-owner",
            "test-repo",
            "feature");

        var notFound = Assert.IsType<VcsNotFoundException>(mapped);
        Assert.Equal("branch", notFound.Resource);
        Assert.Same(exception, notFound.InnerException);
    }
}
