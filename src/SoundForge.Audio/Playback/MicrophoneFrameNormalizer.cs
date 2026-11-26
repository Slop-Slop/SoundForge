using System.Buffers.Binary;
using NAudio.Wave;
using SoundForge.Core.Models;

namespace SoundForge.Audio.Playback;

/// <summary>
/// Pre-allocated, zero-allocation converter that normalizes incoming capture bytes
/// of arbitrary sample rates, channels, and bit-depths (including IEEE float, WaveFormatExtensible,
/// 16-bit PCM, 24-bit PCM, and 24-bit-in-32-bit slot) into 48 kHz stereo float frames
/// and pushes them into an SPSC ring buffer.
/// </summary>
public sealed class MicrophoneFrameNormalizer
{
    private static readonly Guid SubtypeIeeeFloat = new("00000003-0000-0010-8000-00aa00389b71");
    private static readonly Guid SubtypePcm = new("00000001-0000-0010-8000-00aa00389b71");

    private readonly SpscFloatRingBuffer _destination;
    private readonly WaveFormat _sourceFormat;
    private readonly float[] _sourceStereoBuffer;
    private readonly float[] _resampledBuffer;
    private readonly bool _isFloat;
    private readonly bool _is24BitIn32;
    private readonly int _bytesPerSample;
    private readonly int _channels;
    private readonly int _blockAlign;
    private readonly bool _isSameSampleRate;
    private double _resampleFraction;

    public MicrophoneFrameNormalizer(WaveFormat sourceFormat, SpscFloatRingBuffer destination)
    {
        _sourceFormat = sourceFormat ?? throw new ArgumentNullException(nameof(sourceFormat));
        _destination = destination ?? throw new ArgumentNullException(nameof(destination));

        _bytesPerSample = sourceFormat.BitsPerSample / 8;
        _channels = Math.Max(1, sourceFormat.Channels);
        _blockAlign = sourceFormat.BlockAlign > 0 ? sourceFormat.BlockAlign : _bytesPerSample * _channels;
        _isSameSampleRate = sourceFormat.SampleRate == DecodedAudio.InternalSampleRate;

        // Check if format is IEEE Float (standard or extensible)
        if (sourceFormat.Encoding == WaveFormatEncoding.IeeeFloat)
        {
            _isFloat = true;
        }
        else if (sourceFormat is WaveFormatExtensible ext)
        {
            if (ext.SubFormat == SubtypeIeeeFloat)
            {
                _isFloat = true;
            }
            else if (ext.SubFormat == SubtypePcm && _bytesPerSample == 4)
            {
                _is24BitIn32 = true;
            }
        }
        else if (sourceFormat.Encoding == WaveFormatEncoding.Extensible && _bytesPerSample == 4)
        {
            // Fallback for extensible format where subformat might match IEEE float
            _isFloat = true;
        }

        // Allocate generous working buffers (at least 1 second of audio at source rate)
        var maxFrames = Math.Max(sourceFormat.SampleRate, DecodedAudio.InternalSampleRate);
        _sourceStereoBuffer = new float[maxFrames * 2];
        _resampledBuffer = new float[maxFrames * 2];
    }

    public void Process(ReadOnlySpan<byte> rawBytes)
    {
        if (rawBytes.IsEmpty || _bytesPerSample <= 0 || _blockAlign <= 0) return;

        var frameCount = rawBytes.Length / _blockAlign;
        if (frameCount <= 0) return;

        var framesToProcess = Math.Min(frameCount, _sourceStereoBuffer.Length / 2);

        // Step 1: Decode to stereo float in source sample rate
        for (var frame = 0; frame < framesToProcess; frame++)
        {
            var offset = frame * _blockAlign;
            float left;
            float right;

            if (_isFloat && _bytesPerSample == 4)
            {
                var ch0Bits = BinaryPrimitives.ReadUInt32LittleEndian(rawBytes.Slice(offset, 4));
                var ch0 = BitConverter.UInt32BitsToSingle(ch0Bits);
                left = float.IsFinite(ch0) ? ch0 : 0f;

                if (_channels > 1)
                {
                    var ch1Bits = BinaryPrimitives.ReadUInt32LittleEndian(rawBytes.Slice(offset + 4, 4));
                    var ch1 = BitConverter.UInt32BitsToSingle(ch1Bits);
                    right = float.IsFinite(ch1) ? ch1 : 0f;
                }
                else
                {
                    right = left;
                }
            }
            else if (_bytesPerSample == 2)
            {
                var ch0 = BinaryPrimitives.ReadInt16LittleEndian(rawBytes.Slice(offset, 2)) / 32768.0f;
                var ch1 = _channels > 1
                    ? BinaryPrimitives.ReadInt16LittleEndian(rawBytes.Slice(offset + 2, 2)) / 32768.0f
                    : ch0;
                left = ch0;
                right = ch1;
            }
            else if (_bytesPerSample == 3)
            {
                var b0 = rawBytes[offset];
                var b1 = rawBytes[offset + 1];
                var b2 = (sbyte)rawBytes[offset + 2];
                var val0 = (b0 | (b1 << 8) | (b2 << 16));
                left = val0 / 8388608.0f;
                if (_channels > 1)
                {
                    var b3 = rawBytes[offset + 3];
                    var b4 = rawBytes[offset + 4];
                    var b5 = (sbyte)rawBytes[offset + 5];
                    var val1 = (b3 | (b4 << 8) | (b5 << 16));
                    right = val1 / 8388608.0f;
                }
                else
                {
                    right = left;
                }
            }
            else if (_bytesPerSample == 4)
            {
                var raw0 = BinaryPrimitives.ReadInt32LittleEndian(rawBytes.Slice(offset, 4));
                var raw1 = _channels > 1
                    ? BinaryPrimitives.ReadInt32LittleEndian(rawBytes.Slice(offset + 4, 4))
                    : raw0;

                if (_is24BitIn32)
                {
                    left = (raw0 >> 8) / 8388608.0f;
                    right = (raw1 >> 8) / 8388608.0f;
                }
                else
                {
                    left = raw0 / 2147483648.0f;
                    right = raw1 / 2147483648.0f;
                }
            }
            else
            {
                left = 0f;
                right = 0f;
            }

            _sourceStereoBuffer[frame * 2] = left;
            _sourceStereoBuffer[frame * 2 + 1] = right;
        }

        // Step 2: If already 48 kHz, write directly to ring buffer
        if (_isSameSampleRate)
        {
            _destination.Write(_sourceStereoBuffer.AsSpan(0, framesToProcess * 2));
            return;
        }

        // Step 3: Resample to 48 kHz using linear interpolation
        var ratio = (double)_sourceFormat.SampleRate / DecodedAudio.InternalSampleRate;
        var outFrames = 0;
        var maxOutFrames = _resampledBuffer.Length / 2;

        while (outFrames < maxOutFrames)
        {
            var inIndex = (int)_resampleFraction;
            var frac = (float)(_resampleFraction - inIndex);

            if (inIndex >= framesToProcess)
            {
                _resampleFraction -= framesToProcess;
                break;
            }

            var currLeft = _sourceStereoBuffer[inIndex * 2];
            var currRight = _sourceStereoBuffer[inIndex * 2 + 1];

            float nextLeft;
            float nextRight;
            if (inIndex + 1 < framesToProcess)
            {
                nextLeft = _sourceStereoBuffer[(inIndex + 1) * 2];
                nextRight = _sourceStereoBuffer[(inIndex + 1) * 2 + 1];
            }
            else
            {
                nextLeft = currLeft;
                nextRight = currRight;
            }

            _resampledBuffer[outFrames * 2] = currLeft + (nextLeft - currLeft) * frac;
            _resampledBuffer[outFrames * 2 + 1] = currRight + (nextRight - currRight) * frac;
            outFrames++;

            _resampleFraction += ratio;
        }

        if (outFrames > 0)
        {
            _destination.Write(_resampledBuffer.AsSpan(0, outFrames * 2));
        }
    }
}
