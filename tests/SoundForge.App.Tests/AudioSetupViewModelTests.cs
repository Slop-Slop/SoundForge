using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using SoundForge.App.ViewModels;
using SoundForge.Audio.Devices;
using SoundForge.Audio.Playback;
using SoundForge.Core.Interfaces;
using SoundForge.Core.Models;
using SoundForge.Infrastructure.FileStorage;
using Xunit;

namespace SoundForge.App.Tests;

public sealed class AudioSetupViewModelTests
{
    [Fact]
    public async Task InitializeAutoSelectsPhysicalMicrophoneInsteadOfCableOutput()
    {
        var token = TestContext.Current.CancellationToken;
        var store = new InMemorySettingsStore(AppSettings.Default);
        var fakeRouter = new FakeVirtualRouter
        {
            CaptureDevices =
            [
                new("cable-out", "CABLE Output (VB-Audio Virtual Cable)", true, AudioDeviceFlow.Capture),
                new("mic-real", "Microphone Array (Realtek(R) Audio)", true, AudioDeviceFlow.Capture)
            ],
            PlaybackDevices =
            [
                new("cable-in", "CABLE Input (VB-Audio Virtual Cable)", true, AudioDeviceFlow.Render)
            ]
        };
        var fakeEngine = new FakeAudioEngine();

        using var viewModel = new AudioSetupViewModel(fakeRouter, fakeEngine, store, NullLogger<AudioSetupViewModel>.Instance);
        await viewModel.InitializeAsync(token);

        Assert.Equal("mic-real", viewModel.SelectedCaptureEndpointId);
        Assert.Equal("cable-in", viewModel.SelectedVirtualOutputEndpointId);
    }

    [Fact]
    public async Task RefreshDevicesRetainsActiveSelectionsWithoutClearing()
    {
        var token = TestContext.Current.CancellationToken;
        var store = new InMemorySettingsStore(AppSettings.Default);
        var fakeRouter = new FakeVirtualRouter
        {
            CaptureDevices = [new("mic-real", "Microphone Array (Realtek(R) Audio)", true, AudioDeviceFlow.Capture)],
            PlaybackDevices = [new("cable-in", "CABLE Input (VB-Audio Virtual Cable)", true, AudioDeviceFlow.Render)]
        };
        var fakeEngine = new FakeAudioEngine();

        using var viewModel = new AudioSetupViewModel(fakeRouter, fakeEngine, store, NullLogger<AudioSetupViewModel>.Instance);
        await viewModel.InitializeAsync(token);
        Assert.Equal("mic-real", viewModel.SelectedCaptureEndpointId);
        Assert.Equal("cable-in", viewModel.SelectedVirtualOutputEndpointId);

        await viewModel.RefreshDevicesCommand.ExecuteAsync(null);
        Assert.Equal("mic-real", viewModel.SelectedCaptureEndpointId);
        Assert.Equal("cable-in", viewModel.SelectedVirtualOutputEndpointId);
        Assert.Equal("spk-1", viewModel.SelectedPhysicalOutputEndpointId);
    }

    [Fact]
    public async Task MainWindowPersistDoesNotClobberAudioSetupSettings()
    {
        var token = TestContext.Current.CancellationToken;
        var store = new InMemorySettingsStore(AppSettings.Default);
        var fakeRouter = new FakeVirtualRouter
        {
            CaptureDevices = [new("mic-real", "Microphone Array", true, AudioDeviceFlow.Capture)],
            PlaybackDevices = [new("cable-in", "CABLE Input", true, AudioDeviceFlow.Render)]
        };
        var fakeEngine = new FakeAudioEngine();
        using var audioSetup = new AudioSetupViewModel(fakeRouter, fakeEngine, store, NullLogger<AudioSetupViewModel>.Instance);
        var mainVm = new MainWindowViewModel(store, NullLogger<MainWindowViewModel>.Instance,
            audioEngine: fakeEngine, virtualRouter: fakeRouter, audioSetup: audioSetup);

        await mainVm.InitializeAsync(token);
        await audioSetup.SelectCaptureDeviceCommand.ExecuteAsync("mic-real");
        await audioSetup.SelectVirtualOutputDeviceCommand.ExecuteAsync("cable-in");
        audioSetup.SetSoundboardOutputModeCommand.Execute(SoundboardOutputMode.PhysicalOnly);
        await Task.Delay(50, token);

        // Window close persists window state AFTER audio setup updates
        await mainVm.PersistWindowStateAsync(1400, 900, isMaximized: true, cancellationToken: token);
        mainVm.Dispose();

        Assert.Equal("mic-real", store.SavedSettings.MicrophoneEndpointId);
        Assert.Equal("cable-in", store.SavedSettings.VirtualOutputEndpointId);
        Assert.Equal(SoundboardOutputMode.PhysicalOnly, store.SavedSettings.OutputMode);
        Assert.False(store.SavedSettings.IsSoundboardToVirtualEnabled);
        Assert.Equal(1400, store.SavedSettings.WindowWidth);
        Assert.True(store.SavedSettings.IsWindowMaximized);
    }

    [Fact]
    public async Task OutputModeSelectionUpdatesPlaybackEngineAndPersistsSelection()
    {
        var token = TestContext.Current.CancellationToken;
        var store = new InMemorySettingsStore(AppSettings.Default);
        var fakeRouter = new FakeVirtualRouter
        {
            CaptureDevices = [new("mic-real", "Microphone Array", true, AudioDeviceFlow.Capture)],
            PlaybackDevices = [new("cable-in", "CABLE Input", true, AudioDeviceFlow.Render)]
        };
        var fakeEngine = new FakeAudioEngine();

        using var viewModel = new AudioSetupViewModel(fakeRouter, fakeEngine, store, NullLogger<AudioSetupViewModel>.Instance);
        await viewModel.InitializeAsync(token);

        Assert.Equal(SoundboardOutputMode.Both, viewModel.SoundboardOutputMode);
        Assert.True(viewModel.IsBothOutputMode);
        Assert.Equal(SoundboardOutputMode.Both, fakeEngine.OutputMode);

        viewModel.IsPhysicalOnlyMode = true;
        await Task.Delay(30, token);
        Assert.Equal(SoundboardOutputMode.PhysicalOnly, viewModel.SoundboardOutputMode);
        Assert.Equal(SoundboardOutputMode.PhysicalOnly, fakeEngine.OutputMode);
        Assert.Equal(SoundboardOutputMode.PhysicalOnly, store.SavedSettings.OutputMode);

        viewModel.IsVirtualOnlyMode = true;
        await Task.Delay(30, token);
        Assert.Equal(SoundboardOutputMode.VirtualOnly, viewModel.SoundboardOutputMode);
        Assert.Equal(SoundboardOutputMode.VirtualOnly, fakeEngine.OutputMode);
        Assert.Equal(SoundboardOutputMode.VirtualOnly, store.SavedSettings.OutputMode);
    }

    [Fact]
    public async Task RefreshDevicesMarksDisconnectedVirtualEndpointUnavailableWithoutFallback()
    {
        var token = TestContext.Current.CancellationToken;
        var store = new InMemorySettingsStore(AppSettings.Default);
        var fakeRouter = new FakeVirtualRouter
        {
            CaptureDevices = [new("mic-real", "Microphone Array", true, AudioDeviceFlow.Capture)],
            PlaybackDevices =
            [
                new("cable-in", "CABLE Input (VB-Audio Virtual Cable)", true, AudioDeviceFlow.Render),
                new("other-out", "Other Device", true, AudioDeviceFlow.Render)
            ]
        };
        var fakeEngine = new FakeAudioEngine();

        using var viewModel = new AudioSetupViewModel(fakeRouter, fakeEngine, store, NullLogger<AudioSetupViewModel>.Instance);
        await viewModel.InitializeAsync(token);
        Assert.Equal("cable-in", viewModel.SelectedVirtualOutputEndpointId);
        Assert.True(fakeRouter.IsVirtualOutputReady);

        // Simulate VB-CABLE disconnection
        fakeRouter.PlaybackDevices = [new("other-out", "Other Device", true, AudioDeviceFlow.Render)];
        await viewModel.RefreshDevicesCommand.ExecuteAsync(null);

        Assert.Null(viewModel.SelectedVirtualOutputEndpointId);
        Assert.Null(fakeRouter.SelectedVirtualOutputDeviceId);
        Assert.False(fakeRouter.IsVirtualOutputReady);
        Assert.Equal("Virtual output unavailable", viewModel.VirtualOutputStatus);
    }

    [Fact]
    public async Task DependencyInjectionResolvesSameVirtualMicMixerForPlaybackEngineAndRouter()
    {
        var token = TestContext.Current.CancellationToken;
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<ISettingsStore, InMemorySettingsStore>(_ => new InMemorySettingsStore(AppSettings.Default));

        var ringBufferCapacity = SpscFloatRingBuffer.CalculateCapacity(
            SoundForge.Audio.Playback.DecodedAudio.InternalSampleRate,
            SoundForge.Audio.Playback.DecodedAudio.InternalChannels,
            TimeSpan.FromSeconds(1.0));
        services.AddSingleton(new SpscFloatRingBuffer(ringBufferCapacity));
        services.AddSingleton<VirtualMicMixer>();
        services.AddSingleton<IWasapiCaptureDeviceService, FakeCaptureDeviceService>();
        services.AddSingleton<IAudioCaptureDeviceService>(sp => sp.GetRequiredService<IWasapiCaptureDeviceService>());
        services.AddSingleton<IOutputDeviceService, FakeOutputDeviceService>();
        services.AddSingleton<IVirtualAudioRouter, VirtualAudioRouter>();
        services.AddSingleton<IAudioDecoder>(new StaticClipDecoder(new SoundForge.Audio.Playback.DecodedAudio([0.4f, 0.4f, 0.4f, 0.4f], 48000, 2)));
        services.AddSingleton<IAudioPlaybackEngine, AudioPlaybackEngine>();
        services.AddSingleton<AudioSetupViewModel>();

        await using var provider = services.BuildServiceProvider();
        var engine = provider.GetRequiredService<IAudioPlaybackEngine>();
        var router = provider.GetRequiredService<IVirtualAudioRouter>();
        var mixer = provider.GetRequiredService<VirtualMicMixer>();

        await engine.SelectOutputDeviceAsync("spk-1", token);
        await router.SelectVirtualOutputDeviceAsync("spk-1", token);
        router.StartRouting();
        await engine.PlayAsync("test.wav", 1.0f, token);

        var outBuf = new float[4];
        mixer.IsMicPassthroughEnabled = false;
        mixer.Read(outBuf);
        Assert.All(outBuf, s => Assert.InRange(s, 0.39f, 0.41f));
        Assert.InRange(router.GetLevels().OutputPeak, 0.39f, 0.41f);
    }

    [Fact]
    public async Task InitializeRestoresSettingsAndAutoSelectsDevices()
    {
        var token = TestContext.Current.CancellationToken;
        var initialSettings = new AppSettings(
            NavigationPage.AudioSetup,
            1280, 800, false,
            MicrophoneEndpointId: "mic-saved",
            VirtualOutputEndpointId: "cable-in",
            IsMicPassthroughEnabled: true,
            IsMicMuted: false,
            MicrophoneVolume: 0.85f,
            IsSoundboardToVirtualEnabled: true,
            SoundboardToVirtualVolume: 0.9f,
            MasterVirtualVolume: 0.95f);

        var store = new InMemorySettingsStore(initialSettings);
        var fakeRouter = new FakeVirtualRouter
        {
            CaptureDevices = [new("mic-saved", "Saved Microphone", true, AudioDeviceFlow.Capture)],
            PlaybackDevices = [new("cable-in", "CABLE Input (VB-Audio Virtual Cable)", true, AudioDeviceFlow.Render)]
        };
        var fakeEngine = new FakeAudioEngine();

        using var viewModel = new AudioSetupViewModel(fakeRouter, fakeEngine, store, NullLogger<AudioSetupViewModel>.Instance);
        await viewModel.InitializeAsync(token);

        Assert.Equal("mic-saved", viewModel.SelectedCaptureEndpointId);
        Assert.Equal("cable-in", viewModel.SelectedVirtualOutputEndpointId);
        Assert.True(viewModel.IsMicPassthroughEnabled);
        Assert.False(viewModel.IsMicMuted);
        Assert.Equal(0.85f, viewModel.MicVolume);
        Assert.Equal(SoundboardOutputMode.Both, viewModel.SoundboardOutputMode);
        Assert.Equal(0.9f, viewModel.SoundboardToVirtualVolume);
        Assert.Equal(0.95f, viewModel.MasterVirtualVolume);
        Assert.True(viewModel.IsRoutingActive);
        Assert.True(fakeRouter.IsRouting);
    }

    [Fact]
    public async Task InitializeAutoSelectsCableInputWhenNoVirtualOutputSaved()
    {
        var token = TestContext.Current.CancellationToken;
        var store = new InMemorySettingsStore(AppSettings.Default);
        var fakeRouter = new FakeVirtualRouter
        {
            CaptureDevices = [new("mic-1", "Realtek Audio Mic", true, AudioDeviceFlow.Capture)],
            PlaybackDevices =
            [
                new("speakers", "Realtek High Definition Audio", true, AudioDeviceFlow.Render),
                new("cable-in", "CABLE Input (VB-Audio Virtual Cable)", true, AudioDeviceFlow.Render)
            ]
        };
        var fakeEngine = new FakeAudioEngine();

        using var viewModel = new AudioSetupViewModel(fakeRouter, fakeEngine, store, NullLogger<AudioSetupViewModel>.Instance);
        await viewModel.InitializeAsync(token);

        Assert.Equal("mic-1", viewModel.SelectedCaptureEndpointId);
        // Should favor CABLE Input over normal speakers
        Assert.Equal("cable-in", viewModel.SelectedVirtualOutputEndpointId);
    }

    [Fact]
    public async Task InitializeWithoutVbCableLeavesVirtualOutputUnselectedInsteadOfPickingSpeakers()
    {
        var token = TestContext.Current.CancellationToken;
        var store = new InMemorySettingsStore(AppSettings.Default);
        var fakeRouter = new FakeVirtualRouter
        {
            CaptureDevices = [new("mic-1", "Realtek Audio Mic", true, AudioDeviceFlow.Capture)],
            PlaybackDevices = [new("speakers", "Realtek High Definition Audio", true, AudioDeviceFlow.Render)]
        };
        var fakeEngine = new FakeAudioEngine();

        using var viewModel = new AudioSetupViewModel(fakeRouter, fakeEngine, store, NullLogger<AudioSetupViewModel>.Instance);
        await viewModel.InitializeAsync(token);

        Assert.Equal("mic-1", viewModel.SelectedCaptureEndpointId);
        Assert.Null(viewModel.SelectedVirtualOutputEndpointId);
        Assert.Null(fakeRouter.SelectedVirtualOutputDeviceId);
        Assert.False(fakeRouter.IsVirtualOutputReady);
        Assert.Equal("No virtual output found (install VB-CABLE)", viewModel.VirtualOutputStatus);
    }

    [Fact]
    public async Task InitializeDoesNotSilentlyFallbackWhenSavedEndpointsAreMissing()
    {
        var token = TestContext.Current.CancellationToken;
        var initialSettings = AppSettings.Default with
        {
            OutputEndpointId = "missing-spk",
            MicrophoneEndpointId = "missing-mic",
            VirtualOutputEndpointId = "missing-cable"
        };
        var store = new InMemorySettingsStore(initialSettings);
        var fakeRouter = new FakeVirtualRouter
        {
            CaptureDevices = [new("mic-other", "Other Mic", true, AudioDeviceFlow.Capture)],
            PlaybackDevices = [new("cable-in", "CABLE Input (VB-Audio Virtual Cable)", true, AudioDeviceFlow.Render)]
        };
        var fakeEngine = new FakeAudioEngine();

        using var viewModel = new AudioSetupViewModel(fakeRouter, fakeEngine, store, NullLogger<AudioSetupViewModel>.Instance);
        await viewModel.InitializeAsync(token);

        Assert.Null(viewModel.SelectedCaptureEndpointId);
        Assert.Equal("Saved microphone unavailable", viewModel.CaptureStatus);
        Assert.Null(viewModel.SelectedVirtualOutputEndpointId);
        Assert.Equal("Saved virtual output unavailable", viewModel.VirtualOutputStatus);
        Assert.Null(viewModel.SelectedPhysicalOutputEndpointId);
        Assert.Equal("Saved physical output unavailable", viewModel.PhysicalOutputStatus);
    }

    [Fact]
    public async Task TogglingMuteAndVolumesUpdatesRouterAndSavesSettings()
    {
        var token = TestContext.Current.CancellationToken;
        var store = new InMemorySettingsStore(AppSettings.Default);
        var fakeRouter = new FakeVirtualRouter
        {
            CaptureDevices = [new("mic-1", "Mic", true, AudioDeviceFlow.Capture)],
            PlaybackDevices = [new("out-1", "CABLE Input", true, AudioDeviceFlow.Render)]
        };
        var fakeEngine = new FakeAudioEngine();

        using var viewModel = new AudioSetupViewModel(fakeRouter, fakeEngine, store, NullLogger<AudioSetupViewModel>.Instance);
        await viewModel.InitializeAsync(token);

        // Toggle mute
        viewModel.ToggleMicMuteCommand.Execute(null);
        Assert.True(viewModel.IsMicMuted);
        Assert.True(fakeRouter.IsMicMuted);

        // Toggle passthrough
        viewModel.ToggleMicPassthroughCommand.Execute(null);
        Assert.False(viewModel.IsMicPassthroughEnabled);
        Assert.False(fakeRouter.IsMicPassthroughEnabled);

        // Change Soundboard output mode via command
        viewModel.SetSoundboardOutputModeCommand.Execute(SoundboardOutputMode.PhysicalOnly);
        Assert.Equal(SoundboardOutputMode.PhysicalOnly, viewModel.SoundboardOutputMode);
        Assert.Equal(SoundboardOutputMode.PhysicalOnly, fakeEngine.OutputMode);

        // Toggle routing
        viewModel.ToggleRoutingCommand.Execute(null);
        Assert.False(viewModel.IsRoutingActive);
        Assert.False(fakeRouter.IsRouting);

        viewModel.ToggleRoutingCommand.Execute(null);
        Assert.True(viewModel.IsRoutingActive);
        Assert.True(fakeRouter.IsRouting);
    }

    [Fact]
    public async Task DependencyInjectionContainerBuildsAndResolvesVirtualMicrophoneServices()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<ISettingsStore, InMemorySettingsStore>(_ => new InMemorySettingsStore(AppSettings.Default));

        var ringBufferCapacity = SpscFloatRingBuffer.CalculateCapacity(
            SoundForge.Audio.Playback.DecodedAudio.InternalSampleRate,
            SoundForge.Audio.Playback.DecodedAudio.InternalChannels,
            TimeSpan.FromSeconds(1.0));
        services.AddSingleton(new SpscFloatRingBuffer(ringBufferCapacity));
        services.AddSingleton<VirtualMicMixer>();
        services.AddSingleton<IWasapiCaptureDeviceService, FakeCaptureDeviceService>();
        services.AddSingleton<IAudioCaptureDeviceService>(sp => sp.GetRequiredService<IWasapiCaptureDeviceService>());
        services.AddSingleton<IOutputDeviceService, FakeOutputDeviceService>();
        services.AddSingleton<IVirtualAudioRouter, VirtualAudioRouter>();
        services.AddSingleton<IAudioPlaybackEngine, FakeAudioEngine>();
        services.AddSingleton<AudioSetupViewModel>();

        await using var provider = services.BuildServiceProvider();

        var ringBuffer = provider.GetRequiredService<SpscFloatRingBuffer>();
        Assert.NotNull(ringBuffer);
        Assert.Equal(131072, ringBuffer.Capacity);

        var mixer = provider.GetRequiredService<VirtualMicMixer>();
        Assert.NotNull(mixer);

        var captureService = provider.GetRequiredService<IWasapiCaptureDeviceService>();
        Assert.NotNull(captureService);

        var router = provider.GetRequiredService<IVirtualAudioRouter>();
        Assert.NotNull(router);

        var viewModel = provider.GetRequiredService<AudioSetupViewModel>();
        Assert.NotNull(viewModel);
    }

    [Fact]
    public async Task MissingVbCableSetsMissingFlagKeepsPhysicalReadyAndExposesWebsiteAndPhysicalModeActions()
    {
        var fakeRouter = new FakeVirtualRouter
        {
            CaptureDevices = [new("mic-1", "Physical Mic", true, AudioDeviceFlow.Capture)],
            PlaybackDevices = [new("spk-1", "Speakers (Realtek Audio)", true, AudioDeviceFlow.Render)]
        };
        var fakeEngine = new FakeAudioEngine();
        var store = new InMemorySettingsStore(AppSettings.Default);
        string? openedUrl = null;
        using var viewModel = new AudioSetupViewModel(fakeRouter, fakeEngine, store, url => openedUrl = url);

        await viewModel.InitializeAsync(TestContext.Current.CancellationToken);

        Assert.False(viewModel.IsVirtualCableDetected);
        Assert.True(viewModel.IsVirtualCableMissing);
        Assert.Null(viewModel.SelectedVirtualOutputEndpointId);
        Assert.Equal("No virtual output found (install VB-CABLE)", viewModel.VirtualOutputStatus);
        Assert.Equal("Ready", viewModel.PhysicalOutputStatus);

        viewModel.OpenVbCableWebsiteCommand.Execute(null);
        Assert.Equal(AudioSetupViewModel.VbCableWebsiteUrl, openedUrl);

        viewModel.UsePhysicalOnlyOutputCommand.Execute(null);
        Assert.Equal(SoundboardOutputMode.PhysicalOnly, viewModel.SoundboardOutputMode);
        Assert.Equal(SoundboardOutputMode.PhysicalOnly, fakeEngine.OutputMode);
    }

    private sealed class FakeCaptureDeviceService : IWasapiCaptureDeviceService
    {
        public Task<IReadOnlyList<AudioDevice>> ListCaptureDevicesAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<AudioDevice>>([]);
        public Task<AudioDevice?> GetDefaultCaptureDeviceAsync(CancellationToken ct = default) =>
            Task.FromResult<AudioDevice?>(null);
        public Task<ICaptureSession> OpenCaptureAsync(string id, Action<ReadOnlySpan<byte>, NAudio.Wave.WaveFormat> onData, Action<Exception?> onStopped, CancellationToken ct = default) =>
            Task.FromResult<ICaptureSession>(new FakeCaptureSession());
    }

    private sealed class FakeCaptureSession : ICaptureSession
    {
        public void Start() { }
        public void StopCapture() { }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class FakeOutputDeviceService : IOutputDeviceService
    {
        public Task<IReadOnlyList<PlaybackDevice>> ListAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<PlaybackDevice>>([new("spk-1", "Speakers", true)]);
        public Task<PlaybackDevice?> GetDefaultMultimediaDeviceAsync(CancellationToken ct = default) =>
            Task.FromResult<PlaybackDevice?>(new("spk-1", "Speakers", true));
        public Task<IOutputSession> OpenAsync(string id, NAudio.Wave.ISampleProvider sampleProvider, CancellationToken ct = default) =>
            Task.FromResult<IOutputSession>(new FakeOutputSession());
    }

    private sealed class StaticClipDecoder(SoundForge.Audio.Playback.DecodedAudio audio) : IAudioDecoder
    {
        public Task<SoundForge.Audio.Playback.DecodedAudio> DecodeAsync(string path, CancellationToken cancellationToken = default) =>
            Task.FromResult(audio);
        public Task<AudioFileInfo> InspectAsync(string path, CancellationToken cancellationToken = default) =>
            Task.FromResult(new AudioFileInfo(audio.Format, audio.SampleRate, audio.Channels, audio.DurationMilliseconds));
    }

    private sealed class FakeOutputSession : IOutputSession
    {
        public void Start() { }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class InMemorySettingsStore(AppSettings initial) : ISettingsStore
    {
        public AppSettings SavedSettings { get; private set; } = initial;
        public Task<AppSettings> LoadAsync(CancellationToken cancellationToken = default) => Task.FromResult(SavedSettings);
        public Task SaveAsync(AppSettings settings, CancellationToken cancellationToken = default)
        {
            SavedSettings = settings;
            return Task.CompletedTask;
        }
    }

    private sealed class FakeVirtualRouter : IVirtualAudioRouter
    {
        public List<AudioDevice> CaptureDevices { get; set; } = [];
        public List<AudioDevice> PlaybackDevices { get; set; } = [];

        public string? SelectedCaptureDeviceId { get; private set; }
        public string? SelectedVirtualOutputDeviceId { get; private set; }
        public string? SelectedMonitorDeviceId { get; private set; }

        public string CaptureState { get; set; } = "Ready";
        public string VirtualOutputState { get; set; } = "Ready";
        public string MonitorState { get; set; } = "Disabled";
        public bool IsVirtualOutputReady => !string.IsNullOrEmpty(SelectedVirtualOutputDeviceId);

        public bool IsMicPassthroughEnabled { get; set; } = true;
        public bool IsMicMuted { get; set; }
        public float MicVolume { get; set; } = 1.0f;
        public bool IsSoundboardToVirtualEnabled { get; set; } = true;
        public float SoundboardToVirtualVolume { get; set; } = 1.0f;
        public bool IsMonitoringEnabled { get; set; }
        public float MonitorVolume { get; set; } = 1.0f;
        public float MasterVirtualVolume { get; set; } = 1.0f;
        public bool IsRouting { get; private set; }

        public AudioLevelSnapshot GetLevels() => new(0.5f, 0.5f, 0, 0);
        public Task<IReadOnlyList<AudioDevice>> GetCaptureDevicesAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<AudioDevice>>(CaptureDevices);
        public Task<IReadOnlyList<AudioDevice>> GetPlaybackDevicesAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<AudioDevice>>(PlaybackDevices);

        public Task SelectCaptureDeviceAsync(string? endpointId, CancellationToken ct = default)
        {
            SelectedCaptureDeviceId = endpointId;
            return Task.CompletedTask;
        }

        public Task SelectVirtualOutputDeviceAsync(string? endpointId, CancellationToken ct = default)
        {
            SelectedVirtualOutputDeviceId = endpointId;
            return Task.CompletedTask;
        }

        public Task SelectMonitorDeviceAsync(string? endpointId, CancellationToken ct = default)
        {
            SelectedMonitorDeviceId = endpointId;
            return Task.CompletedTask;
        }

        public void StartRouting() => IsRouting = true;
        public void StopRouting() => IsRouting = false;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class FakeAudioEngine : IAudioPlaybackEngine
    {
        public float MasterVolume { get; private set; } = 1;
        public SoundboardOutputMode OutputMode { get; set; } = SoundboardOutputMode.Both;
        public IReadOnlyList<PlaybackInstance> Instances { get; } = [];
        public string? SelectedEndpointId { get; private set; }

        public Task<IReadOnlyList<PlaybackDevice>> GetOutputDevicesAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<PlaybackDevice>>([new("spk-1", "Realtek Speakers", true)]);

        public Task<PlaybackDevice?> GetDefaultOutputDeviceAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<PlaybackDevice?>(new("spk-1", "Realtek Speakers", true));

        public Task SelectOutputDeviceAsync(string endpointId, CancellationToken cancellationToken = default)
        {
            SelectedEndpointId = endpointId;
            return Task.CompletedTask;
        }

        public Task<Guid> PlayAsync(string path, float volume = 1, CancellationToken cancellationToken = default) =>
            Task.FromResult(Guid.NewGuid());
        public Task<Guid> PlayAsync(string path, float volume, float playbackSpeed, float pitchSemitones, CancellationToken cancellationToken = default) =>
            Task.FromResult(Guid.NewGuid());
        public Task<Guid> PlayAsync(string path, float volume, float playbackSpeed, float pitchSemitones, SoundAudioEffects? effects, CancellationToken cancellationToken = default) =>
            Task.FromResult(Guid.NewGuid());

        public void Pause(Guid id) { }
        public void ResumePlayback(Guid id) { }
        public void StopPlayback(Guid id) { }
        public void StopAll() { }
        public void SetClipVolume(Guid id, float volume) { }
        public void SetMasterVolume(float volume) { MasterVolume = volume; }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
