using System.Globalization;
using Microsoft.Data.Sqlite;
using SoundForge.Infrastructure.FileStorage;

namespace SoundForge.Infrastructure.Persistence;

public sealed class SoundForgeDatabase(AppPaths paths) : IDisposable
{
    private readonly SemaphoreSlim _initializationGate = new(1, 1);

    public void Dispose() => _initializationGate.Dispose();

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        await _initializationGate.WaitAsync(cancellationToken);
        try
        {
            Directory.CreateDirectory(paths.RootDirectory);
            await using var connection = new SqliteConnection($"Data Source={paths.DatabaseFilePath};Foreign Keys=True");
            await connection.OpenAsync(cancellationToken);
            var schema = """
                CREATE TABLE IF NOT EXISTS SchemaMigrations(Version INTEGER PRIMARY KEY);
                CREATE TABLE IF NOT EXISTS Categories(Id TEXT PRIMARY KEY,Name TEXT NOT NULL COLLATE NOCASE UNIQUE,DisplayOrder INTEGER NOT NULL,CreatedAt TEXT NOT NULL);
                CREATE TABLE IF NOT EXISTS Collections(Id TEXT PRIMARY KEY,Name TEXT NOT NULL COLLATE NOCASE UNIQUE,Description TEXT NULL,DisplayOrder INTEGER NOT NULL,CreatedAt TEXT NOT NULL);
                CREATE TABLE IF NOT EXISTS Sounds(Id TEXT PRIMARY KEY,DisplayName TEXT NOT NULL,ManagedRelativePath TEXT NOT NULL UNIQUE,OriginalFileName TEXT NOT NULL,ContentHash TEXT NOT NULL UNIQUE,Format TEXT NOT NULL,DurationMilliseconds INTEGER NULL,SampleRate INTEGER NOT NULL,ChannelCount INTEGER NOT NULL,FileSize INTEGER NOT NULL,CategoryId TEXT NULL REFERENCES Categories(Id) ON DELETE SET NULL,Volume REAL NOT NULL,DisplayOrder INTEGER NOT NULL,ImportedAt TEXT NOT NULL);
                CREATE TABLE IF NOT EXISTS SoundCollections(SoundId TEXT NOT NULL REFERENCES Sounds(Id) ON DELETE CASCADE,CollectionId TEXT NOT NULL REFERENCES Collections(Id) ON DELETE CASCADE,PRIMARY KEY(SoundId,CollectionId));
                CREATE INDEX IF NOT EXISTS IX_Sounds_CategoryOrder ON Sounds(CategoryId,DisplayOrder);
                CREATE INDEX IF NOT EXISTS IX_Sounds_Name ON Sounds(DisplayName);
                INSERT OR IGNORE INTO SchemaMigrations VALUES(1);
                """;
            await using (var command = connection.CreateCommand())
            {
                command.CommandText = schema;
                await command.ExecuteNonQueryAsync(cancellationToken);
            }

            await using var versionCommand = connection.CreateCommand();
            versionCommand.CommandText = "SELECT MAX(Version) FROM SchemaMigrations";
            var current = Convert.ToInt32(await versionCommand.ExecuteScalarAsync(cancellationToken), CultureInfo.InvariantCulture);
            if (current < 2)
            {
                await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
                await using var migration = connection.CreateCommand();
                migration.Transaction = (SqliteTransaction)transaction;
                migration.CommandText = "ALTER TABLE Collections RENAME TO SoundSets; ALTER TABLE SoundCollections RENAME TO SoundSetSounds; ALTER TABLE SoundSetSounds RENAME COLUMN CollectionId TO SoundSetId; CREATE INDEX IF NOT EXISTS IX_SoundSetSounds_Set ON SoundSetSounds(SoundSetId,SoundId); INSERT INTO SchemaMigrations(Version) VALUES(2);";
                await migration.ExecuteNonQueryAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
            }

            if (current < 3)
            {
                await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
                await using var migration = connection.CreateCommand();
                migration.Transaction = (SqliteTransaction)transaction;
                migration.CommandText = "ALTER TABLE Sounds ADD COLUMN PlaybackSpeed REAL NOT NULL DEFAULT 1.0; ALTER TABLE Sounds ADD COLUMN PitchSemitones REAL NOT NULL DEFAULT 0.0; INSERT INTO SchemaMigrations(Version) VALUES(3);";
                await migration.ExecuteNonQueryAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
            }

            if (current < 4)
            {
                await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
                await using var migration = connection.CreateCommand();
                migration.Transaction = (SqliteTransaction)transaction;
                migration.CommandText = """
                    ALTER TABLE Sounds ADD COLUMN ReverbEnabled INTEGER NOT NULL DEFAULT 0;
                    ALTER TABLE Sounds ADD COLUMN ReverbRoomSize REAL NOT NULL DEFAULT 0.75;
                    ALTER TABLE Sounds ADD COLUMN ReverbDecaySeconds REAL NOT NULL DEFAULT 1.4;
                    ALTER TABLE Sounds ADD COLUMN ReverbMix REAL NOT NULL DEFAULT 0.30;
                    ALTER TABLE Sounds ADD COLUMN DelayEnabled INTEGER NOT NULL DEFAULT 0;
                    ALTER TABLE Sounds ADD COLUMN DelayMilliseconds REAL NOT NULL DEFAULT 300.0;
                    ALTER TABLE Sounds ADD COLUMN DelayFeedback REAL NOT NULL DEFAULT 0.40;
                    ALTER TABLE Sounds ADD COLUMN DelayMix REAL NOT NULL DEFAULT 0.35;
                    INSERT INTO SchemaMigrations(Version) VALUES(4);
                    """;
                await migration.ExecuteNonQueryAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
            }

            if (current < 5)
            {
                await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
                await using var migration = connection.CreateCommand();
                migration.Transaction = (SqliteTransaction)transaction;
                migration.CommandText = """
                    ALTER TABLE Sounds ADD COLUMN DistortionEnabled INTEGER NOT NULL DEFAULT 0;
                    ALTER TABLE Sounds ADD COLUMN DistortionType INTEGER NOT NULL DEFAULT 0;
                    ALTER TABLE Sounds ADD COLUMN DistortionDrive REAL NOT NULL DEFAULT 0.35;
                    ALTER TABLE Sounds ADD COLUMN DistortionMix REAL NOT NULL DEFAULT 0.50;
                    ALTER TABLE Sounds ADD COLUMN BitcrusherBitDepth INTEGER NOT NULL DEFAULT 8;
                    ALTER TABLE Sounds ADD COLUMN BitcrusherSampleRate REAL NOT NULL DEFAULT 16000.0;
                    INSERT INTO SchemaMigrations(Version) VALUES(5);
                    """;
                await migration.ExecuteNonQueryAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
            }
        }
        finally { _initializationGate.Release(); }
    }
}
