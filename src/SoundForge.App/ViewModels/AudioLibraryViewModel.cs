using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using Microsoft.Extensions.Logging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SoundForge.Audio.Playback;
using SoundForge.Core.Interfaces;
using SoundForge.Core.Models;
using SoundForge.Infrastructure.FileStorage;

namespace SoundForge.App.ViewModels;

public sealed partial class AudioLibraryViewModel : ObservableObject, IDisposable
{
    private readonly ISoundLibrary _library;
    private readonly ISoundOrganizationService _organization;
    private readonly IAudioPlaybackEngine _engine;
    private readonly ManagedAudioStore _files;
    private readonly ILogger<AudioLibraryViewModel>? _logger;
    private CancellationTokenSource? _loadCancellation;
    private CancellationTokenSource? _importCancellation;
    private CancellationTokenSource? _membershipCancellation;
    private Task<ImportSummary?>? _activeImport;
    private readonly Dictionary<Guid, Sound> _knownSounds = [];
    private bool _suppressSelectionUpdates;
    private bool _isDisposed;
    private readonly Dictionary<Guid, string> _integrityErrors = [];

    public Func<Task>? LibraryChanged { get; set; }

    public AudioLibraryViewModel(ISoundLibrary library, ISoundOrganizationService organization,
        IAudioPlaybackEngine engine, ManagedAudioStore files, ILogger<AudioLibraryViewModel>? logger = null)
    {
        _library = library; _organization = organization; _engine = engine; _files = files;
        _logger = logger;
        CategoryFilters.Add(new CategoryFilterOption(null, "All categories"));
        CategoryFilters.Add(new CategoryFilterOption(null, "Uncategorized", true));
        SoundSetFilters.Add(new SoundSetFilterOption(null, "All SoundSets"));
        SelectedCategoryFilter = CategoryFilters[0];
        SelectedSoundSetFilter = SoundSetFilters[0];
    }

    public ObservableCollection<Sound> Sounds { get; } = [];
    public ObservableCollection<CategoryFilterOption> CategoryFilters { get; } = [];
    public ObservableCollection<SoundSetFilterOption> SoundSetFilters { get; } = [];
    public ObservableCollection<SoundSetMembershipViewModel> SoundSetMemberships { get; } = [];
    public ObservableCollection<string> ImportDetails { get; } = [];

    [ObservableProperty] private string _searchText = string.Empty;
    [ObservableProperty] private CategoryFilterOption? _selectedCategoryFilter;
    [ObservableProperty] private SoundSetFilterOption? _selectedSoundSetFilter;
    [ObservableProperty] private Sound? _selectedSound;
    [ObservableProperty] private string _renameText = string.Empty;
    [ObservableProperty] private CategoryFilterOption? _selectedCategoryAssignment;
    [ObservableProperty] private float _selectedVolume = 1;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string _status = "Your imported sounds will appear here.";
    [ObservableProperty] private string _errorMessage = string.Empty;
    [ObservableProperty] private string _importStatus = string.Empty;
    [ObservableProperty] private int _importedCount;
    [ObservableProperty] private int _duplicateCount;
    [ObservableProperty] private int _failedCount;
    [ObservableProperty] private bool _isImporting;

    public string DeleteActionText => SelectedSound?.IsAvailable == false ? "Remove unavailable entry" : "Delete sound";

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        await ReloadFiltersAsync(cancellationToken);
        await RefreshAsync(cancellationToken);
    }

    public async Task ReconcileIntegrityAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var results = await _library.CheckIntegrityAsync(cancellationToken);
            ApplyIntegrityResults(results);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception exception)
        {
            LogFailure(exception, "reconcile managed audio files");
            ErrorMessage = $"Could not verify managed audio files: {exception.Message}";
        }
    }

    public void ApplyIntegrityResults(IEnumerable<ManagedSoundIntegrity> results)
    {
        RunOnDispatcher(() =>
        {
            _integrityErrors.Clear();
            foreach (var item in results.Where(item => !item.IsAvailable))
                _integrityErrors[item.SoundId] = item.Error ?? "The managed audio file is unavailable.";

            var selectedId = SelectedSound?.Id;
            _suppressSelectionUpdates = true;
            for (var index = 0; index < Sounds.Count; index++)
            {
                var sound = Sounds[index];
                var updated = _integrityErrors.TryGetValue(sound.Id, out var error)
                    ? sound with { AvailabilityError = error }
                    : sound with { AvailabilityError = null };
                Sounds[index] = updated;
                _knownSounds[updated.Id] = updated;
            }
            if (selectedId is Guid id) SelectedSound = Sounds.FirstOrDefault(sound => sound.Id == id);
            _suppressSelectionUpdates = false;
        });
    }

    [RelayCommand]
    private async Task RefreshLibraryAsync()
    {
        try
        {
            await ReloadFiltersAsync();
            await ReconcileIntegrityAsync();
            await RefreshAsync();
        }
        catch (Exception exception)
        {
            LogFailure(exception, "refresh library");
            ErrorMessage = $"Could not refresh the library: {exception.Message}";
        }
    }

    public async Task ReloadFiltersAsync(CancellationToken cancellationToken = default)
    {
        var priorCategory = SelectedCategoryFilter;
        var priorSet = SelectedSoundSetFilter;
        var categories = await _organization.GetCategoriesAsync(cancellationToken);
        var sets = await _organization.GetSoundSetsAsync(cancellationToken);
        await RunOnDispatcherAsync(() =>
        {
            CategoryFilters.Clear();
            CategoryFilters.Add(new CategoryFilterOption(null, "All categories"));
            CategoryFilters.Add(new CategoryFilterOption(null, "Uncategorized", true));
            foreach (var category in categories) CategoryFilters.Add(new CategoryFilterOption(category.Id, category.Name));
            SelectedCategoryFilter = priorCategory is null || priorCategory.IsUncategorized
                ? CategoryFilters.FirstOrDefault(x => x.IsUncategorized == (priorCategory?.IsUncategorized ?? false))
                : CategoryFilters.FirstOrDefault(x => x.Id == priorCategory.Id) ?? CategoryFilters[0];
            SoundSetFilters.Clear();
            SoundSetFilters.Add(new SoundSetFilterOption(null, "All SoundSets"));
            foreach (var set in sets) SoundSetFilters.Add(new SoundSetFilterOption(set.Id, set.Name));
            SelectedSoundSetFilter = priorSet is null ? SoundSetFilters[0] : SoundSetFilters.FirstOrDefault(x => x.Id == priorSet.Id) ?? SoundSetFilters[0];
        }, cancellationToken);
    }

    public async Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        _loadCancellation?.Cancel(); _loadCancellation?.Dispose();
        _loadCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var token = _loadCancellation.Token;
        try
        {
            IsBusy = true; ErrorMessage = string.Empty;
            var categoryId = SelectedCategoryFilter is { IsUncategorized: false } filter && filter.Name != "All categories" ? filter.Id : null;
            var setId = SelectedSoundSetFilter?.Id;
            var results = await _library.SearchAsync(SearchText, categoryId, setId, token);
            if (SelectedCategoryFilter?.IsUncategorized == true) results = results.Where(x => x.CategoryId is null).ToArray();
            await RunOnDispatcherAsync(() =>
            {
                _suppressSelectionUpdates = true;
                Sounds.Clear();
                foreach (var sound in results)
                {
                    var displaySound = _integrityErrors.TryGetValue(sound.Id, out var issue) ? sound with { AvailabilityError = issue } : sound;
                    Sounds.Add(displaySound); _knownSounds[sound.Id] = displaySound;
                }
                if (SelectedSound is not null) SelectedSound = Sounds.FirstOrDefault(x => x.Id == SelectedSound.Id);
                if (SelectedSound is null && Sounds.Count > 0) SelectedSound = Sounds[0];
                _suppressSelectionUpdates = false;
                Status = $"{Sounds.Count} sound{(Sounds.Count == 1 ? string.Empty : "s")} in library";
            }, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception exception) { _suppressSelectionUpdates = false; LogFailure(exception, "load library"); ErrorMessage = exception.Message; Status = "Could not load the library."; }
        finally { IsBusy = false; }
    }

    public void SelectSound(Sound? sound)
    {
        SelectedSound = sound;
        if (sound is not null) _knownSounds[sound.Id] = sound;
    }

    public Sound? FindSound(Guid id) => _knownSounds.GetValueOrDefault(id) ?? Sounds.FirstOrDefault(x => x.Id == id);

    public Sound? FindByManagedPath(string fullPath) => _knownSounds.Values.FirstOrDefault(sound =>
        string.Equals(_files.Resolve(sound.ManagedRelativePath), fullPath, StringComparison.OrdinalIgnoreCase));

    public Task<ImportSummary?> ImportFilesAsync(IEnumerable<string> paths, CancellationToken cancellationToken = default)
    {
        if (IsImporting) return _activeImport ?? Task.FromResult<ImportSummary?>(null);
        _activeImport = ImportFilesCoreAsync(paths, cancellationToken);
        return _activeImport;
    }

    private async Task<ImportSummary?> ImportFilesCoreAsync(IEnumerable<string> paths, CancellationToken cancellationToken)
    {
        var selected = paths.Where(path => !string.IsNullOrWhiteSpace(path)).ToArray();
        if (selected.Length == 0) return null;
        _importCancellation?.Dispose();
        _importCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var token = _importCancellation.Token;
        ImportedCount = DuplicateCount = FailedCount = 0;
        ImportDetails.Clear();
        ImportStatus = $"Importing {selected.Length} file{(selected.Length == 1 ? string.Empty : "s")}…";
        ErrorMessage = string.Empty; IsImporting = true;
        var acceptProgress = true;
        var progress = new Progress<ImportItemResult>(item =>
        {
            if (!acceptProgress) return;
            if (item.Sound is not null) ImportedCount++;
            else if (item.IsDuplicate) DuplicateCount++;
            else if (item.Error is not null) FailedCount++;
            ImportStatus = item.Error is not null
                ? $"{Path.GetFileName(item.SourcePath)}: {item.Error}"
                : item.IsDuplicate
                    ? $"Skipped duplicate: {Path.GetFileName(item.SourcePath)}"
                    : $"Imported: {item.Sound?.DisplayName}";
            ImportDetails.Add(DescribeImportResult(item));
        });
        try
        {
            var summary = await _library.ImportAsync(selected, progress, token);
            acceptProgress = false;
            ImportedCount = summary.ImportedCount; DuplicateCount = summary.DuplicateCount; FailedCount = summary.FailedCount;
            ImportDetails.Clear();
            foreach (var item in summary.Items) ImportDetails.Add(DescribeImportResult(item));
            ImportStatus = $"Import finished · {ImportedCount} added · {DuplicateCount} duplicates · {FailedCount} failed";
            await ReloadFiltersAsync(cancellationToken);
            await ReconcileIntegrityAsync(cancellationToken);
            await RefreshAsync(cancellationToken);
            await NotifyLibraryChangedAsync("import");
            return summary;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            acceptProgress = false;
            ImportStatus = $"Import cancelled · completed files remain in your library ({ImportedCount} added so far).";
            await RefreshAsync(CancellationToken.None);
            return null;
        }
        catch (Exception exception) { acceptProgress = false; LogFailure(exception, "import files"); ErrorMessage = $"Import could not complete: {exception.Message}"; return null; }
        finally { IsImporting = false; }
    }

    private static string DescribeImportResult(ImportItemResult item) => item.Error is not null
        ? $"Failed · {Path.GetFileName(item.SourcePath)}: {item.Error}"
        : item.IsDuplicate
            ? $"Duplicate · {Path.GetFileName(item.SourcePath)} (existing sound {item.ExistingSoundId?.ToString() ?? "already in library"})"
            : $"Imported · {item.Sound?.DisplayName ?? Path.GetFileName(item.SourcePath)}";

    [RelayCommand]
    private void CancelImport() => _importCancellation?.Cancel();

    [RelayCommand]
    private async Task RenameSelectedAsync()
    {
        var sound = SelectedSound;
        if (sound is null) return;
        try
        {
            await _library.RenameAsync(sound.Id, RenameText);
            await RefreshAsync();
            await NotifyLibraryChangedAsync("rename");
            Status = "Sound name saved.";
        }
        catch (Exception exception) { LogFailure(exception, "rename sound", sound.Id.ToString()); ErrorMessage = $"Sound was not renamed: {exception.Message}"; }
    }

    [RelayCommand]
    private async Task DeleteSelectedAsync()
    {
        if (SelectedSound is null) return;
        var sound = SelectedSound;
        try
        {
            var path = _files.Resolve(sound.ManagedRelativePath);
            foreach (var instance in _engine.Instances.Where(instance => string.Equals(Path.GetFullPath(instance.SourcePath), path, StringComparison.OrdinalIgnoreCase)))
                _engine.StopPlayback(instance.Id);
            await _library.DeleteAsync(sound.Id);
            _knownSounds.Remove(sound.Id);
            SelectedSound = null;
            await RefreshAsync();
            await NotifyLibraryChangedAsync("delete");
            Status = $"Deleted {sound.DisplayName} from the managed library.";
        }
        catch (Exception exception) { LogFailure(exception, "delete sound", sound.Id.ToString()); ErrorMessage = $"Sound was not deleted: {exception.Message}"; }
    }

    [RelayCommand]
    private async Task SaveVolumeAsync()
    {
        var sound = SelectedSound;
        if (sound is null) return;
        try
        {
            var volume = SelectedVolume;
            await _library.SetVolumeAsync(sound.Id, volume);
            _knownSounds[sound.Id] = sound with { Volume = volume };
            foreach (var instance in _engine.Instances.Where(x => string.Equals(Path.GetFullPath(x.SourcePath), _files.Resolve(sound.ManagedRelativePath), StringComparison.OrdinalIgnoreCase)))
                _engine.SetClipVolume(instance.Id, volume);
            await RefreshAsync();
            await NotifyLibraryChangedAsync("volume update");
            Status = "Sound volume saved.";
        }
        catch (Exception exception) { LogFailure(exception, "save sound volume", sound.Id.ToString()); ErrorMessage = $"Volume was not saved: {exception.Message}"; }
    }

    [RelayCommand]
    private async Task AssignCategoryAsync(CategoryFilterOption? category)
    {
        var sound = SelectedSound;
        if (sound is null || category is null) return;
        try
        {
            if (category.IsUncategorized || category.Name == "All categories") await _organization.RemoveSoundFromCategoryAsync(sound.Id);
            else if (category.Id is Guid categoryId) await _organization.AssignSoundToCategoryAsync(sound.Id, categoryId);
            var id = sound.Id;
            await RefreshAsync();
            SelectedSound = Sounds.FirstOrDefault(x => x.Id == id);
            await NotifyLibraryChangedAsync("category assignment");
            Status = "Category assignment saved.";
        }
        catch (Exception exception) { LogFailure(exception, "assign category", category.Id?.ToString() ?? category.Name); ErrorMessage = $"Category assignment failed: {exception.Message}"; }
    }

    [RelayCommand]
    private async Task PlaySelectedAsync()
    {
        var sound = SelectedSound;
        if (sound is null) return;
        if (!sound.IsAvailable) { ErrorMessage = $"{sound.DisplayName} is unavailable: {sound.AvailabilityError}. Remove this broken library entry or restore its managed file."; return; }
        try { await _engine.PlayAsync(_files.Resolve(sound.ManagedRelativePath), sound.Volume); Status = $"Playing {sound.DisplayName}."; }
        catch (Exception exception) { LogFailure(exception, "play library sound", sound.Id.ToString()); ErrorMessage = $"Could not play {sound.DisplayName}: {exception.Message}"; }
    }

    public async Task ReloadMembershipsAsync(CancellationToken cancellationToken = default)
    {
        _membershipCancellation?.Cancel();
        _membershipCancellation?.Dispose();
        _membershipCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var token = _membershipCancellation.Token;
        var selectedSoundId = SelectedSound?.Id;
        await RunOnDispatcherAsync(() => SoundSetMemberships.Clear(), token);
        if (selectedSoundId is null) return;
        try
        {
            var sets = await _organization.GetSoundSetsAsync(token);
            var memberships = new List<SoundSetMembershipViewModel>();
            foreach (var set in sets)
            {
                var sounds = await _organization.GetSoundsInSetAsync(set.Id, token);
                token.ThrowIfCancellationRequested();
                if (SelectedSound?.Id != selectedSoundId) return;
                memberships.Add(new SoundSetMembershipViewModel(set, sounds.Any(x => x.Id == selectedSoundId),
                    (soundSet, add) => UpdateMembershipAsync(soundSet, add)));
            }
            await RunOnDispatcherAsync(() =>
            {
                if (SelectedSound?.Id != selectedSoundId) return;
                SoundSetMemberships.Clear();
                foreach (var vm in memberships) SoundSetMemberships.Add(vm);
            }, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception exception) { LogFailure(exception, "load SoundSet memberships"); ErrorMessage = $"Could not load SoundSet membership: {exception.Message}"; }
    }

    private async Task UpdateMembershipAsync(SoundSet set, bool add)
    {
        var sound = SelectedSound;
        if (sound is null) return;
        try
        {
            if (add) await _organization.AddSoundToSetAsync(sound.Id, set.Id);
            else await _organization.RemoveSoundFromSetAsync(sound.Id, set.Id);
            await NotifyLibraryChangedAsync("SoundSet membership update");
            Status = add ? $"Added to {set.Name}." : $"Removed from {set.Name}.";
        }
        catch (Exception exception) { LogFailure(exception, "update SoundSet membership", set.Id.ToString()); ErrorMessage = $"SoundSet update failed: {exception.Message}"; await ReloadMembershipsAsync(); }
    }

    partial void OnSearchTextChanged(string value) => _ = RefreshAsync();
    partial void OnSelectedCategoryFilterChanged(CategoryFilterOption? value) { if (!_suppressSelectionUpdates) _ = RefreshAsync(); }
    partial void OnSelectedSoundSetFilterChanged(SoundSetFilterOption? value) { if (!_suppressSelectionUpdates) _ = RefreshAsync(); }
    partial void OnSelectedSoundChanged(Sound? value)
    {
        OnPropertyChanged(nameof(DeleteActionText));
        RenameText = value?.DisplayName ?? string.Empty;
        SelectedVolume = value?.Volume ?? 1;
        SelectedCategoryAssignment = value is null
            ? CategoryFilters.FirstOrDefault()
            : CategoryFilters.FirstOrDefault(x => x.Id == value.CategoryId && !x.IsUncategorized && x.Name != "All categories")
              ?? CategoryFilters.FirstOrDefault(x => x.IsUncategorized);
        if (!_suppressSelectionUpdates) _ = ReloadMembershipsAsync();
    }

    private void LogFailure(Exception exception, string operation, string context = "")
    {
        if (_logger is not null) LogOperationFailure(_logger, exception, operation, context);
    }

    private async Task NotifyLibraryChangedAsync(string operation)
    {
        if (LibraryChanged is null) return;
        try { await LibraryChanged(); }
        catch (Exception exception)
        {
            LogFailure(exception, $"refresh after {operation}");
            ErrorMessage = $"The {operation} was saved, but another library view could not refresh: {exception.Message}";
        }
    }

    [LoggerMessage(EventId = 2401, Level = LogLevel.Error, Message = "Audio library operation {Operation} failed. Context={Context}")]
    private static partial void LogOperationFailure(ILogger<AudioLibraryViewModel> logger, Exception exception, string operation, string context);

    public void Dispose()
    {
        if (_isDisposed) return;
        _isDisposed = true;
        _loadCancellation?.Cancel(); _loadCancellation?.Dispose();
        _membershipCancellation?.Cancel(); _membershipCancellation?.Dispose();
        _importCancellation?.Cancel(); _importCancellation?.Dispose();
    }

    public async Task CancelAndWaitForImportAsync()
    {
        if (_isDisposed) return;
        _importCancellation?.Cancel();
        if (_activeImport is not null)
        {
            try { await _activeImport.WaitAsync(TimeSpan.FromSeconds(10)); }
            catch (OperationCanceledException) { }
            catch (TimeoutException exception) { throw new TimeoutException("The import did not stop within the 10-second shutdown window.", exception); }
        }
    }

    private static async Task RunOnDispatcherAsync(Action action, CancellationToken cancellationToken = default)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is not null && !dispatcher.CheckAccess())
        {
            await dispatcher.InvokeAsync(action, System.Windows.Threading.DispatcherPriority.DataBind, cancellationToken).Task;
        }
        else
        {
            action();
        }
    }

    private static void RunOnDispatcher(Action action)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is not null && !dispatcher.CheckAccess())
        {
            dispatcher.Invoke(action, System.Windows.Threading.DispatcherPriority.DataBind);
        }
        else
        {
            action();
        }
    }
}

public sealed record CategoryFilterOption(Guid? Id, string Name, bool IsUncategorized = false);
public sealed record SoundSetFilterOption(Guid? Id, string Name);

public sealed class SoundSetMembershipViewModel : ObservableObject
{
    private readonly Func<SoundSet, bool, Task> _update;
    private bool _isMember;

    public SoundSetMembershipViewModel(SoundSet soundSet, bool isMember, Func<SoundSet, bool, Task> update)
    { SoundSet = soundSet; _isMember = isMember; _update = update; }
    public SoundSet SoundSet { get; }
    public string Name => SoundSet.Name;
    public bool IsMember { get => _isMember; set { if (SetProperty(ref _isMember, value)) _ = _update(SoundSet, value); } }

    public Task SetMembershipAsync(bool isMember)
    {
        if (_isMember == isMember) return Task.CompletedTask;
        _isMember = isMember;
        OnPropertyChanged(nameof(IsMember));
        return _update(SoundSet, isMember);
    }
}
