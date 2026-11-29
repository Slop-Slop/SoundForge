using System.Buffers.Binary;
using Microsoft.Data.Sqlite;
using SoundForge.Core.Interfaces;
using SoundForge.Core.Models;
using SoundForge.Infrastructure.FileStorage;
using SoundForge.Infrastructure.Persistence;
using Xunit;

namespace SoundForge.Infrastructure.Tests;

public sealed class AudioAdjustmentsPersistenceTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"sf-pitch-persist-{Guid.NewGuid():N}");

    [Fact]
    public async Task VersionTwoDatabaseMigratesWithDefaultSpeedAndPitchPreservingCategoriesAndSoundSets()
    {
        var token = TestContext.Current.CancellationToken;
        var paths = new AppPaths(_root);
        Directory.CreateDirectory(paths.RootDirectory);
        var categoryId = Guid.NewGuid();
        var setId = Guid.NewGuid();
        var soundId = Guid.NewGuid();

        await using (var conn = new SqliteConnection($"Data Source={paths.DatabaseFilePath};Foreign Keys=True;Pooling=False"))
        {
            await conn.OpenAsync(token);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                CREATE TABLE SchemaMigrations(Version INTEGER PRIMARY KEY);
                INSERT INTO SchemaMigrations VALUES(1);
                INSERT INTO SchemaMigrations VALUES(2);
                CREATE TABLE Categories(Id TEXT PRIMARY KEY,Name TEXT NOT NULL COLLATE NOCASE UNIQUE,DisplayOrder INTEGER NOT NULL,CreatedAt TEXT NOT NULL);
                CREATE TABLE SoundSets(Id TEXT PRIMARY KEY,Name TEXT NOT NULL COLLATE NOCASE UNIQUE,Description TEXT NULL,DisplayOrder INTEGER NOT NULL,CreatedAt TEXT NOT NULL);
                CREATE TABLE Sounds(Id TEXT PRIMARY KEY,DisplayName TEXT NOT NULL,ManagedRelativePath TEXT NOT NULL UNIQUE,OriginalFileName TEXT NOT NULL,ContentHash TEXT NOT NULL UNIQUE,Format TEXT NOT NULL,DurationMilliseconds INTEGER NULL,SampleRate INTEGER NOT NULL,ChannelCount INTEGER NOT NULL,FileSize INTEGER NOT NULL,CategoryId TEXT NULL REFERENCES Categories(Id) ON DELETE SET NULL,Volume REAL NOT NULL,DisplayOrder INTEGER NOT NULL,ImportedAt TEXT NOT NULL);
                CREATE TABLE SoundSetSounds(SoundId TEXT NOT NULL REFERENCES Sounds(Id) ON DELETE CASCADE,SoundSetId TEXT NOT NULL REFERENCES SoundSets(Id) ON DELETE CASCADE,PRIMARY KEY(SoundId,SoundSetId));
                """;
            await cmd.ExecuteNonQueryAsync(token);

            cmd.CommandText = "INSERT INTO Categories VALUES($cat,'Effects',0,$ts); INSERT INTO SoundSets VALUES($set,'Stream',NULL,0,$ts); INSERT INTO Sounds VALUES($snd,'Laser','Library/laser.wav','laser.wav','hash1','WAV',500,48000,2,4096,$cat,0.8,0,$ts); INSERT INTO SoundSetSounds VALUES($snd,$set);";
            cmd.Parameters.AddWithValue("$cat", categoryId.ToString());
            cmd.Parameters.AddWithValue("$set", setId.ToString());
            cmd.Parameters.AddWithValue("$snd", soundId.ToString());
            cmd.Parameters.AddWithValue("$ts", DateTimeOffset.UtcNow.ToString("O"));
            await cmd.ExecuteNonQueryAsync(token);
        }

        using var db = new SoundForgeDatabase(paths);
        var library = new SqliteSoundLibrary(db, paths, new ManagedAudioStore(paths), new StubInspector());
        var org = new SqliteSoundOrganizationService(db, paths);

        var sounds = await library.SearchAsync(null, cancellationToken: token);
        var migrated = Assert.Single(sounds);
        Assert.Equal(soundId, migrated.Id);
        Assert.Equal(categoryId, migrated.CategoryId);
        Assert.Equal(SoundProcessingDefaults.DefaultPlaybackSpeed, migrated.PlaybackSpeed);
        Assert.Equal(SoundProcessingDefaults.DefaultPitchSemitones, migrated.PitchSemitones);

        var setSounds = await org.GetSoundsInSetAsync(setId, token);
        Assert.Single(setSounds);
    }

    [Fact]
    public async Task SpeedAndPitchPersistAcrossRestartAndLeaveOriginalSourceUntouched()
    {
        var token = TestContext.Current.CancellationToken;
        var sourceDir = Path.Combine(_root, "source");
        Directory.CreateDirectory(sourceDir);
        var wavPath = Path.Combine(sourceDir, "bell.wav");
        WriteValidPcmWav(wavPath);
        var originalBytes = await File.ReadAllBytesAsync(wavPath, token);

        var paths = new AppPaths(Path.Combine(_root, "data"));
        using var db1 = new SoundForgeDatabase(paths);
        var lib1 = new SqliteSoundLibrary(db1, paths, new ManagedAudioStore(paths), new StubInspector());

        var summary = await lib1.ImportAsync([wavPath], cancellationToken: token);
        var imported = Assert.Single(summary.Items).Sound!;
        Assert.Equal(1.0f, imported.PlaybackSpeed);
        Assert.Equal(0.0f, imported.PitchSemitones);

        await lib1.SetAudioAdjustmentsAsync(imported.Id, 1.45f, -5.0f, token);

        // Simulate app restart with fresh database + library instances
        using var db2 = new SoundForgeDatabase(paths);
        var lib2 = new SqliteSoundLibrary(db2, paths, new ManagedAudioStore(paths), new StubInspector());
        var reloaded = Assert.Single(await lib2.SearchAsync(null, cancellationToken: token));
        Assert.Equal(1.45f, reloaded.PlaybackSpeed, 2);
        Assert.Equal(-5.0f, reloaded.PitchSemitones, 2);

        // Reset restores defaults cleanly
        await lib2.ResetAudioAdjustmentsAsync(imported.Id, token);
        var reset = Assert.Single(await lib2.SearchAsync(null, cancellationToken: token));
        Assert.Equal(1.0f, reset.PlaybackSpeed, 2);
        Assert.Equal(0.0f, reset.PitchSemitones, 2);

        // Original imported file remains byte-for-byte identical
        Assert.Equal(originalBytes, await File.ReadAllBytesAsync(wavPath, token));
    }

    [Fact]
    public async Task VersionThreeDatabaseMigratesWithEffectsDisabledPreservingPitchSpeedCategoriesAndSets()
    {
        var token = TestContext.Current.CancellationToken;
        var paths = new AppPaths(Path.Combine(_root, "mig4"));
        Directory.CreateDirectory(paths.RootDirectory);
        var categoryId = Guid.NewGuid();
        var setId = Guid.NewGuid();
        var soundId = Guid.NewGuid();

        await using (var conn = new SqliteConnection($"Data Source={paths.DatabaseFilePath};Foreign Keys=True;Pooling=False"))
        {
            await conn.OpenAsync(token);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                CREATE TABLE SchemaMigrations(Version INTEGER PRIMARY KEY);
                INSERT INTO SchemaMigrations VALUES(1),(2),(3);
                CREATE TABLE Categories(Id TEXT PRIMARY KEY,Name TEXT NOT NULL COLLATE NOCASE UNIQUE,DisplayOrder INTEGER NOT NULL,CreatedAt TEXT NOT NULL);
                CREATE TABLE SoundSets(Id TEXT PRIMARY KEY,Name TEXT NOT NULL COLLATE NOCASE UNIQUE,Description TEXT NULL,DisplayOrder INTEGER NOT NULL,CreatedAt TEXT NOT NULL);
                CREATE TABLE Sounds(Id TEXT PRIMARY KEY,DisplayName TEXT NOT NULL,ManagedRelativePath TEXT NOT NULL UNIQUE,OriginalFileName TEXT NOT NULL,ContentHash TEXT NOT NULL UNIQUE,Format TEXT NOT NULL,DurationMilliseconds INTEGER NULL,SampleRate INTEGER NOT NULL,ChannelCount INTEGER NOT NULL,FileSize INTEGER NOT NULL,CategoryId TEXT NULL REFERENCES Categories(Id) ON DELETE SET NULL,Volume REAL NOT NULL,DisplayOrder INTEGER NOT NULL,ImportedAt TEXT NOT NULL,PlaybackSpeed REAL NOT NULL DEFAULT 1.0,PitchSemitones REAL NOT NULL DEFAULT 0.0);
                CREATE TABLE SoundSetSounds(SoundId TEXT NOT NULL REFERENCES Sounds(Id) ON DELETE CASCADE,SoundSetId TEXT NOT NULL REFERENCES SoundSets(Id) ON DELETE CASCADE,PRIMARY KEY(SoundId,SoundSetId));
                """;
            await cmd.ExecuteNonQueryAsync(token);
            cmd.CommandText = "INSERT INTO Categories VALUES($cat,'Voices',0,$ts); INSERT INTO SoundSets VALUES($set,'Stream',NULL,0,$ts); INSERT INTO Sounds VALUES($snd,'Taunt','Library/t.wav','t.wav','h3','WAV',500,48000,2,4096,$cat,0.6,0,$ts,1.5,-3.0); INSERT INTO SoundSetSounds VALUES($snd,$set);";
            cmd.Parameters.AddWithValue("$cat", categoryId.ToString());
            cmd.Parameters.AddWithValue("$set", setId.ToString());
            cmd.Parameters.AddWithValue("$snd", soundId.ToString());
            cmd.Parameters.AddWithValue("$ts", DateTimeOffset.UtcNow.ToString("O"));
            await cmd.ExecuteNonQueryAsync(token);
        }

        using var db = new SoundForgeDatabase(paths);
        var lib = new SqliteSoundLibrary(db, paths, new ManagedAudioStore(paths), new StubInspector());
        var org = new SqliteSoundOrganizationService(db, paths);

        var migrated = Assert.Single(await lib.SearchAsync(null, cancellationToken: token));
        Assert.Equal(categoryId, migrated.CategoryId);
        Assert.Equal(0.6f, migrated.Volume, 2);
        Assert.Equal(1.5f, migrated.PlaybackSpeed, 2);
        Assert.Equal(-3.0f, migrated.PitchSemitones, 2);
        Assert.False(migrated.Effects.ReverbEnabled);
        Assert.False(migrated.Effects.DelayEnabled);
        Assert.Single(await org.GetSoundsInSetAsync(setId, token));
    }

    [Fact]
    public async Task EffectsPersistAcrossRestartAndResettingEffectsPreservesPitchSpeedVolumeAndCategory()
    {
        var token = TestContext.Current.CancellationToken;
        var sourceDir = Path.Combine(_root, "src-fx");
        Directory.CreateDirectory(sourceDir);
        var wavPath = Path.Combine(sourceDir, "chime.wav");
        WriteValidPcmWav(wavPath);

        var paths = new AppPaths(Path.Combine(_root, "data-fx"));
        using var db1 = new SoundForgeDatabase(paths);
        var lib1 = new SqliteSoundLibrary(db1, paths, new ManagedAudioStore(paths), new StubInspector());
        var org1 = new SqliteSoundOrganizationService(db1, paths);
        var cat = await org1.CreateCategoryAsync("FX", cancellationToken: token);

        var sound = Assert.Single((await lib1.ImportAsync([wavPath], cancellationToken: token)).Items).Sound!;
        await org1.AssignSoundToCategoryAsync(sound.Id, cat.Id, token);
        await lib1.SetVolumeAsync(sound.Id, 0.72f, token);
        await lib1.SetAudioAdjustmentsAsync(sound.Id, 1.35f, 4.0f, token);

        var effects = new SoundAudioEffects(
            ReverbEnabled: true, ReverbRoomSize: 1.4f, ReverbDecaySeconds: 3.1f, ReverbMix: 0.42f,
            DelayEnabled: true, DelayMilliseconds: 425f, DelayFeedback: 0.55f, DelayMix: 0.28f);
        await lib1.SetEffectsAsync(sound.Id, effects, token);

        using var db2 = new SoundForgeDatabase(paths);
        var lib2 = new SqliteSoundLibrary(db2, paths, new ManagedAudioStore(paths), new StubInspector());
        var reloaded = Assert.Single(await lib2.SearchAsync(null, cancellationToken: token));
        Assert.Equal(effects, reloaded.Effects);

        await lib2.ResetEffectsAsync(sound.Id, token);
        var afterReset = Assert.Single(await lib2.SearchAsync(null, cancellationToken: token));
        Assert.Equal(SoundAudioEffects.Default, afterReset.Effects);
        Assert.Equal(cat.Id, afterReset.CategoryId);
        Assert.Equal(0.72f, afterReset.Volume, 2);
        Assert.Equal(1.35f, afterReset.PlaybackSpeed, 2);
        Assert.Equal(4.0f, afterReset.PitchSemitones, 2);
    }

    [Fact]
    public async Task Stage1V4DatabaseMigratesCleanlyToV5PreservingReverbDelaySpeedPitchCategoriesAndSoundSets()
    {
        var token = TestContext.Current.CancellationToken;
        var paths = new AppPaths(Path.Combine(_root, "v4-to-v5"));
        Directory.CreateDirectory(paths.RootDirectory);
        var soundId = Guid.NewGuid();
        var categoryId = Guid.NewGuid();
        var setId = Guid.NewGuid();

        await using (var conn = new SqliteConnection($"Data Source={paths.DatabaseFilePath};Foreign Keys=True;Pooling=False"))
        {
            await conn.OpenAsync(token);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                CREATE TABLE SchemaMigrations(Version INTEGER PRIMARY KEY);
                INSERT INTO SchemaMigrations VALUES(1),(2),(3),(4);
                CREATE TABLE Categories(Id TEXT PRIMARY KEY,Name TEXT NOT NULL COLLATE NOCASE UNIQUE,DisplayOrder INTEGER NOT NULL,CreatedAt TEXT NOT NULL);
                CREATE TABLE SoundSets(Id TEXT PRIMARY KEY,Name TEXT NOT NULL COLLATE NOCASE UNIQUE,Description TEXT NULL,DisplayOrder INTEGER NOT NULL,CreatedAt TEXT NOT NULL);
                CREATE TABLE Sounds(Id TEXT PRIMARY KEY,DisplayName TEXT NOT NULL,ManagedRelativePath TEXT NOT NULL UNIQUE,OriginalFileName TEXT NOT NULL,ContentHash TEXT NOT NULL UNIQUE,Format TEXT NOT NULL,DurationMilliseconds INTEGER NULL,SampleRate INTEGER NOT NULL,ChannelCount INTEGER NOT NULL,FileSize INTEGER NOT NULL,CategoryId TEXT NULL REFERENCES Categories(Id) ON DELETE SET NULL,Volume REAL NOT NULL,DisplayOrder INTEGER NOT NULL,ImportedAt TEXT NOT NULL,PlaybackSpeed REAL NOT NULL DEFAULT 1.0,PitchSemitones REAL NOT NULL DEFAULT 0.0,ReverbEnabled INTEGER NOT NULL DEFAULT 0,ReverbRoomSize REAL NOT NULL DEFAULT 0.75,ReverbDecaySeconds REAL NOT NULL DEFAULT 1.40,ReverbMix REAL NOT NULL DEFAULT 0.30,DelayEnabled INTEGER NOT NULL DEFAULT 0,DelayMilliseconds REAL NOT NULL DEFAULT 300.0,DelayFeedback REAL NOT NULL DEFAULT 0.40,DelayMix REAL NOT NULL DEFAULT 0.35);
                CREATE TABLE SoundSetSounds(SoundId TEXT NOT NULL REFERENCES Sounds(Id) ON DELETE CASCADE,SoundSetId TEXT NOT NULL REFERENCES SoundSets(Id) ON DELETE CASCADE,PRIMARY KEY(SoundId,SoundSetId));
                """;
            await cmd.ExecuteNonQueryAsync(token);
            cmd.CommandText = "INSERT INTO Categories VALUES($cat,'FX',0,$ts); INSERT INTO SoundSets VALUES($set,'Boss',NULL,0,$ts); INSERT INTO Sounds VALUES($snd,'Laser','Library/l.wav','l.wav','h4','WAV',400,48000,2,4096,$cat,0.85,0,$ts,1.25,2.0,1,1.15,2.20,0.40,1,240.0,0.50,0.32); INSERT INTO SoundSetSounds VALUES($snd,$set);";
            cmd.Parameters.AddWithValue("$cat", categoryId.ToString());
            cmd.Parameters.AddWithValue("$set", setId.ToString());
            cmd.Parameters.AddWithValue("$snd", soundId.ToString());
            cmd.Parameters.AddWithValue("$ts", DateTimeOffset.UtcNow.ToString("O"));
            await cmd.ExecuteNonQueryAsync(token);
        }

        using var db = new SoundForgeDatabase(paths);
        var lib = new SqliteSoundLibrary(db, paths, new ManagedAudioStore(paths), new StubInspector());
        var org = new SqliteSoundOrganizationService(db, paths);

        var migrated = Assert.Single(await lib.SearchAsync(null, cancellationToken: token));
        Assert.Equal(categoryId, migrated.CategoryId);
        Assert.Equal(0.85f, migrated.Volume, 2);
        Assert.Equal(1.25f, migrated.PlaybackSpeed, 2);
        Assert.Equal(2.0f, migrated.PitchSemitones, 2);
        Assert.True(migrated.Effects.ReverbEnabled);
        Assert.Equal(1.15f, migrated.Effects.ReverbRoomSize, 2);
        Assert.True(migrated.Effects.DelayEnabled);
        Assert.Equal(240.0f, migrated.Effects.DelayMilliseconds, 1);
        Assert.False(migrated.Effects.DistortionEnabled);
        Assert.Equal(DistortionType.SoftClip, migrated.Effects.DistortionType);
        Assert.Equal(SoundAudioEffects.DefaultBitcrusherBitDepth, migrated.Effects.BitcrusherBitDepth);
        Assert.Single(await org.GetSoundsInSetAsync(setId, token));
    }

    [Fact]
    public async Task AllDistortionTypesPersistAcrossRestartAndIndependentResetPreservesOtherEffectsAndMetadata()
    {
        var token = TestContext.Current.CancellationToken;
        var sourceDir = Path.Combine(_root, "src-dist");
        Directory.CreateDirectory(sourceDir);
        var wavPath = Path.Combine(sourceDir, "synth.wav");
        WriteValidPcmWav(wavPath);

        var paths = new AppPaths(Path.Combine(_root, "data-dist"));
        Guid soundId;
        Guid categoryId;
        using (var db1 = new SoundForgeDatabase(paths))
        {
            var lib1 = new SqliteSoundLibrary(db1, paths, new ManagedAudioStore(paths), new StubInspector());
            var org1 = new SqliteSoundOrganizationService(db1, paths);
            var cat = await org1.CreateCategoryAsync("Combat", cancellationToken: token);
            categoryId = cat.Id;

            var sound = Assert.Single((await lib1.ImportAsync([wavPath], cancellationToken: token)).Items).Sound!;
            soundId = sound.Id;
            await org1.AssignSoundToCategoryAsync(soundId, categoryId, token);
            await lib1.SetVolumeAsync(soundId, 0.68f, token);
            await lib1.SetAudioAdjustmentsAsync(soundId, 0.85f, -3.5f, token);
        }

        foreach (var type in Enum.GetValues<DistortionType>())
        {
            var effects = new SoundAudioEffects(
                ReverbEnabled: true, ReverbRoomSize: 1.1f, ReverbDecaySeconds: 1.9f, ReverbMix: 0.33f,
                DelayEnabled: true, DelayMilliseconds: 310f, DelayFeedback: 0.42f, DelayMix: 0.27f,
                DistortionEnabled: true,
                DistortionType: type,
                DistortionDrive: 0.78f,
                DistortionMix: 0.64f,
                BitcrusherBitDepth: 6,
                BitcrusherSampleRate: 9500f);

            using (var dbSave = new SoundForgeDatabase(paths))
            {
                var libSave = new SqliteSoundLibrary(dbSave, paths, new ManagedAudioStore(paths), new StubInspector());
                await libSave.SetEffectsAsync(soundId, effects, token);
            }

            using (var dbRead = new SoundForgeDatabase(paths))
            {
                var libRead = new SqliteSoundLibrary(dbRead, paths, new ManagedAudioStore(paths), new StubInspector());
                var reloaded = Assert.Single(await libRead.SearchAsync(null, cancellationToken: token));
                Assert.Equal(effects, reloaded.Effects);
            }
        }

        // Independent distortion reset leaves Reverb, Delay, Pitch, Speed, Volume, and Category intact
        using (var dbFinal = new SoundForgeDatabase(paths))
        {
            var libFinal = new SqliteSoundLibrary(dbFinal, paths, new ManagedAudioStore(paths), new StubInspector());
            var current = Assert.Single(await libFinal.SearchAsync(null, cancellationToken: token));
            await libFinal.SetEffectsAsync(soundId, current.Effects.ResetDistortion(), token);

            var afterDistReset = Assert.Single(await libFinal.SearchAsync(null, cancellationToken: token));
            Assert.False(afterDistReset.Effects.DistortionEnabled);
            Assert.Equal(DistortionType.SoftClip, afterDistReset.Effects.DistortionType);
            Assert.True(afterDistReset.Effects.ReverbEnabled);
            Assert.True(afterDistReset.Effects.DelayEnabled);
            Assert.Equal(categoryId, afterDistReset.CategoryId);
            Assert.Equal(0.68f, afterDistReset.Volume, 2);
            Assert.Equal(0.85f, afterDistReset.PlaybackSpeed, 2);
            Assert.Equal(-3.5f, afterDistReset.PitchSemitones, 2);
        }
    }

    private static void WriteValidPcmWav(string path)
    {
        var frames = 4800;
        var dataSize = frames * 4;
        var buffer = new byte[44 + dataSize];
        "RIFF"u8.CopyTo(buffer.AsSpan(0, 4));
        BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(4, 4), 36 + dataSize);
        "WAVE"u8.CopyTo(buffer.AsSpan(8, 4));
        "fmt "u8.CopyTo(buffer.AsSpan(12, 4));
        BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(16, 4), 16);
        BinaryPrimitives.WriteInt16LittleEndian(buffer.AsSpan(20, 2), 1);
        BinaryPrimitives.WriteInt16LittleEndian(buffer.AsSpan(22, 2), 2);
        BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(24, 4), 48000);
        BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(28, 4), 192000);
        BinaryPrimitives.WriteInt16LittleEndian(buffer.AsSpan(32, 2), 4);
        BinaryPrimitives.WriteInt16LittleEndian(buffer.AsSpan(34, 2), 16);
        "data"u8.CopyTo(buffer.AsSpan(36, 4));
        BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(40, 4), dataSize);
        File.WriteAllBytes(path, buffer);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
    }

    private sealed class StubInspector : IAudioFileInspector
    {
        public Task<AudioFileInfo> InspectAsync(string path, CancellationToken cancellationToken = default) =>
            Task.FromResult(new AudioFileInfo("WAV", 48000, 2, 100));
    }
}
