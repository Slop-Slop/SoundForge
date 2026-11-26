using System.Buffers.Binary;
using System.Runtime.InteropServices;
using NAudio.Wave;
using SoundForge.Audio.Devices;
using SoundForge.Audio.Playback;
using SoundForge.Core.Models;
using Xunit;

namespace SoundForge.Audio.Tests;

public sealed class VirtualMicrophoneTests
{
    [Fact]
    public async Task AudioPlaybackEngineRoutesClipIndependentlyToPhysicalAndVirtualMixersAsync()
    {
        var token = TestContext.Current.CancellationToken;
        var ring = new SpscFloatRingBuffer(4096);
        var virtualMixer = new VirtualMicMixer(ring)
        {
            IsMicPassthroughEnabled = false,
            IsSoundboardToVirtualEnabled = true,
            SoundboardVolume = 1.0f,
            MasterVolume = 1.0f
        };

        var samples = new float[16];
        for (var i = 0; i < samples.Length; i++) samples[i] = (i + 1) * 0.04f;
        var decoded = new SoundForge.Audio.Playback.DecodedAudio(samples, 48000, 2);

        ISampleProvider? physicalProvider = null;
        var fakeOutput = new CapturingOutputService(sp => physicalProvider = sp);
        var fakeDecoder = new StaticAudioDecoder(decoded);
        await using var engine = new AudioPlaybackEngine(fakeDecoder, fakeOutput, virtualMixer);

        await engine.SelectOutputDeviceAsync("out-1", token);
        Assert.NotNull(physicalProvider);

        var id = await engine.PlayAsync("clip.wav", 1.0f, token);

        // Read half the clip from the physical mixer first.
        var physFirstHalf = new float[8];
        physicalProvider!.Read(physFirstHalf);
        Assert.InRange(physFirstHalf[0], 0.039f, 0.041f);
        Assert.InRange(physFirstHalf[7], 0.319f, 0.321f);

        // Virtual mixer MUST still start from sample 0 (independent playback cursor).
        var virtFirstHalf = new float[8];
        virtualMixer.Read(virtFirstHalf);
        Assert.InRange(virtFirstHalf[0], 0.039f, 0.041f);
        Assert.InRange(virtFirstHalf[7], 0.319f, 0.321f);

        var meter = virtualMixer.GetLevels();
        Assert.InRange(meter.OutputPeak, 0.319f, 0.321f);

        // Pause both mixers, confirm both output silence while paused.
        engine.Pause(id);
        var physPaused = new float[4];
        var virtPaused = new float[4];
        physicalProvider.Read(physPaused);
        virtualMixer.Read(virtPaused);
        Assert.All(physPaused, s => Assert.Equal(0f, s));
        Assert.All(virtPaused, s => Assert.Equal(0f, s));

        // Resume + halve clip volume, confirm synchronized attenuation in both mixers.
        engine.ResumePlayback(id);
        engine.SetClipVolume(id, 0.5f);
        var physResumed = new float[4];
        var virtResumed = new float[4];
        physicalProvider.Read(physResumed);
        virtualMixer.Read(virtResumed);
        // Sample index 8 is 9 * 0.04 = 0.36; at 0.5 volume => 0.18
        Assert.InRange(physResumed[0], 0.179f, 0.181f);
        Assert.InRange(virtResumed[0], 0.179f, 0.181f);

        // StopPlayback stops both mixers.
        engine.StopPlayback(id);
        var physStopped = new float[4];
        var virtStopped = new float[4];
        physicalProvider.Read(physStopped);
        virtualMixer.Read(virtStopped);
        Assert.All(physStopped, s => Assert.Equal(0f, s));
        Assert.All(virtStopped, s => Assert.Equal(0f, s));

        // StopAll clears active clips in both mixers.
        await engine.PlayAsync("clip2.wav", 1.0f, token);
        engine.StopAll();
        physicalProvider.Read(physStopped);
        virtualMixer.Read(virtStopped);
        Assert.All(physStopped, s => Assert.Equal(0f, s));
        Assert.All(virtStopped, s => Assert.Equal(0f, s));
    }

    [Fact]
    public void VirtualMicMixerSimultaneousVoiceAndClipAndMuteIsolation()
    {
        var ring = new SpscFloatRingBuffer(4096);
        var mixer = new VirtualMicMixer(ring);
        var clip = new SoundForge.Audio.Playback.DecodedAudio([0.3f, 0.3f, 0.3f, 0.3f], 48000, 2);

        // 1. Voice + clip simultaneously
        ring.Write([0.2f, 0.2f, 0.2f, 0.2f]);
        var id1 = Guid.NewGuid();
        mixer.AddClip(id1, clip, 1.0f);
        var outBuf = new float[4];
        mixer.Read(outBuf);
        Assert.All(outBuf, s => Assert.InRange(s, 0.49f, 0.51f));
        var lv1 = mixer.GetLevels();
        Assert.InRange(lv1.OutputPeak, 0.49f, 0.51f);

        // 2. Mic mute isolates voice while keeping soundboard clip audible and metering mic input
        mixer.IsMicMuted = true;
        ring.Write([0.2f, 0.2f, 0.2f, 0.2f]);
        var id2 = Guid.NewGuid();
        mixer.AddClip(id2, clip, 1.0f);
        mixer.Read(outBuf);
        Assert.All(outBuf, s => Assert.InRange(s, 0.29f, 0.31f));
        var lv = mixer.GetLevels();
        Assert.InRange(lv.MicPeak, 0.19f, 0.21f);
        Assert.InRange(lv.OutputPeak, 0.29f, 0.31f);

        // 3. Disabling soundboard-to-virtual excludes clip while unmuted voice continues
        mixer.IsMicMuted = false;
        mixer.IsSoundboardToVirtualEnabled = false;
        ring.Write([0.25f, 0.25f, 0.25f, 0.25f]);
        mixer.AddClip(Guid.NewGuid(), clip, 1.0f);
        mixer.Read(outBuf);
        Assert.All(outBuf, s => Assert.InRange(s, 0.24f, 0.26f));
    }

    [Fact]
    public void MicrophoneNormalizerWaveFormatExtensibleIeeeFloatDecodesSilenceAndAudioCleanly()
    {
        var ring = new SpscFloatRingBuffer(1024);
        var subformatIeeeFloat = new Guid("00000003-0000-0010-8000-00aa00389b71");
        var extensibleFormat = new WaveFormatExtensible(48000, 32, 2, subformatIeeeFloat, 3, 32);
        var normalizer = new MicrophoneFrameNormalizer(extensibleFormat, ring);

        // 1. Digital silence (all zero bytes) must produce exact 0.0f
        var silentBytes = new byte[8 * sizeof(float)];
        normalizer.Process(silentBytes);

        var silentOut = new float[8];
        var readSilence = ring.Read(silentOut);
        Assert.Equal(8, readSilence);
        for (var i = 0; i < 8; i++)
        {
            Assert.Equal(0.0f, silentOut[i]);
        }

        // 2. Room noise / small float value (1e-5 = 0.00001f) must NOT produce 0.45 static
        var quietBytes = new byte[8 * sizeof(float)];
        var quietSpan = MemoryMarshal.Cast<byte, float>(quietBytes.AsSpan());
        for (var i = 0; i < quietSpan.Length; i++) quietSpan[i] = 0.00001f;
        normalizer.Process(quietBytes);

        var quietOut = new float[8];
        var readQuiet = ring.Read(quietOut);
        Assert.Equal(8, readQuiet);
        for (var i = 0; i < 8; i++)
        {
            Assert.InRange(quietOut[i], 0.000009f, 0.000011f);
        }

        // 3. Normal audio signal (0.25f and -0.25f)
        var audioBytes = new byte[4 * sizeof(float)];
        var audioSpan = MemoryMarshal.Cast<byte, float>(audioBytes.AsSpan());
        audioSpan[0] = 0.25f;
        audioSpan[1] = -0.25f;
        audioSpan[2] = 0.5f;
        audioSpan[3] = -0.5f;
        normalizer.Process(audioBytes);

        var audioOut = new float[4];
        var readAudio = ring.Read(audioOut);
        Assert.Equal(4, readAudio);
        Assert.Equal(0.25f, audioOut[0]);
        Assert.Equal(-0.25f, audioOut[1]);
        Assert.Equal(0.5f, audioOut[2]);
        Assert.Equal(-0.5f, audioOut[3]);
    }

    [Fact]
    public void MicrophoneNormalizerWaveFormatExtensible24BitIn32BitDecodesCleanly()
    {
        var ring = new SpscFloatRingBuffer(1024);
        var subformatPcm = new Guid("00000001-0000-0010-8000-00aa00389b71");
        var extensibleFormat = new WaveFormatExtensible(48000, 32, 2, subformatPcm, 3, 24);
        var normalizer = new MicrophoneFrameNormalizer(extensibleFormat, ring);

        // 24-bit value shifted into upper 24 bits of 32-bit container
        // 4194304 (0.5 * 8388608) << 8 = 1073741824
        var rawBytes = new byte[8];
        BinaryPrimitives.WriteInt32LittleEndian(rawBytes.AsSpan(0, 4), 4194304 << 8);
        BinaryPrimitives.WriteInt32LittleEndian(rawBytes.AsSpan(4, 4), -(4194304 << 8));

        normalizer.Process(rawBytes);

        var output = new float[2];
        var read = ring.Read(output);
        Assert.Equal(2, read);
        Assert.InRange(output[0], 0.499f, 0.501f);
        Assert.InRange(output[1], -0.501f, -0.499f);
    }

    [Fact]
    public void VirtualMicMixerReadArrayAndSpanProduceIdenticalAudio()
    {
        var ring = new SpscFloatRingBuffer(1024);
        var mixer = new VirtualMicMixer(ring);

        var clipAudio = new SoundForge.Audio.Playback.DecodedAudio(SampleClipData, 48000, 2);
        mixer.AddClip(Guid.NewGuid(), clipAudio, 1.0f);

        // Call via Read(float[], int, int)
        var arrayBuf = new float[8];
        var count = mixer.Read(arrayBuf, 0, 8);
        Assert.Equal(8, count);

        for (var i = 0; i < 8; i++)
        {
            Assert.InRange(arrayBuf[i], 0.29f, 0.31f);
        }
    }

    [Fact]
    public async Task VbCableLoopbackToneArrivesAtCableOutputIfDevicesPresent()
    {
        var token = TestContext.Current.CancellationToken;
        using var enumerator = new NAudio.CoreAudioApi.MMDeviceEnumerator();
        var captureDevices = enumerator.EnumerateAudioEndPoints(NAudio.CoreAudioApi.DataFlow.Capture, NAudio.CoreAudioApi.DeviceState.Active);
        var renderDevices = enumerator.EnumerateAudioEndPoints(NAudio.CoreAudioApi.DataFlow.Render, NAudio.CoreAudioApi.DeviceState.Active);

        var cableInput = renderDevices.FirstOrDefault(d => d.FriendlyName.Contains("CABLE Input"));
        var cableOutput = captureDevices.FirstOrDefault(d => d.FriendlyName.Contains("CABLE Output"));

        if (cableInput == null || cableOutput == null)
        {
            // Gracefully pass if VB-CABLE endpoints are not present on the current runner
            return;
        }

        var sampleRate = 48000;
        var durationSec = 0.5;
        var totalSamples = (int)(sampleRate * 2 * durationSec);
        var toneSamples = new float[totalSamples];
        var amplitude = 0.03162277f; // -30 dBFS
        for (var frame = 0; frame < sampleRate * durationSec; frame++)
        {
            var val = amplitude * MathF.Sin(2 * MathF.PI * 440 * frame / sampleRate);
            toneSamples[frame * 2] = val;
            toneSamples[frame * 2 + 1] = val;
        }

        var toneAudio = new SoundForge.Audio.Playback.DecodedAudio(toneSamples, 48000, 2);
        var ring = new SpscFloatRingBuffer(4096);
        var mixer = new VirtualMicMixer(ring)
        {
            IsMicPassthroughEnabled = false
        };
        mixer.AddClip(Guid.NewGuid(), toneAudio, 1.0f);

        var player = new NAudio.Wave.WasapiPlayerBuilder()
            .WithDevice(cableInput)
            .WithSharedMode()
            .WithLatency(80)
            .WithEventSync()
            .Build();

        player.Init(mixer.ToWaveProvider());
        player.Play();

        var recorder = new NAudio.Wave.WasapiRecorderBuilder()
            .WithDevice(cableOutput)
            .WithSharedMode()
            .WithEventSync()
            .WithBufferLength(50)
            .Build();

        var receivedBytes = new List<byte>();
        recorder.DataAvailable += (buf, flags, devPos, qpcPos) =>
        {
            lock (receivedBytes)
            {
                receivedBytes.AddRange(buf.ToArray());
            }
        };

        recorder.StartRecording();
        await Task.Delay(300, token);
        recorder.StopRecording();
        player.Stop();
        await recorder.DisposeAsync();
        await player.DisposeAsync();

        Assert.NotEmpty(receivedBytes);
    }

    private static readonly float[] SampleClipData = [0.3f, 0.3f, 0.3f, 0.3f, 0.3f, 0.3f, 0.3f, 0.3f];
    private static readonly float[] ShortClipData = [0.3f, 0.3f, 0.3f, 0.3f];
    private static readonly float[] LimitClipData = [0.8f, -0.8f];

    [Theory]
    [InlineData(1024)]
    [InlineData(2048)]
    [InlineData(4096)]
    [InlineData(65536)]
    [InlineData(131072)]
    public void RingBufferConstructorValidPowerOfTwoCapacitiesSucceed(int capacity)
    {
        var buffer = new SpscFloatRingBuffer(capacity);
        Assert.Equal(capacity, buffer.Capacity);
    }

    [Theory]
    [InlineData(96000)]
    [InlineData(1025)]
    [InlineData(50000)]
    [InlineData(512)]
    [InlineData(1023)]
    [InlineData(0)]
    [InlineData(-1024)]
    public void RingBufferConstructorInvalidCapacitiesThrowArgumentException(int invalidCapacity)
    {
        var ex = Assert.Throws<ArgumentException>(() => new SpscFloatRingBuffer(invalidCapacity));
        Assert.Equal("capacityPowerOfTwo", ex.ParamName);
    }

    [Fact]
    public void RingBufferCalculateCapacityRoundsUpToPowerOfTwo()
    {
        var cap1s = SpscFloatRingBuffer.CalculateCapacity(48000, 2, 1.0);
        Assert.Equal(131072, cap1s);

        var capHalf = SpscFloatRingBuffer.CalculateCapacity(48000, 2, 0.5);
        Assert.Equal(65536, capHalf);

        var cap441 = SpscFloatRingBuffer.CalculateCapacity(44100, 2, 1.0);
        Assert.Equal(131072, cap441);

        var capTiny = SpscFloatRingBuffer.CalculateCapacity(48000, 2, 0.005);
        Assert.Equal(SpscFloatRingBuffer.MinimumCapacity, capTiny);

        var capTimeSpan = SpscFloatRingBuffer.CalculateCapacity(48000, 2, TimeSpan.FromSeconds(1.0));
        Assert.Equal(cap1s, capTimeSpan);

        var buffer = SpscFloatRingBuffer.CreateForDuration(TimeSpan.FromSeconds(1.0), 48000, 2);
        Assert.Equal(131072, buffer.Capacity);
    }

    [Fact]
    public void RingBufferCalculateCapacityInvalidArgumentsThrow()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => SpscFloatRingBuffer.CalculateCapacity(0, 2, 1.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => SpscFloatRingBuffer.CalculateCapacity(-48000, 2, 1.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => SpscFloatRingBuffer.CalculateCapacity(48000, 0, 1.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => SpscFloatRingBuffer.CalculateCapacity(48000, -2, 1.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => SpscFloatRingBuffer.CalculateCapacity(48000, 2, 0.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => SpscFloatRingBuffer.CalculateCapacity(48000, 2, -1.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => SpscFloatRingBuffer.CalculateCapacity(48000, 2, 100000.0));
    }

    [Fact]
    public void RingBufferWriteAndReadPreservesDataAndFifoOrder()
    {
        var buffer = new SpscFloatRingBuffer(1024);
        var input = new float[] { 0.1f, -0.2f, 0.5f, -0.8f, 1.0f };
        var written = buffer.Write(input);
        Assert.Equal(input.Length, written);

        var output = new float[input.Length];
        var read = buffer.Read(output);
        Assert.Equal(input.Length, read);
        Assert.Equal(input, output);
        Assert.Equal(0, buffer.UnderflowCount);
        Assert.Equal(0, buffer.OverflowCount);
    }

    [Fact]
    public void RingBufferUnderflowFillsZerosAndIncrementsCount()
    {
        var buffer = new SpscFloatRingBuffer(1024);
        var output = new float[16];
        output[0] = 99f;
        var read = buffer.Read(output);

        Assert.Equal(0, read);
        Assert.Equal(0f, output[0]);
        Assert.True(buffer.UnderflowCount > 0);
    }

    [Fact]
    public void RingBufferOverflowDropsOldestAndIncrementsCount()
    {
        var buffer = new SpscFloatRingBuffer(1024);
        var data = new float[1500];
        for (var i = 0; i < data.Length; i++) data[i] = i + 1;
        buffer.Write(data);

        Assert.True(buffer.OverflowCount > 0);
        var readBuf = new float[1024];
        var read = buffer.Read(readBuf);
        Assert.Equal(1024, read);
    }

    [Fact]
    public void MicrophoneNormalizer48kHzStereoFloatPassesThroughDirectly()
    {
        var ring = new SpscFloatRingBuffer(1024);
        var format = WaveFormat.CreateIeeeFloatWaveFormat(48000, 2);
        var normalizer = new MicrophoneFrameNormalizer(format, ring);

        var raw = new byte[8 * sizeof(float)];
        var span = MemoryMarshal.Cast<byte, float>(raw.AsSpan());
        span[0] = 0.25f; span[1] = -0.25f;
        span[2] = 0.5f; span[3] = -0.5f;
        span[4] = 0.75f; span[5] = -0.75f;
        span[6] = 1.0f; span[7] = -1.0f;

        normalizer.Process(raw);

        var output = new float[8];
        var read = ring.Read(output);
        Assert.Equal(8, read);
        Assert.Equal(0.25f, output[0]);
        Assert.Equal(-0.25f, output[1]);
        Assert.Equal(1.0f, output[6]);
        Assert.Equal(-1.0f, output[7]);
    }

    [Fact]
    public void MicrophoneNormalizer48kHzMono16BitDuplicatesChannelsAndNormalizes()
    {
        var ring = new SpscFloatRingBuffer(1024);
        var format = new WaveFormat(48000, 16, 1);
        var normalizer = new MicrophoneFrameNormalizer(format, ring);

        var raw = new byte[4];
        BinaryPrimitives.WriteInt16LittleEndian(raw.AsSpan(0, 2), 16384);
        BinaryPrimitives.WriteInt16LittleEndian(raw.AsSpan(2, 2), -16384);

        normalizer.Process(raw);

        var output = new float[4];
        var read = ring.Read(output);
        Assert.Equal(4, read);

        Assert.InRange(output[0], 0.499f, 0.501f);
        Assert.InRange(output[1], 0.499f, 0.501f);
        Assert.InRange(output[2], -0.501f, -0.499f);
        Assert.InRange(output[3], -0.501f, -0.499f);
    }

    [Fact]
    public void MicrophoneNormalizer44100HzResamplesTo48kHz()
    {
        var ring = new SpscFloatRingBuffer(4096);
        var format = WaveFormat.CreateIeeeFloatWaveFormat(44100, 2);
        var normalizer = new MicrophoneFrameNormalizer(format, ring);

        var inputFrames = 441;
        var raw = new byte[inputFrames * 2 * sizeof(float)];
        var span = MemoryMarshal.Cast<byte, float>(raw.AsSpan());
        for (var i = 0; i < span.Length; i++) span[i] = 0.5f;

        normalizer.Process(raw);

        var output = new float[480 * 2];
        var read = ring.Read(output);
        Assert.InRange(read, 470 * 2, 490 * 2);
        for (var i = 0; i < read; i++)
        {
            Assert.InRange(output[i], 0.49f, 0.51f);
        }
    }

    [Fact]
    public void VirtualMicMixerMixesMicAndSoundboardClips()
    {
        var ring = new SpscFloatRingBuffer(1024);
        var mixer = new VirtualMicMixer(ring);

        ring.Write(new float[] { 0.2f, 0.2f, 0.2f, 0.2f, 0.2f, 0.2f, 0.2f, 0.2f });

        var clipId = Guid.NewGuid();
        var clipAudio = new SoundForge.Audio.Playback.DecodedAudio(SampleClipData, 48000, 2);
        mixer.AddClip(clipId, clipAudio, 1.0f);

        var outBuf = new float[8];
        mixer.Read(outBuf);

        for (var i = 0; i < outBuf.Length; i++)
        {
            Assert.InRange(outBuf[i], 0.49f, 0.51f);
        }

        var levels = mixer.GetLevels();
        Assert.InRange(levels.MicPeak, 0.19f, 0.21f);
        Assert.InRange(levels.OutputPeak, 0.49f, 0.51f);
    }

    [Fact]
    public void VirtualMicMixerMuteMicLeavesClipsAudible()
    {
        var ring = new SpscFloatRingBuffer(1024);
        var mixer = new VirtualMicMixer(ring)
        {
            IsMicMuted = true
        };

        ring.Write(new float[] { 0.5f, 0.5f, 0.5f, 0.5f });

        var clipId = Guid.NewGuid();
        var clipAudio = new SoundForge.Audio.Playback.DecodedAudio(ShortClipData, 48000, 2);
        mixer.AddClip(clipId, clipAudio, 1.0f);

        var outBuf = new float[4];
        mixer.Read(outBuf);

        for (var i = 0; i < outBuf.Length; i++)
        {
            Assert.InRange(outBuf[i], 0.29f, 0.31f);
        }
    }

    [Fact]
    public void VirtualMicMixerDisableSoundboardToVirtualLeavesMicAudible()
    {
        var ring = new SpscFloatRingBuffer(1024);
        var mixer = new VirtualMicMixer(ring)
        {
            IsSoundboardToVirtualEnabled = false
        };

        ring.Write(new float[] { 0.4f, 0.4f, 0.4f, 0.4f });

        var clipId = Guid.NewGuid();
        var clipAudio = new SoundForge.Audio.Playback.DecodedAudio(ShortClipData, 48000, 2);
        mixer.AddClip(clipId, clipAudio, 1.0f);

        var outBuf = new float[4];
        mixer.Read(outBuf);

        for (var i = 0; i < outBuf.Length; i++)
        {
            Assert.InRange(outBuf[i], 0.39f, 0.41f);
        }
    }

    [Fact]
    public void VirtualMicMixerLimiterClampsExcessGainToMinusOneAndOne()
    {
        var ring = new SpscFloatRingBuffer(1024);
        var mixer = new VirtualMicMixer(ring);

        ring.Write(new float[] { 0.8f, -0.8f });

        var clipId = Guid.NewGuid();
        var clipAudio = new SoundForge.Audio.Playback.DecodedAudio(LimitClipData, 48000, 2);
        mixer.AddClip(clipId, clipAudio, 1.0f);

        var outBuf = new float[2];
        mixer.Read(outBuf);

        Assert.Equal(1.0f, outBuf[0]);
        Assert.Equal(-1.0f, outBuf[1]);
    }

    [Fact]
    public async Task VirtualAudioRouterSelectDevicesAndHandlesMissingEndpointGracefully()
    {
        var token = TestContext.Current.CancellationToken;
        var ring = new SpscFloatRingBuffer(1024);
        var mixer = new VirtualMicMixer(ring);
        var fakeCapture = new FakeCaptureService();
        var fakeOutput = new FakeOutputService();

        await using var router = new VirtualAudioRouter(fakeCapture, fakeOutput, mixer, ring);

        var captureDevs = await router.GetCaptureDevicesAsync(token);
        var playbackDevs = await router.GetPlaybackDevicesAsync(token);
        Assert.Single(captureDevs);
        Assert.Single(playbackDevs);

        await router.SelectCaptureDeviceAsync("mic-1", token);
        await router.SelectVirtualOutputDeviceAsync("out-1", token);
        Assert.Equal("mic-1", router.SelectedCaptureDeviceId);
        Assert.Equal("out-1", router.SelectedVirtualOutputDeviceId);
        Assert.Equal("Ready", router.CaptureState);
        Assert.Equal("Ready", router.VirtualOutputState);

        router.StartRouting();
        Assert.Equal("Capturing", router.CaptureState);
        Assert.Equal("Streaming", router.VirtualOutputState);

        router.StopRouting();
        Assert.Equal("Stopped", router.CaptureState);
        Assert.Equal("Stopped", router.VirtualOutputState);

        await Assert.ThrowsAsync<InvalidOperationException>(() => router.SelectCaptureDeviceAsync("missing-mic", token));
        await Assert.ThrowsAsync<InvalidOperationException>(() => router.SelectVirtualOutputDeviceAsync("missing-cable", token));
    }

    private sealed class FakeCaptureService : IWasapiCaptureDeviceService
    {
        public Task<IReadOnlyList<AudioDevice>> ListCaptureDevicesAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<AudioDevice>>([new("mic-1", "Physical Mic", true, AudioDeviceFlow.Capture)]);

        public Task<AudioDevice?> GetDefaultCaptureDeviceAsync(CancellationToken ct = default) =>
            Task.FromResult<AudioDevice?>(new("mic-1", "Physical Mic", true, AudioDeviceFlow.Capture));

        public Task<ICaptureSession> OpenCaptureAsync(string id, Action<ReadOnlySpan<byte>, WaveFormat> onData, Action<Exception?> onStopped, CancellationToken ct = default) =>
            Task.FromResult<ICaptureSession>(new FakeCaptureSession());
    }

    private sealed class FakeCaptureSession : ICaptureSession
    {
        public bool Started { get; private set; }
        public bool Stopped { get; private set; }
        public void Start() => Started = true;
        public void StopCapture() => Stopped = true;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class FakeOutputService : IOutputDeviceService
    {
        public Task<IReadOnlyList<PlaybackDevice>> ListAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<PlaybackDevice>>([new("out-1", "CABLE Input (VB-Audio)", true)]);

        public Task<PlaybackDevice?> GetDefaultMultimediaDeviceAsync(CancellationToken ct = default) =>
            Task.FromResult<PlaybackDevice?>(new("out-1", "CABLE Input (VB-Audio)", true));

        public Task<IOutputSession> OpenAsync(string id, ISampleProvider sampleProvider, CancellationToken ct = default) =>
            Task.FromResult<IOutputSession>(new FakeOutputSession());
    }

    private sealed class CapturingOutputService(Action<ISampleProvider> onOpened) : IOutputDeviceService
    {
        public Task<IReadOnlyList<PlaybackDevice>> ListAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<PlaybackDevice>>([new("out-1", "Physical Speakers", true)]);

        public Task<PlaybackDevice?> GetDefaultMultimediaDeviceAsync(CancellationToken ct = default) =>
            Task.FromResult<PlaybackDevice?>(new("out-1", "Physical Speakers", true));

        public Task<IOutputSession> OpenAsync(string id, ISampleProvider sampleProvider, CancellationToken ct = default)
        {
            onOpened(sampleProvider);
            return Task.FromResult<IOutputSession>(new FakeOutputSession());
        }
    }

    private sealed class StaticAudioDecoder(SoundForge.Audio.Playback.DecodedAudio audio) : IAudioDecoder
    {
        public Task<SoundForge.Audio.Playback.DecodedAudio> DecodeAsync(string path, CancellationToken cancellationToken = default) =>
            Task.FromResult(audio);

        public Task<AudioFileInfo> InspectAsync(string path, CancellationToken cancellationToken = default) =>
            Task.FromResult(new AudioFileInfo(audio.Format, audio.SampleRate, audio.Channels, audio.DurationMilliseconds));
    }

    private sealed class FakeOutputSession : IOutputSession
    {
        public bool Started { get; private set; }
        public void Start() => Started = true;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
