using Microsoft.Extensions.Hosting;

namespace SoundForge.App;

public sealed class AsyncHostShutdown(IHost host, TimeSpan? timeout = null)
{
    private readonly object _sync = new();
    private Task? _shutdown;
    private readonly TimeSpan _timeout = timeout ?? TimeSpan.FromSeconds(5);

    public Task ShutdownAsync()
    {
        lock (_sync) return _shutdown ??= ShutdownCoreAsync();
    }

    private async Task ShutdownCoreAsync()
    {
        Exception? failure = null;
        using (var timeoutSource = new CancellationTokenSource(_timeout))
        {
            try { await host.StopAsync(timeoutSource.Token).WaitAsync(_timeout); }
            catch (Exception exception) { failure = exception; }
        }

        try
        {
            var disposeTask = host is IAsyncDisposable asyncDisposable
                ? asyncDisposable.DisposeAsync().AsTask()
                : Task.Run(host.Dispose);
            await disposeTask.WaitAsync(_timeout);
        }
        catch (Exception exception) { failure ??= exception; }

        if (failure is not null)
            throw new InvalidOperationException("The application host could not complete its asynchronous shutdown.", failure);
    }
}
