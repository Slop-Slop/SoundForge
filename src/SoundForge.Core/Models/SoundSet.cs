namespace SoundForge.Core.Models;
public sealed record SoundSet(Guid Id,string Name,string? Description,int DisplayOrder,DateTimeOffset CreatedAt);
