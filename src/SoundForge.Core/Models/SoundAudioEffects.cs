namespace SoundForge.Core.Models;

public enum ReverbPreset
{
    Custom = 0,
    SmallRoom = 1,
    LargeRoom = 2,
    Hall = 3,
    Cathedral = 4
}

public enum DelayPreset
{
    Custom = 0,
    Slapback = 1,
    TightEcho = 2,
    LongEcho = 3,
    AmbientRepeat = 4
}

public enum DistortionType
{
    SoftClip = 0,
    HardClip = 1,
    Overdrive = 2,
    Saturation = 3,
    Bitcrusher = 4
}

public enum DistortionPreset
{
    Custom = 0,
    WarmSoftClip = 1,
    PunchyHardClip = 2,
    CrunchOverdrive = 3,
    TapeSaturation = 4,
    RetroBitcrusher = 5
}

/// <summary>Per-sound non-destructive Reverb, Echo/Delay, and Distortion/Saturation configuration.</summary>
public sealed record SoundAudioEffects(
    bool ReverbEnabled = false,
    float ReverbRoomSize = SoundAudioEffects.DefaultReverbRoomSize,
    float ReverbDecaySeconds = SoundAudioEffects.DefaultReverbDecaySeconds,
    float ReverbMix = SoundAudioEffects.DefaultReverbMix,
    bool DelayEnabled = false,
    float DelayMilliseconds = SoundAudioEffects.DefaultDelayMilliseconds,
    float DelayFeedback = SoundAudioEffects.DefaultDelayFeedback,
    float DelayMix = SoundAudioEffects.DefaultDelayMix,
    bool DistortionEnabled = false,
    DistortionType DistortionType = DistortionType.SoftClip,
    float DistortionDrive = SoundAudioEffects.DefaultDistortionDrive,
    float DistortionMix = SoundAudioEffects.DefaultDistortionMix,
    int BitcrusherBitDepth = SoundAudioEffects.DefaultBitcrusherBitDepth,
    float BitcrusherSampleRate = SoundAudioEffects.DefaultBitcrusherSampleRate)
{
    public const float MinReverbRoomSize = 0.10f;
    public const float MaxReverbRoomSize = 2.00f;
    public const float DefaultReverbRoomSize = 0.75f;

    public const float MinReverbDecaySeconds = 0.20f;
    public const float MaxReverbDecaySeconds = 8.00f;
    public const float DefaultReverbDecaySeconds = 1.40f;

    public const float MinWetMix = 0.00f;
    public const float MaxWetMix = 1.00f;
    public const float DefaultReverbMix = 0.30f;

    public const float MinDelayMilliseconds = 50.0f;
    public const float MaxDelayMilliseconds = 1500.0f;
    public const float DefaultDelayMilliseconds = 300.0f;

    public const float MinDelayFeedback = 0.00f;
    public const float MaxDelayFeedback = 0.85f;
    public const float DefaultDelayFeedback = 0.40f;

    public const float DefaultDelayMix = 0.35f;

    public const float MinDistortionDrive = 0.00f;
    public const float MaxDistortionDrive = 1.00f;
    public const float DefaultDistortionDrive = 0.35f;
    public const float DefaultDistortionMix = 0.50f;

    public const int MinBitcrusherBitDepth = 4;
    public const int MaxBitcrusherBitDepth = 16;
    public const int DefaultBitcrusherBitDepth = 8;

    public const float MinBitcrusherSampleRate = 4000.0f;
    public const float MaxBitcrusherSampleRate = 48000.0f;
    public const float DefaultBitcrusherSampleRate = 16000.0f;

    public static SoundAudioEffects Default { get; } = new();

    public bool IsReverbActive => ReverbEnabled && ClampMix(ReverbMix) > 0.0001f;
    public bool IsDelayActive => DelayEnabled && ClampMix(DelayMix) > 0.0001f;
    public bool IsDistortionActive => DistortionEnabled && ClampMix(DistortionMix) > 0.0001f;
    public bool HasActiveEffects => IsReverbActive || IsDelayActive || IsDistortionActive;
    public bool HasEnabledEffects => ReverbEnabled || DelayEnabled || DistortionEnabled;

    public SoundAudioEffects Normalize() => new(
        ReverbEnabled,
        ClampRoomSize(ReverbRoomSize),
        ClampDecaySeconds(ReverbDecaySeconds),
        ClampMix(ReverbMix, DefaultReverbMix),
        DelayEnabled,
        ClampDelayMilliseconds(DelayMilliseconds),
        ClampDelayFeedback(DelayFeedback),
        ClampMix(DelayMix, DefaultDelayMix),
        DistortionEnabled,
        ClampDistortionType(DistortionType),
        ClampDistortionDrive(DistortionDrive),
        ClampMix(DistortionMix, DefaultDistortionMix),
        ClampBitcrusherBitDepth(BitcrusherBitDepth),
        ClampBitcrusherSampleRate(BitcrusherSampleRate));

    public SoundAudioEffects ResetReverb() => this with
    {
        ReverbEnabled = false,
        ReverbRoomSize = DefaultReverbRoomSize,
        ReverbDecaySeconds = DefaultReverbDecaySeconds,
        ReverbMix = DefaultReverbMix
    };

    public SoundAudioEffects ResetDelay() => this with
    {
        DelayEnabled = false,
        DelayMilliseconds = DefaultDelayMilliseconds,
        DelayFeedback = DefaultDelayFeedback,
        DelayMix = DefaultDelayMix
    };

    public SoundAudioEffects ResetDistortion() => this with
    {
        DistortionEnabled = false,
        DistortionType = DistortionType.SoftClip,
        DistortionDrive = DefaultDistortionDrive,
        DistortionMix = DefaultDistortionMix,
        BitcrusherBitDepth = DefaultBitcrusherBitDepth,
        BitcrusherSampleRate = DefaultBitcrusherSampleRate
    };

    public static (float RoomSize, float DecaySeconds, float Mix) GetReverbPresetValues(ReverbPreset preset) => preset switch
    {
        ReverbPreset.SmallRoom => (0.35f, 0.60f, 0.22f),
        ReverbPreset.LargeRoom => (0.75f, 1.40f, 0.30f),
        ReverbPreset.Hall => (1.20f, 2.60f, 0.38f),
        ReverbPreset.Cathedral => (1.80f, 5.00f, 0.48f),
        _ => (DefaultReverbRoomSize, DefaultReverbDecaySeconds, DefaultReverbMix)
    };

    public static (float DelayMilliseconds, float Feedback, float Mix) GetDelayPresetValues(DelayPreset preset) => preset switch
    {
        DelayPreset.Slapback => (110.0f, 0.15f, 0.30f),
        DelayPreset.TightEcho => (220.0f, 0.35f, 0.32f),
        DelayPreset.LongEcho => (500.0f, 0.50f, 0.38f),
        DelayPreset.AmbientRepeat => (750.0f, 0.65f, 0.42f),
        _ => (DefaultDelayMilliseconds, DefaultDelayFeedback, DefaultDelayMix)
    };

    public static (DistortionType Type, float Drive, float Mix, int BitDepth, float SampleRate) GetDistortionPresetValues(DistortionPreset preset) => preset switch
    {
        DistortionPreset.WarmSoftClip => (DistortionType.SoftClip, 0.35f, 0.60f, DefaultBitcrusherBitDepth, DefaultBitcrusherSampleRate),
        DistortionPreset.PunchyHardClip => (DistortionType.HardClip, 0.55f, 0.55f, DefaultBitcrusherBitDepth, DefaultBitcrusherSampleRate),
        DistortionPreset.CrunchOverdrive => (DistortionType.Overdrive, 0.65f, 0.70f, DefaultBitcrusherBitDepth, DefaultBitcrusherSampleRate),
        DistortionPreset.TapeSaturation => (DistortionType.Saturation, 0.45f, 0.65f, DefaultBitcrusherBitDepth, DefaultBitcrusherSampleRate),
        DistortionPreset.RetroBitcrusher => (DistortionType.Bitcrusher, 0.20f, 0.80f, 8, 12000.0f),
        _ => (DistortionType.SoftClip, DefaultDistortionDrive, DefaultDistortionMix, DefaultBitcrusherBitDepth, DefaultBitcrusherSampleRate)
    };

    public ReverbPreset DetectReverbPreset()
    {
        foreach (var preset in new[] { ReverbPreset.SmallRoom, ReverbPreset.LargeRoom, ReverbPreset.Hall, ReverbPreset.Cathedral })
        {
            var (room, decay, mix) = GetReverbPresetValues(preset);
            if (MathF.Abs(ReverbRoomSize - room) < 0.02f &&
                MathF.Abs(ReverbDecaySeconds - decay) < 0.05f &&
                MathF.Abs(ReverbMix - mix) < 0.02f)
            {
                return preset;
            }
        }
        return ReverbPreset.Custom;
    }

    public DelayPreset DetectDelayPreset()
    {
        foreach (var preset in new[] { DelayPreset.Slapback, DelayPreset.TightEcho, DelayPreset.LongEcho, DelayPreset.AmbientRepeat })
        {
            var (ms, fb, mix) = GetDelayPresetValues(preset);
            if (MathF.Abs(DelayMilliseconds - ms) < 5.0f &&
                MathF.Abs(DelayFeedback - fb) < 0.02f &&
                MathF.Abs(DelayMix - mix) < 0.02f)
            {
                return preset;
            }
        }
        return DelayPreset.Custom;
    }

    public DistortionPreset DetectDistortionPreset()
    {
        foreach (var preset in new[]
        {
            DistortionPreset.WarmSoftClip,
            DistortionPreset.PunchyHardClip,
            DistortionPreset.CrunchOverdrive,
            DistortionPreset.TapeSaturation,
            DistortionPreset.RetroBitcrusher
        })
        {
            var (type, drive, mix, bits, rate) = GetDistortionPresetValues(preset);
            if (DistortionType == type &&
                MathF.Abs(DistortionDrive - drive) < 0.02f &&
                MathF.Abs(DistortionMix - mix) < 0.02f &&
                (type != DistortionType.Bitcrusher || (BitcrusherBitDepth == bits && MathF.Abs(BitcrusherSampleRate - rate) < 100.0f)))
            {
                return preset;
            }
        }
        return DistortionPreset.Custom;
    }

    public static float ClampRoomSize(float value) =>
        float.IsFinite(value) ? Math.Clamp(value, MinReverbRoomSize, MaxReverbRoomSize) : DefaultReverbRoomSize;

    public static float ClampDecaySeconds(float value) =>
        float.IsFinite(value) ? Math.Clamp(value, MinReverbDecaySeconds, MaxReverbDecaySeconds) : DefaultReverbDecaySeconds;

    public static float ClampDelayMilliseconds(float value) =>
        float.IsFinite(value) ? Math.Clamp(value, MinDelayMilliseconds, MaxDelayMilliseconds) : DefaultDelayMilliseconds;

    public static float ClampDelayFeedback(float value) =>
        float.IsFinite(value) ? Math.Clamp(value, MinDelayFeedback, MaxDelayFeedback) : DefaultDelayFeedback;

    public static float ClampDistortionDrive(float value) =>
        float.IsFinite(value) ? Math.Clamp(value, MinDistortionDrive, MaxDistortionDrive) : DefaultDistortionDrive;

    public static DistortionType ClampDistortionType(DistortionType value) =>
        Enum.IsDefined(value) ? value : DistortionType.SoftClip;

    public static int ClampBitcrusherBitDepth(int value) =>
        Math.Clamp(value, MinBitcrusherBitDepth, MaxBitcrusherBitDepth);

    public static float ClampBitcrusherSampleRate(float value) =>
        float.IsFinite(value) ? Math.Clamp(value, MinBitcrusherSampleRate, MaxBitcrusherSampleRate) : DefaultBitcrusherSampleRate;

    public static float ClampMix(float value, float fallback = MinWetMix) =>
        float.IsFinite(value) ? Math.Clamp(value, MinWetMix, MaxWetMix) : fallback;
}
