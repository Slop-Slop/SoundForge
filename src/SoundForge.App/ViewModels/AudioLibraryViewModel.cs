using System.Collections.ObjectModel;
using System.Globalization;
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
    private bool _suppressEffectPresetSync;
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

        ReverbPresets.Add(new ReverbPresetOption(ReverbPreset.Custom, "Custom"));
        ReverbPresets.Add(new ReverbPresetOption(ReverbPreset.SmallRoom, "Small Room"));
        ReverbPresets.Add(new ReverbPresetOption(ReverbPreset.LargeRoom, "Large Room"));
        ReverbPresets.Add(new ReverbPresetOption(ReverbPreset.Hall, "Hall"));
        ReverbPresets.Add(new ReverbPresetOption(ReverbPreset.Cathedral, "Cathedral"));
        _selectedReverbPreset = ReverbPresets.First(x => x.Preset == ReverbPreset.LargeRoom);

        DelayPresets.Add(new DelayPresetOption(DelayPreset.Custom, "Custom"));
        DelayPresets.Add(new DelayPresetOption(DelayPreset.Slapback, "Slapback"));
        DelayPresets.Add(new DelayPresetOption(DelayPreset.TightEcho, "Tight Echo"));
        DelayPresets.Add(new DelayPresetOption(DelayPreset.LongEcho, "Long Echo"));
        DelayPresets.Add(new DelayPresetOption(DelayPreset.AmbientRepeat, "Ambient Repeat"));
        _selectedDelayPreset = DelayPresets.First(x => x.Preset == DelayPreset.Custom);

        DistortionTypes.Add(new DistortionTypeOption(DistortionType.SoftClip, "Soft Clip"));
        DistortionTypes.Add(new DistortionTypeOption(DistortionType.HardClip, "Hard Clip"));
        DistortionTypes.Add(new DistortionTypeOption(DistortionType.Overdrive, "Overdrive"));
        DistortionTypes.Add(new DistortionTypeOption(DistortionType.Saturation, "Saturation"));
        DistortionTypes.Add(new DistortionTypeOption(DistortionType.Bitcrusher, "Bitcrusher"));
        _selectedDistortionType = DistortionTypes[0];

        DistortionPresets.Add(new DistortionPresetOption(DistortionPreset.Custom, "Custom"));
        DistortionPresets.Add(new DistortionPresetOption(DistortionPreset.WarmSoftClip, "Warm Soft Clip"));
        DistortionPresets.Add(new DistortionPresetOption(DistortionPreset.PunchyHardClip, "Punchy Hard Clip"));
        DistortionPresets.Add(new DistortionPresetOption(DistortionPreset.CrunchOverdrive, "Crunch Overdrive"));
        DistortionPresets.Add(new DistortionPresetOption(DistortionPreset.TapeSaturation, "Tape Saturation"));
        DistortionPresets.Add(new DistortionPresetOption(DistortionPreset.RetroBitcrusher, "Retro Bitcrusher"));
        _selectedDistortionPreset = DistortionPresets[0];
    }

    public ObservableCollection<Sound> Sounds { get; } = [];
    public ObservableCollection<CategoryFilterOption> CategoryFilters { get; } = [];
    public ObservableCollection<SoundSetFilterOption> SoundSetFilters { get; } = [];
    public ObservableCollection<SoundSetMembershipViewModel> SoundSetMemberships { get; } = [];
    public ObservableCollection<string> ImportDetails { get; } = [];
    public ObservableCollection<ReverbPresetOption> ReverbPresets { get; } = [];
    public ObservableCollection<DelayPresetOption> DelayPresets { get; } = [];
    public ObservableCollection<DistortionTypeOption> DistortionTypes { get; } = [];
    public ObservableCollection<DistortionPresetOption> DistortionPresets { get; } = [];

    [ObservableProperty] private string _searchText = string.Empty;
    [ObservableProperty] private CategoryFilterOption? _selectedCategoryFilter;
    [ObservableProperty] private SoundSetFilterOption? _selectedSoundSetFilter;
    [ObservableProperty] private Sound? _selectedSound;
    [ObservableProperty] private string _renameText = string.Empty;
    [ObservableProperty] private CategoryFilterOption? _selectedCategoryAssignment;
    [ObservableProperty] private float _selectedVolume = 1;
    [ObservableProperty] private float _selectedPlaybackSpeed = SoundProcessingDefaults.DefaultPlaybackSpeed;
    [ObservableProperty] private float _selectedPitchSemitones = SoundProcessingDefaults.DefaultPitchSemitones;
    [ObservableProperty] private bool _isReverbEnabled;
    [ObservableProperty] private float _reverbRoomSize = SoundAudioEffects.DefaultReverbRoomSize;
    [ObservableProperty] private float _reverbDecaySeconds = SoundAudioEffects.DefaultReverbDecaySeconds;
    [ObservableProperty] private float _reverbMix = SoundAudioEffects.DefaultReverbMix;
    [ObservableProperty] private ReverbPresetOption? _selectedReverbPreset;
    [ObservableProperty] private bool _isDelayEnabled;
    [ObservableProperty] private float _delayMilliseconds = SoundAudioEffects.DefaultDelayMilliseconds;
    [ObservableProperty] private float _delayFeedback = SoundAudioEffects.DefaultDelayFeedback;
    [ObservableProperty] private float _delayMix = SoundAudioEffects.DefaultDelayMix;
    [ObservableProperty] private DelayPresetOption? _selectedDelayPreset;
    [ObservableProperty] private bool _isDistortionEnabled;
    [ObservableProperty] private DistortionTypeOption? _selectedDistortionType;
    [ObservableProperty] private DistortionPresetOption? _selectedDistortionPreset;
    [ObservableProperty] private float _distortionDrive = SoundAudioEffects.DefaultDistortionDrive;
    [ObservableProperty] private float _distortionMix = SoundAudioEffects.DefaultDistortionMix;
    [ObservableProperty] private int _bitcrusherBitDepth = SoundAudioEffects.DefaultBitcrusherBitDepth;
    [ObservableProperty] private float _bitcrusherSampleRate = SoundAudioEffects.DefaultBitcrusherSampleRate;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string _status = "Your imported sounds will appear here.";
    [ObservableProperty] private string _errorMessage = string.Empty;
    [ObservableProperty] private string _importStatus = string.Empty;
    [ObservableProperty] private int _importedCount;
    [ObservableProperty] private int _duplicateCount;
    [ObservableProperty] private int _failedCount;
    [ObservableProperty] private bool _isImporting;

    public static double MinPlaybackSpeedOption => SoundProcessingDefaults.MinPlaybackSpeed;
    public static double MaxPlaybackSpeedOption => SoundProcessingDefaults.MaxPlaybackSpeed;
    public static double MinPitchSemitonesOption => SoundProcessingDefaults.MinPitchSemitones;
    public static double MaxPitchSemitonesOption => SoundProcessingDefaults.MaxPitchSemitones;
    public static double MinReverbRoomSizeOption => SoundAudioEffects.MinReverbRoomSize;
    public static double MaxReverbRoomSizeOption => SoundAudioEffects.MaxReverbRoomSize;
    public static double MinReverbDecayOption => SoundAudioEffects.MinReverbDecaySeconds;
    public static double MaxReverbDecayOption => SoundAudioEffects.MaxReverbDecaySeconds;
    public static double MinDelayMsOption => SoundAudioEffects.MinDelayMilliseconds;
    public static double MaxDelayMsOption => SoundAudioEffects.MaxDelayMilliseconds;
    public static double MinDelayFeedbackOption => SoundAudioEffects.MinDelayFeedback;
    public static double MaxDelayFeedbackOption => SoundAudioEffects.MaxDelayFeedback;
    public static double MinDistortionDriveOption => SoundAudioEffects.MinDistortionDrive;
    public static double MaxDistortionDriveOption => SoundAudioEffects.MaxDistortionDrive;
    public static double MinBitcrusherBitDepthOption => SoundAudioEffects.MinBitcrusherBitDepth;
    public static double MaxBitcrusherBitDepthOption => SoundAudioEffects.MaxBitcrusherBitDepth;
    public static double MinBitcrusherSampleRateOption => SoundAudioEffects.MinBitcrusherSampleRate;
    public static double MaxBitcrusherSampleRateOption => SoundAudioEffects.MaxBitcrusherSampleRate;
    public bool IsBitcrusherSelected => SelectedDistortionType?.Type == DistortionType.Bitcrusher;
    public string DeleteActionText => SelectedSound?.IsAvailable == false ? "Remove unavailable entry" : "Delete sound";
    public string ReverbRoomSizeText => string.Create(CultureInfo.InvariantCulture, $"{SoundAudioEffects.ClampRoomSize(ReverbRoomSize):0.00}×");
    public string ReverbDecayText => string.Create(CultureInfo.InvariantCulture, $"{SoundAudioEffects.ClampDecaySeconds(ReverbDecaySeconds):0.00} s");
    public string ReverbMixText => string.Create(CultureInfo.InvariantCulture, $"{SoundAudioEffects.ClampMix(ReverbMix, SoundAudioEffects.DefaultReverbMix):P0}");
    public string DelayMsText => string.Create(CultureInfo.InvariantCulture, $"{SoundAudioEffects.ClampDelayMilliseconds(DelayMilliseconds):0} ms");
    public string DelayFeedbackText => string.Create(CultureInfo.InvariantCulture, $"{SoundAudioEffects.ClampDelayFeedback(DelayFeedback):P0}");
    public string DelayMixText => string.Create(CultureInfo.InvariantCulture, $"{SoundAudioEffects.ClampMix(DelayMix, SoundAudioEffects.DefaultDelayMix):P0}");
    public string DistortionDriveText => string.Create(CultureInfo.InvariantCulture, $"{SoundAudioEffects.ClampDistortionDrive(DistortionDrive):P0}");
    public string DistortionMixText => string.Create(CultureInfo.InvariantCulture, $"{SoundAudioEffects.ClampMix(DistortionMix, SoundAudioEffects.DefaultDistortionMix):P0}");
    public string BitcrusherBitDepthText => string.Create(CultureInfo.InvariantCulture, $"{SoundAudioEffects.ClampBitcrusherBitDepth(BitcrusherBitDepth)}-bit");
    public string BitcrusherSampleRateText => string.Create(CultureInfo.InvariantCulture, $"{SoundAudioEffects.ClampBitcrusherSampleRate(BitcrusherSampleRate) / 1000.0:0.#} kHz");
    public string SelectedSpeedText => string.Create(CultureInfo.InvariantCulture, $"{SoundProcessingDefaults.ClampPlaybackSpeed(SelectedPlaybackSpeed):0.00}×");
    public string SelectedPitchText => SoundProcessingDefaults.ClampPitchSemitones(SelectedPitchSemitones) switch
    {
        > 0.05f => string.Create(CultureInfo.InvariantCulture, $"+{SoundProcessingDefaults.ClampPitchSemitones(SelectedPitchSemitones):0.#} st"),
        var p => string.Create(CultureInfo.InvariantCulture, $"{p:0.#} st")
    };
    public string AdjustedDurationText => SelectedSound?.DurationMilliseconds is long ms
        ? TimeSpan.FromMilliseconds(Math.Max(1, Math.Round(ms / (double)SoundProcessingDefaults.ClampPlaybackSpeed(SelectedPlaybackSpeed)))).ToString(@"m\:ss", CultureInfo.InvariantCulture)
        : "—";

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
                if (!_isDisposed && SelectedSound is not null) _ = ReloadMembershipsAsync();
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
    private async Task SaveAudioAdjustmentsAsync()
    {
        var sound = SelectedSound;
        if (sound is null) return;
        try
        {
            var speed = SoundProcessingDefaults.ClampPlaybackSpeed(SelectedPlaybackSpeed);
            var pitch = SoundProcessingDefaults.ClampPitchSemitones(SelectedPitchSemitones);
            await _library.SetAudioAdjustmentsAsync(sound.Id, speed, pitch);
            _knownSounds[sound.Id] = sound with { PlaybackSpeed = speed, PitchSemitones = pitch };
            await RefreshAsync();
            await NotifyLibraryChangedAsync("speed and pitch update");
            Status = $"Saved {SelectedSpeedText}, {SelectedPitchText} for {sound.DisplayName}.";
        }
        catch (Exception exception) { LogFailure(exception, "save speed and pitch", sound.Id.ToString()); ErrorMessage = $"Speed and pitch could not be saved: {exception.Message}"; }
    }

    [RelayCommand]
    private async Task ResetSpeedAsync()
    {
        SelectedPlaybackSpeed = SoundProcessingDefaults.DefaultPlaybackSpeed;
        var sound = SelectedSound;
        if (sound is null) return;
        try
        {
            await _library.SetPlaybackSpeedAsync(sound.Id, SoundProcessingDefaults.DefaultPlaybackSpeed);
            _knownSounds[sound.Id] = sound with { PlaybackSpeed = SoundProcessingDefaults.DefaultPlaybackSpeed };
            await RefreshAsync();
            await NotifyLibraryChangedAsync("speed reset");
            Status = $"Reset playback speed for {sound.DisplayName}.";
        }
        catch (Exception exception) { LogFailure(exception, "reset playback speed", sound.Id.ToString()); ErrorMessage = $"Playback speed could not be reset: {exception.Message}"; }
    }

    [RelayCommand]
    private async Task ResetPitchAsync()
    {
        SelectedPitchSemitones = SoundProcessingDefaults.DefaultPitchSemitones;
        var sound = SelectedSound;
        if (sound is null) return;
        try
        {
            await _library.SetPitchSemitonesAsync(sound.Id, SoundProcessingDefaults.DefaultPitchSemitones);
            _knownSounds[sound.Id] = sound with { PitchSemitones = SoundProcessingDefaults.DefaultPitchSemitones };
            await RefreshAsync();
            await NotifyLibraryChangedAsync("pitch reset");
            Status = $"Reset pitch shift for {sound.DisplayName}.";
        }
        catch (Exception exception) { LogFailure(exception, "reset pitch shift", sound.Id.ToString()); ErrorMessage = $"Pitch shift could not be reset: {exception.Message}"; }
    }

    [RelayCommand]
    private async Task ResetAudioAdjustmentsAsync()
    {
        SelectedPlaybackSpeed = SoundProcessingDefaults.DefaultPlaybackSpeed;
        SelectedPitchSemitones = SoundProcessingDefaults.DefaultPitchSemitones;
        var sound = SelectedSound;
        if (sound is null) return;
        try
        {
            await _library.ResetAudioAdjustmentsAsync(sound.Id);
            _knownSounds[sound.Id] = sound with
            {
                PlaybackSpeed = SoundProcessingDefaults.DefaultPlaybackSpeed,
                PitchSemitones = SoundProcessingDefaults.DefaultPitchSemitones
            };
            await RefreshAsync();
            await NotifyLibraryChangedAsync("speed and pitch reset");
            Status = $"Reset speed and pitch for {sound.DisplayName}.";
        }
        catch (Exception exception) { LogFailure(exception, "reset speed and pitch", sound.Id.ToString()); ErrorMessage = $"Speed and pitch could not be reset: {exception.Message}"; }
    }

    [RelayCommand]
    private async Task SaveEffectsAsync()
    {
        var sound = SelectedSound;
        if (sound is null) return;
        try
        {
            var effects = BuildEffects();
            await _library.SetEffectsAsync(sound.Id, effects);
            _knownSounds[sound.Id] = sound with { Effects = effects };
            await RefreshAsync();
            await NotifyLibraryChangedAsync("effects update");
            Status = $"Saved audio effects for {sound.DisplayName}.";
        }
        catch (Exception exception) { LogFailure(exception, "save audio effects", sound.Id.ToString()); ErrorMessage = $"Effects could not be saved: {exception.Message}"; }
    }

    [RelayCommand]
    private Task ResetReverbAsync() =>
        ResetEffectSectionAsync(fx => fx.ResetReverb(), "reverb reset", "Reverb");

    [RelayCommand]
    private Task ResetDelayAsync() =>
        ResetEffectSectionAsync(fx => fx.ResetDelay(), "echo/delay reset", "Echo/Delay");

    [RelayCommand]
    private Task ResetDistortionAsync() =>
        ResetEffectSectionAsync(fx => fx.ResetDistortion(), "distortion reset", "Distortion");

    private async Task ResetEffectSectionAsync(
        Func<SoundAudioEffects, SoundAudioEffects> transform,
        string notifyOperation,
        string label)
    {
        var updated = transform(BuildEffects());
        ApplyEffectsToProperties(updated);
        var sound = SelectedSound;
        if (sound is null) return;
        try
        {
            await _library.SetEffectsAsync(sound.Id, updated);
            _knownSounds[sound.Id] = sound with { Effects = updated };
            await RefreshAsync();
            await NotifyLibraryChangedAsync(notifyOperation);
            Status = $"Reset {label.ToLowerInvariant()} for {sound.DisplayName}.";
        }
        catch (Exception exception)
        {
            LogFailure(exception, $"reset {label.ToLowerInvariant()}", sound.Id.ToString());
            ErrorMessage = $"{label} could not be reset: {exception.Message}";
        }
    }

    [RelayCommand]
    private async Task ResetEffectsAsync()
    {
        ApplyEffectsToProperties(SoundAudioEffects.Default);
        var sound = SelectedSound;
        if (sound is null) return;
        try
        {
            await _library.ResetEffectsAsync(sound.Id);
            _knownSounds[sound.Id] = sound with { Effects = SoundAudioEffects.Default };
            await RefreshAsync();
            await NotifyLibraryChangedAsync("effects reset");
            Status = $"Reset all effects for {sound.DisplayName}.";
        }
        catch (Exception exception) { LogFailure(exception, "reset effects", sound.Id.ToString()); ErrorMessage = $"Effects could not be reset: {exception.Message}"; }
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
        try
        {
            var speed = SoundProcessingDefaults.ClampPlaybackSpeed(SelectedPlaybackSpeed);
            var pitch = SoundProcessingDefaults.ClampPitchSemitones(SelectedPitchSemitones);
            var effects = BuildEffects();
            await _engine.PlayAsync(_files.Resolve(sound.ManagedRelativePath), SelectedVolume, speed, pitch, effects);
            Status = $"Previewing {sound.DisplayName} ({SelectedSpeedText}, {SelectedPitchText}).";
        }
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
        SelectedPlaybackSpeed = value?.PlaybackSpeed ?? SoundProcessingDefaults.DefaultPlaybackSpeed;
        SelectedPitchSemitones = value?.PitchSemitones ?? SoundProcessingDefaults.DefaultPitchSemitones;
        ApplyEffectsToProperties(value?.Effects ?? SoundAudioEffects.Default);
        OnPropertyChanged(nameof(AdjustedDurationText));
        SelectedCategoryAssignment = value is null
            ? CategoryFilters.FirstOrDefault()
            : CategoryFilters.FirstOrDefault(x => x.Id == value.CategoryId && !x.IsUncategorized && x.Name != "All categories")
              ?? CategoryFilters.FirstOrDefault(x => x.IsUncategorized);
        if (!_suppressSelectionUpdates) _ = ReloadMembershipsAsync();
    }

    partial void OnSelectedPlaybackSpeedChanged(float value)
    {
        OnPropertyChanged(nameof(SelectedSpeedText));
        OnPropertyChanged(nameof(AdjustedDurationText));
    }

    partial void OnSelectedPitchSemitonesChanged(float value) => OnPropertyChanged(nameof(SelectedPitchText));

    partial void OnSelectedReverbPresetChanged(ReverbPresetOption? value)
    {
        if (_suppressEffectPresetSync || value is null || value.Preset == ReverbPreset.Custom) return;
        var (room, decay, mix) = SoundAudioEffects.GetReverbPresetValues(value.Preset);
        _suppressEffectPresetSync = true;
        try
        {
            IsReverbEnabled = true;
            ReverbRoomSize = room;
            ReverbDecaySeconds = decay;
            ReverbMix = mix;
        }
        finally
        {
            _suppressEffectPresetSync = false;
        }
    }

    partial void OnReverbRoomSizeChanged(float value)
    {
        OnPropertyChanged(nameof(ReverbRoomSizeText));
        SyncDetectedReverbPreset();
    }

    partial void OnReverbDecaySecondsChanged(float value)
    {
        OnPropertyChanged(nameof(ReverbDecayText));
        SyncDetectedReverbPreset();
    }

    partial void OnReverbMixChanged(float value)
    {
        OnPropertyChanged(nameof(ReverbMixText));
        SyncDetectedReverbPreset();
    }

    partial void OnSelectedDelayPresetChanged(DelayPresetOption? value)
    {
        if (_suppressEffectPresetSync || value is null || value.Preset == DelayPreset.Custom) return;
        var (ms, feedback, mix) = SoundAudioEffects.GetDelayPresetValues(value.Preset);
        _suppressEffectPresetSync = true;
        try
        {
            IsDelayEnabled = true;
            DelayMilliseconds = ms;
            DelayFeedback = feedback;
            DelayMix = mix;
        }
        finally
        {
            _suppressEffectPresetSync = false;
        }
    }

    partial void OnDelayMillisecondsChanged(float value)
    {
        OnPropertyChanged(nameof(DelayMsText));
        SyncDetectedDelayPreset();
    }

    partial void OnDelayFeedbackChanged(float value)
    {
        OnPropertyChanged(nameof(DelayFeedbackText));
        SyncDetectedDelayPreset();
    }

    partial void OnDelayMixChanged(float value)
    {
        OnPropertyChanged(nameof(DelayMixText));
        SyncDetectedDelayPreset();
    }

    partial void OnSelectedDistortionPresetChanged(DistortionPresetOption? value)
    {
        if (_suppressEffectPresetSync || value is null || value.Preset == DistortionPreset.Custom) return;
        var (type, drive, mix, bits, rate) = SoundAudioEffects.GetDistortionPresetValues(value.Preset);
        _suppressEffectPresetSync = true;
        try
        {
            IsDistortionEnabled = true;
            SelectedDistortionType = DistortionTypes.FirstOrDefault(t => t.Type == type) ?? DistortionTypes[0];
            DistortionDrive = drive;
            DistortionMix = mix;
            BitcrusherBitDepth = bits;
            BitcrusherSampleRate = rate;
        }
        finally
        {
            _suppressEffectPresetSync = false;
        }
        OnPropertyChanged(nameof(IsBitcrusherSelected));
    }

    partial void OnSelectedDistortionTypeChanged(DistortionTypeOption? value)
    {
        OnPropertyChanged(nameof(IsBitcrusherSelected));
        SyncDetectedDistortionPreset();
    }

    partial void OnDistortionDriveChanged(float value)
    {
        OnPropertyChanged(nameof(DistortionDriveText));
        SyncDetectedDistortionPreset();
    }

    partial void OnDistortionMixChanged(float value)
    {
        OnPropertyChanged(nameof(DistortionMixText));
        SyncDetectedDistortionPreset();
    }

    partial void OnBitcrusherBitDepthChanged(int value)
    {
        OnPropertyChanged(nameof(BitcrusherBitDepthText));
        SyncDetectedDistortionPreset();
    }

    partial void OnBitcrusherSampleRateChanged(float value)
    {
        OnPropertyChanged(nameof(BitcrusherSampleRateText));
        SyncDetectedDistortionPreset();
    }

    private SoundAudioEffects BuildEffects() => new SoundAudioEffects(
        IsReverbEnabled,
        ReverbRoomSize,
        ReverbDecaySeconds,
        ReverbMix,
        IsDelayEnabled,
        DelayMilliseconds,
        DelayFeedback,
        DelayMix,
        IsDistortionEnabled,
        SelectedDistortionType?.Type ?? DistortionType.SoftClip,
        DistortionDrive,
        DistortionMix,
        BitcrusherBitDepth,
        BitcrusherSampleRate).Normalize();

    private void ApplyEffectsToProperties(SoundAudioEffects effects)
    {
        var normalized = effects.Normalize();
        _suppressEffectPresetSync = true;
        try
        {
            IsReverbEnabled = normalized.ReverbEnabled;
            ReverbRoomSize = normalized.ReverbRoomSize;
            ReverbDecaySeconds = normalized.ReverbDecaySeconds;
            ReverbMix = normalized.ReverbMix;
            SelectedReverbPreset = ReverbPresets.FirstOrDefault(p => p.Preset == normalized.DetectReverbPreset()) ?? ReverbPresets[0];

            IsDelayEnabled = normalized.DelayEnabled;
            DelayMilliseconds = normalized.DelayMilliseconds;
            DelayFeedback = normalized.DelayFeedback;
            DelayMix = normalized.DelayMix;
            SelectedDelayPreset = DelayPresets.FirstOrDefault(p => p.Preset == normalized.DetectDelayPreset()) ?? DelayPresets[0];

            IsDistortionEnabled = normalized.DistortionEnabled;
            SelectedDistortionType = DistortionTypes.FirstOrDefault(t => t.Type == normalized.DistortionType) ?? DistortionTypes[0];
            DistortionDrive = normalized.DistortionDrive;
            DistortionMix = normalized.DistortionMix;
            BitcrusherBitDepth = normalized.BitcrusherBitDepth;
            BitcrusherSampleRate = normalized.BitcrusherSampleRate;
            SelectedDistortionPreset = DistortionPresets.FirstOrDefault(p => p.Preset == normalized.DetectDistortionPreset()) ?? DistortionPresets[0];
        }
        finally
        {
            _suppressEffectPresetSync = false;
        }
        OnPropertyChanged(nameof(IsBitcrusherSelected));
    }

    private void SyncDetectedReverbPreset()
    {
        if (_suppressEffectPresetSync) return;
        _suppressEffectPresetSync = true;
        try
        {
            var detected = BuildEffects().DetectReverbPreset();
            SelectedReverbPreset = ReverbPresets.FirstOrDefault(p => p.Preset == detected) ?? ReverbPresets[0];
        }
        finally
        {
            _suppressEffectPresetSync = false;
        }
    }

    private void SyncDetectedDelayPreset()
    {
        if (_suppressEffectPresetSync) return;
        _suppressEffectPresetSync = true;
        try
        {
            var detected = BuildEffects().DetectDelayPreset();
            SelectedDelayPreset = DelayPresets.FirstOrDefault(p => p.Preset == detected) ?? DelayPresets[0];
        }
        finally
        {
            _suppressEffectPresetSync = false;
        }
    }

    private void SyncDetectedDistortionPreset()
    {
        if (_suppressEffectPresetSync) return;
        _suppressEffectPresetSync = true;
        try
        {
            var detected = BuildEffects().DetectDistortionPreset();
            SelectedDistortionPreset = DistortionPresets.FirstOrDefault(p => p.Preset == detected) ?? DistortionPresets[0];
        }
        finally
        {
            _suppressEffectPresetSync = false;
        }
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
public sealed record ReverbPresetOption(ReverbPreset Preset, string Name);
public sealed record DelayPresetOption(DelayPreset Preset, string Name);
public sealed record DistortionTypeOption(DistortionType Type, string Name);
public sealed record DistortionPresetOption(DistortionPreset Preset, string Name);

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
