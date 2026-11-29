using System.Buffers;
using NAudio.Dsp;
using NAudio.Effects;
using NAudio.Wave;
using SoundForge.Core.Models;

namespace SoundForge.Audio.Playback;

/// <summary>
/// Applies non-destructive, off-callback pitch shifting, varispeed resampling,
/// Echo/Delay, and FDN Reverb processing to decoded 48 kHz stereo floating-point audio buffers.
/// </summary>
public static class AudioClipProcessor
{
    private const int PitchFftFrameSize = 2048;
    private const int PitchOversampling = 16;
    private const int PitchLatencyFrames = PitchFftFrameSize - (PitchFftFrameSize / PitchOversampling); // 1920 frames (40 ms @ 48 kHz)
    private const int ResampleChunkFrames = 4096;
    private const int EffectChunkFrames = 4096;
    private const double MaxEffectTailSeconds = 8.0;
    private const int MaxTotalProcessedFrames = 48_000 * 600; // 10-minute safety ceiling
    private const float TailSilenceThreshold = 0.00025f; // ~ -72 dBFS

    /// <summary>
    /// Processes decoded audio with independent pitch shift (semitones) and varispeed playback rate.
    /// Returns the original <see cref="DecodedAudio"/> instance untouched when all processing is bypassed.
    /// </summary>
    public static DecodedAudio Process(
        DecodedAudio source,
        float playbackSpeed,
        float pitchSemitones,
        CancellationToken cancellationToken = default) =>
        Process(source, playbackSpeed, pitchSemitones, SoundAudioEffects.Default, cancellationToken);

    /// <summary>
    /// Processes decoded audio with pitch shift, playback speed, Echo/Delay, and Reverb.
    /// Returns the original <see cref="DecodedAudio"/> instance untouched when all processing is bypassed.
    /// </summary>
    public static DecodedAudio Process(
        DecodedAudio source,
        float playbackSpeed,
        float pitchSemitones,
        SoundAudioEffects? effects,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);

        var clampedSpeed = SoundProcessingDefaults.ClampPlaybackSpeed(playbackSpeed);
        var clampedPitch = SoundProcessingDefaults.ClampPitchSemitones(pitchSemitones);
        var normalizedEffects = (effects ?? SoundAudioEffects.Default).Normalize();

        if (source.Samples.Length == 0 ||
            (SoundProcessingDefaults.IsIdentity(clampedSpeed, clampedPitch) && !normalizedEffects.HasActiveEffects))
        {
            return source;
        }

        if (source.Channels <= 0 || source.SampleRate <= 0)
        {
            throw new ArgumentException("Source audio must specify positive sample rate and channel count.", nameof(source));
        }

        var working = source.Samples;

        if (MathF.Abs(clampedPitch) >= 0.0001f)
        {
            working = ApplyPitchShift(working, source.SampleRate, source.Channels, clampedPitch, cancellationToken);
        }

        if (MathF.Abs(clampedSpeed - 1.0f) >= 0.0001f)
        {
            working = ApplyPlaybackSpeed(working, source.SampleRate, source.Channels, clampedSpeed, cancellationToken);
        }

        if (normalizedEffects.IsDistortionActive)
        {
            working = ApplyDistortion(working, source.SampleRate, source.Channels, normalizedEffects, cancellationToken);
        }

        if (normalizedEffects.IsDelayActive || normalizedEffects.IsReverbActive)
        {
            working = ApplyTimeEffects(working, source.SampleRate, source.Channels, normalizedEffects, cancellationToken);
        }

        var outputFrames = working.Length / source.Channels;
        var durationMs = (long)Math.Round(outputFrames * 1000.0 / source.SampleRate);

        return source with
        {
            Samples = working,
            DurationMilliseconds = durationMs
        };
    }

    private static float[] ApplyDistortion(
        float[] interleaved,
        int sampleRate,
        int channels,
        SoundAudioEffects effects,
        CancellationToken cancellationToken)
    {
        if (interleaved.Length == 0)
        {
            return interleaved;
        }

        var output = new float[interleaved.Length];
        for (var i = 0; i < interleaved.Length; i++)
        {
            var s = interleaved[i];
            output[i] = float.IsFinite(s) ? s : 0.0f;
        }

        var waveFormat = WaveFormat.CreateIeeeFloatWaveFormat(sampleRate, channels);
        var drive = effects.DistortionDrive;
        var mix = effects.DistortionMix;
        var chunkSamples = EffectChunkFrames * channels;

        if (effects.DistortionType == DistortionType.Bitcrusher)
        {
            var bitcrusher = new BitCrusherEffect
            {
                Bypass = false,
                BitDepth = effects.BitcrusherBitDepth,
                TargetSampleRate = effects.BitcrusherSampleRate >= sampleRate - 1 ? 0 : (int)MathF.Round(effects.BitcrusherSampleRate),
                Smoothing = false,
                Mix = 1.0f
            };
            bitcrusher.Configure(waveFormat);
            WarmUpSmoother(bitcrusher, channels);

            var preGain = 1.0f + drive * 1.5f;
            var dryScratch = ArrayPool<float>.Shared.Rent(chunkSamples);
            try
            {
                for (var offset = 0; offset < output.Length; offset += chunkSamples)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var count = Math.Min(chunkSamples, output.Length - offset);
                    var span = output.AsSpan(offset, count);
                    var drySpan = dryScratch.AsSpan(0, count);
                    span.CopyTo(drySpan);

                    if (preGain > 1.0001f)
                    {
                        for (var i = 0; i < count; i++)
                        {
                            span[i] = Math.Clamp(span[i] * preGain, -1.0f, 1.0f);
                        }
                    }

                    bitcrusher.Process(span);

                    for (var i = 0; i < count; i++)
                    {
                        var blended = (1.0f - mix) * drySpan[i] + mix * span[i];
                        span[i] = float.IsFinite(blended) ? Math.Clamp(blended, -1.0f, 1.0f) : 0.0f;
                    }
                }
            }
            finally
            {
                ArrayPool<float>.Shared.Return(dryScratch);
            }

            return output;
        }

        var saturator = CreateSaturationEffect(effects.DistortionType, drive, mix);
        saturator.Configure(waveFormat);
        WarmUpSmoother(saturator, channels);

        for (var offset = 0; offset < output.Length; offset += chunkSamples)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var count = Math.Min(chunkSamples, output.Length - offset);
            var span = output.AsSpan(offset, count);
            saturator.Process(span);

            for (var i = 0; i < count; i++)
            {
                var sample = span[i];
                span[i] = float.IsFinite(sample) ? Math.Clamp(sample, -1.0f, 1.0f) : 0.0f;
            }
        }

        return output;
    }

    private static SaturationEffect CreateSaturationEffect(DistortionType type, float drive, float mix) => type switch
    {
        DistortionType.SoftClip => new SaturationEffect
        {
            Bypass = false,
            Curve = SaturationCurve.Cubic,
            OversampleFactor = 4,
            DriveDb = drive * 18.0f,
            OutputGainDb = -(drive * 4.5f),
            Mix = mix
        },
        DistortionType.HardClip => new SaturationEffect
        {
            Bypass = false,
            Curve = SaturationCurve.HardClip,
            OversampleFactor = 1,
            DriveDb = drive * 24.0f,
            OutputGainDb = -(drive * 8.0f),
            Mix = mix
        },
        DistortionType.Overdrive => new SaturationEffect
        {
            Bypass = false,
            Curve = SaturationCurve.ArcTan,
            OversampleFactor = 4,
            DriveDb = 6.0f + drive * 24.0f,
            OutputGainDb = -(2.0f + drive * 10.0f),
            Mix = mix
        },
        DistortionType.Saturation => new SaturationEffect
        {
            Bypass = false,
            Curve = SaturationCurve.Tanh,
            OversampleFactor = 4,
            DriveDb = drive * 20.0f,
            OutputGainDb = -(drive * 6.0f),
            Mix = mix
        },
        _ => new SaturationEffect
        {
            Bypass = false,
            Curve = SaturationCurve.Cubic,
            OversampleFactor = 4,
            DriveDb = drive * 18.0f,
            OutputGainDb = -(drive * 4.5f),
            Mix = mix
        }
    };

    private static float[] ApplyTimeEffects(
        float[] interleaved,
        int sampleRate,
        int channels,
        SoundAudioEffects effects,
        CancellationToken cancellationToken)
    {
        var dryFrames = interleaved.Length / channels;
        if (dryFrames == 0)
        {
            return interleaved;
        }

        var tailSeconds = CalculateTailSeconds(effects);
        var maxTailFrames = Math.Max(0, MaxTotalProcessedFrames - dryFrames);
        var tailFrames = Math.Min((int)Math.Ceiling(tailSeconds * sampleRate), maxTailFrames);
        var totalFrames = dryFrames + tailFrames;

        var buffer = new float[totalFrames * channels];
        interleaved.AsSpan().CopyTo(buffer);

        var waveFormat = WaveFormat.CreateIeeeFloatWaveFormat(sampleRate, channels);
        DelayEffect? delay = null;
        FdnReverbEffect? reverb = null;

        if (effects.IsDelayActive)
        {
            delay = new DelayEffect
            {
                Bypass = false,
                TempoSync = false,
                DelayMs = effects.DelayMilliseconds,
                Feedback = effects.DelayFeedback,
                Damping = 0.10f,
                PingPong = false,
                Mix = effects.DelayMix
            };
            delay.Configure(waveFormat);
            WarmUpSmoother(delay, channels);
        }

        if (effects.IsReverbActive)
        {
            reverb = new FdnReverbEffect
            {
                Bypass = false,
                Size = effects.ReverbRoomSize,
                DecaySeconds = effects.ReverbDecaySeconds,
                Damping = 0.30f,
                PreDelayMs = 15.0f,
                Width = 1.0f,
                Mix = effects.ReverbMix
            };
            reverb.Configure(waveFormat);
            WarmUpSmoother(reverb, channels);
        }

        var chunkSamples = EffectChunkFrames * channels;
        for (var offset = 0; offset < buffer.Length; offset += chunkSamples)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var count = Math.Min(chunkSamples, buffer.Length - offset);
            var span = buffer.AsSpan(offset, count);

            delay?.Process(span);
            reverb?.Process(span);

            for (var i = 0; i < count; i++)
            {
                var sample = span[i];
                span[i] = float.IsFinite(sample) ? Math.Clamp(sample, -1.0f, 1.0f) : 0.0f;
            }
        }

        if (tailFrames == 0)
        {
            return buffer;
        }

        var activeEndFrame = FindLastSignificantFrame(buffer, dryFrames, totalFrames, channels);
        if (activeEndFrame < totalFrames)
        {
            var fadeMarginFrames = Math.Min(sampleRate / 50, totalFrames - activeEndFrame); // 20 ms smooth fade tail
            var finalFrames = activeEndFrame + fadeMarginFrames;
            ApplyTailFadeOut(buffer, finalFrames, fadeMarginFrames, channels);
            return buffer.AsSpan(0, finalFrames * channels).ToArray();
        }

        // Capped at MaxEffectTailSeconds: apply a short cosine fade-out so cutoff never clicks
        var capFadeFrames = Math.Min(sampleRate / 50, tailFrames);
        ApplyTailFadeOut(buffer, totalFrames, capFadeFrames, channels);
        return buffer;
    }

    private static double CalculateTailSeconds(SoundAudioEffects effects)
    {
        double tailSeconds = 0.0;

        if (effects.IsDelayActive)
        {
            var delaySeconds = effects.DelayMilliseconds / 1000.0;
            var feedback = effects.DelayFeedback;
            var repeats = feedback < 0.001f
                ? 1
                : (int)Math.Ceiling(Math.Log(0.001) / Math.Log(feedback));
            tailSeconds += delaySeconds * Math.Clamp(repeats, 1, 64);
        }

        if (effects.IsReverbActive)
        {
            tailSeconds += effects.ReverbDecaySeconds + 0.05;
        }

        return Math.Clamp(tailSeconds, 0.0, MaxEffectTailSeconds);
    }

    private static void WarmUpSmoother(AudioEffect effect, int channels)
    {
        var silence = ArrayPool<float>.Shared.Rent(1024 * channels);
        try
        {
            silence.AsSpan(0, 1024 * channels).Clear();
            effect.Process(silence.AsSpan(0, 1024 * channels));
        }
        finally
        {
            ArrayPool<float>.Shared.Return(silence);
        }
    }

    private static int FindLastSignificantFrame(float[] buffer, int dryFrames, int totalFrames, int channels)
    {
        for (var frame = totalFrames - 1; frame >= dryFrames; frame--)
        {
            var start = frame * channels;
            for (var ch = 0; ch < channels; ch++)
            {
                if (MathF.Abs(buffer[start + ch]) > TailSilenceThreshold)
                {
                    return frame + 1;
                }
            }
        }
        return dryFrames;
    }

    private static void ApplyTailFadeOut(float[] buffer, int endFrame, int fadeFrames, int channels)
    {
        if (fadeFrames <= 1 || endFrame < fadeFrames)
        {
            return;
        }

        var startFrame = endFrame - fadeFrames;
        for (var i = 0; i < fadeFrames; i++)
        {
            var gain = 0.5f * (1.0f + MathF.Cos(MathF.PI * i / fadeFrames));
            var baseIdx = (startFrame + i) * channels;
            for (var ch = 0; ch < channels; ch++)
            {
                buffer[baseIdx + ch] *= gain;
            }
        }
    }

    private static float[] ApplyPitchShift(
        float[] interleaved,
        int sampleRate,
        int channels,
        float pitchSemitones,
        CancellationToken cancellationToken)
    {
        var frameCount = interleaved.Length / channels;
        if (frameCount == 0)
        {
            return interleaved;
        }

        var pitchFactor = MathF.Pow(2.0f, pitchSemitones / 12.0f);
        var paddedFrames = frameCount + PitchLatencyFrames;
        var output = new float[frameCount * channels];
        var channelWork = new float[paddedFrames];

        for (var ch = 0; ch < channels; ch++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            Array.Clear(channelWork);
            for (var f = 0; f < frameCount; f++)
            {
                channelWork[f] = interleaved[f * channels + ch];
            }

            var shifter = new SmbPitchShifter();
            shifter.PitchShift(pitchFactor, paddedFrames, PitchFftFrameSize, PitchOversampling, sampleRate, channelWork);

            for (var f = 0; f < frameCount; f++)
            {
                var sample = channelWork[f + PitchLatencyFrames];
                output[f * channels + ch] = float.IsFinite(sample) ? Math.Clamp(sample, -1.0f, 1.0f) : 0.0f;
            }
        }

        return output;
    }

    private static float[] ApplyPlaybackSpeed(
        float[] interleaved,
        int sampleRate,
        int channels,
        float playbackSpeed,
        CancellationToken cancellationToken)
    {
        var inputFrames = interleaved.Length / channels;
        if (inputFrames == 0)
        {
            return interleaved;
        }

        var resampler = new WdlResampler();
        resampler.SetMode(interp: true, filtercnt: 2, sinc: false);
        resampler.SetFeedMode(wantInputDriven: false);
        resampler.SetRates(sampleRate * (double)playbackSpeed, sampleRate);

        var outputWriter = new ArrayBufferWriter<float>((int)Math.Ceiling(inputFrames / (double)playbackSpeed) * channels + 64);
        var chunkSamples = new float[ResampleChunkFrames * channels];
        var inputFrameOffset = 0;
        var flushed = false;

        while (!flushed)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var framesRequested = resampler.ResamplePrepare(ResampleChunkFrames, channels, out var inBuffer);
            var framesAvailable = Math.Min(framesRequested, inputFrames - inputFrameOffset);

            if (framesAvailable > 0)
            {
                interleaved.AsSpan(inputFrameOffset * channels, framesAvailable * channels).CopyTo(inBuffer);
                inputFrameOffset += framesAvailable;
            }

            if (framesAvailable < framesRequested)
            {
                flushed = true;
            }

            var framesProduced = resampler.ResampleOut(chunkSamples, framesAvailable, ResampleChunkFrames, channels);
            if (framesProduced <= 0)
            {
                continue;
            }

            var sampleCount = framesProduced * channels;
            var dest = outputWriter.GetSpan(sampleCount);
            for (var i = 0; i < sampleCount; i++)
            {
                var s = chunkSamples[i];
                dest[i] = float.IsFinite(s) ? Math.Clamp(s, -1.0f, 1.0f) : 0.0f;
            }
            outputWriter.Advance(sampleCount);
        }

        return outputWriter.WrittenSpan.ToArray();
    }
}
