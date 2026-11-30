using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using SoundForge.Audio.Devices;
using SoundForge.Audio.Playback;
using SoundForge.Core.Interfaces;
using SoundForge.Core.Models;

namespace SoundForge.App.ViewModels;

public sealed partial class AudioSetupViewModel : ObservableObject, IDisposable
{
    public const string VbCableWebsiteUrl = "https://www.vb-cable.com/";

    private readonly IVirtualAudioRouter _router;
    private readonly IAudioPlaybackEngine _playbackEngine;
    private readonly ISettingsStore _settingsStore;
    private readonly ILogger<AudioSetupViewModel>? _logger;
    private readonly Action<string> _openExternalUrl;
    private readonly DispatcherTimer _levelTimer;
    private AppSettings _settings = AppSettings.Default;
    private bool _isInitialized;
    private bool _suppressSelectionCallbacks;

    [Microsoft.Extensions.DependencyInjection.ActivatorUtilitiesConstructor]
    public AudioSetupViewModel(
        IVirtualAudioRouter router,
        IAudioPlaybackEngine playbackEngine,
        ISettingsStore settingsStore,
        ILogger<AudioSetupViewModel>? logger = null)
    {
        _router = router ?? throw new ArgumentNullException(nameof(router));
        _playbackEngine = playbackEngine ?? throw new ArgumentNullException(nameof(playbackEngine));
        _settingsStore = settingsStore ?? throw new ArgumentNullException(nameof(settingsStore));
        _logger = logger;
        _openExternalUrl = OpenExternalUrlWithShell;

        CaptureDevices = new ObservableCollection<AudioDevice>();
        VirtualOutputDevices = new ObservableCollection<AudioDevice>();
        PhysicalOutputDevices = new ObservableCollection<PlaybackDevice>();

        _levelTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(50)
        };
        _levelTimer.Tick += OnLevelTimerTick;
    }

    public AudioSetupViewModel(
        IVirtualAudioRouter router,
        IAudioPlaybackEngine playbackEngine,
        ISettingsStore settingsStore,
        Action<string> openExternalUrl,
        ILogger<AudioSetupViewModel>? logger = null)
        : this(router, playbackEngine, settingsStore, logger)
    {
        _openExternalUrl = openExternalUrl ?? throw new ArgumentNullException(nameof(openExternalUrl));
    }

    public ObservableCollection<AudioDevice> CaptureDevices { get; }
    public ObservableCollection<AudioDevice> VirtualOutputDevices { get; }
    public ObservableCollection<PlaybackDevice> PhysicalOutputDevices { get; }

    [ObservableProperty]
    private string? _selectedCaptureEndpointId;

    [ObservableProperty]
    private string _captureStatus = "Initializing...";

    [ObservableProperty]
    private bool _isMicPassthroughEnabled = true;

    [ObservableProperty]
    private bool _isMicMuted;

    [ObservableProperty]
    private float _micVolume = 1.0f;

    [ObservableProperty]
    private double _liveMicLevel;

    [ObservableProperty]
    private string? _selectedVirtualOutputEndpointId;

    [ObservableProperty]
    private string _virtualOutputStatus = "Initializing...";

    public Action? OutputModeChanged { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPhysicalOnlyMode))]
    [NotifyPropertyChangedFor(nameof(IsVirtualOnlyMode))]
    [NotifyPropertyChangedFor(nameof(IsBothOutputMode))]
    [NotifyPropertyChangedFor(nameof(SoundboardOutputModeDescription))]
    private SoundboardOutputMode _soundboardOutputMode = SoundboardOutputMode.Both;

    public bool IsPhysicalOnlyMode
    {
        get => SoundboardOutputMode == SoundboardOutputMode.PhysicalOnly;
        set { if (value) SoundboardOutputMode = SoundboardOutputMode.PhysicalOnly; }
    }

    public bool IsVirtualOnlyMode
    {
        get => SoundboardOutputMode == SoundboardOutputMode.VirtualOnly;
        set { if (value) SoundboardOutputMode = SoundboardOutputMode.VirtualOnly; }
    }

    public bool IsBothOutputMode
    {
        get => SoundboardOutputMode == SoundboardOutputMode.Both;
        set { if (value) SoundboardOutputMode = SoundboardOutputMode.Both; }
    }

    public string SoundboardOutputModeDescription => SoundboardOutputMode switch
    {
        SoundboardOutputMode.PhysicalOnly => "Soundboard clips play only through local speakers/headphones. Physical microphone passthrough stays active.",
        SoundboardOutputMode.VirtualOnly => "Soundboard clips stream exclusively to VB-CABLE (Discord/Meet/Zoom) and remain silent on local speakers.",
        _ => "Soundboard clips play through local speakers and VB-CABLE simultaneously with independent playback positions.",
    };

    [ObservableProperty]
    private float _soundboardToVirtualVolume = 1.0f;

    [ObservableProperty]
    private float _masterVirtualVolume = 1.0f;

    [ObservableProperty]
    private double _liveVirtualOutputLevel;

    [ObservableProperty]
    private string? _selectedPhysicalOutputEndpointId;

    [ObservableProperty]
    private string _physicalOutputStatus = "Not selected";

    [ObservableProperty]
    private bool _isRoutingActive = true;

    [ObservableProperty]
    private long _bufferOverflows;

    [ObservableProperty]
    private long _bufferUnderflows;

    [ObservableProperty]
    private string? _errorMessage;

    [ObservableProperty]
    private string? _statusMessage;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsVirtualCableMissing))]
    private bool _isVirtualCableDetected = true;

    public bool IsVirtualCableMissing => !IsVirtualCableDetected;

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            _settings = (await _settingsStore.LoadAsync(cancellationToken)).Normalize();

            IsMicPassthroughEnabled = _settings.IsMicPassthroughEnabled;
            IsMicMuted = _settings.IsMicMuted;
            MicVolume = _settings.MicrophoneVolume;
            SoundboardOutputMode = _settings.OutputMode;
            SoundboardToVirtualVolume = _settings.SoundboardToVirtualVolume;
            MasterVirtualVolume = _settings.MasterVirtualVolume;

            _router.IsMicPassthroughEnabled = IsMicPassthroughEnabled;
            _router.IsMicMuted = IsMicMuted;
            _router.MicVolume = MicVolume;
            _router.IsSoundboardToVirtualEnabled = true;
            _router.SoundboardToVirtualVolume = SoundboardToVirtualVolume;
            _router.MasterVirtualVolume = MasterVirtualVolume;
            _playbackEngine.OutputMode = SoundboardOutputMode;

            await RefreshDevicesAsync(cancellationToken);

            // Auto-select or restore capture device (avoid picking VB-CABLE Output as physical mic)
            var savedMic = _settings.MicrophoneEndpointId;
            if (!string.IsNullOrEmpty(savedMic))
            {
                if (CaptureDevices.Any(d => d.Id == savedMic))
                {
                    SelectedCaptureEndpointId = savedMic;
                    await ApplyCaptureDeviceSelectionAsync(savedMic, cancellationToken);
                }
                else
                {
                    SelectedCaptureEndpointId = null;
                    CaptureStatus = "Saved microphone unavailable";
                }
            }
            else
            {
                var physicalMic = CaptureDevices.FirstOrDefault(d =>
                    d.IsActive &&
                    !d.Name.Contains("CABLE Output", StringComparison.OrdinalIgnoreCase) &&
                    !d.Name.Contains("VB-Audio", StringComparison.OrdinalIgnoreCase));
                var defaultMic = physicalMic ?? CaptureDevices.FirstOrDefault(d => d.IsActive) ?? CaptureDevices.FirstOrDefault();
                if (defaultMic is not null)
                {
                    SelectedCaptureEndpointId = defaultMic.Id;
                    await ApplyCaptureDeviceSelectionAsync(defaultMic.Id, cancellationToken);
                }
                else
                {
                    CaptureStatus = "No microphone found";
                }
            }

            // Auto-select or restore virtual output device (favoring VB-CABLE Input; never fall back to physical speakers)
            var savedVirtual = _settings.VirtualOutputEndpointId;
            if (!string.IsNullOrEmpty(savedVirtual))
            {
                if (VirtualOutputDevices.Any(d => d.Id == savedVirtual))
                {
                    SelectedVirtualOutputEndpointId = savedVirtual;
                    await ApplyVirtualOutputSelectionAsync(savedVirtual, cancellationToken);
                }
                else
                {
                    SelectedVirtualOutputEndpointId = null;
                    VirtualOutputStatus = "Saved virtual output unavailable";
                }
            }
            else
            {
                var cableInput = VirtualOutputDevices.FirstOrDefault(d =>
                    d.Name.Contains("CABLE Input", StringComparison.OrdinalIgnoreCase) ||
                    d.Name.Contains("VB-Audio", StringComparison.OrdinalIgnoreCase));
                if (cableInput is not null)
                {
                    SelectedVirtualOutputEndpointId = cableInput.Id;
                    await ApplyVirtualOutputSelectionAsync(cableInput.Id, cancellationToken);
                }
                else
                {
                    SelectedVirtualOutputEndpointId = null;
                    VirtualOutputStatus = "No virtual output found (install VB-CABLE)";
                }
            }

            // Physical output
            var savedPhysical = _settings.OutputEndpointId;
            if (!string.IsNullOrEmpty(savedPhysical))
            {
                if (PhysicalOutputDevices.Any(d => d.Id == savedPhysical))
                {
                    SelectedPhysicalOutputEndpointId = savedPhysical;
                    PhysicalOutputStatus = "Ready";
                }
                else
                {
                    SelectedPhysicalOutputEndpointId = null;
                    PhysicalOutputStatus = "Saved physical output unavailable";
                }
            }
            else if (PhysicalOutputDevices.Count > 0)
            {
                var physicalSpeaker = PhysicalOutputDevices.FirstOrDefault(d =>
                    !d.Name.Contains("CABLE Input", StringComparison.OrdinalIgnoreCase) &&
                    !d.Name.Contains("VB-Audio", StringComparison.OrdinalIgnoreCase));
                SelectedPhysicalOutputEndpointId = (physicalSpeaker ?? PhysicalOutputDevices[0]).Id;
                PhysicalOutputStatus = "Ready";
            }

            _router.StartRouting();
            IsRoutingActive = true;
            _levelTimer.Start();
            _isInitialized = true;
            StatusMessage = IsVirtualCableDetected
                ? "Virtual microphone audio engine is running."
                : "Physical audio is ready. Optional VB-CABLE driver is not installed — virtual microphone routing requires VB-CABLE.";
        }
        catch (Exception ex)
        {
            if (_logger is not null) LogInitFailure(_logger, ex);
            ErrorMessage = $"Audio setup failed: {ex.Message}";
        }
    }

    [RelayCommand]
    public async Task RefreshDevicesAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var captureList = await _router.GetCaptureDevicesAsync(cancellationToken);
            var playbackAudioDevices = await _router.GetPlaybackDevicesAsync(cancellationToken);
            var physicalList = await _playbackEngine.GetOutputDevicesAsync(cancellationToken);

            var retainedCapture = SelectedCaptureEndpointId;
            var retainedVirtual = SelectedVirtualOutputEndpointId;
            var retainedPhysical = SelectedPhysicalOutputEndpointId;

            _suppressSelectionCallbacks = true;
            try
            {
                CaptureDevices.Clear();
                foreach (var dev in captureList) CaptureDevices.Add(dev);
                SelectedCaptureEndpointId = retainedCapture is not null && CaptureDevices.Any(d => d.Id == retainedCapture)
                    ? retainedCapture
                    : null;

                VirtualOutputDevices.Clear();
                foreach (var dev in playbackAudioDevices) VirtualOutputDevices.Add(dev);
                IsVirtualCableDetected = playbackAudioDevices.Any(IsVbCableEndpoint);
                SelectedVirtualOutputEndpointId = retainedVirtual is not null && VirtualOutputDevices.Any(d => d.Id == retainedVirtual)
                    ? retainedVirtual
                    : null;

                PhysicalOutputDevices.Clear();
                foreach (var dev in physicalList) PhysicalOutputDevices.Add(dev);
                SelectedPhysicalOutputEndpointId = retainedPhysical is not null && PhysicalOutputDevices.Any(d => d.Id == retainedPhysical)
                    ? retainedPhysical
                    : null;
            }
            finally
            {
                _suppressSelectionCallbacks = false;
            }

            if (_isInitialized && retainedCapture is not null && SelectedCaptureEndpointId is null)
            {
                await _router.SelectCaptureDeviceAsync(null, cancellationToken);
                CaptureStatus = "Microphone unavailable";
            }

            if (_isInitialized && retainedVirtual is not null && SelectedVirtualOutputEndpointId is null)
            {
                await _router.SelectVirtualOutputDeviceAsync(null, cancellationToken);
                VirtualOutputStatus = "Virtual output unavailable";
            }

            if (_isInitialized && retainedPhysical is not null && SelectedPhysicalOutputEndpointId is null)
            {
                PhysicalOutputStatus = "Physical output unavailable";
            }

            ErrorMessage = null;
        }
        catch (Exception ex)
        {
            if (_logger is not null) LogRefreshFailure(_logger, ex);
            ErrorMessage = $"Device refresh failed: {ex.Message}";
        }
    }

    [RelayCommand]
    public async Task SelectCaptureDeviceAsync(string? endpointId)
    {
        if (string.IsNullOrEmpty(endpointId)) return;
        SelectedCaptureEndpointId = endpointId;
        await ApplyCaptureDeviceSelectionAsync(endpointId);
        await PersistSettingsAsync();
    }

    [RelayCommand]
    public async Task SelectVirtualOutputDeviceAsync(string? endpointId)
    {
        if (string.IsNullOrEmpty(endpointId)) return;
        SelectedVirtualOutputEndpointId = endpointId;
        await ApplyVirtualOutputSelectionAsync(endpointId);
        await PersistSettingsAsync();
    }

    [RelayCommand]
    public async Task SelectPhysicalOutputDeviceAsync(string? endpointId)
    {
        if (string.IsNullOrEmpty(endpointId)) return;
        try
        {
            SelectedPhysicalOutputEndpointId = endpointId;
            await _playbackEngine.SelectOutputDeviceAsync(endpointId);
            PhysicalOutputStatus = "Ready";
            await PersistSettingsAsync();
            ErrorMessage = null;
        }
        catch (Exception ex)
        {
            if (_logger is not null) LogPhysicalOutputFailure(_logger, endpointId, ex);
            PhysicalOutputStatus = $"Error: {ex.Message}";
            ErrorMessage = $"Physical output error: {ex.Message}";
        }
    }

    [RelayCommand]
    public void ToggleMicMute() => IsMicMuted = !IsMicMuted;

    [RelayCommand]
    public void ToggleMicPassthrough() => IsMicPassthroughEnabled = !IsMicPassthroughEnabled;

    [RelayCommand]
    public void SetSoundboardOutputMode(SoundboardOutputMode mode) => SoundboardOutputMode = mode;

    [RelayCommand]
    public void UsePhysicalOnlyOutput()
    {
        SoundboardOutputMode = SoundboardOutputMode.PhysicalOnly;
        StatusMessage = "Switched soundboard output to Physical Only (local speakers/headphones).";
        ErrorMessage = null;
    }

    [RelayCommand]
    public void OpenVbCableWebsite()
    {
        try
        {
            _openExternalUrl(VbCableWebsiteUrl);
            StatusMessage = $"Opened official VB-CABLE page ({VbCableWebsiteUrl}).";
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Could not open {VbCableWebsiteUrl}: {ex.Message}";
        }
    }

    private static bool IsVbCableEndpoint(AudioDevice device) =>
        device.IsActive &&
        (device.Name.Contains("CABLE Input", StringComparison.OrdinalIgnoreCase) ||
         device.Name.Contains("VB-Audio", StringComparison.OrdinalIgnoreCase));

    private static void OpenExternalUrlWithShell(string url) =>
        Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });

    [RelayCommand]
    public void ToggleRouting()
    {
        if (IsRoutingActive)
        {
            _router.StopRouting();
            IsRoutingActive = false;
            CaptureStatus = "Stopped";
            VirtualOutputStatus = "Stopped";
            StatusMessage = "Virtual routing paused.";
        }
        else
        {
            _router.StartRouting();
            IsRoutingActive = true;
            CaptureStatus = _router.CaptureState;
            VirtualOutputStatus = _router.VirtualOutputState;
            StatusMessage = "Virtual routing active.";
        }
    }

    partial void OnSelectedCaptureEndpointIdChanged(string? value)
    {
        if (!_isInitialized || _suppressSelectionCallbacks || string.IsNullOrEmpty(value)) return;
        _ = SelectCaptureDeviceAsync(value);
    }

    partial void OnSelectedVirtualOutputEndpointIdChanged(string? value)
    {
        if (!_isInitialized || _suppressSelectionCallbacks || string.IsNullOrEmpty(value)) return;
        _ = SelectVirtualOutputDeviceAsync(value);
    }

    partial void OnSelectedPhysicalOutputEndpointIdChanged(string? value)
    {
        if (!_isInitialized || _suppressSelectionCallbacks || string.IsNullOrEmpty(value)) return;
        _ = SelectPhysicalOutputDeviceAsync(value);
    }

    partial void OnIsMicPassthroughEnabledChanged(bool value)
    {
        _router.IsMicPassthroughEnabled = value;
        if (_isInitialized) _ = PersistSettingsAsync();
    }

    partial void OnIsMicMutedChanged(bool value)
    {
        _router.IsMicMuted = value;
        if (_isInitialized) _ = PersistSettingsAsync();
    }

    partial void OnSoundboardOutputModeChanged(SoundboardOutputMode value)
    {
        _playbackEngine.OutputMode = value;
        OutputModeChanged?.Invoke();
        if (_isInitialized) _ = PersistSettingsAsync();
    }

    partial void OnMicVolumeChanged(float value)
    {
        _router.MicVolume = value;
        if (_isInitialized) _ = PersistSettingsAsync();
    }

    partial void OnSoundboardToVirtualVolumeChanged(float value)
    {
        _router.SoundboardToVirtualVolume = value;
        if (_isInitialized) _ = PersistSettingsAsync();
    }

    partial void OnMasterVirtualVolumeChanged(float value)
    {
        _router.MasterVirtualVolume = value;
        if (_isInitialized) _ = PersistSettingsAsync();
    }

    private async Task ApplyCaptureDeviceSelectionAsync(string endpointId, CancellationToken ct = default)
    {
        try
        {
            await _router.SelectCaptureDeviceAsync(endpointId, ct);
            CaptureStatus = _router.CaptureState;
            ErrorMessage = null;
        }
        catch (Exception ex)
        {
            if (_logger is not null) LogCaptureFailure(_logger, endpointId, ex);
            CaptureStatus = $"Error: {ex.Message}";
            ErrorMessage = $"Microphone selection failed: {ex.Message}";
        }
    }

    private async Task ApplyVirtualOutputSelectionAsync(string endpointId, CancellationToken ct = default)
    {
        try
        {
            await _router.SelectVirtualOutputDeviceAsync(endpointId, ct);
            VirtualOutputStatus = _router.VirtualOutputState;
            ErrorMessage = null;
        }
        catch (Exception ex)
        {
            if (_logger is not null) LogVirtualOutputFailure(_logger, endpointId, ex);
            VirtualOutputStatus = $"Error: {ex.Message}";
            ErrorMessage = $"Virtual output selection failed: {ex.Message}";
        }
    }

    private async Task PersistSettingsAsync()
    {
        try
        {
            var latest = (await _settingsStore.LoadAsync()).Normalize();
            _settings = latest with
            {
                MicrophoneEndpointId = SelectedCaptureEndpointId,
                VirtualOutputEndpointId = SelectedVirtualOutputEndpointId,
                OutputEndpointId = SelectedPhysicalOutputEndpointId,
                IsMicPassthroughEnabled = IsMicPassthroughEnabled,
                IsMicMuted = IsMicMuted,
                MicrophoneVolume = MicVolume,
                IsSoundboardToVirtualEnabled = SoundboardOutputMode != SoundboardOutputMode.PhysicalOnly,
                SoundboardToVirtualVolume = SoundboardToVirtualVolume,
                MasterVirtualVolume = MasterVirtualVolume,
                OutputMode = SoundboardOutputMode
            };
            await _settingsStore.SaveAsync(_settings);
        }
        catch (Exception ex)
        {
            if (_logger is not null) LogPersistWarning(_logger, ex);
        }
    }

    private void OnLevelTimerTick(object? sender, EventArgs e)
    {
        var levels = _router.GetLevels();
        var targetMic = Math.Clamp(levels.MicPeak * 100.0, 0.0, 100.0);
        var targetOutput = Math.Clamp(levels.OutputPeak * 100.0, 0.0, 100.0);

        // Smooth decay: instant attack, gradual decay
        LiveMicLevel = targetMic >= LiveMicLevel ? targetMic : Math.Max(0.0, LiveMicLevel * 0.85);
        LiveVirtualOutputLevel = targetOutput >= LiveVirtualOutputLevel ? targetOutput : Math.Max(0.0, LiveVirtualOutputLevel * 0.85);

        BufferOverflows = levels.Overflows;
        BufferUnderflows = levels.Underflows;
    }

    public void Dispose()
    {
        _levelTimer.Stop();
        _levelTimer.Tick -= OnLevelTimerTick;
    }

    [LoggerMessage(EventId = 3001, Level = LogLevel.Error, Message = "Failed to initialize AudioSetupViewModel.")]
    private static partial void LogInitFailure(ILogger logger, Exception ex);

    [LoggerMessage(EventId = 3002, Level = LogLevel.Error, Message = "Failed to refresh audio devices.")]
    private static partial void LogRefreshFailure(ILogger logger, Exception ex);

    [LoggerMessage(EventId = 3003, Level = LogLevel.Error, Message = "Failed to select physical output device {EndpointId}.")]
    private static partial void LogPhysicalOutputFailure(ILogger logger, string endpointId, Exception ex);

    [LoggerMessage(EventId = 3004, Level = LogLevel.Error, Message = "Failed to apply microphone device {EndpointId}.")]
    private static partial void LogCaptureFailure(ILogger logger, string endpointId, Exception ex);

    [LoggerMessage(EventId = 3005, Level = LogLevel.Error, Message = "Failed to apply virtual output device {EndpointId}.")]
    private static partial void LogVirtualOutputFailure(ILogger logger, string endpointId, Exception ex);

    [LoggerMessage(EventId = 3006, Level = LogLevel.Warning, Message = "Failed to persist audio setup settings.")]
    private static partial void LogPersistWarning(ILogger logger, Exception ex);
}
