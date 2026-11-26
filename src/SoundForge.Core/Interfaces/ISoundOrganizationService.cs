using SoundForge.Core.Models;
namespace SoundForge.Core.Interfaces;
public interface ISoundOrganizationService
{
 Task<Category> CreateCategoryAsync(string name,int displayOrder=0,CancellationToken cancellationToken=default);
 Task RenameCategoryAsync(Guid id,string name,CancellationToken cancellationToken=default); Task DeleteCategoryAsync(Guid id,CancellationToken cancellationToken=default);
 Task<IReadOnlyList<Category>> GetCategoriesAsync(CancellationToken cancellationToken=default); Task<Category> GetCategoryAsync(Guid id,CancellationToken cancellationToken=default); Task ReorderCategoriesAsync(IReadOnlyList<Guid> ids,CancellationToken cancellationToken=default);
 Task AssignSoundToCategoryAsync(Guid soundId,Guid categoryId,CancellationToken cancellationToken=default); Task RemoveSoundFromCategoryAsync(Guid soundId,CancellationToken cancellationToken=default); Task<IReadOnlyList<Sound>> GetSoundsByCategoryAsync(Guid categoryId,CancellationToken cancellationToken=default);
 Task<SoundSet> CreateSoundSetAsync(string name,string? description=null,int displayOrder=0,CancellationToken cancellationToken=default); Task RenameSoundSetAsync(Guid id,string name,CancellationToken cancellationToken=default); Task DeleteSoundSetAsync(Guid id,CancellationToken cancellationToken=default);
 Task<IReadOnlyList<SoundSet>> GetSoundSetsAsync(CancellationToken cancellationToken=default); Task<SoundSet> GetSoundSetAsync(Guid id,CancellationToken cancellationToken=default); Task ReorderSoundSetsAsync(IReadOnlyList<Guid> ids,CancellationToken cancellationToken=default);
 Task AddSoundToSetAsync(Guid soundId,Guid soundSetId,CancellationToken cancellationToken=default); Task RemoveSoundFromSetAsync(Guid soundId,Guid soundSetId,CancellationToken cancellationToken=default); Task<IReadOnlyList<Sound>> GetSoundsInSetAsync(Guid soundSetId,CancellationToken cancellationToken=default);
}
