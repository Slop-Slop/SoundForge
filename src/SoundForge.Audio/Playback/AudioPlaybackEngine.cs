using System.Collections.Concurrent;
using SoundForge.Audio.Devices;
namespace SoundForge.Audio.Playback;
public sealed class AudioPlaybackEngine : IAudioPlaybackEngine
{
    private readonly IAudioDecoder _decoder;
    private readonly IOutputDeviceService _devices;
    private readonly VirtualMicMixer? _virtualMixer;
    private readonly RealtimeMixer _mixer = new();
    private readonly ConcurrentDictionary<Guid, PlaybackInstance> _instances = new();
    private readonly SemaphoreSlim _gate = new(1, 1);
    private IOutputSession? _session;
    private string? _selectedId;
    private int _disposed;
    private readonly object _disposeSync = new();
    private Task? _disposeTask;

    public AudioPlaybackEngine(IAudioDecoder decoder, IOutputDeviceService devices, VirtualMicMixer? virtualMixer = null)
    {
        _decoder = decoder;
        _devices = devices;
        _virtualMixer = virtualMixer;
    }
    public float MasterVolume { get; private set; } = 1; public IReadOnlyList<PlaybackInstance> Instances { get { Drain(); return _instances.Values.OrderBy(x => x.Id).ToArray(); } }
    public Task<IReadOnlyList<PlaybackDevice>> GetOutputDevicesAsync(CancellationToken cancellationToken = default) => _devices.ListAsync(cancellationToken);
    public Task<PlaybackDevice?> GetDefaultOutputDeviceAsync(CancellationToken cancellationToken = default) => _devices.GetDefaultMultimediaDeviceAsync(cancellationToken);
    public async Task SelectOutputDeviceAsync(string endpointId, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            var available = await _devices.ListAsync(cancellationToken);
            if (!available.Any(x => x.Id == endpointId)) throw new InvalidOperationException("The selected playback device is no longer available.");
            var next = await _devices.OpenAsync(endpointId, _mixer, cancellationToken);
            try { next.Start(); }
            catch { await next.DisposeAsync(); throw; }
            var prior = Interlocked.Exchange(ref _session, next);
            _selectedId = endpointId;
            if (prior is not null) await prior.DisposeAsync();
        }
        finally { _gate.Release(); }
    }
    public async Task<Guid> PlayAsync(string path, float volume = 1, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        var decoded = await _decoder.DecodeAsync(path, cancellationToken);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            if (_selectedId is null || _session is null) throw new InvalidOperationException("Select a playback device before playing audio.");
            var id = Guid.NewGuid();
            var instance = new PlaybackInstance(id, path, ClipPlaybackState.Playing, Clamp(volume));
            _instances[id] = instance;
            _mixer.Add(id, decoded, instance.Volume);
            _virtualMixer?.AddClip(id, decoded, instance.Volume);
            return id;
        }
        finally { _gate.Release(); }
    }
    public void Pause(Guid id)
    {
        Update(id, ClipPlaybackState.Paused);
        _mixer.Pause(id);
        _virtualMixer?.PauseClip(id);
    }
    public void ResumePlayback(Guid id)
    {
        Update(id, ClipPlaybackState.Playing);
        _mixer.Resume(id);
        _virtualMixer?.ResumeClip(id);
    }
    public void StopPlayback(Guid id)
    {
        Update(id, ClipPlaybackState.Stopped);
        _mixer.Stop(id);
        _virtualMixer?.StopClip(id);
    }
    public void StopAll()
    {
        foreach (var id in _instances.Keys) Update(id, ClipPlaybackState.Stopped);
        _mixer.StopAll();
        _virtualMixer?.StopAllClips();
    }
    public void SetClipVolume(Guid id, float volume)
    {
        if (_instances.TryGetValue(id, out var value)) _instances[id] = value with { Volume = Clamp(volume) };
        _mixer.SetVolume(id, Clamp(volume));
        _virtualMixer?.SetClipVolume(id, Clamp(volume));
    }
    public void SetMasterVolume(float volume) { MasterVolume = Clamp(volume); _mixer.SetMasterVolume(MasterVolume); }
    public ValueTask DisposeAsync()
    {
        lock (_disposeSync) return new ValueTask(_disposeTask ??= DisposeCoreAsync());
    }

    private async Task DisposeCoreAsync()
    {
        Interlocked.Exchange(ref _disposed, 1);
        StopAll();
        await _gate.WaitAsync();
        try
        {
            var session = Interlocked.Exchange(ref _session, null);
            _selectedId = null;
            if (session is not null) await session.DisposeAsync();
        }
        finally { _gate.Release(); }
    }
    private void Update(Guid id, ClipPlaybackState state) { if (!_instances.TryGetValue(id, out var value)) return; if (state is ClipPlaybackState.Completed or ClipPlaybackState.Stopped) _instances.TryRemove(id, out _); else _instances[id] = value with { State = state }; }
    private void Drain() { while (_mixer.TryDequeueFinished(out var item)) Update(item.Id, item.State); }
    private static float Clamp(float value) => float.IsFinite(value) ? Math.Clamp(value, 0, 1) : 1;
}
