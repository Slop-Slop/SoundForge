using SoundForge.Core.Models;

namespace SoundForge.Audio.Playback;

public enum ClipPlaybackState { Playing, Paused, Stopped, Completed, Faulted }
public sealed record PlaybackDevice(string Id, string Name, bool IsActive)
{
    public string DisplayName { get; init; } = Name;
}
public sealed record PlaybackInstance(
    Guid Id,
    string SourcePath,
    ClipPlaybackState State,
    float Volume,
    float PlaybackSpeed = SoundProcessingDefaults.DefaultPlaybackSpeed,
    float PitchSemitones = SoundProcessingDefaults.DefaultPitchSemitones,
    SoundAudioEffects? Effects = null);
public sealed record DecodedAudio(float[] Samples, int SampleRate, int Channels, int SourceSampleRate = 0,
    int SourceChannels = 0, long? DurationMilliseconds = null, string Format = "WAV")
{ public const int InternalSampleRate = 48000; public const int InternalChannels = 2; }
public sealed class AudioDecodeException : Exception { public AudioDecodeException(string message, Exception? inner = null) : base(message, inner) { } }
public interface IAudioDecoder
{
    Task<DecodedAudio> DecodeAsync(string path, CancellationToken cancellationToken = default);
    Task<SoundForge.Core.Models.AudioFileInfo> InspectAsync(string path, CancellationToken cancellationToken = default);
}
public interface IAudioPlaybackEngine : IAsyncDisposable
{
    float MasterVolume { get; }
    SoundboardOutputMode OutputMode { get; set; }
    IReadOnlyList<PlaybackInstance> Instances { get; }
    Task<IReadOnlyList<PlaybackDevice>> GetOutputDevicesAsync(CancellationToken cancellationToken = default);
    Task<PlaybackDevice?> GetDefaultOutputDeviceAsync(CancellationToken cancellationToken = default);
    Task SelectOutputDeviceAsync(string endpointId, CancellationToken cancellationToken = default);
    Task<Guid> PlayAsync(string path, float volume = 1, CancellationToken cancellationToken = default) =>
        PlayAsync(path, volume, SoundProcessingDefaults.DefaultPlaybackSpeed, SoundProcessingDefaults.DefaultPitchSemitones, null, cancellationToken);
    Task<Guid> PlayAsync(string path, float volume, float playbackSpeed, float pitchSemitones, CancellationToken cancellationToken = default) =>
        PlayAsync(path, volume, playbackSpeed, pitchSemitones, null, cancellationToken);
    Task<Guid> PlayAsync(string path, float volume, float playbackSpeed, float pitchSemitones, SoundAudioEffects? effects, CancellationToken cancellationToken = default);
    void Pause(Guid id); void ResumePlayback(Guid id); void StopPlayback(Guid id); void StopAll(); void SetClipVolume(Guid id, float volume); void SetMasterVolume(float volume);
}
