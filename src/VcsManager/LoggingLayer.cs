using System.Diagnostics;

namespace VcsManager;

/// <summary>
/// Emits start, success, and failure events for provider operations.
/// Events contain only safe fields and never include tokens, authorization
/// headers, request bodies, or exception messages.
/// </summary>
public sealed class LoggingLayer : IVcsProviderLayer
{
    private readonly IVcsProviderLogger _logger;
    private readonly string _providerName;

    /// <summary>
    /// Initializes a new instance of the <see cref="LoggingLayer"/> class.
    /// </summary>
    /// <param name="options">The logging options, or <see langword="null"/> for defaults.</param>
    /// <exception cref="ArgumentNullException">The logger is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The provider name is empty or whitespace.</exception>
    public LoggingLayer(LoggingLayerOptions? options = null)
    {
        // Copy the values so that later changes to the caller's options object
        // cannot bypass the validation below.
        var source = options ?? new LoggingLayerOptions();
        ArgumentNullException.ThrowIfNull(source.Logger);
        ArgumentException.ThrowIfNullOrWhiteSpace(source.ProviderName);
        _logger = source.Logger;
        _providerName = source.ProviderName;
    }

    /// <inheritdoc/>
    public IVcsProvider Wrap(IVcsProvider inner)
    {
        ArgumentNullException.ThrowIfNull(inner);
        return new LoggingProvider(inner, _logger, _providerName);
    }

    private sealed class LoggingProvider(IVcsProvider inner, IVcsProviderLogger logger, string providerName)
        : VcsProviderDecorator(inner)
    {
        protected override async Task<T> ExecuteAsync<T>(
            string operation,
            string? repository,
            int? pullRequestNumber,
            Func<CancellationToken, Task<T>> providerCall,
            CancellationToken cancellationToken)
        {
            var context = new VcsProviderLogContext
            {
                ProviderName = providerName,
                Operation = operation,
                Repository = repository,
                PullRequestNumber = pullRequestNumber,
            };

            var started = Stopwatch.GetTimestamp();
            Log(() => logger.LogStart(context with { Outcome = "start" }));

            T result;
            try
            {
                result = await providerCall(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                Log(() => logger.LogFailure(
                    context with { Outcome = "failure" },
                    Stopwatch.GetElapsedTime(started),
                    exception.GetType().Name));
                throw;
            }

            Log(() => logger.LogSuccess(
                context with { Outcome = "success" },
                Stopwatch.GetElapsedTime(started)));
            return result;
        }

        // A logger failure must neither fail a succeeded operation nor mask the
        // original exception of a failed one.
        private static void Log(Action log)
        {
            try
            {
                log();
            }
            catch (Exception)
            {
                // Intentionally ignored.
            }
        }
    }
}
