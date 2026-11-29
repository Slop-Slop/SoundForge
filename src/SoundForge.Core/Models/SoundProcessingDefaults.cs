namespace SoundForge.Core.Models;

/// <summary>Default values, valid ranges, and clamping helpers for per-sound speed and pitch adjustments.</summary>
public static class SoundProcessingDefaults
{
    public const float MinPlaybackSpeed = 0.5f;
    public const float MaxPlaybackSpeed = 2.0f;
    public const float DefaultPlaybackSpeed = 1.0f;

    public const float MinPitchSemitones = -12.0f;
    public const float MaxPitchSemitones = 12.0f;
    public const float DefaultPitchSemitones = 0.0f;

    public static float ClampPlaybackSpeed(float value) =>
        float.IsFinite(value) ? Math.Clamp(value, MinPlaybackSpeed, MaxPlaybackSpeed) : DefaultPlaybackSpeed;

    public static float ClampPitchSemitones(float value) =>
        float.IsFinite(value) ? Math.Clamp(value, MinPitchSemitones, MaxPitchSemitones) : DefaultPitchSemitones;

    public static bool IsIdentity(float playbackSpeed, float pitchSemitones) =>
        MathF.Abs(ClampPlaybackSpeed(playbackSpeed) - DefaultPlaybackSpeed) < 0.0001f &&
        MathF.Abs(ClampPitchSemitones(pitchSemitones) - DefaultPitchSemitones) < 0.0001f;
}
