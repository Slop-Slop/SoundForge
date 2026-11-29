using NAudio.Wave;
using SoundForge.Audio.Devices;
using SoundForge.Audio.Playback;
using SoundForge.Core.Interfaces;
using SoundForge.Core.Models;
using Xunit;
using PlaybackDecodedAudio = SoundForge.Audio.Playback.DecodedAudio;

namespace SoundForge.Audio.Tests;

public sealed class AudioDistortionProcessorTests
{
    [Fact]
    public void DisabledOrZeroMixDistortionProducesIdentityOutput()
    {
        var source = CreateStereoTone(440f, 440f, durationSeconds: 0.1f);

        var disabled = AudioClipProcessor.Process(
            source, 1.0f, 0.0f,
            new SoundAudioEffects(
                DistortionEnabled: false,
                DistortionType: DistortionType.Overdrive,
                DistortionDrive: 1.0f,
                DistortionMix: 1.0f),
            TestContext.Current.CancellationToken);
        Assert.Same(source, disabled);

        foreach (var type in Enum.GetValues<DistortionType>())
        {
            var zeroMix = AudioClipProcessor.Process(
                source, 1.0f, 0.0f,
                new SoundAudioEffects(
                    DistortionEnabled: true,
                    DistortionType: type,
                    DistortionDrive: 1.0f,
                    DistortionMix: 0.0f,
                    BitcrusherBitDepth: 4,
                    BitcrusherSampleRate: 4000f),
                TestContext.Current.CancellationToken);

            Assert.Same(source, zeroMix);
        }
    }

    [Fact]
    public void SoftClipOverdriveAndSaturationGenerateHarmonicsWithoutClippingOrDcOffset()
    {
        var source = CreateStereoTone(440f, 440f, durationSeconds: 0.25f);
        var originalSnapshot = source.Samples.ToArray();

        foreach (var type in new[] { DistortionType.SoftClip, DistortionType.Overdrive, DistortionType.Saturation })
        {
            var lowDrive = AudioClipProcessor.Process(
                source, 1.0f, 0.0f,
                new SoundAudioEffects(
                    DistortionEnabled: true,
                    DistortionType: type,
                    DistortionDrive: 0.05f,
                    DistortionMix: 1.0f),
                TestContext.Current.CancellationToken);

            var highDrive = AudioClipProcessor.Process(
                source, 1.0f, 0.0f,
                new SoundAudioEffects(
                    DistortionEnabled: true,
                    DistortionType: type,
                    DistortionDrive: 0.95f,
                    DistortionMix: 1.0f),
                TestContext.Current.CancellationToken);

            Assert.All(highDrive.Samples, s => Assert.True(float.IsFinite(s) && s >= -1.0f && s <= 1.0f));

            var dcMean = MeasureMean(highDrive.Samples, channel: 0, 2, startFrame: 2400, frameCount: 7200);
            Assert.True(MathF.Abs(dcMean) < 0.005f, $"{type} introduced DC offset {dcMean}");

            var lowHarmonicRatio = MeasureHarmonicRatio(lowDrive.Samples, channel: 0, 2, 48000, 440f, 1320f, startFrame: 2400, frameCount: 7200);
            var highHarmonicRatio = MeasureHarmonicRatio(highDrive.Samples, channel: 0, 2, 48000, 440f, 1320f, startFrame: 2400, frameCount: 7200);
            Assert.True(highHarmonicRatio > 0.03f, $"{type} high drive should add 3rd-harmonic saturation, got ratio {highHarmonicRatio}");
            Assert.True(highHarmonicRatio > lowHarmonicRatio * 1.4f, $"{type} harmonic ratio should grow with drive: low={lowHarmonicRatio}, high={highHarmonicRatio}");
        }

        // Source samples were processed non-destructively
        Assert.Equal(originalSnapshot, source.Samples);
    }

    [Fact]
    public void HardClipFlattensWaveCrestsAndLimitsAmplitudeCeiling()
    {
        var source = CreateStereoTone(440f, 440f, durationSeconds: 0.25f);
        var cleanCrest = MeasurePeak(source.Samples, 0, 2, 2400, 7200) / MeasureRms(source.Samples, 0, 2, 2400, 7200);

        var clipped = AudioClipProcessor.Process(
            source, 1.0f, 0.0f,
            new SoundAudioEffects(
                DistortionEnabled: true,
                DistortionType: DistortionType.HardClip,
                DistortionDrive: 1.0f,
                DistortionMix: 1.0f),
            TestContext.Current.CancellationToken);

        var clippedPeak = MeasurePeak(clipped.Samples, 0, 2, 2400, 7200);
        var clippedRms = MeasureRms(clipped.Samples, 0, 2, 2400, 7200);
        var clippedCrest = clippedPeak / clippedRms;

        Assert.All(clipped.Samples, s => Assert.True(float.IsFinite(s) && s >= -1.0f && s <= 1.0f));
        Assert.True(clippedCrest < cleanCrest - 0.25f, $"HardClip should square crests (clean crest={cleanCrest:0.00}, clipped={clippedCrest:0.00})");
        Assert.True(clippedPeak < 0.50f, $"OutputGainDb should keep hard-clipped ceiling bounded without volume jump, got {clippedPeak}");
    }

    [Fact]
    public void BitcrusherReducesBitDepthAndSampleRateControlled()
    {
        var source = CreateStereoTone(440f, 440f, durationSeconds: 0.15f);

        var crush4Bit = AudioClipProcessor.Process(
            source, 1.0f, 0.0f,
            new SoundAudioEffects(
                DistortionEnabled: true,
                DistortionType: DistortionType.Bitcrusher,
                DistortionDrive: 0.0f,
                DistortionMix: 1.0f,
                BitcrusherBitDepth: 4,
                BitcrusherSampleRate: 48000f),
            TestContext.Current.CancellationToken);

        var crush16Bit = AudioClipProcessor.Process(
            source, 1.0f, 0.0f,
            new SoundAudioEffects(
                DistortionEnabled: true,
                DistortionType: DistortionType.Bitcrusher,
                DistortionDrive: 0.0f,
                DistortionMix: 1.0f,
                BitcrusherBitDepth: 16,
                BitcrusherSampleRate: 48000f),
            TestContext.Current.CancellationToken);

        // 4-bit mid-tread quantization produces <= 17 discrete amplitude steps and far more quantization error than 16-bit
        var distinct4Bit = new HashSet<float>();
        double sqErr4 = 0;
        double sqErr16 = 0;
        var frames = source.Samples.Length / 2;
        for (var f = 1000; f < frames; f++)
        {
            var s = source.Samples[f * 2];
            var q4 = crush4Bit.Samples[f * 2];
            var q16 = crush16Bit.Samples[f * 2];
            distinct4Bit.Add(MathF.Round(q4, 4));
            sqErr4 += (q4 - s) * (q4 - s);
            sqErr16 += (q16 - s) * (q16 - s);
        }

        Assert.InRange(distinct4Bit.Count, 4, 17);
        Assert.True(sqErr4 > sqErr16 * 50.0, $"4-bit quantization error ({sqErr4}) should far exceed 16-bit ({sqErr16}).");

        // Downsampling holds consecutive sample values across decimation step
        var downsampled = AudioClipProcessor.Process(
            source, 1.0f, 0.0f,
            new SoundAudioEffects(
                DistortionEnabled: true,
                DistortionType: DistortionType.Bitcrusher,
                DistortionDrive: 0.0f,
                DistortionMix: 1.0f,
                BitcrusherBitDepth: 16,
                BitcrusherSampleRate: 6000f), // hold factor = 8 @ 48 kHz
            TestContext.Current.CancellationToken);

        var heldCount = 0;
        var totalPairs = 0;
        for (var f = 1200; f < frames; f++)
        {
            if (MathF.Abs(downsampled.Samples[f * 2] - downsampled.Samples[(f - 1) * 2]) < 1e-6f)
            {
                heldCount++;
            }
            totalPairs++;
        }

        var heldRatio = (double)heldCount / totalPairs;
        Assert.InRange(heldRatio, 0.75, 0.92);
    }

    [Fact]
    public void WetDryMixBlendsProportionallyForAllDistortionTypes()
    {
        var source = CreateStereoTone(440f, 440f, durationSeconds: 0.15f);

        foreach (var type in new[] { DistortionType.SoftClip, DistortionType.Bitcrusher })
        {
            var fxBase = new SoundAudioEffects(
                DistortionEnabled: true,
                DistortionType: type,
                DistortionDrive: 0.8f,
                BitcrusherBitDepth: 4,
                BitcrusherSampleRate: 8000f);

            var mixLow = AudioClipProcessor.Process(source, 1.0f, 0.0f, fxBase with { DistortionMix = 0.15f }, TestContext.Current.CancellationToken);
            var mixMid = AudioClipProcessor.Process(source, 1.0f, 0.0f, fxBase with { DistortionMix = 0.50f }, TestContext.Current.CancellationToken);
            var mixHigh = AudioClipProcessor.Process(source, 1.0f, 0.0f, fxBase with { DistortionMix = 1.00f }, TestContext.Current.CancellationToken);

            var diffLow = MeasureRmsDifference(source.Samples, mixLow.Samples, 2400, 4800);
            var diffMid = MeasureRmsDifference(source.Samples, mixMid.Samples, 2400, 4800);
            var diffHigh = MeasureRmsDifference(source.Samples, mixHigh.Samples, 2400, 4800);

            Assert.True(diffLow > 0.001f);
            Assert.True(diffLow < diffMid && diffMid < diffHigh,
                $"{type} wet/dry blend should scale diff from dry monotonically: low={diffLow}, mid={diffMid}, high={diffHigh}");
        }
    }

    [Fact]
    public void StereoChannelsPreserveIsolationForLeftOnlySignalAcrossAllTypes()
    {
        var frames = 4800;
        var samples = new float[frames * 2];
        for (var f = 0; f < frames; f++)
        {
            samples[f * 2] = (float)(0.75 * Math.Sin(2.0 * Math.PI * 330.0 * f / 48000.0));
            samples[f * 2 + 1] = 0.0f;
        }
        var source = new PlaybackDecodedAudio(samples, 48000, 2, 48000, 2, 100, "WAV");

        foreach (var type in Enum.GetValues<DistortionType>())
        {
            var processed = AudioClipProcessor.Process(
                source, 1.0f, 0.0f,
                new SoundAudioEffects(
                    DistortionEnabled: true,
                    DistortionType: type,
                    DistortionDrive: 0.9f,
                    DistortionMix: 1.0f,
                    BitcrusherBitDepth: 4,
                    BitcrusherSampleRate: 8000f),
                TestContext.Current.CancellationToken);

            var leftPeak = MeasurePeak(processed.Samples, channel: 0, 2, 0, frames);
            var rightPeak = MeasurePeak(processed.Samples, channel: 1, 2, 0, frames);
            Assert.True(leftPeak > 0.1f, $"{type} produced insufficient Left channel output.");
            Assert.True(rightPeak < 1e-6f, $"{type} leaked into silent Right channel ({rightPeak}).");
        }
    }

    [Fact]
    public void SilenceAndNonFiniteInputsProduceCleanFiniteZeroSafeOutput()
    {
        var silence = new PlaybackDecodedAudio(new float[9600], 48000, 2, 48000, 2, 100, "WAV");
        var dirtySamples = new float[9600];
        for (var i = 0; i < dirtySamples.Length; i += 2)
        {
            dirtySamples[i] = 0.4f;
            dirtySamples[i + 1] = -0.4f;
        }
        dirtySamples[200] = float.NaN;
        dirtySamples[201] = float.PositiveInfinity;
        dirtySamples[500] = float.NegativeInfinity;
        var dirty = new PlaybackDecodedAudio(dirtySamples, 48000, 2, 48000, 2, 100, "WAV");

        foreach (var type in Enum.GetValues<DistortionType>())
        {
            var fx = new SoundAudioEffects(
                DistortionEnabled: true,
                DistortionType: type,
                DistortionDrive: 1.0f,
                DistortionMix: 1.0f,
                BitcrusherBitDepth: 4,
                BitcrusherSampleRate: 4000f);

            var silenceOut = AudioClipProcessor.Process(silence, 1.0f, 0.0f, fx, TestContext.Current.CancellationToken);
            Assert.All(silenceOut.Samples, s => Assert.Equal(0.0f, s));

            var dirtyOut = AudioClipProcessor.Process(dirty, 1.0f, 0.0f, fx, TestContext.Current.CancellationToken);
            Assert.All(dirtyOut.Samples, s => Assert.True(float.IsFinite(s) && s >= -1.0f && s <= 1.0f));
        }
    }

    [Fact]
    public void FullChainPitchSpeedDistortionDelayReverbPreservesTailAndStaysBounded()
    {
        var source = CreateStereoTone(440f, 554.37f, durationSeconds: 0.15f);
        var fullChain = new SoundAudioEffects(
            ReverbEnabled: true,
            ReverbRoomSize: 1.1f,
            ReverbDecaySeconds: 1.6f,
            ReverbMix: 0.35f,
            DelayEnabled: true,
            DelayMilliseconds: 180f,
            DelayFeedback: 0.45f,
            DelayMix: 0.35f,
            DistortionEnabled: true,
            DistortionType: DistortionType.Overdrive,
            DistortionDrive: 0.7f,
            DistortionMix: 0.8f);

        var processed = AudioClipProcessor.Process(source, 1.25f, 3.0f, fullChain, TestContext.Current.CancellationToken);

        // 0.15s @ 1.25x speed = 0.12s dry, expanded by Delay + Reverb tail > 1.0s
        Assert.True(processed.DurationMilliseconds > 900, $"Expected preserved Delay/Reverb tail, got {processed.DurationMilliseconds} ms");
        Assert.All(processed.Samples, s => Assert.True(float.IsFinite(s) && s >= -1.0f && s <= 1.0f));

        var tailRms = MeasureRms(processed.Samples, 0, 2, startFrame: 24000, frameCount: 9600);
        Assert.True(tailRms > 0.001f, $"Expected non-trivial Delay/Reverb tail RMS after distortion stage, got {tailRms}");
    }

    [Fact]
    public async Task EnginePlaysSimultaneousDistortedClipsPauseResumeStopCompleteWithMicPassthrough()
    {
        var token = TestContext.Current.CancellationToken;
        var tone = CreateStereoTone(440f, 440f, durationSeconds: 0.10f); // 4800 frames = 9600 samples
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

        var bitcrushed = new SoundAudioEffects(
            DistortionEnabled: true,
            DistortionType: DistortionType.Bitcrusher,
            DistortionDrive: 0.3f,
            DistortionMix: 0.85f,
            BitcrusherBitDepth: 6,
            BitcrusherSampleRate: 8000f);

        var id1 = await engine.PlayAsync("clip1.wav", 1.0f, 1.0f, 0.0f, bitcrushed, token);
        var physChunk = new float[2048];
        physicalProvider!.Read(physChunk);
        Assert.Contains(physChunk, s => MathF.Abs(s) > 0.01f);

        // Pause -> silent physical output while virtual cursor stays intact
        engine.Pause(id1);
        var pausedChunk = new float[1024];
        physicalProvider.Read(pausedChunk);
        Assert.All(pausedChunk, s => Assert.Equal(0.0f, s));

        engine.ResumePlayback(id1);
        var virtChunk = new float[2048];
        virtualMixer.Read(virtChunk);
        for (var i = 0; i < physChunk.Length; i++)
        {
            Assert.InRange(MathF.Abs(virtChunk[i] - physChunk[i]), 0f, 0.0001f);
        }

        // Play second simultaneous saturated clip + verify StopPlayback and natural completion
        var saturated = new SoundAudioEffects(
            DistortionEnabled: true,
            DistortionType: DistortionType.Saturation,
            DistortionDrive: 0.6f,
            DistortionMix: 0.7f);
        var id2 = await engine.PlayAsync("clip2.wav", 0.5f, 1.0f, 0.0f, saturated, token);
        Assert.Equal(2, engine.Instances.Count);

        engine.StopPlayback(id1);
        Assert.Single(engine.Instances);

        // Drain clip2 completely until natural completion removes it
        var drain = new float[4096];
        for (var i = 0; i < 6; i++)
        {
            physicalProvider.Read(drain);
            virtualMixer.Read(drain);
        }
        Assert.Empty(engine.Instances);

        // Mic passthrough continues cleanly alongside playback routing
        ring.Write([0.25f, 0.25f, 0.25f, 0.25f]);
        var micBuf = new float[4];
        virtualMixer.Read(micBuf);
        Assert.Contains(micBuf, s => MathF.Abs(s) > 0.01f);
        _ = id2;
    }

    private static PlaybackDecodedAudio CreateStereoTone(float leftHz, float rightHz, float durationSeconds)
    {
        var frames = (int)Math.Round(PlaybackDecodedAudio.InternalSampleRate * durationSeconds);
        var samples = new float[frames * PlaybackDecodedAudio.InternalChannels];
        for (var f = 0; f < frames; f++)
        {
            var t = f / (double)PlaybackDecodedAudio.InternalSampleRate;
            samples[f * 2] = (float)(0.6 * Math.Sin(2.0 * Math.PI * leftHz * t));
            samples[f * 2 + 1] = (float)(0.6 * Math.Sin(2.0 * Math.PI * rightHz * t));
        }

        return new PlaybackDecodedAudio(samples, PlaybackDecodedAudio.InternalSampleRate, PlaybackDecodedAudio.InternalChannels,
            PlaybackDecodedAudio.InternalSampleRate, PlaybackDecodedAudio.InternalChannels,
            (long)Math.Round(durationSeconds * 1000), "WAV");
    }

    private static float MeasureHarmonicRatio(
        float[] interleaved, int channel, int channels, int sampleRate,
        float fundamentalHz, float harmonicHz, int startFrame, int frameCount)
    {
        var f1 = MeasureToneMagnitude(interleaved, channel, channels, sampleRate, fundamentalHz, startFrame, frameCount);
        var f3 = MeasureToneMagnitude(interleaved, channel, channels, sampleRate, harmonicHz, startFrame, frameCount);
        return f1 <= 1e-6f ? 0f : f3 / f1;
    }

    private static float MeasureToneMagnitude(
        float[] interleaved, int channel, int channels, int sampleRate,
        float targetHz, int startFrame, int frameCount)
    {
        var end = Math.Min(interleaved.Length / channels, startFrame + frameCount);
        double re = 0, im = 0;
        var n = end - startFrame;
        for (var f = startFrame; f < end; f++)
        {
            var x = interleaved[f * channels + channel];
            var angle = 2.0 * Math.PI * targetHz * f / sampleRate;
            re += x * Math.Cos(angle);
            im -= x * Math.Sin(angle);
        }
        return n == 0 ? 0f : (float)(Math.Sqrt(re * re + im * im) / n);
    }

    private static float MeasureMean(float[] interleaved, int channel, int channels, int startFrame, int frameCount)
    {
        var end = Math.Min(interleaved.Length / channels, startFrame + frameCount);
        double sum = 0;
        var count = 0;
        for (var f = startFrame; f < end; f++)
        {
            sum += interleaved[f * channels + channel];
            count++;
        }
        return count == 0 ? 0f : (float)(sum / count);
    }

    private static float MeasureRmsDifference(float[] a, float[] b, int startFrame, int frameCount)
    {
        var end = Math.Min(Math.Min(a.Length, b.Length) / 2, startFrame + frameCount);
        double sumSq = 0;
        var count = 0;
        for (var f = startFrame; f < end; f++)
        {
            var d = a[f * 2] - b[f * 2];
            sumSq += d * d;
            count++;
        }
        return count == 0 ? 0f : (float)Math.Sqrt(sumSq / count);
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
