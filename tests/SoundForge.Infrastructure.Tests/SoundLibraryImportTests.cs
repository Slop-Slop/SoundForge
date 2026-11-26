using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using NAudio.Wave;
using SoundForge.Audio.Playback;
using SoundForge.Core.Interfaces;
using SoundForge.Core.Models;
using SoundForge.Infrastructure.FileStorage;
using SoundForge.Infrastructure.Persistence;
using Xunit;

namespace SoundForge.Infrastructure.Tests;

public sealed class SoundLibraryImportTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"sf-import-{Guid.NewGuid():N}");
    private readonly string _sourceDirectory = Path.Combine(Path.GetTempPath(), $"sf-source-{Guid.NewGuid():N}");
    private readonly SoundForgeDatabase _database;
    private AppPaths Paths => new(_root);

    public SoundLibraryImportTests() => _database = new SoundForgeDatabase(Paths);

    [Fact]
    public async Task ImportsDecodedAudioToManagedCopyAndPreservesSource()
    {
        var token = TestContext.Current.CancellationToken;
        Directory.CreateDirectory(_sourceDirectory);
        var source = WritePcm("original.wav");
        var originalHash = await HashAsync(source, token);
        var library = CreateLibrary();
        var summary = await library.ImportAsync([source], cancellationToken: token);

        var imported = Assert.Single(summary.Items).Sound!;
        Assert.Equal(1, summary.ImportedCount);
        Assert.Equal("WAV", imported.Format);
        Assert.Equal(48_000, imported.SampleRate);
        Assert.Equal(2, imported.ChannelCount);
        Assert.Equal(new FileInfo(source).Length, imported.FileSize);
        Assert.Equal(originalHash, imported.ContentHash);
        Assert.Equal(originalHash, await HashAsync(source, token));
        Assert.NotEqual(source, new ManagedAudioStore(Paths).Resolve(imported.ManagedRelativePath));
        Assert.NotEqual(Path.GetFileName(source), Path.GetFileName(imported.ManagedRelativePath));
        Assert.Single(await library.SearchAsync("original", cancellationToken: token));
        var decoded = await new AudioFileDecoder().DecodeAsync(new ManagedAudioStore(Paths).Resolve(imported.ManagedRelativePath), token);
        Assert.NotEmpty(decoded.Samples);
    }

    [Fact]
    public async Task ImportsAllAdvertisedFormatsAndManagedCopiesRemainPlayable()
    {
        var token = TestContext.Current.CancellationToken;
        Directory.CreateDirectory(_sourceDirectory);
        var wav = WritePcm("source.wav");
        var mp3 = Path.Combine(_sourceDirectory, "source.mp3");
        var flac = Path.Combine(_sourceDirectory, "source.flac");
        var m4a = Path.Combine(_sourceDirectory, "source.m4a");
        using (var reader = new WaveFileReader(wav)) MediaFoundationEncoder.EncodeToMp3(reader, mp3);
        using (var reader = new WaveFileReader(wav)) MediaFoundationEncoder.EncodeToFlac(reader, flac);
        using (var reader = new WaveFileReader(wav)) MediaFoundationEncoder.EncodeToAac(reader, m4a);
        var ogg = Path.Combine(AppContext.BaseDirectory, "Fixtures", "naudio-vorbis-generated-stereo.ogg");
        var sources = new[] { wav, mp3, flac, ogg, m4a };

        var summary = await CreateLibrary().ImportAsync(sources, cancellationToken: token);

        Assert.Equal(5, summary.ImportedCount);
        Assert.Equal(0, summary.FailedCount);
        var sounds = await CreateLibrary().SearchAsync(null, cancellationToken: token);
        Assert.Equal(5, sounds.Count);
        var decoder = new AudioFileDecoder();
        foreach (var sound in sounds)
        {
            var managed = new ManagedAudioStore(Paths).Resolve(sound.ManagedRelativePath);
            var decoded = await decoder.DecodeAsync(managed, token);
            Assert.NotEmpty(decoded.Samples);
            Assert.Equal(sound.Format, decoded.Format);
            Assert.Equal(sound.SampleRate, decoded.SourceSampleRate);
            Assert.Equal(sound.ChannelCount, decoded.SourceChannels);
        }
    }

    [Fact]
    public async Task IdenticalContentIsSkippedByHashAndReportsExistingSoundId()
    {
        var token = TestContext.Current.CancellationToken;
        Directory.CreateDirectory(_sourceDirectory);
        var first = WritePcm("first.wav");
        var second = Path.Combine(_sourceDirectory, "renamed.wav");
        File.Copy(first, second);
        var library = CreateLibrary();
        var initial = await library.ImportAsync([first], cancellationToken: token);
        var duplicate = await library.ImportAsync([second], cancellationToken: token);

        Assert.Equal(1, duplicate.DuplicateCount);
        Assert.Equal(initial.Items[0].Sound!.Id, duplicate.Items[0].ExistingSoundId);
        Assert.Single(await library.SearchAsync(null, cancellationToken: token));
        Assert.Single(Directory.GetFiles(Paths.LibraryDirectory, "*.wav"));
    }

    [Fact]
    public async Task MultiFileImportKeepsValidItemsAndReportsFailures()
    {
        var token = TestContext.Current.CancellationToken;
        Directory.CreateDirectory(_sourceDirectory);
        var valid = WritePcm("valid.wav");
        var invalid = Path.Combine(_sourceDirectory, "invalid.wav");
        await File.WriteAllTextAsync(invalid, "not a WAV file", token);
        var missing = Path.Combine(_sourceDirectory, "missing.wav");
        var summary = await CreateLibrary().ImportAsync([valid, invalid, missing], cancellationToken: token);

        Assert.Equal(1, summary.ImportedCount);
        Assert.Equal(2, summary.FailedCount);
        Assert.All(summary.Items.Where(item => item.Error is not null), item => Assert.False(string.IsNullOrWhiteSpace(item.Error)));
        Assert.Single(await CreateLibrary().SearchAsync(null, cancellationToken: token));
        Assert.Empty(Directory.GetFiles(Path.Combine(Paths.LibraryDirectory, ".staging")));
    }

    [Fact]
    public async Task ConcurrentIdenticalImportsDoNotCreateDuplicateRecords()
    {
        var token = TestContext.Current.CancellationToken;
        Directory.CreateDirectory(_sourceDirectory);
        var first = WritePcm("one.wav");
        var second = Path.Combine(_sourceDirectory, "two.wav");
        File.Copy(first, second);
        var library = CreateLibrary();
        var summaries = await Task.WhenAll(
            library.ImportAsync([first], cancellationToken: token),
            library.ImportAsync([second], cancellationToken: token));

        Assert.Equal(1, summaries.Sum(summary => summary.ImportedCount));
        Assert.Equal(1, summaries.Sum(summary => summary.DuplicateCount));
        Assert.Single(await library.SearchAsync(null, cancellationToken: token));
        Assert.Single(Directory.GetFiles(Paths.LibraryDirectory, "*.wav"));
    }

    [Fact]
    public async Task PreCancelledImportDoesNotCreateStagingFiles()
    {
        Directory.CreateDirectory(_sourceDirectory);
        var source = WritePcm("cancel.wav");
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => CreateLibrary().ImportAsync([source], cancellationToken: cancellation.Token));
        Assert.Empty(Directory.Exists(Paths.LibraryDirectory) ? Directory.GetFiles(Paths.LibraryDirectory, "*", SearchOption.AllDirectories) : []);
    }

    [Fact]
    public async Task CancellationKeepsEarlierSuccessfulImports()
    {
        var token = TestContext.Current.CancellationToken;
        Directory.CreateDirectory(_sourceDirectory);
        var first = WritePcm("first-completed.wav");
        var second = WritePcm("second-cancelled.wav");
        var library = CreateLibrary();
        using var cancellation = new CancellationTokenSource();
        var progress = new InlineProgress<ImportItemResult>(item =>
        {
            if (item.Sound is not null) cancellation.Cancel();
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => library.ImportAsync([first, second], progress, cancellation.Token));
        var persisted = await library.SearchAsync(null, cancellationToken: token);
        Assert.Single(persisted);
        Assert.Equal("first-completed", persisted[0].DisplayName);
        Assert.Empty(Directory.GetFiles(Path.Combine(Paths.LibraryDirectory, ".staging")));
    }

    [Fact]
    public async Task DatabaseInsertFailureRemovesCommittedCopyAndStagingFile()
    {
        var token = TestContext.Current.CancellationToken;
        Directory.CreateDirectory(_sourceDirectory);
        var source = WritePcm("db-failure.wav");
        await _database.InitializeAsync(token);
        await using (var connection = new SqliteConnection($"Data Source={Paths.DatabaseFilePath};Foreign Keys=True;Pooling=False"))
        {
            await connection.OpenAsync(token);
            await using var command = connection.CreateCommand();
            command.CommandText = "CREATE TRIGGER FailSoundInsert BEFORE INSERT ON Sounds BEGIN SELECT RAISE(ABORT,'injected database write failure'); END;";
            await command.ExecuteNonQueryAsync(token);
        }

        var summary = await CreateLibrary().ImportAsync([source], cancellationToken: token);
        Assert.Equal(1, summary.FailedCount);
        Assert.Contains("injected database write failure", summary.Items[0].Error);
        Assert.Empty(await CreateLibrary().SearchAsync(null, cancellationToken: token));
        Assert.Empty(Directory.GetFiles(Paths.LibraryDirectory, "*.wav"));
        Assert.Empty(Directory.GetFiles(Path.Combine(Paths.LibraryDirectory, ".staging")));
    }

    private SqliteSoundLibrary CreateLibrary()
    {
        return new SqliteSoundLibrary(_database, Paths, new ManagedAudioStore(Paths), new AudioFileInspector(new AudioFileDecoder()));
    }

    private string WritePcm(string name)
    {
        var path = Path.Combine(_sourceDirectory, name);
        using var writer = new WaveFileWriter(path, new WaveFormat(48_000, 16, 2));
        var pcm = new byte[48_000 * 2 * 2 / 10];
        for (var frame = 0; frame < 4_800; frame++)
        {
            var sample = (short)(Math.Sin(frame * 2 * Math.PI * 440 / 48_000) * 10_000);
            BitConverter.TryWriteBytes(pcm.AsSpan(frame * 4, 2), sample);
            BitConverter.TryWriteBytes(pcm.AsSpan(frame * 4 + 2, 2), sample);
        }
        writer.Write(pcm, 0, pcm.Length);
        return path;
    }

    private static async Task<string> HashAsync(string path, CancellationToken cancellationToken)
    {
        await using var stream = File.OpenRead(path);
        return Convert.ToHexString(await SHA256.HashDataAsync(stream, cancellationToken));
    }

    private sealed class InlineProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }

    public void Dispose()
    {
        _database.Dispose();
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
        if (Directory.Exists(_sourceDirectory)) Directory.Delete(_sourceDirectory, true);
    }
}
