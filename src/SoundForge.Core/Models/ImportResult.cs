namespace SoundForge.Core.Models;
public sealed record ImportItemResult(string SourcePath,Sound? Sound,bool IsDuplicate,string? Error,Guid? ExistingSoundId=null);
public sealed record ImportSummary(IReadOnlyList<ImportItemResult> Items)
{ public int ImportedCount=>Items.Count(x=>x.Sound is not null&&!x.IsDuplicate); public int DuplicateCount=>Items.Count(x=>x.IsDuplicate); public int FailedCount=>Items.Count(x=>x.Error is not null); }
