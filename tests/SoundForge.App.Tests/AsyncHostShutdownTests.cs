using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using SoundForge.App;
using Xunit;

namespace SoundForge.App.Tests;

public sealed class AsyncHostShutdownTests
{
    [Fact]
    public async Task RepeatedShutdownStopsAndAsynchronouslyDisposesHostOnce()
    {
        var host = new FakeHost();
        var shutdown = new AsyncHostShutdown(host);

        await shutdown.ShutdownAsync();
        await shutdown.ShutdownAsync();

        Assert.Equal(1, host.StopCount);
        Assert.Equal(1, host.DisposeAsyncCount);
        Assert.Equal(0, host.DisposeCount);
    }

    [Fact]
    public async Task StopFailureStillAttemptsAsynchronousDisposal()
    {
        var host = new FakeHost { StopFailure = new InvalidOperationException("injected stop failure") };
        var shutdown = new AsyncHostShutdown(host);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => shutdown.ShutdownAsync());

        Assert.Contains("asynchronous shutdown", exception.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(1, host.DisposeAsyncCount);
    }

    private sealed class FakeHost : IHost, IAsyncDisposable
    {
        private readonly ServiceProvider _services = new ServiceCollection().BuildServiceProvider();
        public int StopCount { get; private set; }
        public int DisposeAsyncCount { get; private set; }
        public int DisposeCount { get; private set; }
        public Exception? StopFailure { get; init; }
        public IServiceProvider Services => _services;
        public Task StartAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task StopAsync(CancellationToken cancellationToken = default)
        {
            StopCount++;
            return StopFailure is null ? Task.CompletedTask : Task.FromException(StopFailure);
        }
        public void Dispose() => DisposeCount++;
        public async ValueTask DisposeAsync()
        {
            DisposeAsyncCount++;
            await _services.DisposeAsync();
        }
    }
}
