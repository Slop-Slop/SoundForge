using SoundForge.Core.Models;

namespace SoundForge.Audio.Playback;

/// <summary>
/// Lock-free, bounded Single-Producer Single-Consumer (SPSC) ring buffer for float samples.
/// Thread-safe for one producer (microphone capture) and one consumer (real-time render callback).
/// </summary>
public sealed class SpscFloatRingBuffer
{
    public const int MinimumCapacity = 1024;
    public const int MaximumCapacity = 0x40000000; // 2^30 = 1,073,741,824 samples (~6.2 hours at 48kHz stereo)

    private readonly float[] _buffer;
    private readonly int _mask;
    private long _writePos;
    private long _readPos;
    private long _overflowCount;
    private long _underflowCount;

    public SpscFloatRingBuffer(int capacityPowerOfTwo = 65536)
    {
        if (capacityPowerOfTwo < MinimumCapacity || (capacityPowerOfTwo & (capacityPowerOfTwo - 1)) != 0)
            throw new ArgumentException("Capacity must be a power of two and at least 1024.", nameof(capacityPowerOfTwo));

        _buffer = new float[capacityPowerOfTwo];
        _mask = capacityPowerOfTwo - 1;
    }

    public int Capacity => _buffer.Length;
    public long OverflowCount => Volatile.Read(ref _overflowCount);
    public long UnderflowCount => Volatile.Read(ref _underflowCount);

    public int AvailableRead
    {
        get
        {
            var write = Volatile.Read(ref _writePos);
            var read = Volatile.Read(ref _readPos);
            return (int)Math.Max(0, write - read);
        }
    }

    /// <summary>
    /// Calculates the required buffer capacity in samples by taking sample rate, channel count,
    /// and buffering duration, safely rounding up to the next power of two (minimum 1024).
    /// </summary>
    public static int CalculateCapacity(int sampleRate, int channels, double bufferDurationSeconds = 1.0)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(sampleRate, 0);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(channels, 0);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(bufferDurationSeconds, 0.0);

        var requiredDouble = sampleRate * (double)channels * bufferDurationSeconds;
        if (double.IsNaN(requiredDouble) || double.IsInfinity(requiredDouble) || requiredDouble > MaximumCapacity)
        {
            throw new ArgumentOutOfRangeException(nameof(bufferDurationSeconds), "Buffer duration or audio parameters exceed allowable capacity limits.");
        }

        var requiredSamples = (long)Math.Ceiling(requiredDouble);
        return RoundUpToPowerOfTwo(requiredSamples);
    }

    /// <summary>
    /// Calculates the required buffer capacity in samples for a given duration.
    /// </summary>
    public static int CalculateCapacity(int sampleRate, int channels, TimeSpan bufferDuration) =>
        CalculateCapacity(sampleRate, channels, bufferDuration.TotalSeconds);

    /// <summary>
    /// Safely rounds a sample count up to the next power of two, enforcing MinimumCapacity (1024).
    /// </summary>
    public static int RoundUpToPowerOfTwo(long value)
    {
        if (value <= MinimumCapacity)
        {
            return MinimumCapacity;
        }

        if (value > MaximumCapacity)
        {
            throw new ArgumentOutOfRangeException(nameof(value), "Value exceeds maximum allowable power-of-two buffer capacity.");
        }

        return (int)System.Numerics.BitOperations.RoundUpToPowerOf2((uint)value);
    }

    /// <summary>
    /// Helper factory that creates an SPSC ring buffer sized for the given duration, sample rate, and channels.
    /// </summary>
    public static SpscFloatRingBuffer CreateForDuration(
        TimeSpan duration,
        int sampleRate = DecodedAudio.InternalSampleRate,
        int channels = DecodedAudio.InternalChannels)
    {
        var capacity = CalculateCapacity(sampleRate, channels, duration);
        return new SpscFloatRingBuffer(capacity);
    }

    public int Write(ReadOnlySpan<float> samples)
    {
        if (samples.IsEmpty) return 0;
        var write = Volatile.Read(ref _writePos);
        var read = Volatile.Read(ref _readPos);
        var availableSpace = _buffer.Length - (int)(write - read);

        if (samples.Length > availableSpace)
        {
            var drop = samples.Length - availableSpace;
            Volatile.Write(ref _readPos, read + drop);
            Interlocked.Add(ref _overflowCount, drop);
        }

        for (var i = 0; i < samples.Length; i++)
        {
            _buffer[(int)((write + i) & _mask)] = samples[i];
        }

        Volatile.Write(ref _writePos, write + samples.Length);
        return samples.Length;
    }

    public int Read(Span<float> destination)
    {
        if (destination.IsEmpty) return 0;
        var write = Volatile.Read(ref _writePos);
        var read = Volatile.Read(ref _readPos);
        var available = (int)Math.Max(0, write - read);
        var toRead = Math.Min(destination.Length, available);

        for (var i = 0; i < toRead; i++)
        {
            destination[i] = _buffer[(int)((read + i) & _mask)];
        }

        if (toRead < destination.Length)
        {
            destination[toRead..].Clear();
            var underflow = destination.Length - toRead;
            Interlocked.Add(ref _underflowCount, underflow);
        }

        Volatile.Write(ref _readPos, read + toRead);
        return toRead;
    }

    public void Reset()
    {
        var write = Volatile.Read(ref _writePos);
        Volatile.Write(ref _readPos, write);
    }
}
