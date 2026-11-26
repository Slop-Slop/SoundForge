using SoundForge.Core.Models;

namespace SoundForge.Core.Interfaces;

public interface IAudioCaptureDeviceService
{
    Task<IReadOnlyList<AudioDevice>> ListCaptureDevicesAsync(CancellationToken ct = default);
    Task<AudioDevice?> GetDefaultCaptureDeviceAsync(CancellationToken ct = default);
}
