namespace SoundForge.Core.Models;

public sealed record ManagedSoundIntegrity(Guid SoundId, bool IsAvailable, string? Error);
