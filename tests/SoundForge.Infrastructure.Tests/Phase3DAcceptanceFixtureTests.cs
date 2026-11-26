using NAudio.Wave;
using Xunit;

namespace SoundForge.Infrastructure.Tests;

public sealed class Phase3DAcceptanceFixtureTests
{
    [Fact]
    public void ExportAcceptanceFixturesWhenRequested()
    {
        var targetDir = Environment.GetEnvironmentVariable("SOUNDFORGE_FIXTURE_OUTPUT_DIR");
        if (string.IsNullOrWhiteSpace(targetDir)) return;

        Directory.CreateDirectory(targetDir);

        // 1. Generate 48kHz stereo PCM WAV (2 seconds of 440 Hz tone)
        var wavPath = Path.Combine(targetDir, "fmt-wav.wav");
        WritePcm(wavPath, 48000, 2, 440, 2.0);

        // 2. Encode to MP3 using Windows Media Foundation
        var mp3Path = Path.Combine(targetDir, "fmt-mp3.mp3");
        using (var reader = new WaveFileReader(wavPath))
        {
            MediaFoundationEncoder.EncodeToMp3(reader, mp3Path);
        }

        // 3. Encode to FLAC using Windows Media Foundation
        var flacPath = Path.Combine(targetDir, "fmt-flac.flac");
        using (var reader = new WaveFileReader(wavPath))
        {
            MediaFoundationEncoder.EncodeToFlac(reader, flacPath);
        }

        // 4. Encode to AAC / M4A using Windows Media Foundation
        var m4aPath = Path.Combine(targetDir, "fmt-m4a.m4a");
        using (var reader = new WaveFileReader(wavPath))
        {
            MediaFoundationEncoder.EncodeToAac(reader, m4aPath);
        }

        // 5. Copy Vorbis OGG fixture
        var oggFixture = Path.Combine(AppContext.BaseDirectory, "Fixtures", "naudio-vorbis-generated-stereo.ogg");
        var oggPath = Path.Combine(targetDir, "fmt-ogg.ogg");
        File.Copy(oggFixture, oggPath, overwrite: true);

        // 6. Corrupt file (declared as .wav but corrupt text content)
        var corruptPath = Path.Combine(targetDir, "corrupt.wav");
        File.WriteAllText(corruptPath, "this is not a valid audio file -- corrupt payload for testing");

        // 7. Duplicate file (same content as wavPath but different filename)
        var dupPath = Path.Combine(targetDir, "duplicate-tone.wav");
        File.Copy(wavPath, dupPath, overwrite: true);

        // 8. Batch new file (different audio so different SHA256)
        var batchWavPath = Path.Combine(targetDir, "batch-valid.wav");
        WritePcm(batchWavPath, 48000, 2, 880, 1.5);

        // 9. Batch corrupt file
        var batchCorruptPath = Path.Combine(targetDir, "batch-corrupt.wav");
        File.WriteAllText(batchCorruptPath, "corrupted batch item");

        // 10. Unsupported format file
        var txtPath = Path.Combine(targetDir, "unsupported.txt");
        File.WriteAllText(txtPath, "unsupported format text");

        Assert.True(File.Exists(wavPath));
        Assert.True(File.Exists(mp3Path));
        Assert.True(File.Exists(flacPath));
        Assert.True(File.Exists(m4aPath));
        Assert.True(File.Exists(oggPath));
    }

    private static void WritePcm(string path, int rate, int channels, double frequency, double durationSeconds)
    {
        using var writer = new WaveFileWriter(path, new WaveFormat(rate, 16, channels));
        var totalFrames = (int)(rate * durationSeconds);
        var bytes = new byte[totalFrames * channels * 2];
        for (var frame = 0; frame < totalFrames; frame++)
        {
            var value = (short)(Math.Sin(frame * 2 * Math.PI * frequency / rate) * 12000);
            for (var ch = 0; ch < channels; ch++)
            {
                BitConverter.TryWriteBytes(bytes.AsSpan((frame * channels + ch) * 2, 2), value);
            }
        }
        writer.Write(bytes, 0, bytes.Length);
    }
}
