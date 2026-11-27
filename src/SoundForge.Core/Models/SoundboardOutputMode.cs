namespace SoundForge.Core.Models;

/// <summary>
/// Controls where newly triggered soundboard clips are routed.
/// Physical microphone passthrough to the virtual microphone is independent of this setting.
/// </summary>
public enum SoundboardOutputMode
{
    PhysicalOnly = 0,
    VirtualOnly = 1,
    Both = 2,
}
