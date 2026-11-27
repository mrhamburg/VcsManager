using System.Net;
using Octokit;
using Octokit.Internal;
using VcsManager.GitHub.Internal;

namespace VcsManager.GitHub.Tests;

/// <summary>
/// Replaces Octokit's HTTP layer so the real <see cref="GitHubClient"/> runs against canned responses.
/// </summary>
internal sealed class OctokitTestHttpClient : IHttpClient
{
    private static readonly Uri BaseAddress = new("https://github.test/api/v3/");

    private readonly Func<IRequest, Task<IResponse>> _respond;

    public OctokitTestHttpClient(Func<IRequest, IResponse> respond)
        : this(request => Task.FromResult(respond(request)))
    {
    }

    public OctokitTestHttpClient(Func<IRequest, Task<IResponse>> respond)
    {
        _respond = respond;
    }

    public List<IRequest> Requests { get; } = [];

    public IRequest LastRequest => Requests[^1];

    public static IResponse Json(
        string json,
        HttpStatusCode status = HttpStatusCode.OK,
        params (string Name, string Value)[] headers)
    {
        return new TestResponse(
            status,
            json,
            headers.ToDictionary(header => header.Name, header => header.Value, StringComparer.OrdinalIgnoreCase));
    }

    public static OctokitGitHubApiClient CreateClient(OctokitTestHttpClient http)
    {
        var connection = new Connection(
            new ProductHeaderValue("VcsManager.Tests"),
            BaseAddress,
            new InMemoryCredentialStore(new Credentials("test-token")),
            http,
            new SimpleJsonSerializer());

        return new OctokitGitHubApiClient(new GitHubClient(connection), BaseAddress);
    }

    public static string PathOf(IRequest request)
    {
        return new Uri(request.BaseAddress, request.Endpoint).AbsolutePath;
    }

    public static Dictionary<string, string> QueryOf(IRequest request)
    {
        // Octokit appends GET parameters to the endpoint before it builds the request.
        var query = new Uri(request.BaseAddress, request.Endpoint).Query.TrimStart('?');
        return query
            .Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Select(part => part.Split('=', 2))
            .ToDictionary(
                part => Uri.UnescapeDataString(part[0]),
                part => Uri.UnescapeDataString(part[1]),
                StringComparer.Ordinal);
    }

    public Task<IResponse> Send(
        IRequest request,
        CancellationToken cancellationToken,
        Func<object, object>? preprocessResponseBody = null)
    {
        Requests.Add(request);
        return _respond(request);
    }

    public void SetRequestTimeout(TimeSpan timeout)
    {
    }

    public void Dispose()
    {
    }
}

/// <summary>
/// Octokit's own response type is internal, so this one builds the API info (links and
/// rate limit) from the headers the same way Octokit does.
/// </summary>
internal sealed class TestResponse : IResponse
{
    public TestResponse(HttpStatusCode statusCode, string body, Dictionary<string, string> headers)
    {
        StatusCode = statusCode;
        Body = body;
        Headers = headers;

        var links = new Dictionary<string, Uri>();
        if (headers.TryGetValue("Link", out var link))
        {
            foreach (var part in link.Split(','))
            {
                var segments = part.Split(';');
                var url = segments[0].Trim().Trim('<', '>');
                var rel = segments[1].Trim()["rel=".Length..].Trim('"');
                links[rel] = new Uri(url);
            }
        }

        ApiInfo = new ApiInfo(links, [], [], string.Empty, new RateLimit(headers));
    }

    public object Body { get; }

    public IReadOnlyDictionary<string, string> Headers { get; }

    public ApiInfo ApiInfo { get; }

    public HttpStatusCode StatusCode { get; }

    public string ContentType => "application/json";
}
