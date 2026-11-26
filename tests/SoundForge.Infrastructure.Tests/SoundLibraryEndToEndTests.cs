using NAudio.Wave;
using SoundForge.Audio.Devices;
using SoundForge.Audio.Playback;
using SoundForge.Core.Models;
using SoundForge.Infrastructure.FileStorage;
using SoundForge.Infrastructure.Persistence;
using Xunit;

namespace SoundForge.Infrastructure.Tests;

public sealed class SoundLibraryEndToEndTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"sf-e2e-{Guid.NewGuid():N}");
    private readonly string _source = Path.Combine(Path.GetTempPath(), $"e2e-tone-{Guid.NewGuid():N}.wav");
    private readonly AppPaths _paths;
    private readonly SoundForgeDatabase _database;

    public SoundLibraryEndToEndTests() { _paths = new AppPaths(_root); _database = new SoundForgeDatabase(_paths); }

    [Fact]
    public async Task ImportOrganizeResolveDecodeAndPlaybackLifecycleAcrossLayers()
    {
        var ct = TestContext.Current.CancellationToken;
        WriteTone(_source);
        var storage = new ManagedAudioStore(_paths);
        var library = new SqliteSoundLibrary(_database, _paths, storage, new AudioFileInspector(new AudioFileDecoder()));
        var organization = new SqliteSoundOrganizationService(_database, _paths);

        var imported = Assert.Single((await library.ImportAsync([_source], cancellationToken: ct)).Items).Sound!;
        await library.SetVolumeAsync(imported.Id, 0.42f, ct);
        var stored = Assert.Single(await library.SearchAsync("e2e-tone", cancellationToken: ct));
        Assert.Equal(imported.Id, stored.Id);
        Assert.Equal(0.42f, stored.Volume, 2);
        var managedPath = storage.Resolve(stored.ManagedRelativePath);
        Assert.True(File.Exists(managedPath));
        File.Delete(_source);
        var integrityAfterOriginalRemoval = Assert.Single(await library.CheckIntegrityAsync(ct));
        Assert.True(integrityAfterOriginalRemoval.IsAvailable);
        var decoded = await new AudioFileDecoder().DecodeAsync(managedPath, ct);
        Assert.NotEmpty(decoded.Samples);
        Assert.Contains(decoded.Samples, sample => Math.Abs(sample) > 0.01f);

        var category = await organization.CreateCategoryAsync("Integration category", cancellationToken: ct);
        await organization.AssignSoundToCategoryAsync(stored.Id, category.Id, ct);
        Assert.Equal(stored.Id, Assert.Single(await organization.GetSoundsByCategoryAsync(category.Id, ct)).Id);
        var soundSet = await organization.CreateSoundSetAsync("Integration set", cancellationToken: ct);
        await organization.AddSoundToSetAsync(stored.Id, soundSet.Id, ct);
        Assert.Equal(stored.Id, Assert.Single(await organization.GetSoundsInSetAsync(soundSet.Id, ct)).Id);
        await organization.RenameCategoryAsync(category.Id, "Renamed category", ct);
        await organization.RenameSoundSetAsync(soundSet.Id, "Renamed set", ct);
        await organization.DeleteCategoryAsync(category.Id, ct);
        Assert.Null(Assert.Single(await library.SearchAsync(null, cancellationToken: ct)).CategoryId);
        await organization.DeleteSoundSetAsync(soundSet.Id, ct);
        Assert.Single(await library.SearchAsync(null, cancellationToken: ct));

        var devices = new FakeOutputDeviceService();
        await using var engine = new AudioPlaybackEngine(new AudioFileDecoder(), devices);
        await engine.SelectOutputDeviceAsync("fake-endpoint", ct);
        var id = await engine.PlayAsync(managedPath, stored.Volume, ct);
        Assert.Equal(ClipPlaybackState.Playing, Assert.Single(engine.Instances).State);
        var rendered = devices.Session!.Render(20_000);
        Assert.Contains(rendered, sample => Math.Abs(sample) > 0.01f);
        engine.StopPlayback(id);
        devices.Session.Render(16);
        Assert.Empty(engine.Instances);

        var first = await engine.PlayAsync(managedPath, stored.Volume, ct);
        var second = await engine.PlayAsync(managedPath, stored.Volume, ct);
        Assert.Equal(2, engine.Instances.Count);
        engine.StopPlayback(first);
        devices.Session.Render(16);
        Assert.Single(engine.Instances);
        engine.StopAll();
        devices.Session.Render(16);
        Assert.Empty(engine.Instances);

        File.Delete(managedPath);
        var missing = Assert.Single(await library.CheckIntegrityAsync(ct));
        Assert.False(missing.IsAvailable);
        Assert.Contains("missing", missing.Error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task IntegrityCheckFlagsCorruptManagedAudioWithoutDeletingRecoverableRecordOrFile()
    {
        var ct = TestContext.Current.CancellationToken;
        WriteTone(_source);
        var storage = new ManagedAudioStore(_paths);
        var library = new SqliteSoundLibrary(_database, _paths, storage, new AudioFileInspector(new AudioFileDecoder()));
        var sound = Assert.Single((await library.ImportAsync([_source], cancellationToken: ct)).Items).Sound!;
        var managedPath = storage.Resolve(sound.ManagedRelativePath);
        await File.WriteAllTextAsync(managedPath, "not an audio file", ct);

        var integrity = Assert.Single(await library.CheckIntegrityAsync(ct));
        Assert.False(integrity.IsAvailable);
        Assert.NotEmpty(integrity.Error!);
        Assert.True(File.Exists(managedPath));
        Assert.Equal(sound.Id, Assert.Single(await library.SearchAsync(null, cancellationToken: ct)).Id);
    }

    private static void WriteTone(string path)
    {
        using var writer = new WaveFileWriter(path, new WaveFormat(48_000, 16, 2));
        var pcm = new byte[4_800 * 4];
        for (var frame = 0; frame < 4_800; frame++)
        {
            var sample = (short)(Math.Sin(frame * 2 * Math.PI * 440 / 48_000) * 9_000);
            BitConverter.TryWriteBytes(pcm.AsSpan(frame * 4, 2), sample);
            BitConverter.TryWriteBytes(pcm.AsSpan(frame * 4 + 2, 2), sample);
        }
        writer.Write(pcm, 0, pcm.Length);
    }

    public void Dispose()
    {
        _database.Dispose();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        if (File.Exists(_source)) File.Delete(_source);
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
    }

    private sealed class FakeOutputDeviceService : IOutputDeviceService
    {
        public FakeSession? Session { get; private set; }
        public Task<IReadOnlyList<PlaybackDevice>> ListAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<PlaybackDevice>>([new("fake-endpoint", "Fake endpoint", true)]);
        public Task<PlaybackDevice?> GetDefaultMultimediaDeviceAsync(CancellationToken ct = default) => Task.FromResult<PlaybackDevice?>(new("fake-endpoint", "Fake endpoint", true));
        public Task<IOutputSession> OpenAsync(string id, ISampleProvider mixer, CancellationToken ct = default) => Task.FromResult<IOutputSession>(Session = new FakeSession(mixer));
    }

    private sealed class FakeSession(ISampleProvider mixer) : IOutputSession
    {
        public void Start() { }
        public float[] Render(int sampleCount)
        {
            var samples = new float[sampleCount];
            mixer.Read(samples);
            return samples;
        }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
