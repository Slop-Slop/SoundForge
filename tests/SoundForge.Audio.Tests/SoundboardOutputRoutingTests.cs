using NAudio.Wave;
using SoundForge.Audio.Devices;
using SoundForge.Audio.Playback;
using SoundForge.Core.Interfaces;
using SoundForge.Core.Models;
using Xunit;

namespace SoundForge.Audio.Tests;

public sealed class SoundboardOutputRoutingTests
{
    [Fact]
    public async Task PhysicalOnlyRoutesClipsExclusivelyToRealtimeMixerWithoutRequiringVirtualOutput()
    {
        var token = TestContext.Current.CancellationToken;
        var ring = new SpscFloatRingBuffer(4096);
        var virtualMixer = new VirtualMicMixer(ring);
        var unavailableRouter = new StubVirtualRouter { IsVirtualOutputReady = false };

        ISampleProvider? physicalProvider = null;
        var outputDevices = new FakeOutputDevices(sp => physicalProvider = sp);
        await using var engine = new AudioPlaybackEngine(
            new StaticDecoder([0.4f, 0.4f, 0.4f, 0.4f]),
            outputDevices,
            virtualMixer,
            unavailableRouter);

        await engine.SelectOutputDeviceAsync("spk-1", token);
        engine.OutputMode = SoundboardOutputMode.PhysicalOnly;

        // Feed voice into mic ring buffer; mic passthrough must still work
        ring.Write([0.2f, 0.2f, 0.2f, 0.2f]);

        // Even though virtual output is unavailable, PhysicalOnly succeeds
        await engine.PlayAsync("clip.wav", 1.0f, token);

        var physBuf = new float[4];
        physicalProvider!.Read(physBuf);
        Assert.All(physBuf, s => Assert.InRange(s, 0.39f, 0.41f));

        // VirtualMicMixer contains ONLY voice (0.2f), NOT the clip (0.4f)
        var virtBuf = new float[4];
        virtualMixer.Read(virtBuf);
        Assert.All(virtBuf, s => Assert.InRange(s, 0.19f, 0.21f));
    }

    [Fact]
    public async Task VirtualOnlyRoutesClipsExclusivelyToVirtualMicMixerWithoutRequiringPhysicalDevice()
    {
        var token = TestContext.Current.CancellationToken;
        var ring = new SpscFloatRingBuffer(4096);
        var virtualMixer = new VirtualMicMixer(ring);
        var readyRouter = new StubVirtualRouter { IsVirtualOutputReady = true };

        // No physical output selected (no speakers!)
        var outputDevices = new FakeOutputDevices(_ => { });
        await using var engine = new AudioPlaybackEngine(
            new StaticDecoder([0.35f, 0.35f, 0.35f, 0.35f]),
            outputDevices,
            virtualMixer,
            readyRouter);

        engine.OutputMode = SoundboardOutputMode.VirtualOnly;
        ring.Write([0.15f, 0.15f, 0.15f, 0.15f]);

        var id = await engine.PlayAsync("clip.wav", 1.0f, token);
        Assert.Single(engine.Instances);

        var virtBuf = new float[4];
        virtualMixer.Read(virtBuf);
        Assert.All(virtBuf, s => Assert.InRange(s, 0.49f, 0.51f));

        // Draining completed VirtualMicMixer source removes finished instance from engine.Instances
        Assert.Empty(engine.Instances);
        Assert.NotEqual(Guid.Empty, id);
    }

    [Fact]
    public async Task BothRoutesToBothMixersAndKeepsIndependentPlaybackPositions()
    {
        var token = TestContext.Current.CancellationToken;
        var ring = new SpscFloatRingBuffer(4096);
        var virtualMixer = new VirtualMicMixer(ring);
        var readyRouter = new StubVirtualRouter { IsVirtualOutputReady = true };

        ISampleProvider? physicalProvider = null;
        var outputDevices = new FakeOutputDevices(sp => physicalProvider = sp);
        await using var engine = new AudioPlaybackEngine(
            new StaticDecoder([0.1f, 0.1f, 0.2f, 0.2f, 0.3f, 0.3f, 0.4f, 0.4f]),
            outputDevices,
            virtualMixer,
            readyRouter);

        await engine.SelectOutputDeviceAsync("spk-1", token);
        engine.OutputMode = SoundboardOutputMode.Both;

        await engine.PlayAsync("clip.wav", 1.0f, token);

        var phys1 = new float[4];
        physicalProvider!.Read(phys1);
        Assert.InRange(phys1[0], 0.09f, 0.11f);
        Assert.InRange(phys1[2], 0.19f, 0.21f);

        // Virtual mixer still reads from position 0 independently
        var virt1 = new float[4];
        virtualMixer.Read(virt1);
        Assert.InRange(virt1[0], 0.09f, 0.11f);
        Assert.InRange(virt1[2], 0.19f, 0.21f);

        // Both complete after reading remaining 4 samples
        physicalProvider.Read(phys1);
        virtualMixer.Read(virt1);
        Assert.Empty(engine.Instances);
    }

    [Fact]
    public async Task MicPassthroughWorksInAllModesAndMicMuteNeverMutesClips()
    {
        var token = TestContext.Current.CancellationToken;
        var ring = new SpscFloatRingBuffer(4096);
        var virtualMixer = new VirtualMicMixer(ring);
        var readyRouter = new StubVirtualRouter { IsVirtualOutputReady = true };

        ISampleProvider? physicalProvider = null;
        var outputDevices = new FakeOutputDevices(sp => physicalProvider = sp);
        await using var engine = new AudioPlaybackEngine(
            new StaticDecoder([0.3f, 0.3f, 0.3f, 0.3f]),
            outputDevices,
            virtualMixer,
            readyRouter);

        await engine.SelectOutputDeviceAsync("spk-1", token);

        foreach (var mode in new[] { SoundboardOutputMode.PhysicalOnly, SoundboardOutputMode.VirtualOnly, SoundboardOutputMode.Both })
        {
            engine.OutputMode = mode;
            virtualMixer.IsMicMuted = false;
            ring.Write([0.2f, 0.2f, 0.2f, 0.2f]);
            var virtBuf = new float[4];
            virtualMixer.Read(virtBuf);
            Assert.All(virtBuf, s => Assert.InRange(s, 0.19f, 0.21f));
        }

        // Mute microphone during VirtualOnly clip playback: clip stays 0.3f
        engine.OutputMode = SoundboardOutputMode.VirtualOnly;
        virtualMixer.IsMicMuted = true;
        ring.Write([0.5f, 0.5f, 0.5f, 0.5f]);
        await engine.PlayAsync("clip.wav", 1.0f, token);
        var mutedVirtBuf = new float[4];
        virtualMixer.Read(mutedVirtBuf);
        Assert.All(mutedVirtBuf, s => Assert.InRange(s, 0.29f, 0.31f));
        Assert.NotNull(physicalProvider);
    }

    [Fact]
    public async Task SoundboardVirtualGainRemainsIndependentOfPhysicalGain()
    {
        var token = TestContext.Current.CancellationToken;
        var ring = new SpscFloatRingBuffer(4096);
        var virtualMixer = new VirtualMicMixer(ring)
        {
            IsMicPassthroughEnabled = false,
            SoundboardVolume = 0.25f
        };
        var readyRouter = new StubVirtualRouter { IsVirtualOutputReady = true };

        ISampleProvider? physicalProvider = null;
        var outputDevices = new FakeOutputDevices(sp => physicalProvider = sp);
        await using var engine = new AudioPlaybackEngine(
            new StaticDecoder([0.8f, 0.8f, 0.8f, 0.8f]),
            outputDevices,
            virtualMixer,
            readyRouter);

        await engine.SelectOutputDeviceAsync("spk-1", token);
        engine.OutputMode = SoundboardOutputMode.Both;
        await engine.PlayAsync("clip.wav", 1.0f, token);

        var physBuf = new float[4];
        var virtBuf = new float[4];
        physicalProvider!.Read(physBuf);
        virtualMixer.Read(virtBuf);

        Assert.All(physBuf, s => Assert.InRange(s, 0.79f, 0.81f));
        Assert.All(virtBuf, s => Assert.InRange(s, 0.19f, 0.21f));
    }

    [Fact]
    public async Task LifecycleControlsPauseResumeStopStopAllAndModeSwitchKeepActiveClipsOnOriginalRoute()
    {
        var token = TestContext.Current.CancellationToken;
        var ring = new SpscFloatRingBuffer(4096);
        var virtualMixer = new VirtualMicMixer(ring) { IsMicPassthroughEnabled = false };
        var readyRouter = new StubVirtualRouter { IsVirtualOutputReady = true };

        ISampleProvider? physicalProvider = null;
        var outputDevices = new FakeOutputDevices(sp => physicalProvider = sp);
        await using var engine = new AudioPlaybackEngine(
            new StaticDecoder([0.4f, 0.4f, 0.4f, 0.4f, 0.4f, 0.4f, 0.4f, 0.4f, 0.4f, 0.4f, 0.4f, 0.4f]),
            outputDevices,
            virtualMixer,
            readyRouter);

        await engine.SelectOutputDeviceAsync("spk-1", token);

        // Start clip A in Both mode
        engine.OutputMode = SoundboardOutputMode.Both;
        var clipA = await engine.PlayAsync("a.wav", 1.0f, token);

        // Switch mode to PhysicalOnly mid-playback: clip A MUST stay controllable on both routes!
        engine.OutputMode = SoundboardOutputMode.PhysicalOnly;

        engine.Pause(clipA);
        var buf = new float[4];
        physicalProvider!.Read(buf);
        Assert.All(buf, s => Assert.Equal(0f, s));
        virtualMixer.Read(buf);
        Assert.All(buf, s => Assert.Equal(0f, s));

        engine.ResumePlayback(clipA);
        engine.SetClipVolume(clipA, 0.5f);
        physicalProvider.Read(buf);
        Assert.All(buf, s => Assert.InRange(s, 0.19f, 0.21f));
        virtualMixer.Read(buf);
        Assert.All(buf, s => Assert.InRange(s, 0.19f, 0.21f));

        // Newly triggered clip B in PhysicalOnly goes ONLY to physical
        var clipB = await engine.PlayAsync("b.wav", 1.0f, token);
        engine.StopPlayback(clipA);

        physicalProvider.Read(buf);
        Assert.All(buf, s => Assert.InRange(s, 0.39f, 0.41f));
        virtualMixer.Read(buf);
        Assert.All(buf, s => Assert.Equal(0f, s));

        // Repeated playback + StopAll
        await engine.PlayAsync("b.wav", 1.0f, token);
        Assert.Equal(2, engine.Instances.Count);
        engine.StopAll();
        Assert.Empty(engine.Instances);
        physicalProvider.Read(buf);
        Assert.All(buf, s => Assert.Equal(0f, s));
    }

    [Fact]
    public async Task MissingVirtualEndpointFailsInVirtualOnlyAndBothWithoutSilentFallback()
    {
        var token = TestContext.Current.CancellationToken;
        var ring = new SpscFloatRingBuffer(4096);
        var virtualMixer = new VirtualMicMixer(ring);
        var missingRouter = new StubVirtualRouter { IsVirtualOutputReady = false };

        var physicalPlayed = false;
        ISampleProvider? physicalProvider = null;
        var outputDevices = new FakeOutputDevices(sp => physicalProvider = sp);
        await using var engine = new AudioPlaybackEngine(
            new StaticDecoder([0.5f, 0.5f, 0.5f, 0.5f]),
            outputDevices,
            virtualMixer,
            missingRouter);

        await engine.SelectOutputDeviceAsync("spk-1", token);

        engine.OutputMode = SoundboardOutputMode.VirtualOnly;
        await Assert.ThrowsAsync<InvalidOperationException>(() => engine.PlayAsync("clip.wav", 1.0f, token));

        engine.OutputMode = SoundboardOutputMode.Both;
        await Assert.ThrowsAsync<InvalidOperationException>(() => engine.PlayAsync("clip.wav", 1.0f, token));

        var physBuf = new float[4];
        physicalProvider!.Read(physBuf);
        physicalPlayed = physBuf.Any(s => MathF.Abs(s) > 0f);
        Assert.False(physicalPlayed);
        Assert.Empty(engine.Instances);
    }

    private sealed class StaticDecoder(float[] samples) : IAudioDecoder
    {
        public Task<SoundForge.Audio.Playback.DecodedAudio> DecodeAsync(string path, CancellationToken cancellationToken = default) =>
            Task.FromResult(new SoundForge.Audio.Playback.DecodedAudio(samples, 48000, 2));

        public Task<AudioFileInfo> InspectAsync(string path, CancellationToken cancellationToken = default) =>
            Task.FromResult(new AudioFileInfo("WAV", 48000, 2, 100));
    }

    private sealed class FakeOutputDevices(Action<ISampleProvider> onOpened) : IOutputDeviceService
    {
        public Task<IReadOnlyList<PlaybackDevice>> ListAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<PlaybackDevice>>([new("spk-1", "Speakers", true)]);

        public Task<PlaybackDevice?> GetDefaultMultimediaDeviceAsync(CancellationToken ct = default) =>
            Task.FromResult<PlaybackDevice?>(new("spk-1", "Speakers", true));

        public Task<IOutputSession> OpenAsync(string id, ISampleProvider sampleProvider, CancellationToken ct = default)
        {
            onOpened(sampleProvider);
            return Task.FromResult<IOutputSession>(new FakeSession());
        }
    }

    private sealed class FakeSession : IOutputSession
    {
        public void Start() { }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class StubVirtualRouter : IVirtualAudioRouter
    {
        public string? SelectedCaptureDeviceId => "mic-1";
        public string? SelectedVirtualOutputDeviceId => IsVirtualOutputReady ? "cable-in" : null;
        public string? SelectedMonitorDeviceId => null;
        public string CaptureState => "Capturing";
        public string VirtualOutputState => IsVirtualOutputReady ? "Streaming" : "Virtual output unavailable";
        public string MonitorState => "Disabled";
        public bool IsVirtualOutputReady { get; set; }
        public bool IsMicPassthroughEnabled { get; set; } = true;
        public bool IsMicMuted { get; set; }
        public float MicVolume { get; set; } = 1.0f;
        public bool IsSoundboardToVirtualEnabled { get; set; } = true;
        public float SoundboardToVirtualVolume { get; set; } = 1.0f;
        public bool IsMonitoringEnabled { get; set; }
        public float MonitorVolume { get; set; } = 1.0f;
        public float MasterVirtualVolume { get; set; } = 1.0f;
        public AudioLevelSnapshot GetLevels() => new(0, 0, 0, 0);
        public Task<IReadOnlyList<AudioDevice>> GetCaptureDevicesAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<AudioDevice>>([]);
        public Task<IReadOnlyList<AudioDevice>> GetPlaybackDevicesAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<AudioDevice>>([]);
        public Task SelectCaptureDeviceAsync(string? endpointId, CancellationToken ct = default) => Task.CompletedTask;
        public Task SelectVirtualOutputDeviceAsync(string? endpointId, CancellationToken ct = default) => Task.CompletedTask;
        public Task SelectMonitorDeviceAsync(string? endpointId, CancellationToken ct = default) => Task.CompletedTask;
        public void StartRouting() { }
        public void StopRouting() { }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
