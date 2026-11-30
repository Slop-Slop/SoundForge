namespace SoundForge.Core.Models;

public sealed record AppSettings(
    NavigationPage LastPage,
    double WindowWidth,
    double WindowHeight,
    bool IsWindowMaximized,
    Guid? LastCategoryId = null,
    Guid? LastSoundSetId = null,
    bool LastSelectionIsSoundSet = false,
    string? OutputEndpointId = null,
    string? MicrophoneEndpointId = null,
    string? VirtualOutputEndpointId = null,
    bool IsMicPassthroughEnabled = true,
    bool IsMicMuted = false,
    float MicrophoneVolume = 1.0f,
    bool IsSoundboardToVirtualEnabled = true,
    float SoundboardToVirtualVolume = 1.0f,
    float MasterVirtualVolume = 1.0f,
    bool IsMonitoringEnabled = false,
    string? MonitorEndpointId = null,
    float MonitorVolume = 1.0f,
    SoundboardOutputMode OutputMode = SoundboardOutputMode.Both,
    AppTheme Theme = AppTheme.Dark)
{
    public static AppSettings Default { get; } = new(
        NavigationPage.Soundboard,
        WindowWidth: 1280,
        WindowHeight: 800,
        IsWindowMaximized: false);

    public AppSettings Normalize()
    {
        var page = Enum.IsDefined(LastPage) ? LastPage : NavigationPage.Soundboard;
        var width = double.IsFinite(WindowWidth) ? Math.Clamp(WindowWidth, 960, 3840) : Default.WindowWidth;
        var height = double.IsFinite(WindowHeight) ? Math.Clamp(WindowHeight, 640, 2160) : Default.WindowHeight;
        var micVol = float.IsFinite(MicrophoneVolume) ? Math.Clamp(MicrophoneVolume, 0f, 1f) : 1.0f;
        var sbVol = float.IsFinite(SoundboardToVirtualVolume) ? Math.Clamp(SoundboardToVirtualVolume, 0f, 1f) : 1.0f;
        var masterVol = float.IsFinite(MasterVirtualVolume) ? Math.Clamp(MasterVirtualVolume, 0f, 1f) : 1.0f;
        var monVol = float.IsFinite(MonitorVolume) ? Math.Clamp(MonitorVolume, 0f, 1f) : 1.0f;
        var outputMode = Enum.IsDefined(OutputMode) ? OutputMode : SoundboardOutputMode.Both;
        var theme = Enum.IsDefined(Theme) ? Theme : AppTheme.Dark;

        return this with
        {
            LastPage = page,
            WindowWidth = width,
            WindowHeight = height,
            MicrophoneVolume = micVol,
            SoundboardToVirtualVolume = sbVol,
            MasterVirtualVolume = masterVol,
            MonitorVolume = monVol,
            OutputMode = outputMode,
            Theme = theme,
        };
    }
}
