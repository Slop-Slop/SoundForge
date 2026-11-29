using PlaybackDecodedAudio = SoundForge.Audio.Playback.DecodedAudio;
using NAudio.Wave;
using SoundForge.Audio.Devices;
using SoundForge.Audio.Playback;
using SoundForge.Core.Interfaces;
using SoundForge.Core.Models;
using Xunit;

namespace SoundForge.Audio.Tests;

public sealed class AudioClipProcessorTests
{
    [Fact]
    public void DefaultSettingsAndClampBehaviorMatchCoreLimits()
    {
        Assert.Equal(1.0f, SoundProcessingDefaults.DefaultPlaybackSpeed);
        Assert.Equal(0.0f, SoundProcessingDefaults.DefaultPitchSemitones);
        Assert.Equal(0.5f, SoundProcessingDefaults.ClampPlaybackSpeed(0.1f));
        Assert.Equal(2.0f, SoundProcessingDefaults.ClampPlaybackSpeed(4.0f));
        Assert.Equal(1.0f, SoundProcessingDefaults.ClampPlaybackSpeed(float.NaN));
        Assert.Equal(-12.0f, SoundProcessingDefaults.ClampPitchSemitones(-24.0f));
        Assert.Equal(12.0f, SoundProcessingDefaults.ClampPitchSemitones(24.0f));
        Assert.Equal(0.0f, SoundProcessingDefaults.ClampPitchSemitones(float.PositiveInfinity));

        var source = CreateStereoTone(440f, 440f, 1.0f);
        var identity = AudioClipProcessor.Process(source, 1.0f, 0.0f, TestContext.Current.CancellationToken);
        Assert.Same(source, identity);
    }

    [Theory]
    [InlineData(2.0f, 500, 880f)]
    [InlineData(0.5f, 2000, 220f)]
    [InlineData(1.5f, 667, 660f)]
    public void PlaybackSpeedChangesDurationAndPitchProportionally(float speed, long expectedMs, float expectedFreqHz)
    {
        var source = CreateStereoTone(440f, 440f, 1.0f);
        var processed = AudioClipProcessor.Process(source, speed, 0.0f, TestContext.Current.CancellationToken);

        Assert.InRange(processed.DurationMilliseconds ?? 0, expectedMs - 15, expectedMs + 15);

        var actualFrames = processed.Samples.Length / PlaybackDecodedAudio.InternalChannels;
        var expectedFrames = (int)Math.Round(PlaybackDecodedAudio.InternalSampleRate / speed);
        Assert.InRange(actualFrames, expectedFrames - 128, expectedFrames + 128);

        var measuredLeft = EstimateDominantFrequencyHz(processed.Samples, channel: 0, PlaybackDecodedAudio.InternalChannels, PlaybackDecodedAudio.InternalSampleRate);
        var measuredRight = EstimateDominantFrequencyHz(processed.Samples, channel: 1, PlaybackDecodedAudio.InternalChannels, PlaybackDecodedAudio.InternalSampleRate);

        Assert.InRange(measuredLeft, expectedFreqHz * 0.96f, expectedFreqHz * 1.04f);
        Assert.InRange(measuredRight, expectedFreqHz * 0.96f, expectedFreqHz * 1.04f);
    }

    [Theory]
    [InlineData(12.0f, 880.0f)]
    [InlineData(7.0f, 659.25f)]
    [InlineData(-5.0f, 329.63f)]
    [InlineData(-12.0f, 220.0f)]
    public void PitchShiftChangesFrequencyPreservingDuration(float semitones, float expectedFreqHz)
    {
        var source = CreateStereoTone(440f, 440f, 1.0f);
        var processed = AudioClipProcessor.Process(source, 1.0f, semitones, TestContext.Current.CancellationToken);

        Assert.Equal(source.Samples.Length, processed.Samples.Length);
        Assert.Equal(1000, processed.DurationMilliseconds);

        var measuredLeft = EstimateDominantFrequencyHz(processed.Samples, channel: 0, PlaybackDecodedAudio.InternalChannels, PlaybackDecodedAudio.InternalSampleRate);
        var measuredRight = EstimateDominantFrequencyHz(processed.Samples, channel: 1, PlaybackDecodedAudio.InternalChannels, PlaybackDecodedAudio.InternalSampleRate);

        Assert.InRange(measuredLeft, expectedFreqHz * 0.95f, expectedFreqHz * 1.05f);
        Assert.InRange(measuredRight, expectedFreqHz * 0.95f, expectedFreqHz * 1.05f);
    }

    [Fact]
    public void PitchShiftMaintainsStereoChannelIndependence()
    {
        // Left = 440 Hz, Right = 660 Hz -> shifted +7 semitones -> Left ~659 Hz, Right ~989 Hz
        var source = CreateStereoTone(440f, 660f, 1.0f);
        var processed = AudioClipProcessor.Process(source, 1.0f, 7.0f, TestContext.Current.CancellationToken);

        var measuredLeft = EstimateDominantFrequencyHz(processed.Samples, channel: 0, 2, PlaybackDecodedAudio.InternalSampleRate);
        var measuredRight = EstimateDominantFrequencyHz(processed.Samples, channel: 1, 2, PlaybackDecodedAudio.InternalSampleRate);

        Assert.InRange(measuredLeft, 659.25f * 0.95f, 659.25f * 1.05f);
        Assert.InRange(measuredRight, 988.88f * 0.95f, 988.88f * 1.05f);
    }

    [Theory]
    [InlineData(2.0f, -12.0f, 500, 440.0f)]
    [InlineData(0.5f, 12.0f, 2000, 440.0f)]
    public void CombinedSpeedAndPitchAdjustmentsApplyIndependently(float speed, float semitones, long expectedMs, float expectedFreqHz)
    {
        var source = CreateStereoTone(440f, 440f, 1.0f);
        var processed = AudioClipProcessor.Process(source, speed, semitones, TestContext.Current.CancellationToken);

        Assert.InRange(processed.DurationMilliseconds ?? 0, expectedMs - 15, expectedMs + 15);
        var measuredFreq = EstimateDominantFrequencyHz(processed.Samples, channel: 0, 2, PlaybackDecodedAudio.InternalSampleRate);
        Assert.InRange(measuredFreq, expectedFreqHz * 0.94f, expectedFreqHz * 1.06f);
    }

    [Fact]
    public async Task EngineOutputsIdenticalProcessedAudioToPhysicalAndVirtualRoutesWithIndependentPositionsAndLifecycle()
    {
        var token = TestContext.Current.CancellationToken;
        var tone = CreateStereoTone(440f, 440f, 0.25f);
        var ring = new SpscFloatRingBuffer(65536);
        var virtualMixer = new VirtualMicMixer(ring);
        var router = new StubVirtualRouter { IsVirtualOutputReady = true };

        ISampleProvider? physicalProvider = null;
        await using var engine = new AudioPlaybackEngine(
            new StaticToneDecoder(tone),
            new StubOutputDevices(sp => physicalProvider = sp),
            virtualMixer,
            router);

        await engine.SelectOutputDeviceAsync("spk-1", token);
        engine.OutputMode = SoundboardOutputMode.Both;

        // Play at 2.0x speed and -12st pitch -> half duration, same pitch, same samples on both routes
        var id = await engine.PlayAsync("tone.wav", 1.0f, 2.0f, -12.0f, token);
        var active = Assert.Single(engine.Instances);
        Assert.Equal(2.0f, active.PlaybackSpeed);
        Assert.Equal(-12.0f, active.PitchSemitones);

        var halfBlock = new float[2048];
        physicalProvider!.Read(halfBlock);

        // Pause -> physical reads silence while virtual still starts cleanly from offset 0
        engine.Pause(id);
        var pausedPhys = new float[2048];
        physicalProvider.Read(pausedPhys);
        Assert.All(pausedPhys, s => Assert.Equal(0.0f, s));

        // Resume -> both routes complete independently; verify first chunk of virtual matches first chunk of physical
        engine.ResumePlayback(id);
        var virtBlock = new float[2048];
        virtualMixer.Read(virtBlock);
        for (var i = 0; i < halfBlock.Length; i++)
        {
            Assert.InRange(MathF.Abs(virtBlock[i] - halfBlock[i]), 0f, 0.0001f);
        }

        // Simultaneous second clip with different pitch/speed while mic passthrough stays live
        var id2 = await engine.PlayAsync("tone2.wav", 0.5f, 1.5f, 5.0f, token);
        Assert.Equal(2, engine.Instances.Count);

        ring.Write([0.25f, 0.25f, 0.25f, 0.25f]);
        var micMix = new float[4];
        virtualMixer.Read(micMix);
        Assert.Contains(micMix, s => MathF.Abs(s) > 0.01f);

        engine.StopPlayback(id2);
        engine.StopAll();
        Assert.Empty(engine.Instances);
    }

    [Fact]
    public async Task NaturalCompletionRemovesAdjustedClipFromBothMixers()
    {
        var token = TestContext.Current.CancellationToken;
        var tone = CreateStereoTone(440f, 440f, 0.1f); // 4800 frames -> 2.0x -> ~2400 frames = 4800 samples
        var ring = new SpscFloatRingBuffer(32768);
        var virtualMixer = new VirtualMicMixer(ring);
        var router = new StubVirtualRouter { IsVirtualOutputReady = true };

        ISampleProvider? physicalProvider = null;
        await using var engine = new AudioPlaybackEngine(
            new StaticToneDecoder(tone),
            new StubOutputDevices(sp => physicalProvider = sp),
            virtualMixer,
            router);

        await engine.SelectOutputDeviceAsync("spk-1", token);
        engine.OutputMode = SoundboardOutputMode.Both;

        await engine.PlayAsync("short.wav", 1.0f, 2.0f, 0.0f, token);
        Assert.Single(engine.Instances);

        var drain = new float[16384];
        physicalProvider!.Read(drain);
        Assert.Single(engine.Instances); // still active on virtual route!

        virtualMixer.Read(drain);
        Assert.Empty(engine.Instances);
    }

    private static PlaybackDecodedAudio CreateStereoTone(float leftHz, float rightHz, float durationSeconds)
    {
        var frames = (int)Math.Round(PlaybackDecodedAudio.InternalSampleRate * durationSeconds);
        var samples = new float[frames * PlaybackDecodedAudio.InternalChannels];
        for (var f = 0; f < frames; f++)
        {
            var t = f / (double)PlaybackDecodedAudio.InternalSampleRate;
            samples[f * 2] = (float)(0.5 * Math.Sin(2.0 * Math.PI * leftHz * t));
            samples[f * 2 + 1] = (float)(0.5 * Math.Sin(2.0 * Math.PI * rightHz * t));
        }

        return new PlaybackDecodedAudio(samples, PlaybackDecodedAudio.InternalSampleRate, PlaybackDecodedAudio.InternalChannels,
            PlaybackDecodedAudio.InternalSampleRate, PlaybackDecodedAudio.InternalChannels,
            (long)Math.Round(durationSeconds * 1000), "WAV");
    }

    private static float EstimateDominantFrequencyHz(float[] interleaved, int channel, int channels, int sampleRate)
    {
        var totalFrames = interleaved.Length / channels;
        var startFrame = Math.Min(totalFrames / 6, 2048);
        var length = Math.Min(8192, totalFrames - startFrame * 2);
        if (length < 512)
        {
            startFrame = 0;
            length = totalFrames;
        }

        // Goertzel sweep 100 Hz .. 2000 Hz in 2 Hz steps with Hann window
        var bestFreq = 0f;
        var bestMag = -1.0;

        for (var freq = 100.0; freq <= 2000.0; freq += 2.0)
        {
            var omega = 2.0 * Math.PI * freq / sampleRate;
            var coeff = 2.0 * Math.Cos(omega);
            double q0 = 0, q1 = 0, q2 = 0;

            for (var i = 0; i < length; i++)
            {
                var window = 0.5 * (1.0 - Math.Cos(2.0 * Math.PI * i / (length - 1)));
                var sample = interleaved[(startFrame + i) * channels + channel] * window;
                q0 = coeff * q1 - q2 + sample;
                q2 = q1;
                q1 = q0;
            }

            var mag = q1 * q1 + q2 * q2 - q1 * q2 * coeff;
            if (mag > bestMag)
            {
                bestMag = mag;
                bestFreq = (float)freq;
            }
        }

        return bestFreq;
    }

    private sealed class StaticToneDecoder(PlaybackDecodedAudio audio) : IAudioDecoder
    {
        public Task<PlaybackDecodedAudio> DecodeAsync(string path, CancellationToken cancellationToken = default) => Task.FromResult(audio);
        public Task<AudioFileInfo> InspectAsync(string path, CancellationToken cancellationToken = default) =>
            Task.FromResult(new AudioFileInfo("WAV", audio.SampleRate, audio.Channels, audio.DurationMilliseconds));
    }

    private sealed class StubOutputDevices(Action<ISampleProvider> onOpen) : IOutputDeviceService
    {
        public Task<IReadOnlyList<PlaybackDevice>> ListAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<PlaybackDevice>>([new("spk-1", "Speakers", true)]);
        public Task<PlaybackDevice?> GetDefaultMultimediaDeviceAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<PlaybackDevice?>(new("spk-1", "Speakers", true));
        public Task<IOutputSession> OpenAsync(string endpointId, ISampleProvider mixer, CancellationToken cancellationToken = default)
        {
            onOpen(mixer);
            return Task.FromResult<IOutputSession>(new StubSession());
        }
    }

    private sealed class StubSession : IOutputSession
    {
        public void Start() { }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class StubVirtualRouter : IVirtualAudioRouter
    {
        public string? SelectedCaptureDeviceId => "mic-1";
        public string? SelectedVirtualOutputDeviceId => "cable-in";
        public string? SelectedMonitorDeviceId => null;
        public string CaptureState => "Capturing";
        public string VirtualOutputState => IsVirtualOutputReady ? "Streaming" : "Virtual output unavailable";
        public string MonitorState => "Disabled";
        public bool IsVirtualOutputReady { get; set; } = true;
        public bool IsMicPassthroughEnabled { get; set; } = true;
        public bool IsMicMuted { get; set; }
        public float MicVolume { get; set; } = 1.0f;
        public bool IsSoundboardToVirtualEnabled { get; set; } = true;
        public float SoundboardToVirtualVolume { get; set; } = 1.0f;
        public float MasterVirtualVolume { get; set; } = 1.0f;
        public bool IsMonitoringEnabled { get; set; }
        public float MonitorVolume { get; set; } = 1.0f;
        public AudioLevelSnapshot GetLevels() => default;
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
