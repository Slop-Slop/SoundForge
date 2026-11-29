namespace SoundForge.Core.Models;
public sealed record Sound(
    Guid Id,
    string DisplayName,
    string ManagedRelativePath,
    string OriginalFileName,
    string ContentHash,
    string Format,
    long? DurationMilliseconds,
    int SampleRate,
    int ChannelCount,
    long FileSize,
    Guid? CategoryId,
    float Volume,
    int DisplayOrder,
    DateTimeOffset ImportedAt,
    float PlaybackSpeed = SoundProcessingDefaults.DefaultPlaybackSpeed,
    float PitchSemitones = SoundProcessingDefaults.DefaultPitchSemitones)
{
    public SoundAudioEffects Effects { get; init; } = SoundAudioEffects.Default;
    // Derived during library reconciliation. It is never persisted in SQLite.
    public string? AvailabilityError { get; init; }
    public bool IsAvailable => AvailabilityError is null;
}
