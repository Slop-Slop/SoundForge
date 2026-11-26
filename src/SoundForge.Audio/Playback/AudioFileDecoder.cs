using System.Buffers;
using NAudio.Vorbis;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using SoundForge.Core.Models;

namespace SoundForge.Audio.Playback;

/// <summary>Decodes the formats supported by the playback path to 48 kHz stereo float.</summary>
public sealed class AudioFileDecoder : IAudioDecoder
{
    private static readonly HashSet<string> SupportedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".wav", ".mp3", ".flac", ".ogg", ".m4a"
    };

    public Task<DecodedAudio> DecodeAsync(string path, CancellationToken cancellationToken = default) =>
        Task.Run(() => Decode(path, cancellationToken), cancellationToken);

    public Task<AudioFileInfo> InspectAsync(string path, CancellationToken cancellationToken = default) =>
        Task.Run(() => Inspect(path, cancellationToken), cancellationToken);

    private static DecodedAudio Decode(string path, CancellationToken token)
    {
        try
        {
            using var file = Open(path, token);
            var samples = ReadSamples(file.Provider, retainSamples: true, token);
            if (samples.Length == 0) throw new AudioDecodeException("The audio file contains no decodable samples.");
            return new DecodedAudio(samples, DecodedAudio.InternalSampleRate, DecodedAudio.InternalChannels,
                file.SampleRate, file.Channels, file.DurationMilliseconds, file.Format);
        }
        catch (AudioDecodeException) { throw; }
        catch (OperationCanceledException) { throw; }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            throw new AudioDecodeException($"The audio file could not be decoded: {exception.Message}", exception);
        }
    }

    private static AudioFileInfo Inspect(string path, CancellationToken token)
    {
        try
        {
            using var file = Open(path, token);
            _ = ReadSamples(file.Provider, retainSamples: false, token);
            return new AudioFileInfo(file.Format, file.SampleRate, file.Channels, file.DurationMilliseconds);
        }
        catch (AudioDecodeException) { throw; }
        catch (OperationCanceledException) { throw; }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            throw new AudioDecodeException($"The audio file could not be inspected: {exception.Message}", exception);
        }
    }

    private static OpenedAudioFile Open(string path, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new AudioDecodeException("An audio file path is required.");
        if (!File.Exists(path)) throw new AudioDecodeException($"Audio file was not found: {path}");
        var extension = Path.GetExtension(path);
        if (!SupportedExtensions.Contains(extension)) throw new AudioDecodeException($"The file extension '{extension}' is not supported.");
        token.ThrowIfCancellationRequested();
        var format = IdentifyFormat(path);
        if (format is null) throw new AudioDecodeException("The file contents are not a supported audio format.");
        if (!ExtensionMatchesFormat(extension, format))
            throw new AudioDecodeException($"The file contents are {format}, but the filename extension is '{extension}'.");

        WaveStream? reader = null;
        try
        {
            reader = format == "OGG" ? new VorbisWaveReader(path) : new AudioFileReader(path);
            var sourceRate = reader.WaveFormat.SampleRate;
            var sourceChannels = reader.WaveFormat.Channels;
            if (sourceRate <= 0 || sourceChannels <= 0)
                throw new AudioDecodeException("The audio file reports invalid sample-rate or channel metadata.");
            ISampleProvider provider = reader is ISampleProvider sampleProvider ? sampleProvider : reader.ToSampleProvider();
            if (sourceChannels != 2) provider = new DownmixToStereoSampleProvider(provider);
            if (provider.WaveFormat.SampleRate != DecodedAudio.InternalSampleRate)
                provider = new WdlResamplingSampleProvider(provider, DecodedAudio.InternalSampleRate);
            var duration = reader.TotalTime > TimeSpan.Zero ? (long?)reader.TotalTime.TotalMilliseconds : null;
            var opened = new OpenedAudioFile(reader, provider, sourceRate, sourceChannels, duration, format);
            reader = null;
            return opened;
        }
        catch
        {
            reader?.Dispose();
            throw;
        }
    }

    private static float[] ReadSamples(ISampleProvider provider, bool retainSamples, CancellationToken token)
    {
        var output = retainSamples ? new ArrayBufferWriter<float>() : null;
        var buffer = ArrayPool<float>.Shared.Rent(8192);
        try
        {
            int read;
            while ((read = provider.Read(buffer.AsSpan(0, 8192))) > 0)
            {
                token.ThrowIfCancellationRequested();
                var block = buffer.AsSpan(0, read);
                foreach (var sample in block)
                    if (!float.IsFinite(sample)) throw new AudioDecodeException("The audio file contains invalid non-finite sample data.");
                if (output is not null)
                {
                    block.CopyTo(output.GetSpan(read));
                    output.Advance(read);
                }
            }
        }
        finally { ArrayPool<float>.Shared.Return(buffer); }
        return output?.WrittenSpan.ToArray() ?? [];
    }

    private static string? IdentifyFormat(string path)
    {
        Span<byte> header = stackalloc byte[512];
        using var stream = File.OpenRead(path);
        var read = stream.Read(header);
        if (read < 4) return null;
        var data = header[..read];
        if (data.Length >= 12 && (data[..4].SequenceEqual("RIFF"u8) || data[..4].SequenceEqual("RF64"u8)) && data[8..12].SequenceEqual("WAVE"u8)) return "WAV";
        if (data[..4].SequenceEqual("fLaC"u8)) return "FLAC";
        if (data.Length >= 8 && data[4..8].SequenceEqual("ftyp"u8)) return "M4A";
        if (data[..4].SequenceEqual("OggS"u8)) return data.IndexOf("vorbis"u8) >= 0 ? "OGG" : null;
        if (data[..3].SequenceEqual("ID3"u8)) return "MP3";
        if (data.Length >= 2 && data[0] == 0xFF && (data[1] & 0xE0) == 0xE0) return "MP3";
        return null;
    }

    private static bool ExtensionMatchesFormat(string extension, string format) => format switch
    {
        "WAV" => extension.Equals(".wav", StringComparison.OrdinalIgnoreCase),
        "MP3" => extension.Equals(".mp3", StringComparison.OrdinalIgnoreCase),
        "FLAC" => extension.Equals(".flac", StringComparison.OrdinalIgnoreCase),
        "OGG" => extension.Equals(".ogg", StringComparison.OrdinalIgnoreCase),
        "M4A" => extension.Equals(".m4a", StringComparison.OrdinalIgnoreCase),
        _ => false
    };

    private sealed class OpenedAudioFile(WaveStream reader, ISampleProvider provider, int sampleRate, int channels, long? durationMilliseconds, string format) : IDisposable
    {
        public ISampleProvider Provider { get; } = provider;
        public int SampleRate { get; } = sampleRate;
        public int Channels { get; } = channels;
        public long? DurationMilliseconds { get; } = durationMilliseconds;
        public string Format { get; } = format;
        public void Dispose() => reader.Dispose();
    }

    private sealed class DownmixToStereoSampleProvider(ISampleProvider source) : ISampleProvider
    {
        private readonly float[] _input = new float[16_384];
        public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(source.WaveFormat.SampleRate, 2);

        public int Read(Span<float> buffer)
        {
            var requestedFrames = buffer.Length / 2;
            var channels = source.WaveFormat.Channels;
            var framesPerRead = Math.Min(requestedFrames, _input.Length / channels);
            var read = source.Read(_input.AsSpan(0, framesPerRead * channels));
            var frames = read / channels;
            for (var frame = 0; frame < frames; frame++)
            {
                var start = frame * channels;
                var left = _input[start];
                var right = channels > 1 ? _input[start + 1] : left;
                if (channels > 2)
                {
                    var center = _input[start + 2] * 0.70710678f;
                    left += center;
                    right += center;
                }
                if (channels > 3)
                {
                    var lfe = _input[start + 3] * 0.5f;
                    left += lfe;
                    right += lfe;
                }
                if (channels > 4) left += _input[start + 4] * 0.70710678f;
                if (channels > 5) right += _input[start + 5] * 0.70710678f;
                var normalization = channels > 2 ? 0.5f : 1f;
                buffer[frame * 2] = left * normalization;
                buffer[frame * 2 + 1] = right * normalization;
            }
            return frames * 2;
        }

        public int Read(float[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
    }
}
