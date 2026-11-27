using System.Net;

namespace VcsManager.GitLab.Internal;

internal sealed class GitLabApiException : Exception
{
    // The mapper only needs substring checks, so keep a bounded prefix of the error body.
    internal const int MaxResponseBodyLength = 2048;

    public GitLabApiException(
        HttpStatusCode statusCode,
        string responseBody,
        TimeSpan? retryAfter)
        : base($"GitLab API request failed with status {(int)statusCode} ({statusCode}).")
    {
        StatusCode = statusCode;
        ResponseBody = responseBody.Length > MaxResponseBodyLength
            ? responseBody[..MaxResponseBodyLength]
            : responseBody;
        RetryAfter = retryAfter;
    }

    public HttpStatusCode StatusCode { get; }

    public string ResponseBody { get; }

    public TimeSpan? RetryAfter { get; }
}
