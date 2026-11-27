using SoundForge.Core.Models;

namespace SoundForge.Core.Interfaces;

public interface IVirtualAudioRouter : IAsyncDisposable
{
    string? SelectedCaptureDeviceId { get; }
    string? SelectedVirtualOutputDeviceId { get; }
    string? SelectedMonitorDeviceId { get; }

    string CaptureState { get; }
    string VirtualOutputState { get; }
    string MonitorState { get; }
    bool IsVirtualOutputReady { get; }

    bool IsMicPassthroughEnabled { get; set; }
    bool IsMicMuted { get; set; }
    float MicVolume { get; set; }

    bool IsSoundboardToVirtualEnabled { get; set; }
    float SoundboardToVirtualVolume { get; set; }

    bool IsMonitoringEnabled { get; set; }
    float MonitorVolume { get; set; }

    float MasterVirtualVolume { get; set; }

    AudioLevelSnapshot GetLevels();

    Task<IReadOnlyList<AudioDevice>> GetCaptureDevicesAsync(CancellationToken ct = default);
    Task<IReadOnlyList<AudioDevice>> GetPlaybackDevicesAsync(CancellationToken ct = default);

    Task SelectCaptureDeviceAsync(string? endpointId, CancellationToken ct = default);
    Task SelectVirtualOutputDeviceAsync(string? endpointId, CancellationToken ct = default);
    Task SelectMonitorDeviceAsync(string? endpointId, CancellationToken ct = default);

    void StartRouting();
    void StopRouting();
}
