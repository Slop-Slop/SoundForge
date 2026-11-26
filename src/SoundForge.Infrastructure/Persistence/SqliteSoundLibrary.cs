using Microsoft.Data.Sqlite;
using System.Globalization;
using SoundForge.Core.Interfaces;
using SoundForge.Core.Models;
using SoundForge.Infrastructure.FileStorage;

namespace SoundForge.Infrastructure.Persistence;

public sealed class SqliteSoundLibrary(SoundForgeDatabase database, AppPaths paths, ManagedAudioStore files, IAudioFileInspector inspector) : ISoundLibrary
{
    public async Task<ImportSummary> ImportAsync(IEnumerable<string> paths, IProgress<ImportItemResult>? progress = null, CancellationToken cancellationToken = default)
    {
        await database.InitializeAsync(cancellationToken);
        var results = new List<ImportItemResult>();
        foreach (var source in paths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            StagedAudioFile? staged = null;
            string? relative = null;
            try
            {
                staged = await files.StageAsync(source, cancellationToken);
                var info = await inspector.InspectAsync(files.Resolve(staged.TemporaryRelativePath), cancellationToken);
                var existingId = await FindByHashAsync(staged.Hash, cancellationToken);
                if (existingId is not null)
                {
                    await files.DiscardAsync(staged);
                    staged = null;
                    Report(new(source, null, true, "Identical audio content is already in the library.", existingId));
                    continue;
                }

                relative = files.Commit(staged);
                await using var connection = Open();
                await connection.OpenAsync(cancellationToken);
                await using var tx = await connection.BeginTransactionAsync(cancellationToken);
                var sound = new Sound(Guid.NewGuid(), Path.GetFileNameWithoutExtension(source), relative, Path.GetFileName(source), staged.Hash,
                    info.Format, info.DurationMilliseconds, info.SampleRate, info.ChannelCount, staged.Size, null, 1, 0, DateTimeOffset.UtcNow);
                await using var add = connection.CreateCommand();
                add.Transaction = (SqliteTransaction)tx;
                add.CommandText = "INSERT INTO Sounds(Id,DisplayName,ManagedRelativePath,OriginalFileName,ContentHash,Format,DurationMilliseconds,SampleRate,ChannelCount,FileSize,CategoryId,Volume,DisplayOrder,ImportedAt) VALUES($id,$name,$path,$original,$hash,$format,$duration,$rate,$channels,$size,NULL,1,0,$imported)";
                add.Parameters.AddWithValue("$id", sound.Id.ToString()); add.Parameters.AddWithValue("$name", sound.DisplayName); add.Parameters.AddWithValue("$path", sound.ManagedRelativePath); add.Parameters.AddWithValue("$original", sound.OriginalFileName); add.Parameters.AddWithValue("$hash", sound.ContentHash); add.Parameters.AddWithValue("$format", sound.Format); add.Parameters.AddWithValue("$duration", (object?)sound.DurationMilliseconds ?? DBNull.Value); add.Parameters.AddWithValue("$rate", sound.SampleRate); add.Parameters.AddWithValue("$channels", sound.ChannelCount); add.Parameters.AddWithValue("$size", sound.FileSize); add.Parameters.AddWithValue("$imported", sound.ImportedAt.ToString("O"));
                await add.ExecuteNonQueryAsync(cancellationToken);
                await tx.CommitAsync(cancellationToken);
                relative = null;
                staged = null;
                Report(new(source, sound, false, null));
            }
            catch (OperationCanceledException)
            {
                if (staged is not null) await files.DiscardAsync(staged);
                if (relative is not null && await FindByPathAsync(relative, CancellationToken.None) is null) await files.DeleteAsync(relative);
                throw;
            }
            catch (SqliteException exception) when (exception.SqliteErrorCode == 19 && staged is not null)
            {
                if (relative is not null) await files.DeleteAsync(relative);
                var existingId = await FindByHashAsync(staged.Hash, cancellationToken);
                await files.DiscardAsync(staged);
                staged = null;
                relative = null;
                if (existingId is not null) Report(new(source, null, true, "Identical audio content was imported concurrently and already exists in the library.", existingId));
                else Report(new(source, null, false, exception.Message));
            }
            catch (Exception exception)
            {
                if (staged is not null) await files.DiscardAsync(staged);
                if (relative is not null && await FindByPathAsync(relative, CancellationToken.None) is null) await files.DeleteAsync(relative);
                Report(new(source, null, false, exception.Message));
            }
        }
        return new(results);
        void Report(ImportItemResult item) { results.Add(item); progress?.Report(item); }
    }

    private async Task<Guid?> FindByHashAsync(string hash, CancellationToken cancellationToken)
    {
        await using var connection = Open(); await connection.OpenAsync(cancellationToken); await using var command = connection.CreateCommand();
        command.CommandText = "SELECT Id FROM Sounds WHERE ContentHash=$hash"; command.Parameters.AddWithValue("$hash", hash);
        var value = await command.ExecuteScalarAsync(cancellationToken);
        return value is string id ? Guid.Parse(id) : null;
    }

    private async Task<Guid?> FindByPathAsync(string relative, CancellationToken cancellationToken)
    {
        await using var connection = Open(); await connection.OpenAsync(cancellationToken); await using var command = connection.CreateCommand();
        command.CommandText = "SELECT Id FROM Sounds WHERE ManagedRelativePath=$path"; command.Parameters.AddWithValue("$path", relative);
        var value = await command.ExecuteScalarAsync(cancellationToken);
        return value is string id ? Guid.Parse(id) : null;
    }

    public async Task<IReadOnlyList<Sound>> SearchAsync(string? query, Guid? categoryId = null, Guid? collectionId = null, CancellationToken cancellationToken = default)
    {
        await database.InitializeAsync(cancellationToken); await using var c = Open(); await c.OpenAsync(cancellationToken); await using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT s.Id,s.DisplayName,s.ManagedRelativePath,s.OriginalFileName,s.ContentHash,s.Format,s.DurationMilliseconds,s.SampleRate,s.ChannelCount,s.FileSize,s.CategoryId,s.Volume,s.DisplayOrder,s.ImportedAt FROM Sounds s WHERE ($q='' OR s.DisplayName LIKE '%'||$q||'%' COLLATE NOCASE OR s.OriginalFileName LIKE '%'||$q||'%' COLLATE NOCASE) AND ($cat IS NULL OR s.CategoryId=$cat) AND ($col IS NULL OR EXISTS(SELECT 1 FROM SoundSetSounds sc WHERE sc.SoundId=s.Id AND sc.SoundSetId=$col)) ORDER BY s.DisplayOrder,s.DisplayName COLLATE NOCASE";
        cmd.Parameters.AddWithValue("$q", query?.Trim() ?? ""); cmd.Parameters.AddWithValue("$cat", (object?)categoryId?.ToString() ?? DBNull.Value); cmd.Parameters.AddWithValue("$col", (object?)collectionId?.ToString() ?? DBNull.Value);
        var list = new List<Sound>(); await using var r = await cmd.ExecuteReaderAsync(cancellationToken);
        while (await r.ReadAsync(cancellationToken)) list.Add(new(Guid.Parse(r.GetString(0)), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetString(5), r.IsDBNull(6) ? null : r.GetInt64(6), r.GetInt32(7), r.GetInt32(8), r.GetInt64(9), r.IsDBNull(10) ? null : Guid.Parse(r.GetString(10)), r.GetFloat(11), r.GetInt32(12), DateTimeOffset.Parse(r.GetString(13), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind)));
        return list;
    }

    public async Task<IReadOnlyList<ManagedSoundIntegrity>> CheckIntegrityAsync(CancellationToken cancellationToken = default)
    {
        var sounds = await SearchAsync(null, cancellationToken: cancellationToken);
        var results = new List<ManagedSoundIntegrity>(sounds.Count);
        foreach (var sound in sounds)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var path = files.Resolve(sound.ManagedRelativePath);
                FileStream stream;
                try
                {
                    stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
                        1, FileOptions.Asynchronous | FileOptions.SequentialScan);
                }
                catch (FileNotFoundException)
                {
                    results.Add(new(sound.Id, false, "The managed audio file is missing."));
                    continue;
                }
                catch (DirectoryNotFoundException)
                {
                    results.Add(new(sound.Id, false, "The managed audio file directory is missing."));
                    continue;
                }
                catch (UnauthorizedAccessException exception)
                {
                    results.Add(new(sound.Id, false, $"The managed audio file cannot be accessed: {exception.Message}"));
                    continue;
                }

                await using (stream)
                {
                    if (stream.Length == 0) throw new InvalidDataException("The managed audio file is empty.");
                }

                await inspector.InspectAsync(path, cancellationToken);
                results.Add(new(sound.Id, true, null));
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                results.Add(new(sound.Id, false, exception.Message));
            }
        }
        return results;
    }
    public Task RenameAsync(Guid id, string name, CancellationToken cancellationToken = default) => UpdateAsync("DisplayName", name.Trim(), id, cancellationToken);
    public Task SetVolumeAsync(Guid id, float volume, CancellationToken cancellationToken = default) => UpdateAsync("Volume", float.IsFinite(volume) ? Math.Clamp(volume, 0, 1) : 1, id, cancellationToken);
    public async Task DeleteAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var sound = (await SearchAsync(null, cancellationToken: cancellationToken)).FirstOrDefault(x => x.Id == id) ?? throw new KeyNotFoundException("Sound not found.");
        var path = files.Resolve(sound.ManagedRelativePath); var staged = path + ".deleting"; if (File.Exists(path)) File.Move(path, staged);
        try { await using var c = Open(); await c.OpenAsync(cancellationToken); await using var tx = await c.BeginTransactionAsync(cancellationToken); await using var cmd = c.CreateCommand(); cmd.Transaction = (SqliteTransaction)tx; cmd.CommandText = "DELETE FROM Sounds WHERE Id=$id"; cmd.Parameters.AddWithValue("$id", id.ToString()); await cmd.ExecuteNonQueryAsync(cancellationToken); await tx.CommitAsync(cancellationToken); if (File.Exists(staged)) File.Delete(staged); }
        catch { if (File.Exists(staged) && !File.Exists(path)) File.Move(staged, path); throw; }
    }
    private async Task UpdateAsync(string column, object value, Guid id, CancellationToken ct) { if (column is not ("DisplayName" or "Volume")) throw new ArgumentOutOfRangeException(nameof(column)); await using var c = Open(); await c.OpenAsync(ct); await using var cmd = c.CreateCommand(); cmd.CommandText = $"UPDATE Sounds SET {column}=$v WHERE Id=$id"; cmd.Parameters.AddWithValue("$v", value); cmd.Parameters.AddWithValue("$id", id.ToString()); if (await cmd.ExecuteNonQueryAsync(ct) == 0) throw new KeyNotFoundException("Sound not found."); }
    private SqliteConnection Open() => new($"Data Source={paths.DatabaseFilePath};Foreign Keys=True");
}
