using Microsoft.Data.Sqlite;
using SoundForge.Infrastructure.FileStorage;
using SoundForge.Infrastructure.Persistence;
using Xunit;
namespace SoundForge.Infrastructure.Tests;
public sealed class SoundOrganizationTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"sf-org-{Guid.NewGuid():N}");
    private AppPaths Paths => new(_root);

    [Fact]
    public async Task CategoryAndSoundSetOperationsMaintainRelations()
    {
        var ct = TestContext.Current.CancellationToken;
        using var db = new SoundForgeDatabase(Paths);
        var service = new SqliteSoundOrganizationService(db, Paths);
        await db.InitializeAsync(ct);
        var soundId = Guid.NewGuid();
        await using (var connection = new SqliteConnection($"Data Source={Paths.DatabaseFilePath};Foreign Keys=True;Pooling=False"))
        {
            await connection.OpenAsync(ct);
            await using var command = connection.CreateCommand();
            command.CommandText = "INSERT INTO Sounds(Id,DisplayName,ManagedRelativePath,OriginalFileName,ContentHash,Format,DurationMilliseconds,SampleRate,ChannelCount,FileSize,CategoryId,Volume,DisplayOrder,ImportedAt) VALUES($id,'beep','Library/a.wav','a.wav','hash','WAV',NULL,48000,2,100,NULL,1,0,$now)";
            command.Parameters.AddWithValue("$id", soundId.ToString()); command.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToString("O"));
            await command.ExecuteNonQueryAsync(ct);
        }
        var category = await service.CreateCategoryAsync("Effects", cancellationToken: ct);
        await Assert.ThrowsAsync<SqliteException>(() => service.CreateCategoryAsync("effects", cancellationToken: ct));
        await service.AssignSoundToCategoryAsync(soundId, category.Id, ct);
        Assert.Single(await service.GetSoundsByCategoryAsync(category.Id, ct));
        await service.DeleteCategoryAsync(category.Id, ct);
        await using (var connection = new SqliteConnection($"Data Source={Paths.DatabaseFilePath};Pooling=False"))
        {
            await connection.OpenAsync(ct); await using var command = connection.CreateCommand(); command.CommandText = "SELECT CategoryId FROM Sounds WHERE Id=$id"; command.Parameters.AddWithValue("$id", soundId.ToString());
            Assert.Equal(DBNull.Value, await command.ExecuteScalarAsync(ct));
        }
        var setA = await service.CreateSoundSetAsync("Favorites", cancellationToken: ct);
        var setB = await service.CreateSoundSetAsync("Work", cancellationToken: ct);
        await service.AddSoundToSetAsync(soundId, setA.Id, ct); await service.AddSoundToSetAsync(soundId, setA.Id, ct); await service.AddSoundToSetAsync(soundId, setB.Id, ct);
        Assert.Single(await service.GetSoundsInSetAsync(setA.Id, ct)); Assert.Single(await service.GetSoundsInSetAsync(setB.Id, ct));
        await service.DeleteSoundSetAsync(setA.Id, ct); Assert.Single(await service.GetSoundsInSetAsync(setB.Id, ct));
    }

    public void Dispose() { SqliteConnection.ClearAllPools(); if (Directory.Exists(_root)) Directory.Delete(_root, true); }
}
