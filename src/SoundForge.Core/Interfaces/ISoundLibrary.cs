using SoundForge.Core.Models;
namespace SoundForge.Core.Interfaces;
public interface ISoundLibrary
{
    Task<ImportSummary> ImportAsync(IEnumerable<string> paths, IProgress<ImportItemResult>? progress = null, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<Sound>> SearchAsync(string? query, Guid? categoryId = null, Guid? collectionId = null, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<ManagedSoundIntegrity>> CheckIntegrityAsync(CancellationToken cancellationToken = default);
    Task RenameAsync(Guid id, string name, CancellationToken cancellationToken = default);
    Task SetVolumeAsync(Guid id, float volume, CancellationToken cancellationToken = default);
    Task DeleteAsync(Guid id, CancellationToken cancellationToken = default);
}
