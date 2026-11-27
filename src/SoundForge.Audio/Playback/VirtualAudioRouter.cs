using NAudio.Wave;
using SoundForge.Audio.Devices;
using SoundForge.Core.Interfaces;
using SoundForge.Core.Models;

namespace SoundForge.Audio.Playback;

public sealed class VirtualAudioRouter : IVirtualAudioRouter
{
    private readonly IWasapiCaptureDeviceService _captureService;
    private readonly IOutputDeviceService _outputService;
    private readonly VirtualMicMixer _mixer;
    private readonly SpscFloatRingBuffer _micBuffer;
    private readonly SemaphoreSlim _gate = new(1, 1);

    private ICaptureSession? _captureSession;
    private IOutputSession? _virtualOutputSession;
    private MicrophoneFrameNormalizer? _normalizer;
    private WaveFormat? _currentCaptureFormat;

    private string? _selectedCaptureDeviceId;
    private string? _selectedVirtualOutputDeviceId;
    private string? _selectedMonitorDeviceId;

    private string _captureState = "No microphone selected";
    private string _virtualOutputState = "No virtual output selected";
    private string _monitorState = "Disabled";

    private bool _isRouting;
    private int _disposed;

    public VirtualAudioRouter(
        IWasapiCaptureDeviceService captureService,
        IOutputDeviceService outputService,
        VirtualMicMixer mixer,
        SpscFloatRingBuffer micBuffer)
    {
        _captureService = captureService ?? throw new ArgumentNullException(nameof(captureService));
        _outputService = outputService ?? throw new ArgumentNullException(nameof(outputService));
        _mixer = mixer ?? throw new ArgumentNullException(nameof(mixer));
        _micBuffer = micBuffer ?? throw new ArgumentNullException(nameof(micBuffer));
    }

    public string? SelectedCaptureDeviceId => _selectedCaptureDeviceId;
    public string? SelectedVirtualOutputDeviceId => _selectedVirtualOutputDeviceId;
    public string? SelectedMonitorDeviceId => _selectedMonitorDeviceId;

    public string CaptureState => _captureState;
    public string VirtualOutputState => _virtualOutputState;
    public string MonitorState => _monitorState;
    public bool IsVirtualOutputReady =>
        Volatile.Read(ref _disposed) == 0 &&
        _virtualOutputSession is not null &&
        !string.IsNullOrWhiteSpace(_selectedVirtualOutputDeviceId) &&
        _virtualOutputState is "Streaming" or "Ready";

    public bool IsMicPassthroughEnabled
    {
        get => _mixer.IsMicPassthroughEnabled;
        set => _mixer.IsMicPassthroughEnabled = value;
    }

    public bool IsMicMuted
    {
        get => _mixer.IsMicMuted;
        set => _mixer.IsMicMuted = value;
    }

    public float MicVolume
    {
        get => _mixer.MicVolume;
        set => _mixer.MicVolume = value;
    }

    public bool IsSoundboardToVirtualEnabled
    {
        get => _mixer.IsSoundboardToVirtualEnabled;
        set => _mixer.IsSoundboardToVirtualEnabled = value;
    }

    public float SoundboardToVirtualVolume
    {
        get => _mixer.SoundboardVolume;
        set => _mixer.SoundboardVolume = value;
    }

    public float MasterVirtualVolume
    {
        get => _mixer.MasterVolume;
        set => _mixer.MasterVolume = value;
    }

    public bool IsMonitoringEnabled { get; set; }
    public float MonitorVolume { get; set; } = 1.0f;

    public AudioLevelSnapshot GetLevels() => _mixer.GetLevels();

    public Task<IReadOnlyList<AudioDevice>> GetCaptureDevicesAsync(CancellationToken ct = default) =>
        _captureService.ListCaptureDevicesAsync(ct);

    public async Task<IReadOnlyList<AudioDevice>> GetPlaybackDevicesAsync(CancellationToken ct = default)
    {
        var devices = await _outputService.ListAsync(ct);
        return devices.Select(d => new AudioDevice(d.Id, d.DisplayName, d.IsActive, AudioDeviceFlow.Render)).ToArray();
    }

    public async Task SelectCaptureDeviceAsync(string? endpointId, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

            var prior = _captureSession;
            _captureSession = null;
            _normalizer = null;
            _currentCaptureFormat = null;
            if (prior is not null)
            {
                await prior.DisposeAsync();
            }

            if (string.IsNullOrWhiteSpace(endpointId))
            {
                _selectedCaptureDeviceId = null;
                _captureState = "No microphone selected";
                return;
            }

            var available = await _captureService.ListCaptureDevicesAsync(ct);
            if (!available.Any(x => x.Id == endpointId))
            {
                _selectedCaptureDeviceId = null;
                _captureState = "Microphone unavailable";
                throw new InvalidOperationException("The selected microphone device is not available.");
            }

            var session = await _captureService.OpenCaptureAsync(
                endpointId,
                OnCaptureDataAvailable,
                OnCaptureStopped,
                ct);

            _captureSession = session;
            _selectedCaptureDeviceId = endpointId;

            if (_isRouting)
            {
                session.Start();
                _captureState = "Capturing";
            }
            else
            {
                _captureState = "Ready";
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SelectVirtualOutputDeviceAsync(string? endpointId, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

            var prior = _virtualOutputSession;
            _virtualOutputSession = null;
            if (prior is not null)
            {
                await prior.DisposeAsync();
            }

            if (string.IsNullOrWhiteSpace(endpointId))
            {
                _selectedVirtualOutputDeviceId = null;
                _virtualOutputState = "No virtual output selected";
                return;
            }

            var available = await _outputService.ListAsync(ct);
            if (!available.Any(x => x.Id == endpointId))
            {
                _selectedVirtualOutputDeviceId = null;
                _virtualOutputState = "Virtual output unavailable";
                throw new InvalidOperationException("The selected virtual output device is not available.");
            }

            try
            {
                var session = await _outputService.OpenAsync(endpointId, _mixer, ct);
                _virtualOutputSession = session;
                _selectedVirtualOutputDeviceId = endpointId;

                if (_isRouting)
                {
                    session.Start();
                    _virtualOutputState = "Streaming";
                }
                else
                {
                    _virtualOutputState = "Ready";
                }
            }
            catch (Exception ex)
            {
                _selectedVirtualOutputDeviceId = null;
                _virtualOutputState = $"Virtual output error: {ex.Message}";
                throw;
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public Task SelectMonitorDeviceAsync(string? endpointId, CancellationToken ct = default)
    {
        _selectedMonitorDeviceId = endpointId;
        _monitorState = string.IsNullOrWhiteSpace(endpointId) ? "Disabled" : "Configured";
        return Task.CompletedTask;
    }

    public void StartRouting()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        _isRouting = true;
        try
        {
            _captureSession?.Start();
            if (_captureSession is not null) _captureState = "Capturing";
        }
        catch (Exception ex)
        {
            _captureState = $"Capture error: {ex.Message}";
        }

        try
        {
            _virtualOutputSession?.Start();
            if (_virtualOutputSession is not null) _virtualOutputState = "Streaming";
        }
        catch (Exception ex)
        {
            _virtualOutputState = $"Output error: {ex.Message}";
        }
    }

    public void StopRouting()
    {
        _isRouting = false;
        try
        {
            _captureSession?.StopCapture();
            if (_captureSession is not null) _captureState = "Stopped";
        }
        catch
        {
        }

        if (_virtualOutputSession is not null)
        {
            _virtualOutputState = "Stopped";
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        StopRouting();

        await _gate.WaitAsync();
        try
        {
            var capture = Interlocked.Exchange(ref _captureSession, null);
            var output = Interlocked.Exchange(ref _virtualOutputSession, null);
            _normalizer = null;

            if (capture is not null) await capture.DisposeAsync();
            if (output is not null) await output.DisposeAsync();
        }
        finally
        {
            _gate.Release();
        }
    }

    private void OnCaptureDataAvailable(ReadOnlySpan<byte> rawData, WaveFormat format)
    {
        if (_normalizer is null || !IsSameFormat(_currentCaptureFormat, format))
        {
            _currentCaptureFormat = format;
            _normalizer = new MicrophoneFrameNormalizer(format, _micBuffer);
        }

        _normalizer.Process(rawData);
    }

    private void OnCaptureStopped(Exception? exception)
    {
        if (exception is not null)
        {
            _captureState = $"Capture disconnected: {exception.Message}";
        }
        else
        {
            _captureState = "Microphone stopped";
        }
    }

    private static bool IsSameFormat(WaveFormat? a, WaveFormat? b)
    {
        if (a is null || b is null) return false;
        if (a.SampleRate != b.SampleRate ||
            a.Channels != b.Channels ||
            a.BitsPerSample != b.BitsPerSample ||
            a.Encoding != b.Encoding)
        {
            return false;
        }

        if (a is WaveFormatExtensible extA && b is WaveFormatExtensible extB)
        {
            return extA.SubFormat == extB.SubFormat;
        }

        return true;
    }
}
