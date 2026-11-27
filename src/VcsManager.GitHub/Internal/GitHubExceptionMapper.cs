using System.Globalization;
using System.Net;
using Octokit;
using VcsManager.Internal;

namespace VcsManager.GitHub.Internal;

internal static class GitHubExceptionMapper
{
    public static Exception MapRepository(
        Exception exception,
        string operation,
        string? owner,
        string name)
    {
        return Map(
            exception,
            operation,
            $"repository '{FormatRepositoryName(owner, name)}'",
            inner => new RepositoryNotFoundException(owner, null, name, inner));
    }

    public static Exception MapPullRequest(
        Exception exception,
        string operation,
        RepositoryRef repository,
        int number)
    {
        return Map(
            exception,
            operation,
            $"pull request #{number} in repository '{FormatRepositoryName(repository)}'",
            inner => new PullRequestNotFoundException(repository, number, inner));
    }

    public static Exception MapBranch(
        Exception exception,
        string operation,
        string owner,
        string name,
        string branch)
    {
        return Map(
            exception,
            operation,
            $"branch '{branch}' in repository '{FormatRepositoryName(owner, name)}'",
            inner => new VcsNotFoundException(
                "branch",
                $"Branch '{branch}' was not found in repository '{FormatRepositoryName(owner, name)}'.",
                inner));
    }

    public static bool IsInternalVisibilityUnsupported(Exception exception)
    {
        return exception is ApiException { StatusCode: HttpStatusCode.UnprocessableEntity } apiException &&
            ApiErrorContains(apiException, "internal");
    }

    /// <summary>
    /// Returns <see langword="true"/> when the exception is the result of deleting a
    /// reference that no longer exists (404, or 422 "Reference does not exist").
    /// </summary>
    public static bool IsMissingReference(Exception exception)
    {
        return exception is ApiException { StatusCode: HttpStatusCode.NotFound } ||
            (exception is ApiException { StatusCode: HttpStatusCode.UnprocessableEntity } apiException &&
                ApiErrorContains(apiException, "reference does not exist"));
    }

    public static Exception MapOperation(Exception exception, string operation)
    {
        return Map(
            exception,
            operation,
            "the GitHub API",
            inner => new VcsNotFoundException(
                "resource",
                FormatMessage(operation, "the GitHub API"),
                inner));
    }

    private static Exception Map(
        Exception exception,
        string operation,
        string target,
        Func<Exception, Exception> notFound)
    {
        if (exception is VcsProviderException)
        {
            return exception;
        }

        var message = FormatMessage(operation, target);

        return exception switch
        {
            RateLimitExceededException rateLimit => new VcsRateLimitException(
                $"{message}: {rateLimit.Message}",
                GetRetryAfter(rateLimit),
                rateLimit),
            SecondaryRateLimitExceededException secondaryRateLimit => new VcsRateLimitException(
                $"{message}: {secondaryRateLimit.Message}",
                GetRetryAfter(secondaryRateLimit),
                secondaryRateLimit),
            AuthorizationException authorization => new VcsAuthenticationException(
                $"{message}: {authorization.Message}",
                authorization),
            NotFoundException notFoundException => notFound(notFoundException),
            ForbiddenException forbidden => new VcsAuthorizationException(
                $"{message}: {forbidden.Message}",
                forbidden),
            PullRequestNotMergeableException conflict => new VcsConflictException(
                $"{message}: {conflict.Message}",
                conflict),
            PullRequestMismatchException conflict => new VcsConflictException(
                $"{message}: {conflict.Message}",
                conflict),
            ApiException api => MapApiException(api, operation, message, notFound),
            HttpRequestException http => new VcsProviderException(
                $"{message}: {http.Message}",
                http,
                isTransient: true),
            TimeoutException timeout => new VcsProviderException(
                $"{message}: {timeout.Message}",
                timeout,
                isTransient: true),
            OperationCanceledException canceled => new VcsProviderException(
                $"{message}: the request timed out.",
                canceled,
                isTransient: true),
            _ => new VcsProviderException($"{message}: {exception.Message}", exception),
        };
    }

    private static Exception MapApiException(
        ApiException exception,
        string operation,
        string message,
        Func<Exception, Exception> notFound)
    {
        return exception.StatusCode switch
        {
            HttpStatusCode.Unauthorized => new VcsAuthenticationException(
                $"{message}: {exception.Message}",
                exception),
            HttpStatusCode.Forbidden => new VcsAuthorizationException(
                $"{message}: {exception.Message}",
                exception),
            HttpStatusCode.NotFound => notFound(exception),
            HttpStatusCode.MethodNotAllowed => new VcsUnsupportedOperationException(
                VcsProviderNames.GitHub,
                operation,
                exception),
            HttpStatusCode.Conflict => new VcsConflictException(
                $"{message}: {exception.Message}",
                exception),
            HttpStatusCode.UnprocessableEntity when IsAlreadyExists(exception) => new VcsConflictException(
                $"{message}: {exception.Message}",
                exception),
            HttpStatusCode.UnprocessableEntity => new VcsProviderException(
                $"{message}: {exception.Message}",
                exception),
            HttpStatusCode.TooManyRequests => new VcsRateLimitException(
                $"{message}: {exception.Message}",
                GetRetryAfter(exception),
                exception),
            >= HttpStatusCode.InternalServerError => new VcsProviderException(
                $"{message}: {exception.Message}",
                exception,
                isTransient: true),
            _ => new VcsProviderException($"{message}: {exception.Message}", exception),
        };
    }

    private static bool IsAlreadyExists(ApiException exception)
    {
        return ApiErrorContains(exception, "already exists", "already_exists", "already been taken");
    }

    private static bool ApiErrorContains(ApiException exception, params string[] terms)
    {
        return terms.Any(term =>
            exception.Message.Contains(term, StringComparison.OrdinalIgnoreCase) ||
            exception.ApiError?.Message?.Contains(term, StringComparison.OrdinalIgnoreCase) == true ||
            exception.ApiError?.Errors?.Any(detail =>
                detail.Message?.Contains(term, StringComparison.OrdinalIgnoreCase) == true ||
                detail.Code?.Contains(term, StringComparison.OrdinalIgnoreCase) == true) == true);
    }

    // Secondary limits and 429 responses carry Retry-After; primary limits carry
    // only the x-ratelimit-reset epoch, so fall back to it. Null when neither is present.
    private static TimeSpan? GetRetryAfter(ApiException exception)
    {
        if (GetHeader(exception, "Retry-After") is { } retryAfter)
        {
            using var response = new HttpResponseMessage();
            response.Headers.TryAddWithoutValidation("Retry-After", retryAfter);
            if (ProviderHttp.GetRetryAfter(response) is { } delay)
            {
                return delay;
            }
        }

        if (long.TryParse(
                GetHeader(exception, "X-RateLimit-Reset"),
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out var epochSeconds))
        {
            var untilReset = DateTimeOffset.FromUnixTimeSeconds(epochSeconds) - DateTimeOffset.UtcNow;
            return untilReset > TimeSpan.Zero ? untilReset : TimeSpan.Zero;
        }

        return null;
    }

    private static string? GetHeader(ApiException exception, string name)
    {
        var value = exception.HttpResponse?.Headers
            .FirstOrDefault(header => string.Equals(header.Key, name, StringComparison.OrdinalIgnoreCase))
            .Value;

        return string.IsNullOrWhiteSpace(value) ? null : value;
    }

    private static string FormatMessage(string operation, string target)
    {
        return $"GitHub {operation} failed for {target}.";
    }

    private static string FormatRepositoryName(string? owner, string name)
    {
        return string.IsNullOrWhiteSpace(owner) ? name : $"{owner}/{name}";
    }

    private static string FormatRepositoryName(RepositoryRef repository)
    {
        return FormatRepositoryName(repository.Owner, repository.Name);
    }
}
