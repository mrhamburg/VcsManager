using NSubstitute;

namespace VcsManager.Tests;

public class TimeoutLayerTests
{
    [Fact]
    public async Task ThrowsTransientProviderException_WhenOperationDoesNotComplete()
    {
        var inner = Substitute.For<IVcsProvider>();
        inner.RepositoryExistsAsync(Arg.Any<RepositoryRef>(), Arg.Any<CancellationToken>())
            .Returns(async callInfo =>
            {
                await Task.Delay(TimeSpan.FromSeconds(5), callInfo.Arg<CancellationToken>());
                return true;
            });

        var provider = new TimeoutLayer(new TimeoutLayerOptions
        {
            Timeout = TimeSpan.FromMilliseconds(50),
        }).Wrap(inner);

        var exception = await Assert.ThrowsAsync<VcsProviderException>(
            () => provider.RepositoryExistsAsync(new RepositoryRef { Name = "core" }));

        Assert.True(exception.IsTransient);
        Assert.IsType<TimeoutException>(exception.InnerException);
        Assert.Contains("RepositoryExists", exception.Message);
    }


    [Fact]
    public async Task CancelsInnerToken_WhenOperationTimesOut()
    {
        var innerToken = CancellationToken.None;
        var inner = Substitute.For<IVcsProvider>();
        inner.RepositoryExistsAsync(Arg.Any<RepositoryRef>(), Arg.Any<CancellationToken>())
            .Returns(async callInfo =>
            {
                innerToken = callInfo.Arg<CancellationToken>();
                await Task.Delay(TimeSpan.FromSeconds(5), innerToken);
                return true;
            });

        var provider = new TimeoutLayer(new TimeoutLayerOptions
        {
            Timeout = TimeSpan.FromMilliseconds(50),
        }).Wrap(inner);

        await Assert.ThrowsAsync<VcsProviderException>(
            () => provider.RepositoryExistsAsync(new RepositoryRef { Name = "core" }));

        Assert.True(innerToken.IsCancellationRequested);
    }

    [Fact]
    public async Task CallerCancellation_StillSurfacesOperationCanceledException()
    {
        using var cancellation = new CancellationTokenSource();
        var inner = Substitute.For<IVcsProvider>();
        inner.RepositoryExistsAsync(Arg.Any<RepositoryRef>(), Arg.Any<CancellationToken>())
            .Returns(async callInfo =>
            {
                await Task.Delay(TimeSpan.FromSeconds(5), callInfo.Arg<CancellationToken>());
                return true;
            });

        var provider = new TimeoutLayer(new TimeoutLayerOptions
        {
            Timeout = TimeSpan.FromSeconds(30),
        }).Wrap(inner);

        var task = provider.RepositoryExistsAsync(new RepositoryRef { Name = "core" }, cancellation.Token);
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
    }

    [Fact]
    public async Task SeedRepository_ThrowsTransientProviderException_WhenOperationDoesNotComplete()
    {
        var inner = Substitute.For<IVcsProvider>();
        inner.SeedRepositoryAsync(
                Arg.Any<RepositoryRef>(),
                Arg.Any<SeedRepositoryRequest>(),
                Arg.Any<CancellationToken>())
            .Returns(async callInfo =>
            {
                await Task.Delay(TimeSpan.FromSeconds(5), callInfo.Arg<CancellationToken>());
            });

        var provider = new TimeoutLayer(new TimeoutLayerOptions
        {
            Timeout = TimeSpan.FromMilliseconds(50),
        }).Wrap(inner);

        var exception = await Assert.ThrowsAsync<VcsProviderException>(
            () => provider.SeedRepositoryAsync(
                new RepositoryRef { Name = "core" },
                new SeedRepositoryRequest
                {
                    Branch = "main",
                    Files =
                    [
                        new RepositorySeedFile
                        {
                            Path = "README.md",
                            Content = "seed"u8.ToArray(),
                        },
                    ],
                }));

        Assert.True(exception.IsTransient);
        Assert.IsType<TimeoutException>(exception.InnerException);
        Assert.Contains("SeedRepository", exception.Message);
    }

    [Fact]
    public async Task ThrowsTransientProviderException_WhenOperationIgnoresCancellationToken()
    {
        var completion = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var inner = Substitute.For<IVcsProvider>();
        inner.RepositoryExistsAsync(Arg.Any<RepositoryRef>(), Arg.Any<CancellationToken>())
            .Returns(completion.Task);

        var provider = new TimeoutLayer(new TimeoutLayerOptions
        {
            Timeout = TimeSpan.FromMilliseconds(50),
        }).Wrap(inner);

        var exception = await Assert.ThrowsAsync<VcsProviderException>(
            () => provider.RepositoryExistsAsync(new RepositoryRef { Name = "core" }));

        Assert.True(exception.IsTransient);
        Assert.IsType<TimeoutException>(exception.InnerException);
        Assert.Contains("RepositoryExists", exception.Message);
    }

    [Fact]
    public async Task DoesNotConvertUserCancellationToTimeout()
    {
        var inner = Substitute.For<IVcsProvider>();
        inner.RepositoryExistsAsync(Arg.Any<RepositoryRef>(), Arg.Any<CancellationToken>())
            .Returns(async callInfo =>
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, callInfo.Arg<CancellationToken>());
                return true;
            });

        var provider = new TimeoutLayer(new TimeoutLayerOptions
        {
            Timeout = TimeSpan.FromSeconds(5),
        }).Wrap(inner);
        using var cancellationSource = new CancellationTokenSource();
        cancellationSource.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => provider.RepositoryExistsAsync(
                new RepositoryRef { Name = "core" },
                cancellationSource.Token));
    }

    [Fact]
    public async Task InnerOperationCanceled_PropagatesUnchanged_WhenNoTokenIsCanceled()
    {
        var inner = Substitute.For<IVcsProvider>();
        inner.RepositoryExistsAsync(Arg.Any<RepositoryRef>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException<bool>(new OperationCanceledException()));

        var provider = new TimeoutLayer(new TimeoutLayerOptions
        {
            Timeout = TimeSpan.FromSeconds(30),
        }).Wrap(inner);

        await Assert.ThrowsAsync<OperationCanceledException>(
            () => provider.RepositoryExistsAsync(new RepositoryRef { Name = "core" }));
    }
}
