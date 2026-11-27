using System.Collections.Concurrent;
using NAudio.Wave;
using SoundForge.Core.Models;

namespace SoundForge.Audio.Playback;

/// <summary>
/// Real-time audio mixer that combines physical microphone capture and soundboard playback clips
/// into a single 48 kHz stereo floating-point stream intended for VB-CABLE Input.
/// Fully lock-free and allocation-free in the real-time audio callback.
/// </summary>
public sealed class VirtualMicMixer : ISampleProvider
{
    private readonly SpscFloatRingBuffer _micBuffer;
    private readonly ConcurrentQueue<ClipCommand> _clipCommands = new();
    private readonly ConcurrentQueue<(Guid Id, ClipPlaybackState State)> _finished = new();
    private readonly Dictionary<Guid, Source> _sources = new();
    private readonly List<Guid> _finishedClipIds = new();
    private readonly float[] _tempMicBuffer = new float[8192];

    private int _isMicPassthroughEnabled = 1;
    private int _isMicMuted;
    private float _micVolume = 1.0f;

    private int _isSoundboardToVirtualEnabled = 1;
    private float _soundboardVolume = 1.0f;
    private float _masterVolume = 1.0f;

    private float _micPeak;
    private float _outputPeak;

    public VirtualMicMixer(SpscFloatRingBuffer micBuffer)
    {
        _micBuffer = micBuffer ?? throw new ArgumentNullException(nameof(micBuffer));
    }

    public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(DecodedAudio.InternalSampleRate, DecodedAudio.InternalChannels);

    public bool IsMicPassthroughEnabled
    {
        get => Volatile.Read(ref _isMicPassthroughEnabled) == 1;
        set => Volatile.Write(ref _isMicPassthroughEnabled, value ? 1 : 0);
    }

    public bool IsMicMuted
    {
        get => Volatile.Read(ref _isMicMuted) == 1;
        set => Volatile.Write(ref _isMicMuted, value ? 1 : 0);
    }

    public float MicVolume
    {
        get => Volatile.Read(ref _micVolume);
        set => Volatile.Write(ref _micVolume, Clamp(value));
    }

    public bool IsSoundboardToVirtualEnabled
    {
        get => Volatile.Read(ref _isSoundboardToVirtualEnabled) == 1;
        set => Volatile.Write(ref _isSoundboardToVirtualEnabled, value ? 1 : 0);
    }

    public float SoundboardVolume
    {
        get => Volatile.Read(ref _soundboardVolume);
        set => Volatile.Write(ref _soundboardVolume, Clamp(value));
    }

    public float MasterVolume
    {
        get => Volatile.Read(ref _masterVolume);
        set => Volatile.Write(ref _masterVolume, Clamp(value));
    }

    public void AddClip(Guid id, DecodedAudio audio, float volume) =>
        _clipCommands.Enqueue(new(ClipCommandKind.Add, id, audio.Samples, Clamp(volume)));

    public void PauseClip(Guid id) => _clipCommands.Enqueue(new(ClipCommandKind.Pause, id));
    public void ResumeClip(Guid id) => _clipCommands.Enqueue(new(ClipCommandKind.Resume, id));
    public void StopClip(Guid id) => _clipCommands.Enqueue(new(ClipCommandKind.Stop, id));
    public void StopAllClips() => _clipCommands.Enqueue(new(ClipCommandKind.StopAll, Guid.Empty));
    public void SetClipVolume(Guid id, float volume) =>
        _clipCommands.Enqueue(new(ClipCommandKind.Volume, id, null, Clamp(volume)));

    public bool TryDequeueFinished(out (Guid Id, ClipPlaybackState State) result) =>
        _finished.TryDequeue(out result);

    public AudioLevelSnapshot GetLevels()
    {
        var mic = Interlocked.Exchange(ref _micPeak, 0f);
        var output = Interlocked.Exchange(ref _outputPeak, 0f);
        return new AudioLevelSnapshot(mic, output, _micBuffer.OverflowCount, _micBuffer.UnderflowCount);
    }

    public int Read(float[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public int Read(Span<float> buffer)
    {
        ApplyCommands();
        buffer.Clear();

        var passthrough = Volatile.Read(ref _isMicPassthroughEnabled) == 1;
        var muted = Volatile.Read(ref _isMicMuted) == 1;
        var micVol = Volatile.Read(ref _micVolume);

        float localMicPeak = 0f;
        float localOutputPeak = 0f;

        // Step 1: Process Microphone
        if (passthrough && !muted)
        {
            var micSpan = _tempMicBuffer.AsSpan(0, Math.Min(buffer.Length, _tempMicBuffer.Length));
            var readCount = _micBuffer.Read(micSpan);

            for (var i = 0; i < readCount; i++)
            {
                var sample = micSpan[i];
                var abs = Math.Abs(sample);
                if (abs > localMicPeak) localMicPeak = abs;

                buffer[i] = sample * micVol;
            }
        }
        else
        {
            // Drain mic buffer while muted or passthrough disabled so audio doesn't lag when unmuted
            // Also measure localMicPeak so input level meter shows physical mic activity
            var micSpan = _tempMicBuffer.AsSpan(0, Math.Min(buffer.Length, _tempMicBuffer.Length));
            var readCount = _micBuffer.Read(micSpan);
            for (var i = 0; i < readCount; i++)
            {
                var abs = Math.Abs(micSpan[i]);
                if (abs > localMicPeak) localMicPeak = abs;
            }
        }

        // Step 2: Mix Soundboard Clips
        var sbEnabled = Volatile.Read(ref _isSoundboardToVirtualEnabled) == 1;
        var sbVol = Volatile.Read(ref _soundboardVolume);

        if (sbEnabled && sbVol > 0.0001f && _sources.Count > 0)
        {
            _finishedClipIds.Clear();
            foreach (var pair in _sources)
            {
                var source = pair.Value;
                if (source.Paused) continue;

                var remaining = source.Samples.Length - source.Position;
                var count = Math.Min(buffer.Length, remaining);
                var effectiveVol = source.Volume * sbVol;

                for (var i = 0; i < count; i++)
                {
                    buffer[i] += source.Samples[source.Position + i] * effectiveVol;
                }

                source.Position += count;
                if (source.Position >= source.Samples.Length)
                {
                    _finishedClipIds.Add(pair.Key);
                }
            }

            foreach (var finishedId in _finishedClipIds)
            {
                _sources.Remove(finishedId);
                _finished.Enqueue((finishedId, ClipPlaybackState.Completed));
            }
        }

        // Step 3: Master Volume and Limiter
        var master = Volatile.Read(ref _masterVolume);
        for (var i = 0; i < buffer.Length; i++)
        {
            var sample = Math.Clamp(buffer[i] * master, -1.0f, 1.0f);
            buffer[i] = sample;
            var abs = Math.Abs(sample);
            if (abs > localOutputPeak) localOutputPeak = abs;
        }

        // Update atomic peaks
        UpdatePeak(ref _micPeak, localMicPeak);
        UpdatePeak(ref _outputPeak, localOutputPeak);

        return buffer.Length;
    }

    private void ApplyCommands()
    {
        while (_clipCommands.TryDequeue(out var cmd))
        {
            switch (cmd.Kind)
            {
                case ClipCommandKind.Add:
                    _sources[cmd.Id] = new(cmd.Samples!, cmd.Volume);
                    break;
                case ClipCommandKind.Pause:
                    if (_sources.TryGetValue(cmd.Id, out var p)) p.Paused = true;
                    break;
                case ClipCommandKind.Resume:
                    if (_sources.TryGetValue(cmd.Id, out var r)) r.Paused = false;
                    break;
                case ClipCommandKind.Stop:
                    if (_sources.Remove(cmd.Id)) _finished.Enqueue((cmd.Id, ClipPlaybackState.Stopped));
                    break;
                case ClipCommandKind.StopAll:
                    foreach (var activeId in _sources.Keys)
                    {
                        _finished.Enqueue((activeId, ClipPlaybackState.Stopped));
                    }
                    _sources.Clear();
                    break;
                case ClipCommandKind.Volume:
                    if (_sources.TryGetValue(cmd.Id, out var v)) v.Volume = cmd.Volume;
                    break;
            }
        }
    }

    private static void UpdatePeak(ref float field, float value)
    {
        float current;
        do
        {
            current = Volatile.Read(ref field);
            if (value <= current) return;
        } while (Interlocked.CompareExchange(ref field, value, current) != current);
    }

    private static float Clamp(float value) => float.IsFinite(value) ? Math.Clamp(value, 0f, 1f) : 1f;

    private sealed class Source(float[] samples, float volume)
    {
        public float[] Samples { get; } = samples;
        public int Position;
        public float Volume = volume;
        public bool Paused;
    }

    private sealed record ClipCommand(ClipCommandKind Kind, Guid Id, float[]? Samples = null, float Volume = 1f);
    private enum ClipCommandKind { Add, Pause, Resume, Stop, StopAll, Volume }
}
