namespace VcsManager;

/// <summary>
/// Enforces a timeout on each provider operation.
/// </summary>
public sealed class TimeoutLayer : IVcsProviderLayer
{
    private readonly TimeSpan _timeout;

    /// <summary>
    /// Initializes a new instance of the <see cref="TimeoutLayer"/> class.
    /// </summary>
    /// <param name="options">The timeout options, or <see langword="null"/> for defaults.</param>
    /// <exception cref="ArgumentOutOfRangeException">The timeout is not positive.</exception>
    public TimeoutLayer(TimeoutLayerOptions? options = null)
    {
        // Copy the values so that later changes to the caller's options object
        // cannot bypass the validation below.
        _timeout = (options ?? new TimeoutLayerOptions()).Timeout;

        if (_timeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(TimeoutLayerOptions.Timeout));
        }
    }

    /// <inheritdoc/>
    public IVcsProvider Wrap(IVcsProvider inner)
    {
        ArgumentNullException.ThrowIfNull(inner);
        return new TimeoutProvider(inner, _timeout);
    }

    private sealed class TimeoutProvider(IVcsProvider inner, TimeSpan timeout)
        : VcsProviderDecorator(inner)
    {
        protected override async Task<T> ExecuteAsync<T>(
            string operation,
            string? repository,
            int? pullRequestNumber,
            Func<CancellationToken, Task<T>> providerCall,
            CancellationToken cancellationToken)
        {
            // The inner call observes a token that is cancelled on timeout, so an
            // operation that honors cancellation stops instead of running on.
            using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutSource.CancelAfter(timeout);
            Task<T>? task = null;

            try
            {
                task = providerCall(timeoutSource.Token);

                // WaitAsync also bounds the wait for an inner call that ignores its token.
                return await task.WaitAsync(timeout, cancellationToken).ConfigureAwait(false);
            }
            catch (TimeoutException) when (task is { IsCompleted: false })
            {
                throw CreateTimeoutException(operation);
            }
            catch (OperationCanceledException)
                when (timeoutSource.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
            {
                throw CreateTimeoutException(operation);
            }
        }

        private VcsProviderException CreateTimeoutException(string operation)
        {
            var message = $"{operation} did not complete within {timeout}.";
            return new VcsProviderException(message, new TimeoutException(message), isTransient: true);
        }
    }
}
