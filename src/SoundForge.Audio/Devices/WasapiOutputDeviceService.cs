using NAudio.CoreAudioApi;
using NAudio.Wave;
using SoundForge.Audio.Playback;
namespace SoundForge.Audio.Devices;
public interface IOutputDeviceService { Task<IReadOnlyList<PlaybackDevice>> ListAsync(CancellationToken ct = default); Task<PlaybackDevice?> GetDefaultMultimediaDeviceAsync(CancellationToken ct = default); Task<IOutputSession> OpenAsync(string id, ISampleProvider sampleProvider, CancellationToken ct = default); }
public interface IOutputSession : IAsyncDisposable { void Start(); }
public sealed class WasapiOutputDeviceService : IOutputDeviceService
{
    public Task<IReadOnlyList<PlaybackDevice>> ListAsync(CancellationToken ct = default) => Task.Run<IReadOnlyList<PlaybackDevice>>(() =>
    {
        using var enumerator = new MMDeviceEnumerator();
        var endpoints = enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active);
        var devices = new List<PlaybackDevice>(endpoints.Count);
        foreach (var endpoint in endpoints)
        {
            using (endpoint) devices.Add(new PlaybackDevice(endpoint.ID, endpoint.FriendlyName, endpoint.State == DeviceState.Active));
        }
        return devices;
    }, ct);
    public Task<PlaybackDevice?> GetDefaultMultimediaDeviceAsync(CancellationToken ct = default) => Task.Run<PlaybackDevice?>(() => { using var e = new MMDeviceEnumerator(); using var d = e.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia); return d.State == DeviceState.Active ? new PlaybackDevice(d.ID, d.FriendlyName, true) : null; }, ct);
    public Task<IOutputSession> OpenAsync(string id, ISampleProvider sampleProvider, CancellationToken ct = default) => Task.Run<IOutputSession>(() =>
    {
        ct.ThrowIfCancellationRequested();
        var enumerator = new MMDeviceEnumerator();
        MMDevice? device = null;
        WasapiPlayer? player = null;
        try
        {
            device = enumerator.GetDevice(id);
            if (device.State != DeviceState.Active) throw new InvalidOperationException("The selected playback device is unavailable.");
            player = new WasapiPlayerBuilder().WithDevice(device).WithSharedMode().WithLatency(80).WithEventSync().Build();
            player.Init(sampleProvider.ToWaveProvider());
            var session = new Session(enumerator, device, player);
            device = null;
            player = null;
            return session;
        }
        catch
        {
            if (player is not null) player.DisposeAsync().AsTask().GetAwaiter().GetResult();
            device?.Dispose();
            enumerator.Dispose();
            throw;
        }
    }, ct);
    private sealed class Session(MMDeviceEnumerator enumerator, MMDevice device, WasapiPlayer player) : IOutputSession
    {
        private int _disposed;
        public void Start() => player.Play();
        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            try { await player.DisposeAsync(); }
            finally { device.Dispose(); enumerator.Dispose(); }
        }
    }
}
