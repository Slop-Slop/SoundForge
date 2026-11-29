using Microsoft.Data.Sqlite;
using SoundForge.Infrastructure.FileStorage;
using SoundForge.Infrastructure.Persistence;
using Xunit;

namespace SoundForge.Infrastructure.Tests;

public sealed class CollectionMigrationTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"sf-migration-{Guid.NewGuid():N}");

    [Fact]
    public async Task VersionOneCollectionsAndMembershipsKeepIdsWhenMigratedToSoundSets()
    {
        var token = TestContext.Current.CancellationToken;
        var paths = new AppPaths(_root);
        Directory.CreateDirectory(paths.RootDirectory);
        var soundId = Guid.NewGuid();
        var collectionId = Guid.NewGuid();
        await using (var connection = new SqliteConnection($"Data Source={paths.DatabaseFilePath};Foreign Keys=True;Pooling=False"))
        {
            await connection.OpenAsync(token);
            await using var command = connection.CreateCommand();
            command.CommandText = """
                CREATE TABLE SchemaMigrations(Version INTEGER PRIMARY KEY);
                INSERT INTO SchemaMigrations VALUES(1);
                CREATE TABLE Categories(Id TEXT PRIMARY KEY,Name TEXT NOT NULL COLLATE NOCASE UNIQUE,DisplayOrder INTEGER NOT NULL,CreatedAt TEXT NOT NULL);
                CREATE TABLE Collections(Id TEXT PRIMARY KEY,Name TEXT NOT NULL COLLATE NOCASE UNIQUE,Description TEXT NULL,DisplayOrder INTEGER NOT NULL,CreatedAt TEXT NOT NULL);
                CREATE TABLE Sounds(Id TEXT PRIMARY KEY,DisplayName TEXT NOT NULL,ManagedRelativePath TEXT NOT NULL UNIQUE,OriginalFileName TEXT NOT NULL,ContentHash TEXT NOT NULL UNIQUE,Format TEXT NOT NULL,DurationMilliseconds INTEGER NULL,SampleRate INTEGER NOT NULL,ChannelCount INTEGER NOT NULL,FileSize INTEGER NOT NULL,CategoryId TEXT NULL REFERENCES Categories(Id) ON DELETE SET NULL,Volume REAL NOT NULL,DisplayOrder INTEGER NOT NULL,ImportedAt TEXT NOT NULL);
                CREATE TABLE SoundCollections(SoundId TEXT NOT NULL REFERENCES Sounds(Id) ON DELETE CASCADE,CollectionId TEXT NOT NULL REFERENCES Collections(Id) ON DELETE CASCADE,PRIMARY KEY(SoundId,CollectionId));
                """;
            await command.ExecuteNonQueryAsync(token);
            command.CommandText = "INSERT INTO Collections(Id,Name,Description,DisplayOrder,CreatedAt) VALUES($set,'Saved','existing collection',7,$created); INSERT INTO Sounds(Id,DisplayName,ManagedRelativePath,OriginalFileName,ContentHash,Format,DurationMilliseconds,SampleRate,ChannelCount,FileSize,CategoryId,Volume,DisplayOrder,ImportedAt) VALUES($sound,'Imported','Library/kept.wav','kept.wav','hash-before-migration','WAV',250,44100,2,123,NULL,0.75,4,$created); INSERT INTO SoundCollections(SoundId,CollectionId) VALUES($sound,$set);";
            command.Parameters.AddWithValue("$set", collectionId.ToString());
            command.Parameters.AddWithValue("$sound", soundId.ToString());
            command.Parameters.AddWithValue("$created", DateTimeOffset.UtcNow.ToString("O"));
            await command.ExecuteNonQueryAsync(token);
        }

        using var database = new SoundForgeDatabase(paths);
        await database.InitializeAsync(token);
        await using var migrated = new SqliteConnection($"Data Source={paths.DatabaseFilePath};Foreign Keys=True;Pooling=False");
        await migrated.OpenAsync(token);
        await using var verify = migrated.CreateCommand();
        verify.CommandText = "SELECT ss.SoundSetId,ss.SoundId,s.ContentHash FROM SoundSetSounds ss JOIN Sounds s ON s.Id=ss.SoundId";
        await using var reader = await verify.ExecuteReaderAsync(token);
        Assert.True(await reader.ReadAsync(token));
        Assert.Equal(collectionId, Guid.Parse(reader.GetString(0)));
        Assert.Equal(soundId, Guid.Parse(reader.GetString(1)));
        Assert.Equal("hash-before-migration", reader.GetString(2));
        Assert.False(await reader.ReadAsync(token));
        await reader.DisposeAsync();
        verify.CommandText = "SELECT Version FROM SchemaMigrations ORDER BY Version";
        await using var versions = await verify.ExecuteReaderAsync(token);
        Assert.True(await versions.ReadAsync(token)); Assert.Equal(1, versions.GetInt32(0));
        Assert.True(await versions.ReadAsync(token)); Assert.Equal(2, versions.GetInt32(0));
        Assert.True(await versions.ReadAsync(token)); Assert.Equal(3, versions.GetInt32(0));
        Assert.True(await versions.ReadAsync(token)); Assert.Equal(4, versions.GetInt32(0));
        Assert.True(await versions.ReadAsync(token)); Assert.Equal(5, versions.GetInt32(0));
        Assert.False(await versions.ReadAsync(token));
        await versions.DisposeAsync();
        verify.CommandText = "SELECT PlaybackSpeed, PitchSemitones, ReverbEnabled, DelayEnabled, DistortionEnabled FROM Sounds WHERE Id=$id";
        verify.Parameters.AddWithValue("$id", soundId.ToString());
        await using var defaults = await verify.ExecuteReaderAsync(token);
        Assert.True(await defaults.ReadAsync(token));
        Assert.Equal(1.0, defaults.GetDouble(0), 3);
        Assert.Equal(0.0, defaults.GetDouble(1), 3);
        Assert.Equal(0, defaults.GetInt32(2));
        Assert.Equal(0, defaults.GetInt32(3));
        Assert.Equal(0, defaults.GetInt32(4));
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
    }
}
