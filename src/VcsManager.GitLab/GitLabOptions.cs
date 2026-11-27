namespace VcsManager.GitLab;

/// <summary>
/// Configures the GitLab provider.
/// </summary>
public sealed class GitLabOptions
{
    /// <summary>
    /// The default GitLab base URL.
    /// </summary>
    public const string DefaultBaseUrl = "https://gitlab.com";

    /// <summary>
    /// Gets or sets the personal access token used to authenticate.
    /// </summary>
    public string? Token { get; set; }

    /// <summary>
    /// Gets or sets the GitLab base URL. Defaults to
    /// <see cref="DefaultBaseUrl"/>. For self-hosted GitLab use the server
    /// URL, for example <c>https://gitlab.example.com</c>. The URL must not
    /// contain user information, a query string, or a fragment. HTTP is allowed
    /// for self-hosted instances, but it sends the personal access token in
    /// cleartext; use HTTPS.
    /// </summary>
    public string BaseUrl { get; set; } = DefaultBaseUrl;

    /// <summary>
    /// Gets or sets the default namespace used when a request does not specify
    /// an owner.
    /// </summary>
    public string? DefaultNamespace { get; set; }

    /// <summary>
    /// Gets or sets the timeout for one GitLab HTTP request. Defaults to 100 seconds.
    /// </summary>
    public TimeSpan RequestTimeout { get; set; } = TimeSpan.FromSeconds(100);

    internal void Validate()
    {
        if (string.IsNullOrWhiteSpace(Token))
        {
            throw new ArgumentException(
                "A GitLab token is required. Set GitLabOptions.Token or the 'token' configuration setting.",
                nameof(Token));
        }

        if (string.IsNullOrWhiteSpace(BaseUrl))
        {
            throw new ArgumentException(
                "A GitLab base URL is required. Set GitLabOptions.BaseUrl or the 'base.url' configuration setting.",
                nameof(BaseUrl));
        }

        if (!Uri.TryCreate(BaseUrl, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new ArgumentException(
                "The GitLab base URL must be an absolute HTTP or HTTPS URL.",
                nameof(BaseUrl));
        }

        if (uri.UserInfo.Length > 0 ||
            uri.Query.Length > 0 ||
            uri.Fragment.Length > 0 ||
            BaseUrl.AsSpan().IndexOfAny('?', '#') >= 0)
        {
            throw new ArgumentException(
                "The GitLab base URL must not contain user information, a query string, or a fragment.",
                nameof(BaseUrl));
        }

        if (RequestTimeout <= TimeSpan.Zero)
        {
            throw new ArgumentException(
                "The GitLab request timeout must be positive.",
                nameof(RequestTimeout));
        }
    }

    internal Uri CreateApiBaseAddress()
    {
        var baseUrl = BaseUrl.TrimEnd('/');
        if (!baseUrl.EndsWith("/api/v4", StringComparison.OrdinalIgnoreCase))
        {
            baseUrl += "/api/v4";
        }

        return new Uri(baseUrl + "/", UriKind.Absolute);
    }
}
