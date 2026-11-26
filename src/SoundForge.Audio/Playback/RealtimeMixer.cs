using System.Collections.Concurrent;
using NAudio.Wave;

namespace SoundForge.Audio.Playback;

public sealed class RealtimeMixer : ISampleProvider
{
    private readonly ConcurrentQueue<Command> _commands = new();
    private readonly Dictionary<Guid, Source> _sources = new();
    private readonly ConcurrentQueue<(Guid Id, ClipPlaybackState State)> _finished = new();
    private float _masterVolume = 1;
    public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(DecodedAudio.InternalSampleRate, DecodedAudio.InternalChannels);
    public void Add(Guid id, DecodedAudio audio, float volume) => _commands.Enqueue(new(CommandKind.Add, id, audio.Samples, Clamp(volume)));
    public void Pause(Guid id) => _commands.Enqueue(new(CommandKind.Pause, id)); public void Resume(Guid id) => _commands.Enqueue(new(CommandKind.Resume, id));
    public void Stop(Guid id) => _commands.Enqueue(new(CommandKind.Stop, id)); public void StopAll() => _commands.Enqueue(new(CommandKind.StopAll, Guid.Empty));
    public void SetVolume(Guid id, float volume) => _commands.Enqueue(new(CommandKind.Volume, id, null, Clamp(volume))); public void SetMasterVolume(float volume) => _commands.Enqueue(new(CommandKind.Master, Guid.Empty, null, Clamp(volume)));
    public bool TryDequeueFinished(out (Guid Id, ClipPlaybackState State) result) => _finished.TryDequeue(out result);
    public int Read(Span<float> buffer)
    {
        Apply(); buffer.Clear();
        foreach (var pair in _sources.ToArray())
        {
            var source = pair.Value; if (source.Paused) continue;
            var remaining = source.Samples.Length - source.Position; var count = Math.Min(buffer.Length, remaining);
            for (var i = 0; i < count; i++) buffer[i] += source.Samples[source.Position + i] * source.Volume;
            source.Position += count;
            if (source.Position >= source.Samples.Length) { _sources.Remove(pair.Key); _finished.Enqueue((pair.Key, ClipPlaybackState.Completed)); }
        }
        for (var i = 0; i < buffer.Length; i++) buffer[i] = Math.Clamp(buffer[i] * _masterVolume, -1f, 1f);
        return buffer.Length;
    }
    private void Apply() { while (_commands.TryDequeue(out var c)) switch (c.Kind) { case CommandKind.Add: _sources[c.Id] = new(c.Samples!, c.Volume); break; case CommandKind.Pause: if (_sources.TryGetValue(c.Id, out var p)) p.Paused = true; break; case CommandKind.Resume: if (_sources.TryGetValue(c.Id, out var r)) r.Paused = false; break; case CommandKind.Stop: if (_sources.Remove(c.Id)) _finished.Enqueue((c.Id, ClipPlaybackState.Stopped)); break; case CommandKind.StopAll: foreach (var id in _sources.Keys.ToArray()) _finished.Enqueue((id, ClipPlaybackState.Stopped)); _sources.Clear(); break; case CommandKind.Volume: if (_sources.TryGetValue(c.Id, out var v)) v.Volume = c.Volume; break; case CommandKind.Master: _masterVolume = c.Volume; break; } }
    private static float Clamp(float value) => float.IsFinite(value) ? Math.Clamp(value, 0, 1) : 1;
    private sealed class Source(float[] samples, float volume) { public float[] Samples { get; } = samples; public int Position; public float Volume = volume; public bool Paused; }
    private sealed record Command(CommandKind Kind, Guid Id, float[]? Samples = null, float Volume = 1); private enum CommandKind { Add, Pause, Resume, Stop, StopAll, Volume, Master }
}
