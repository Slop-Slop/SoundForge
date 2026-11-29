using System.Collections.Concurrent;
using SoundForge.Audio.Devices;
using SoundForge.Core.Interfaces;
using SoundForge.Core.Models;

namespace SoundForge.Audio.Playback;

public sealed class AudioPlaybackEngine : IAudioPlaybackEngine
{
    private readonly IAudioDecoder _decoder;
    private readonly IOutputDeviceService _devices;
    private readonly VirtualMicMixer? _virtualMixer;
    private readonly IVirtualAudioRouter? _virtualRouter;
    private readonly RealtimeMixer _mixer = new();
    private readonly ConcurrentDictionary<Guid, PlaybackInstance> _instances = new();
    private readonly Dictionary<Guid, PlaybackRouteTargets> _instanceRoutes = new();
    private readonly object _routeSync = new();
    private readonly SemaphoreSlim _gate = new(1, 1);
    private IOutputSession? _session;
    private string? _selectedId;
    private int _outputMode = (int)SoundboardOutputMode.Both;
    private int _disposed;
    private readonly object _disposeSync = new();
    private Task? _disposeTask;

    public AudioPlaybackEngine(
        IAudioDecoder decoder,
        IOutputDeviceService devices,
        VirtualMicMixer? virtualMixer = null,
        IVirtualAudioRouter? virtualRouter = null)
    {
        _decoder = decoder;
        _devices = devices;
        _virtualMixer = virtualMixer;
        _virtualRouter = virtualRouter;
    }

    public float MasterVolume { get; private set; } = 1;

    public SoundboardOutputMode OutputMode
    {
        get => (SoundboardOutputMode)Volatile.Read(ref _outputMode);
        set
        {
            if (Enum.IsDefined(value))
            {
                Volatile.Write(ref _outputMode, (int)value);
            }
        }
    }

    public IReadOnlyList<PlaybackInstance> Instances
    {
        get
        {
            Drain();
            return _instances.Values.OrderBy(x => x.Id).ToArray();
        }
    }

    public Task<IReadOnlyList<PlaybackDevice>> GetOutputDevicesAsync(CancellationToken cancellationToken = default) =>
        _devices.ListAsync(cancellationToken);

    public Task<PlaybackDevice?> GetDefaultOutputDeviceAsync(CancellationToken cancellationToken = default) =>
        _devices.GetDefaultMultimediaDeviceAsync(cancellationToken);

    public async Task SelectOutputDeviceAsync(string endpointId, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            var available = await _devices.ListAsync(cancellationToken);
            if (!available.Any(x => x.Id == endpointId))
            {
                throw new InvalidOperationException("The selected playback device is no longer available.");
            }

            var next = await _devices.OpenAsync(endpointId, _mixer, cancellationToken);
            try
            {
                next.Start();
            }
            catch
            {
                await next.DisposeAsync();
                throw;
            }

            var prior = Interlocked.Exchange(ref _session, next);
            _selectedId = endpointId;
            if (prior is not null)
            {
                await prior.DisposeAsync();
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public Task<Guid> PlayAsync(string path, float volume = 1, CancellationToken cancellationToken = default) =>
        PlayAsync(path, volume, SoundProcessingDefaults.DefaultPlaybackSpeed, SoundProcessingDefaults.DefaultPitchSemitones, null, cancellationToken);

    public Task<Guid> PlayAsync(string path, float volume, float playbackSpeed, float pitchSemitones, CancellationToken cancellationToken = default) =>
        PlayAsync(path, volume, playbackSpeed, pitchSemitones, null, cancellationToken);

    public async Task<Guid> PlayAsync(
        string path,
        float volume,
        float playbackSpeed,
        float pitchSemitones,
        SoundAudioEffects? effects,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        var clampedSpeed = SoundProcessingDefaults.ClampPlaybackSpeed(playbackSpeed);
        var clampedPitch = SoundProcessingDefaults.ClampPitchSemitones(pitchSemitones);
        var normalizedEffects = (effects ?? SoundAudioEffects.Default).Normalize();
        var decoded = await _decoder.DecodeAsync(path, cancellationToken);
        var processed = SoundProcessingDefaults.IsIdentity(clampedSpeed, clampedPitch) && !normalizedEffects.HasActiveEffects
            ? decoded
            : await Task.Run(() => AudioClipProcessor.Process(decoded, clampedSpeed, clampedPitch, normalizedEffects, cancellationToken), cancellationToken);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

            var mode = OutputMode;
            var routePhysical = mode is SoundboardOutputMode.PhysicalOnly or SoundboardOutputMode.Both;
            var routeVirtual = mode is SoundboardOutputMode.VirtualOnly or SoundboardOutputMode.Both;

            if (routePhysical && (_selectedId is null || _session is null))
            {
                throw new InvalidOperationException(mode == SoundboardOutputMode.PhysicalOnly
                    ? "Select a physical playback device before playing audio."
                    : "Select a physical playback device before playing in Both output mode.");
            }

            if (routeVirtual)
            {
                if (_virtualRouter is not null)
                {
                    if (_virtualMixer is null || !_virtualRouter.IsVirtualOutputReady)
                    {
                        throw new InvalidOperationException(
                            "Virtual microphone output is unavailable. Select an active virtual output device in Audio Setup, or switch output mode to Physical Only.");
                    }
                }
                else if (mode == SoundboardOutputMode.VirtualOnly && _virtualMixer is null)
                {
                    throw new InvalidOperationException("Virtual microphone mixer is not available.");
                }
            }

            var id = Guid.NewGuid();
            var instance = new PlaybackInstance(id, path, ClipPlaybackState.Playing, Clamp(volume), clampedSpeed, clampedPitch, normalizedEffects);
            var targets = PlaybackRouteTargets.None;
            if (routePhysical) targets |= PlaybackRouteTargets.Physical;
            if (routeVirtual && _virtualMixer is not null) targets |= PlaybackRouteTargets.Virtual;

            lock (_routeSync)
            {
                _instanceRoutes[id] = targets;
                _instances[id] = instance;
            }

            if ((targets & PlaybackRouteTargets.Physical) != 0)
            {
                _mixer.Add(id, processed, instance.Volume);
            }

            if ((targets & PlaybackRouteTargets.Virtual) != 0)
            {
                _virtualMixer!.AddClip(id, processed, instance.Volume);
            }

            return id;
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Pause(Guid id)
    {
        var targets = GetRouteTargets(id);
        Update(id, ClipPlaybackState.Paused);
        if ((targets & PlaybackRouteTargets.Physical) != 0) _mixer.Pause(id);
        if ((targets & PlaybackRouteTargets.Virtual) != 0) _virtualMixer?.PauseClip(id);
    }

    public void ResumePlayback(Guid id)
    {
        var targets = GetRouteTargets(id);
        Update(id, ClipPlaybackState.Playing);
        if ((targets & PlaybackRouteTargets.Physical) != 0) _mixer.Resume(id);
        if ((targets & PlaybackRouteTargets.Virtual) != 0) _virtualMixer?.ResumeClip(id);
    }

    public void StopPlayback(Guid id)
    {
        PlaybackRouteTargets targets;
        lock (_routeSync)
        {
            targets = _instanceRoutes.Remove(id, out var recorded) ? recorded : PlaybackRouteTargets.Both;
        }

        Update(id, ClipPlaybackState.Stopped);
        if ((targets & PlaybackRouteTargets.Physical) != 0) _mixer.Stop(id);
        if ((targets & PlaybackRouteTargets.Virtual) != 0) _virtualMixer?.StopClip(id);
    }

    public void StopAll()
    {
        lock (_routeSync)
        {
            foreach (var id in _instances.Keys) Update(id, ClipPlaybackState.Stopped);
            _instanceRoutes.Clear();
        }

        _mixer.StopAll();
        _virtualMixer?.StopAllClips();
    }

    public void SetClipVolume(Guid id, float volume)
    {
        var clamped = Clamp(volume);
        var targets = GetRouteTargets(id);
        if (_instances.TryGetValue(id, out var value)) _instances[id] = value with { Volume = clamped };
        if ((targets & PlaybackRouteTargets.Physical) != 0) _mixer.SetVolume(id, clamped);
        if ((targets & PlaybackRouteTargets.Virtual) != 0) _virtualMixer?.SetClipVolume(id, clamped);
    }

    public void SetMasterVolume(float volume)
    {
        MasterVolume = Clamp(volume);
        _mixer.SetMasterVolume(MasterVolume);
    }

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
        finally
        {
            _gate.Release();
        }
    }

    private PlaybackRouteTargets GetRouteTargets(Guid id)
    {
        lock (_routeSync)
        {
            return _instanceRoutes.TryGetValue(id, out var targets) ? targets : PlaybackRouteTargets.Both;
        }
    }

    private void Update(Guid id, ClipPlaybackState state)
    {
        if (!_instances.TryGetValue(id, out var value)) return;
        if (state is ClipPlaybackState.Completed or ClipPlaybackState.Stopped)
        {
            _instances.TryRemove(id, out _);
        }
        else
        {
            _instances[id] = value with { State = state };
        }
    }

    private void Drain()
    {
        while (_mixer.TryDequeueFinished(out var item))
        {
            CompleteRoute(item.Id, PlaybackRouteTargets.Physical, item.State);
        }

        if (_virtualMixer is not null)
        {
            while (_virtualMixer.TryDequeueFinished(out var item))
            {
                CompleteRoute(item.Id, PlaybackRouteTargets.Virtual, item.State);
            }
        }
    }

    private void CompleteRoute(Guid id, PlaybackRouteTargets route, ClipPlaybackState state)
    {
        lock (_routeSync)
        {
            if (state == ClipPlaybackState.Stopped)
            {
                _instanceRoutes.Remove(id);
                Update(id, ClipPlaybackState.Stopped);
                return;
            }

            if (!_instanceRoutes.TryGetValue(id, out var remaining))
            {
                Update(id, state);
                return;
            }

            remaining &= ~route;
            if (remaining == PlaybackRouteTargets.None)
            {
                _instanceRoutes.Remove(id);
                Update(id, state);
            }
            else
            {
                _instanceRoutes[id] = remaining;
            }
        }
    }

    private static float Clamp(float value) => float.IsFinite(value) ? Math.Clamp(value, 0, 1) : 1;

    [Flags]
    private enum PlaybackRouteTargets
    {
        None = 0,
        Physical = 1,
        Virtual = 2,
        Both = Physical | Virtual,
    }
}
