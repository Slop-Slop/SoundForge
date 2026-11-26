using System.Security.Cryptography;

namespace SoundForge.Infrastructure.FileStorage;

public sealed record StagedAudioFile(string TemporaryRelativePath, string Extension, string Hash, long Size);

public sealed class ManagedAudioStore(AppPaths paths)
{
    public async Task<StagedAudioFile> StageAsync(string source, CancellationToken cancellationToken = default)
    {
        if (!File.Exists(source)) throw new FileNotFoundException("Source audio file was not found.", source);
        Directory.CreateDirectory(paths.LibraryDirectory);
        var extension = Path.GetExtension(source).ToLowerInvariant();
        var stagingDirectory = Path.Combine(paths.LibraryDirectory, ".staging");
        Directory.CreateDirectory(stagingDirectory);
        var name = $"{Guid.NewGuid():N}.tmp{extension}";
        var temporary = Path.Combine(stagingDirectory, name);
        try
        {
            await using (var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.Asynchronous | FileOptions.SequentialScan))
            await using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                await input.CopyToAsync(output, cancellationToken);
                await output.FlushAsync(cancellationToken);
            }
            var hash = await HashAsync(temporary, cancellationToken);
            return new StagedAudioFile(Path.GetRelativePath(paths.RootDirectory, temporary), extension, hash, new FileInfo(temporary).Length);
        }
        catch
        {
            if (File.Exists(temporary)) File.Delete(temporary);
            throw;
        }
    }

    public string Commit(StagedAudioFile staged)
    {
        var temporary = Resolve(staged.TemporaryRelativePath);
        var name = $"{Guid.NewGuid():N}{staged.Extension}";
        var relative = Path.Combine("Library", name);
        var final = Resolve(relative);
        File.Move(temporary, final);
        return relative;
    }

    public string Resolve(string relative)
    {
        if (Path.IsPathRooted(relative)) throw new InvalidOperationException("Managed paths must be relative to the application data directory.");
        var root = Path.GetFullPath(paths.RootDirectory) + Path.DirectorySeparatorChar;
        var resolved = Path.GetFullPath(Path.Combine(paths.RootDirectory, relative));
        if (!resolved.StartsWith(root, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Managed path escaped the application data directory.");
        return resolved;
    }

    public Task DeleteAsync(string relative)
    {
        var file = Resolve(relative);
        if (File.Exists(file)) File.Delete(file);
        return Task.CompletedTask;
    }

    public Task DiscardAsync(StagedAudioFile staged) => DeleteAsync(staged.TemporaryRelativePath);

    private static async Task<string> HashAsync(string path, CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.Asynchronous | FileOptions.SequentialScan);
        return Convert.ToHexString(await SHA256.HashDataAsync(stream, cancellationToken));
    }
}
