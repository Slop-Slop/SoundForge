namespace SoundForge.Core.Models;

public enum AudioDeviceFlow
{
    Render,
    Capture
}

public sealed record AudioDevice(string Id, string Name, bool IsActive, AudioDeviceFlow Flow)
{
    public string DisplayName { get; init; } = Name;
}

public readonly record struct AudioLevelSnapshot(float MicPeak, float OutputPeak, long Overflows = 0, long Underflows = 0);
