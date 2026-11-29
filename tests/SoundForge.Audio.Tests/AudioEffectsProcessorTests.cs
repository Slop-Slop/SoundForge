using NAudio.Wave;
using SoundForge.Audio.Devices;
using SoundForge.Audio.Playback;
using SoundForge.Core.Interfaces;
using SoundForge.Core.Models;
using Xunit;
using PlaybackDecodedAudio = SoundForge.Audio.Playback.DecodedAudio;

namespace SoundForge.Audio.Tests;

public sealed class AudioEffectsProcessorTests
{
    [Fact]
    public void BypassedEffectsReturnOriginalInstanceUnchanged()
    {
        var source = CreateImpulseAudio(durationSeconds: 0.25f, leftAmp: 0.8f, rightAmp: 0.8f);

        var bypassed = AudioClipProcessor.Process(
            source,
            SoundProcessingDefaults.DefaultPlaybackSpeed,
            SoundProcessingDefaults.DefaultPitchSemitones,
            SoundAudioEffects.Default,
            TestContext.Current.CancellationToken);

        Assert.Same(source, bypassed);

        var zeroMix = new SoundAudioEffects(ReverbEnabled: true, ReverbMix: 0f, DelayEnabled: true, DelayMix: 0f);
        var zeroMixOut = AudioClipProcessor.Process(source, 1.0f, 0.0f, zeroMix, TestContext.Current.CancellationToken);
        Assert.Same(source, zeroMixOut);
    }

    [Fact]
    public void ReverbExtendsTailAndDecaysEnergyOverTime()
    {
        var source = CreateImpulseAudio(durationSeconds: 0.05f, leftAmp: 0.9f, rightAmp: 0.9f);
        var effects = new SoundAudioEffects(
            ReverbEnabled: true,
            ReverbRoomSize: 1.2f,
            ReverbDecaySeconds: 2.0f,
            ReverbMix: 0.6f);

        var processed = AudioClipProcessor.Process(source, 1.0f, 0.0f, effects, TestContext.Current.CancellationToken);

        Assert.True(processed.Samples.Length > source.Samples.Length, "Reverb should append decay tail beyond 50 ms clip.");
        Assert.True(processed.DurationMilliseconds > 500);

        // Compare RMS energy in early tail (0.1s..0.3s) vs late tail (1.5s..1.7s)
        var earlyRms = MeasureRms(processed.Samples, channel: 0, 2, startFrame: 4800, frameCount: 9600);
        var lateRms = MeasureRms(processed.Samples, channel: 0, 2, startFrame: 72000, frameCount: 9600);
        Assert.True(earlyRms > 0.002f, $"Expected non-trivial early reverb tail energy, got {earlyRms}");
        Assert.True(earlyRms > lateRms * 2.0f, $"Expected decaying reverb tail: early={earlyRms}, late={lateRms}");
    }

    [Fact]
    public void ReverbWetDryMixScalesTailAndPreservesStereoDecorrelation()
    {
        // Impulse on Left channel only
        var source = CreateImpulseAudio(durationSeconds: 0.1f, leftAmp: 0.9f, rightAmp: 0.0f);

        var dryHeavy = AudioClipProcessor.Process(
            source, 1.0f, 0.0f,
            new SoundAudioEffects(ReverbEnabled: true, ReverbRoomSize: 1.0f, ReverbDecaySeconds: 1.2f, ReverbMix: 0.15f),
            TestContext.Current.CancellationToken);

        var wetHeavy = AudioClipProcessor.Process(
            source, 1.0f, 0.0f,
            new SoundAudioEffects(ReverbEnabled: true, ReverbRoomSize: 1.0f, ReverbDecaySeconds: 1.2f, ReverbMix: 0.85f),
            TestContext.Current.CancellationToken);

        // Higher wet mix lowers direct frame-0 dry peak and increases tail RMS
        Assert.True(dryHeavy.Samples[0] > wetHeavy.Samples[0]);
        var dryHeavyTail = MeasureRms(dryHeavy.Samples, 0, 2, 4800, 9600);
        var wetHeavyTail = MeasureRms(wetHeavy.Samples, 0, 2, 4800, 9600);
        Assert.True(wetHeavyTail > dryHeavyTail * 2.5f);

        // Stereo FDN reverb spreads reflection energy to Right and keeps L/R distinct
        var rightTail = MeasureRms(wetHeavy.Samples, 1, 2, 4800, 9600);
        Assert.True(rightTail > 0.002f);
        float maxStereoDiff = 0f;
        for (var f = 4800; f < 14400; f++)
        {
            maxStereoDiff = MathF.Max(maxStereoDiff, MathF.Abs(wetHeavy.Samples[f * 2] - wetHeavy.Samples[f * 2 + 1]));
        }
        Assert.True(maxStereoDiff > 0.001f);
    }

    [Fact]
    public void DelayTimingFeedbackDecayWetDryAndStereoIsolationWorkNumerically()
    {
        // Left-only impulse at frame 0 (50 ms dry clip); 100 ms delay = 4800 frames @ 48 kHz
        var source = CreateImpulseAudio(durationSeconds: 0.05f, leftAmp: 0.8f, rightAmp: 0.0f);
        var lowMixEffects = new SoundAudioEffects(
            DelayEnabled: true,
            DelayMilliseconds: 100.0f,
            DelayFeedback: 0.50f,
            DelayMix: 0.25f);
        var highMixEffects = lowMixEffects with { DelayMix = 0.75f };

        var lowMixOut = AudioClipProcessor.Process(source, 1.0f, 0.0f, lowMixEffects, TestContext.Current.CancellationToken);
        var highMixOut = AudioClipProcessor.Process(source, 1.0f, 0.0f, highMixEffects, TestContext.Current.CancellationToken);

        Assert.True(lowMixOut.Samples.Length / 2 > 14400, "Echo tail should extend past 3 repeats (300 ms).");

        // Wet/Dry mix scales direct impulse down and echo repeat up
        var lowDry = MeasurePeak(lowMixOut.Samples, channel: 0, 2, 0, 32);
        var highDry = MeasurePeak(highMixOut.Samples, channel: 0, 2, 0, 32);
        var lowEcho1 = MeasurePeak(lowMixOut.Samples, channel: 0, 2, 4760, 80);
        var highEcho1 = MeasurePeak(highMixOut.Samples, channel: 0, 2, 4760, 80);
        Assert.True(lowDry > highDry, $"Higher wet mix should lower dry amplitude: low={lowDry}, high={highDry}");
        Assert.True(highEcho1 > lowEcho1 * 2.0f, $"Higher wet mix should raise echo amplitude: low={lowEcho1}, high={highEcho1}");

        // Exact timing & monotonic feedback decay across taps (0, 100 ms, 200 ms, 300 ms)
        var echo2 = MeasurePeak(highMixOut.Samples, channel: 0, 2, 9560, 80);
        var echo3 = MeasurePeak(highMixOut.Samples, channel: 0, 2, 14360, 80);
        var betweenGap = MeasurePeak(highMixOut.Samples, channel: 0, 2, 2400, 500);

        Assert.True(betweenGap < 0.001f, $"Expected silence between echo taps, got {betweenGap}");
        Assert.True(highEcho1 > 0.35f, $"Expected first repeat near frame 4800, got {highEcho1}");
        Assert.True(echo2 > 0.15f && echo2 < highEcho1, $"Expected decaying 2nd repeat: e1={highEcho1}, e2={echo2}");
        Assert.True(echo3 > 0.05f && echo3 < echo2, $"Expected decaying 3rd repeat: e2={echo2}, e3={echo3}");

        // Right channel stayed silent because input was Left-only and PingPong is disabled
        var rightChannelPeak = MeasurePeak(highMixOut.Samples, channel: 1, 2, 0, highMixOut.Samples.Length / 2);
        Assert.True(rightChannelPeak < 0.0001f, $"Expected silent Right channel, got {rightChannelPeak}");
    }

    [Fact]
    public void CombinedEffectsPitchSpeedAndMemoryTailCapStayBoundedAndValid()
    {
        var source = CreateStereoTone(440f, 440f, 0.20f);
        var extremeEffects = new SoundAudioEffects(
            ReverbEnabled: true,
            ReverbRoomSize: 2.0f,
            ReverbDecaySeconds: 8.0f,
            ReverbMix: 0.45f,
            DelayEnabled: true,
            DelayMilliseconds: 1500.0f,
            DelayFeedback: 0.85f,
            DelayMix: 0.45f);

        var processed = AudioClipProcessor.Process(source, 2.0f, -5.0f, extremeEffects, TestContext.Current.CancellationToken);

        // 0.20s at 2.0x speed = 0.10s dry + <= 8.0s capped tail
        var frames = processed.Samples.Length / 2;
        Assert.True(frames > 4800 * 3, "Combined delay and reverb should preserve substantial tail.");
        Assert.True(frames <= (4800 + (48000 * 8) + 1000), $"Tail exceeded memory cap: {frames} frames");
        Assert.All(processed.Samples, s => Assert.True(float.IsFinite(s) && s >= -1.0f && s <= 1.0f));
    }

    [Fact]
    public async Task EnginePlaysSimultaneousEffectClipsIdenticallyAcrossPhysicalAndVirtualRoutesWithMicPassthrough()
    {
        var token = TestContext.Current.CancellationToken;
        var tone = CreateImpulseAudio(durationSeconds: 0.05f, leftAmp: 0.7f, rightAmp: 0.7f);
        var ring = new SpscFloatRingBuffer(65536);
        var virtualMixer = new VirtualMicMixer(ring);
        var router = new StubVirtualRouter { IsVirtualOutputReady = true };

        ISampleProvider? physicalProvider = null;
        await using var engine = new AudioPlaybackEngine(
            new StaticDecoder(tone),
            new StubOutputDevices(sp => physicalProvider = sp),
            virtualMixer,
            router);

        await engine.SelectOutputDeviceAsync("spk-1", token);
        engine.OutputMode = SoundboardOutputMode.Both;

        var reverbDelay = new SoundAudioEffects(
            ReverbEnabled: true, ReverbRoomSize: 0.8f, ReverbDecaySeconds: 0.6f, ReverbMix: 0.35f,
            DelayEnabled: true, DelayMilliseconds: 120f, DelayFeedback: 0.35f, DelayMix: 0.3f);

        var id1 = await engine.PlayAsync("clip1.wav", 1.0f, 1.0f, 0.0f, reverbDelay, token);
        var active = Assert.Single(engine.Instances);
        Assert.True(active.Effects!.HasActiveEffects);

        var physChunk = new float[4096];
        physicalProvider!.Read(physChunk);

        // Pause affects physical route without disturbing virtual cursor at offset 0
        engine.Pause(id1);
        var paused = new float[1024];
        physicalProvider.Read(paused);
        Assert.All(paused, s => Assert.Equal(0.0f, s));

        engine.ResumePlayback(id1);
        var virtChunk = new float[4096];
        virtualMixer.Read(virtChunk);
        for (var i = 0; i < physChunk.Length; i++)
        {
            Assert.InRange(MathF.Abs(virtChunk[i] - physChunk[i]), 0f, 0.0001f);
        }

        // Start a second simultaneous clip with different effects while mic passthrough stays active
        var id2 = await engine.PlayAsync("clip2.wav", 0.5f, 1.25f, 4.0f, new SoundAudioEffects(DelayEnabled: true, DelayMilliseconds: 80f, DelayFeedback: 0.25f, DelayMix: 0.4f), token);
        Assert.Equal(2, engine.Instances.Count);

        engine.StopPlayback(id1);
        Assert.Single(engine.Instances);

        ring.Write([0.2f, 0.2f, 0.2f, 0.2f]);
        var micBuf = new float[4];
        virtualMixer.Read(micBuf);
        Assert.Contains(micBuf, s => MathF.Abs(s) > 0.01f);

        engine.StopPlayback(id2);
        engine.StopAll();
        Assert.Empty(engine.Instances);
    }

    private static PlaybackDecodedAudio CreateImpulseAudio(float durationSeconds, float leftAmp, float rightAmp)
    {
        var frames = (int)Math.Round(PlaybackDecodedAudio.InternalSampleRate * durationSeconds);
        var samples = new float[frames * PlaybackDecodedAudio.InternalChannels];
        samples[0] = leftAmp;
        samples[1] = rightAmp;
        return new PlaybackDecodedAudio(samples, PlaybackDecodedAudio.InternalSampleRate, PlaybackDecodedAudio.InternalChannels,
            PlaybackDecodedAudio.InternalSampleRate, PlaybackDecodedAudio.InternalChannels,
            (long)Math.Round(durationSeconds * 1000), "WAV");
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

    private static float MeasureRms(float[] interleaved, int channel, int channels, int startFrame, int frameCount)
    {
        var end = Math.Min(interleaved.Length / channels, startFrame + frameCount);
        double sumSq = 0;
        var count = 0;
        for (var f = startFrame; f < end; f++)
        {
            var s = interleaved[f * channels + channel];
            sumSq += s * s;
            count++;
        }
        return count == 0 ? 0f : (float)Math.Sqrt(sumSq / count);
    }

    private static float MeasurePeak(float[] interleaved, int channel, int channels, int startFrame, int frameCount)
    {
        var end = Math.Min(interleaved.Length / channels, startFrame + frameCount);
        var peak = 0f;
        for (var f = startFrame; f < end; f++)
        {
            peak = MathF.Max(peak, MathF.Abs(interleaved[f * channels + channel]));
        }
        return peak;
    }

    private sealed class StaticDecoder(PlaybackDecodedAudio audio) : IAudioDecoder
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
