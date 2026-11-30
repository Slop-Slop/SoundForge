using System.Collections.ObjectModel;
using System.IO;
using System.Globalization;
using System.Windows;
using Microsoft.Extensions.Logging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SoundForge.Audio.Playback;
using SoundForge.Core.Interfaces;
using SoundForge.Core.Models;
using SoundForge.Infrastructure.FileStorage;

namespace SoundForge.App.ViewModels;

public enum SoundboardViewFilter { AllSounds, Uncategorized, Category, SoundSet }

public sealed partial class SoundboardViewModel : ObservableObject
{
    private readonly ISoundLibrary _library;
    private readonly ISoundOrganizationService _organization;
    private readonly IAudioPlaybackEngine _engine;
    private readonly ManagedAudioStore _files;
    private readonly AudioLibraryViewModel _audioLibrary;
    private readonly Action<Sound> _manageSound;
    private readonly ILogger<SoundboardViewModel>? _logger;
    private readonly IVirtualAudioRouter? _virtualRouter;
    public Func<string, Task>? PersistOutputEndpoint { get; set; }
    private readonly Dictionary<Guid, Guid> _instanceSounds = [];
    private CancellationTokenSource? _refreshCancellation;
    private readonly object _deviceRefreshSync = new();
    private Task? _deviceRefreshTask;
    private string? _configuredEndpointId;
    private readonly Dictionary<Guid, string> _integrityErrors = [];

    public SoundboardViewModel(ISoundLibrary library, ISoundOrganizationService organization,
        IAudioPlaybackEngine engine, ManagedAudioStore files, AudioLibraryViewModel audioLibrary,
        Action<Sound> manageSound, ILogger<SoundboardViewModel>? logger = null,
        IVirtualAudioRouter? virtualRouter = null)
    {
        _library = library;
        _organization = organization;
        _engine = engine;
        _files = files;
        _audioLibrary = audioLibrary;
        _manageSound = manageSound;
        _logger = logger;
        _virtualRouter = virtualRouter;
    }

    public ObservableCollection<Category> Categories { get; } = [];
    public ObservableCollection<SoundSet> SoundSets { get; } = [];
    public ObservableCollection<SoundTileViewModel> Sounds { get; } = [];
    public ObservableCollection<ActivePlaybackViewModel> ActivePlaybacks { get; } = [];
    public ObservableCollection<PlaybackDevice> OutputDevices { get; } = [];

    [ObservableProperty] private SoundboardViewFilter _filter = SoundboardViewFilter.AllSounds;
    [ObservableProperty] private Category? _selectedCategory;
    [ObservableProperty] private SoundSet? _selectedSoundSet;
    [ObservableProperty] private bool _showUncategorized;
    [ObservableProperty] private string _searchText = string.Empty;
    [ObservableProperty] private string _newCategoryName = string.Empty;
    [ObservableProperty] private string _newSoundSetName = string.Empty;
    [ObservableProperty] private string _editCategoryName = string.Empty;
    [ObservableProperty] private string _editSoundSetName = string.Empty;
    [ObservableProperty] private string _status = "Loading your sound library…";
    [ObservableProperty] private string _errorMessage = string.Empty;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string? _selectedOutputEndpointId;
    [ObservableProperty] private string _outputState = "Initializing";
    [ObservableProperty] private bool _isPlaybackReady;

    public PlaybackDevice? SelectedOutputDevice => SelectedOutputEndpointId is null
        ? null
        : OutputDevices.FirstOrDefault(device => string.Equals(device.Id, SelectedOutputEndpointId, StringComparison.Ordinal));

    public string ContextTitle => Filter switch
    {
        SoundboardViewFilter.Category => SelectedCategory?.Name ?? "Category",
        SoundboardViewFilter.SoundSet => SelectedSoundSet?.Name ?? "SoundSet",
        SoundboardViewFilter.Uncategorized => "Uncategorized",
        _ => "All Sounds",
    };

    public async Task InitializeAsync(Guid? categoryId = null, Guid? soundSetId = null, bool restoreSoundSet = false,
        CancellationToken cancellationToken = default)
    {
        try
        {
            IsBusy = true;
            ErrorMessage = string.Empty;
            await ReloadOrganizationAsync(cancellationToken);
            if (restoreSoundSet && soundSetId is Guid setId)
            {
                SelectedSoundSet = SoundSets.FirstOrDefault(x => x.Id == setId);
                Filter = SelectedSoundSet is null ? SoundboardViewFilter.AllSounds : SoundboardViewFilter.SoundSet;
            }
            else if (categoryId is Guid catId)
            {
                SelectedCategory = Categories.FirstOrDefault(x => x.Id == catId);
                Filter = SelectedCategory is null ? SoundboardViewFilter.AllSounds : SoundboardViewFilter.Category;
            }
            await ReconcileLibraryAsync(cancellationToken);
            await RefreshSoundsAsync(cancellationToken);
            await RefreshOutputDevicesAsync(cancellationToken);
            RefreshPlaybackSnapshots();
            if (string.IsNullOrEmpty(Status)) Status = "Ready. Select a playback device to start.";
        }
        catch (Exception exception) { LogFailure(exception, "initialize Soundboard"); ErrorMessage = exception.Message; Status = "Could not load the soundboard."; }
        finally { IsBusy = false; }
    }

    public async Task InitializeOutputAsync(string? savedEndpointId, Func<string, Task> persistEndpoint, CancellationToken cancellationToken = default)
    {
        OutputState = "Initializing"; IsPlaybackReady = false;
        _configuredEndpointId = savedEndpointId;
        try
        {
            await RefreshOutputDevicesAsync(cancellationToken);
            PlaybackDevice? device;
            if (!string.IsNullOrWhiteSpace(savedEndpointId))
            {
                device = OutputDevices.FirstOrDefault(x => string.Equals(x.Id, savedEndpointId, StringComparison.Ordinal));
                if (device is null) { OutputState = "DeviceMissing"; Status = "Saved playback device is unavailable. Select an output and click Use output."; return; }
            }
            else
            {
                device = await _engine.GetDefaultOutputDeviceAsync(cancellationToken);
                if (device is null || !OutputDevices.Any(x => x.Id == device.Id)) { OutputState = "DeviceMissing"; Status = "Windows has no active default multimedia playback device."; return; }
            }
            SelectedOutputEndpointId = device.Id;
            await _engine.SelectOutputDeviceAsync(device.Id, cancellationToken);
            _configuredEndpointId = device.Id;
            IsPlaybackReady = true; OutputState = "Ready"; Status = $"Playback ready · {device.Name}";
            if (string.IsNullOrWhiteSpace(savedEndpointId))
            {
                try { await persistEndpoint(device.Id); }
                catch (Exception persistenceException)
                {
                    LogFailure(persistenceException, "persist initialized playback endpoint", device.Id);
                    ErrorMessage = $"Playback is ready on {device.Name}, but its endpoint could not be saved: {persistenceException.Message}";
                }
            }
        }
        catch (Exception ex) { IsPlaybackReady = false; OutputState = "InitializationFailed"; LogFailure(ex, "initialize playback output"); ErrorMessage = $"Playback output initialization failed: {ex.Message}"; Status = "Playback is unavailable."; }
    }

    public async Task ReloadOrganizationAsync(CancellationToken cancellationToken = default)
    {
        var categories = await _organization.GetCategoriesAsync(cancellationToken);
        var soundSets = await _organization.GetSoundSetsAsync(cancellationToken);
        await RunOnDispatcherAsync(() =>
        {
            Categories.Clear();
            foreach (var category in categories) Categories.Add(category);
            SoundSets.Clear();
            foreach (var soundSet in soundSets) SoundSets.Add(soundSet);
            if (SelectedCategory is not null) SelectedCategory = Categories.FirstOrDefault(x => x.Id == SelectedCategory.Id);
            if (SelectedSoundSet is not null) SelectedSoundSet = SoundSets.FirstOrDefault(x => x.Id == SelectedSoundSet.Id);
        }, cancellationToken);
    }

    public async Task RefreshSoundsAsync(CancellationToken cancellationToken = default)
    {
        _refreshCancellation?.Cancel();
        _refreshCancellation?.Dispose();
        _refreshCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var token = _refreshCancellation.Token;
        try
        {
            ErrorMessage = string.Empty;
            var categoryId = Filter == SoundboardViewFilter.Category ? SelectedCategory?.Id : null;
            var setId = Filter == SoundboardViewFilter.SoundSet ? SelectedSoundSet?.Id : null;
            var sounds = await _library.SearchAsync(SearchText, categoryId, setId, token);
            if (Filter == SoundboardViewFilter.Uncategorized) sounds = sounds.Where(x => x.CategoryId is null).ToArray();
            await RunOnDispatcherAsync(() =>
            {
                Sounds.Clear();
                var categoryLookup = Categories.ToDictionary(c => c.Id, c => c.Name);
                for (var index = 0; index < sounds.Count; index++)
                {
                    var sound = sounds[index];
                    var displaySound = _integrityErrors.TryGetValue(sound.Id, out var issue)
                        ? sound with { AvailabilityError = issue }
                        : sound;
                    var categoryName = sound.CategoryId is Guid cid && categoryLookup.TryGetValue(cid, out var name)
                        ? name
                        : null;
                    Sounds.Add(new SoundTileViewModel(displaySound, index + 1, categoryName, PlaySoundAsync, SaveSoundVolumeAsync, ManageSound));
                }
                Status = sounds.Count == 0 ? "No sounds match this view yet." : $"{sounds.Count} sound{(sounds.Count == 1 ? string.Empty : "s")} ready";
                RefreshPlaybackSnapshots();
            }, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception exception) { LogFailure(exception, "load sounds", Filter.ToString()); ErrorMessage = exception.Message; Status = "Could not load sounds."; }
    }

    public async Task ReconcileLibraryAsync(CancellationToken cancellationToken = default)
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

    private void ApplyIntegrityResults(IEnumerable<ManagedSoundIntegrity> results)
    {
        _integrityErrors.Clear();
        foreach (var result in results.Where(result => !result.IsAvailable))
            _integrityErrors[result.SoundId] = result.Error ?? "The managed audio file is unavailable.";
        _audioLibrary.ApplyIntegrityResults(results);
    }

    [RelayCommand]
    private async Task RefreshLibraryAsync()
    {
        await ReconcileLibraryAsync();
        await ReloadOrganizationAsync();
        await RefreshSoundsAsync();
        await _audioLibrary.ReloadFiltersAsync();
        await _audioLibrary.RefreshAsync();
    }

    public Task RefreshOutputDevicesAsync(CancellationToken cancellationToken = default)
    {
        lock (_deviceRefreshSync)
        {
            if (_deviceRefreshTask is { IsCompleted: false }) return _deviceRefreshTask;
            var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _deviceRefreshTask = completion.Task;
            _ = RefreshOutputDevicesCoreAsync(cancellationToken).ContinueWith(task =>
            {
                if (task.IsCanceled) completion.TrySetCanceled(cancellationToken);
                else if (task.IsFaulted) completion.TrySetException(task.Exception!.InnerExceptions);
                else completion.TrySetResult();
                lock (_deviceRefreshSync)
                    if (ReferenceEquals(_deviceRefreshTask, completion.Task)) _deviceRefreshTask = null;
            }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            return completion.Task;
        }
    }

    private async Task RefreshOutputDevicesCoreAsync(CancellationToken cancellationToken)
    {
        try
        {
            var devices = await _engine.GetOutputDevicesAsync(cancellationToken);
            await RunOnDispatcherAsync(() => ApplyOutputDevices(devices), cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            LogFailure(exception, "enumerate playback devices");
            ErrorMessage = $"Could not refresh playback devices. The previous device list and selection were kept: {exception.Message}";
        }
    }

    private void ApplyOutputDevices(IReadOnlyList<PlaybackDevice> devices)
    {
        var retainedEndpointId = SelectedOutputEndpointId ?? _configuredEndpointId;
        var currentDevices = devices.Where(device => device.IsActive && !string.IsNullOrWhiteSpace(device.Id))
            .DistinctBy(device => device.Id, StringComparer.Ordinal)
            .ToArray();
        var duplicateNames = currentDevices.GroupBy(device => device.Name, StringComparer.CurrentCultureIgnoreCase)
            .Where(group => group.Count() > 1).Select(group => group.Key).ToHashSet(StringComparer.CurrentCultureIgnoreCase);
        OutputDevices.Clear();
        foreach (var device in currentDevices)
        {
            var displayName = duplicateNames.Contains(device.Name) ? $"{device.Name} · {EndpointSuffix(device.Id)}" : device.Name;
            OutputDevices.Add(device with { DisplayName = displayName });
        }
        SelectedOutputEndpointId = retainedEndpointId is null ? null : OutputDevices.FirstOrDefault(device => device.Id == retainedEndpointId)?.Id;
        OnPropertyChanged(nameof(SelectedOutputDevice));
        if (!string.IsNullOrWhiteSpace(_configuredEndpointId) && !OutputDevices.Any(device => device.Id == _configuredEndpointId))
        {
            IsPlaybackReady = false;
            OutputState = "DeviceMissing";
            Status = "The configured playback device is unavailable. Select an output and click Use output.";
        }
        else if (OutputDevices.Count == 0)
        {
            IsPlaybackReady = false;
            OutputState = "DeviceMissing";
            Status = "No active playback output was found.";
        }
    }

    private static string EndpointSuffix(string endpointId)
    {
        var end = endpointId.TrimEnd('}', ')');
        var separator = Math.Max(end.LastIndexOf('.'), end.LastIndexOf('{'));
        var suffix = end[(separator + 1)..];
        return suffix.Length <= 6 ? suffix : suffix[^6..];
    }

    public async Task SelectOutputDeviceAsync(CancellationToken cancellationToken = default)
    {
        var device = SelectedOutputDevice;
        if (device is null) { ErrorMessage = "Choose an output device first."; return; }
        var previousDeviceId = _configuredEndpointId;
        var wasReady = IsPlaybackReady;
        try
        {
            await _engine.SelectOutputDeviceAsync(device.Id, cancellationToken);
            _configuredEndpointId = device.Id;
            IsPlaybackReady = true; OutputState = "Ready";
            ErrorMessage = string.Empty;
            Status = $"Playback output: {device.Name}";
            if (PersistOutputEndpoint is not null)
            {
                try { await PersistOutputEndpoint(device.Id); }
                catch (Exception persistenceException)
                {
                    LogFailure(persistenceException, "persist selected playback endpoint", device.Id);
                    ErrorMessage = $"Playback is ready on {device.Name}, but the selection could not be saved: {persistenceException.Message}";
                }
            }
        }
        catch (Exception exception)
        {
            LogFailure(exception, "select playback endpoint", device.Id);
            _configuredEndpointId = previousDeviceId;
            IsPlaybackReady = wasReady;
            OutputState = wasReady ? "Ready" : "InitializationFailed";
            SelectedOutputEndpointId = previousDeviceId is null ? null : OutputDevices.FirstOrDefault(item => item.Id == previousDeviceId)?.Id;
            ErrorMessage = $"Could not select {device.Name}: {exception.Message}";
        }
    }

    public void RefreshPlaybackSnapshots()
    {
        RunOnDispatcher(() =>
        {
            try
            {
                var instances = _engine.Instances;
                var activeIds = instances.Select(x => x.Id).ToHashSet();
                foreach (var stale in _instanceSounds.Keys.Where(id => !activeIds.Contains(id)).ToArray()) _instanceSounds.Remove(stale);
                foreach (var instance in instances)
                {
                    var soundId = _instanceSounds.TryGetValue(instance.Id, out var mapped) ? mapped : FindSoundId(instance.SourcePath);
                    if (soundId is null) continue;
                    var sound = FindSound(soundId.Value);
                    var name = sound?.DisplayName ?? Path.GetFileName(instance.SourcePath);
                    var existing = ActivePlaybacks.FirstOrDefault(x => x.Id == instance.Id);
                    if (existing is null)
                        ActivePlaybacks.Add(new ActivePlaybackViewModel(instance, name,
                            id => PausePlayback(id), id => ResumePlayback(id), id => StopPlayback(id),
                            (id, volume) => SetPlaybackVolume(id, volume)));
                    else existing.Update(instance, name);
                }
                for (var index = ActivePlaybacks.Count - 1; index >= 0; index--)
                    if (!activeIds.Contains(ActivePlaybacks[index].Id)) ActivePlaybacks.RemoveAt(index);
                foreach (var tile in Sounds)
                {
                    var active = instances.Where(instance => FindSoundId(instance.SourcePath) == tile.Sound.Id ||
                        _instanceSounds.TryGetValue(instance.Id, out var id) && id == tile.Sound.Id).ToArray();
                    tile.ActiveInstanceCount = active.Length;
                }
            }
            catch (Exception exception) { LogFailure(exception, "refresh playback snapshots"); ErrorMessage = $"Playback status could not be refreshed: {exception.Message}"; }
        });
    }

    public void PrepareForShutdown()
    {
        IsPlaybackReady = false;
        OutputState = "Stopped";
        try { _engine.StopAll(); }
        catch (Exception exception)
        {
            LogFailure(exception, "stop playback during shutdown");
            ErrorMessage = $"Playback could not be stopped cleanly: {exception.Message}";
        }
    }

    [RelayCommand]
    private async Task SelectAllSoundsAsync() { Filter = SoundboardViewFilter.AllSounds; SelectedCategory = null; SelectedSoundSet = null; ShowUncategorized = false; await RefreshSoundsAsync(); }

    [RelayCommand]
    private async Task SelectUncategorizedAsync() { Filter = SoundboardViewFilter.Uncategorized; SelectedCategory = null; SelectedSoundSet = null; ShowUncategorized = true; await RefreshSoundsAsync(); }

    [RelayCommand]
    private async Task SelectCategoryAsync(Category? category)
    {
        if (category is null) return;
        Filter = SoundboardViewFilter.Category; SelectedCategory = category; SelectedSoundSet = null; ShowUncategorized = false;
        EditCategoryName = category.Name; await RefreshSoundsAsync();
    }

    [RelayCommand]
    private async Task SelectSoundSetAsync(SoundSet? soundSet)
    {
        if (soundSet is null) return;
        Filter = SoundboardViewFilter.SoundSet; SelectedSoundSet = soundSet; SelectedCategory = null; ShowUncategorized = false;
        EditSoundSetName = soundSet.Name; await RefreshSoundsAsync();
    }

    [RelayCommand]
    private async Task CreateCategoryAsync()
    {
        try { var created = await _organization.CreateCategoryAsync(NewCategoryName); NewCategoryName = string.Empty; await ReloadOrganizationAsync(); await SelectCategoryAsync(Categories.FirstOrDefault(x => x.Id == created.Id) ?? created); }
        catch (Exception exception) { LogFailure(exception, "create category", NewCategoryName); ErrorMessage = $"Category was not created: {exception.Message}"; }
    }

    [RelayCommand]
    private async Task RenameCategoryAsync()
    {
        var category = SelectedCategory;
        if (category is null) return;
        try { var id = category.Id; await _organization.RenameCategoryAsync(id, EditCategoryName); await ReloadOrganizationAsync(); SelectedCategory = Categories.First(x => x.Id == id); await RefreshSoundsAsync(); }
        catch (Exception exception) { LogFailure(exception, "rename category", category.Id.ToString()); ErrorMessage = $"Category was not renamed: {exception.Message}"; }
    }

    [RelayCommand]
    private async Task DeleteCategoryAsync()
    {
        var category = SelectedCategory;
        if (category is null) return;
        try { await _organization.DeleteCategoryAsync(category.Id); SelectedCategory = null; Filter = SoundboardViewFilter.AllSounds; await ReloadOrganizationAsync(); await RefreshSoundsAsync(); }
        catch (Exception exception) { LogFailure(exception, "delete category", category.Id.ToString()); ErrorMessage = $"Category was not deleted: {exception.Message}"; }
    }

    [RelayCommand]
    private async Task CreateSoundSetAsync()
    {
        try { var created = await _organization.CreateSoundSetAsync(NewSoundSetName); NewSoundSetName = string.Empty; await ReloadOrganizationAsync(); await SelectSoundSetAsync(SoundSets.FirstOrDefault(x => x.Id == created.Id) ?? created); }
        catch (Exception exception) { LogFailure(exception, "create SoundSet", NewSoundSetName); ErrorMessage = $"SoundSet was not created: {exception.Message}"; }
    }

    [RelayCommand]
    private async Task RenameSoundSetAsync()
    {
        var soundSet = SelectedSoundSet;
        if (soundSet is null) return;
        try { var id = soundSet.Id; await _organization.RenameSoundSetAsync(id, EditSoundSetName); await ReloadOrganizationAsync(); SelectedSoundSet = SoundSets.First(x => x.Id == id); await RefreshSoundsAsync(); }
        catch (Exception exception) { LogFailure(exception, "rename SoundSet", soundSet.Id.ToString()); ErrorMessage = $"SoundSet was not renamed: {exception.Message}"; }
    }

    [RelayCommand]
    private async Task DeleteSoundSetAsync()
    {
        var soundSet = SelectedSoundSet;
        if (soundSet is null) return;
        try { await _organization.DeleteSoundSetAsync(soundSet.Id); SelectedSoundSet = null; Filter = SoundboardViewFilter.AllSounds; await ReloadOrganizationAsync(); await RefreshSoundsAsync(); }
        catch (Exception exception) { LogFailure(exception, "delete SoundSet", soundSet.Id.ToString()); ErrorMessage = $"SoundSet was not deleted: {exception.Message}"; }
    }

    [RelayCommand]
    private void StopAll()
    {
        try { _engine.StopAll(); RefreshPlaybackSnapshots(); Status = "All playback stopped."; }
        catch (Exception exception) { LogFailure(exception, "Stop All"); ErrorMessage = $"Could not stop playback: {exception.Message}"; }
    }

    private async Task PlaySoundAsync(SoundTileViewModel tile)
    {
        if (!tile.Sound.IsAvailable)
        {
            ErrorMessage = $"{tile.Sound.DisplayName} is unavailable: {tile.Sound.AvailabilityError ?? "managed file is missing"}. Remove it from Audio Library or restore the managed file.";
            return;
        }

        if (string.Equals(OutputState, "Stopped", StringComparison.Ordinal))
        {
            ErrorMessage = "Playback output is stopped.";
            return;
        }

        var mode = _engine.OutputMode;
        if (mode is SoundboardOutputMode.PhysicalOnly or SoundboardOutputMode.Both && !IsPlaybackReady)
        {
            ErrorMessage = "Playback output is not ready. Select an available device and click Use output.";
            return;
        }

        if (mode is SoundboardOutputMode.VirtualOnly or SoundboardOutputMode.Both && _virtualRouter is { IsVirtualOutputReady: false })
        {
            ErrorMessage = "Virtual microphone routing requires VB-CABLE (https://www.vb-cable.com/). Open Audio Setup to select VB-CABLE, or switch output mode to Physical Only for local playback.";
            return;
        }

        try
        {
            ErrorMessage = string.Empty;
            var path = _files.Resolve(tile.Sound.ManagedRelativePath);
            var id = await _engine.PlayAsync(path, tile.Volume, tile.Sound.PlaybackSpeed, tile.Sound.PitchSemitones, tile.Sound.Effects);
            _instanceSounds[id] = tile.Sound.Id;
            RefreshPlaybackSnapshots();
            Status = $"Playing {tile.Sound.DisplayName}";
        }
        catch (Exception exception) { LogFailure(exception, "play sound", tile.Sound.Id.ToString()); ErrorMessage = $"Could not play {tile.Sound.DisplayName}: {exception.Message}"; }
    }

    private async Task SaveSoundVolumeAsync(Sound sound, float volume)
    {
        try
        {
            await _library.SetVolumeAsync(sound.Id, volume);
            foreach (var instance in _engine.Instances.Where(instance => _instanceSounds.TryGetValue(instance.Id, out var soundId) && soundId == sound.Id))
                _engine.SetClipVolume(instance.Id, volume);
        }
        catch (Exception exception) { LogFailure(exception, "save sound volume", sound.Id.ToString()); ErrorMessage = $"Could not save volume for {sound.DisplayName}: {exception.Message}"; }
    }

    private void ManageSound(Sound sound)
    {
        _audioLibrary.SelectSound(sound);
        _manageSound(sound);
    }

    private void PausePlayback(Guid id) => RunPlaybackControl(id, "pause", () => _engine.Pause(id));
    private void ResumePlayback(Guid id) => RunPlaybackControl(id, "resume", () => _engine.ResumePlayback(id));
    private void StopPlayback(Guid id) => RunPlaybackControl(id, "stop", () => _engine.StopPlayback(id));
    private void SetPlaybackVolume(Guid id, float volume) => RunPlaybackControl(id, "set volume", () => _engine.SetClipVolume(id, volume));

    private void RunPlaybackControl(Guid id, string action, Action operation)
    {
        try { operation(); RefreshPlaybackSnapshots(); }
        catch (Exception exception) { LogFailure(exception, action, id.ToString()); ErrorMessage = $"Could not {action} playback: {exception.Message}"; }
    }

    private void LogFailure(Exception exception, string operation, string context = "")
    {
        if (_logger is not null) LogOperationFailure(_logger, exception, operation, context);
    }

    [LoggerMessage(EventId = 2301, Level = LogLevel.Error, Message = "Soundboard operation {Operation} failed. Context={Context}")]
    private static partial void LogOperationFailure(ILogger<SoundboardViewModel> logger, Exception exception, string operation, string context);

    private Guid? FindSoundId(string sourcePath)
    {
        var fullPath = Path.GetFullPath(sourcePath);
        var found = Sounds.FirstOrDefault(x => string.Equals(_files.Resolve(x.Sound.ManagedRelativePath), fullPath, StringComparison.OrdinalIgnoreCase));
        if (found is not null) return found.Sound.Id;
        var librarySound = _audioLibrary.FindByManagedPath(fullPath);
        return librarySound?.Id;
    }

    private Sound? FindSound(Guid id) => Sounds.FirstOrDefault(x => x.Sound.Id == id)?.Sound ?? _audioLibrary.FindSound(id);

    partial void OnSearchTextChanged(string value) => _ = RefreshSoundsAsync();

    public bool IsPlaybackAvailableForMode =>
        !string.Equals(OutputState, "Stopped", StringComparison.Ordinal) &&
        (_engine.OutputMode == SoundboardOutputMode.VirtualOnly || IsPlaybackReady);

    public void NotifyOutputModeChanged() => OnPropertyChanged(nameof(IsPlaybackAvailableForMode));

    partial void OnIsPlaybackReadyChanged(bool value) => OnPropertyChanged(nameof(IsPlaybackAvailableForMode));

    partial void OnOutputStateChanged(string value) => OnPropertyChanged(nameof(IsPlaybackAvailableForMode));

    partial void OnSelectedOutputEndpointIdChanged(string? value) => OnPropertyChanged(nameof(SelectedOutputDevice));

    partial void OnSelectedCategoryChanged(Category? value)
    {
        EditCategoryName = value?.Name ?? string.Empty;
        OnPropertyChanged(nameof(ContextTitle));
    }

    partial void OnSelectedSoundSetChanged(SoundSet? value)
    {
        EditSoundSetName = value?.Name ?? string.Empty;
        OnPropertyChanged(nameof(ContextTitle));
    }

    partial void OnFilterChanged(SoundboardViewFilter value) => OnPropertyChanged(nameof(ContextTitle));

    public (Guid? CategoryId, Guid? SoundSetId, bool IsSoundSet) GetSelection() =>
        Filter == SoundboardViewFilter.SoundSet
            ? (null, SelectedSoundSet?.Id, true)
            : Filter == SoundboardViewFilter.Category
                ? (SelectedCategory?.Id, null, false)
                : (null, null, false);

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

public sealed partial class SoundTileViewModel : ObservableObject
{
    private readonly Func<SoundTileViewModel, Task> _play;
    private readonly Func<Sound, float, Task> _saveVolume;
    private readonly Action<Sound> _manage;
    private float _volume;

    public SoundTileViewModel(Sound sound, int padNumber, string? categoryName, Func<SoundTileViewModel, Task> play,
        Func<Sound, float, Task> saveVolume, Action<Sound> manage)
    {
        Sound = sound;
        PadNumber = padNumber;
        CategoryName = categoryName;
        _play = play;
        _saveVolume = saveVolume;
        _manage = manage;
        _volume = sound.Volume;
    }

    public Sound Sound { get; }
    public int PadNumber { get; }
    public string PadNumberText => PadNumber.ToString("D2", CultureInfo.InvariantCulture);
    public string? CategoryName { get; }
    public bool HasCategory => !string.IsNullOrWhiteSpace(CategoryName);
    public int CategoryColorIndex => Sound.CategoryId is Guid categoryId
        ? (int)((uint)BitConverter.ToInt32(categoryId.ToByteArray(), 0) % 6u)
        : -1;
    public string DisplayName => Sound.DisplayName;
    public string Format => Sound.Format;
    public string DurationText => Sound.DurationMilliseconds is long ms ? TimeSpan.FromMilliseconds(ms).ToString(@"m\:ss", CultureInfo.InvariantCulture) : "Duration unavailable";
    public bool HasAudioAdjustments => !SoundProcessingDefaults.IsIdentity(Sound.PlaybackSpeed, Sound.PitchSemitones) || Sound.Effects.HasActiveEffects;
    public string AudioAdjustmentText => SoundTileFormatting.FormatAdjustments(Sound.PlaybackSpeed, Sound.PitchSemitones, Sound.Effects);
    public float Volume { get => _volume; set => SetProperty(ref _volume, Math.Clamp(value, 0, 1)); }
    [ObservableProperty] private int _activeInstanceCount;
    public bool IsPlaying => ActiveInstanceCount > 0;
    [RelayCommand] private Task PlayAsync() => _play(this);
    [RelayCommand] private Task SaveVolumeAsync() => _saveVolume(Sound, Volume);
    [RelayCommand] private void Manage() => _manage(Sound);
    partial void OnActiveInstanceCountChanged(int value) => OnPropertyChanged(nameof(IsPlaying));
}

public sealed partial class ActivePlaybackViewModel : ObservableObject
{
    private readonly Action<Guid> _pause;
    private readonly Action<Guid> _resume;
    private readonly Action<Guid> _stop;
    private readonly Action<Guid, float> _setVolume;
    private float _volume;
    private string _name;

    public ActivePlaybackViewModel(PlaybackInstance instance, string name, Action<Guid> pause,
        Action<Guid> resume, Action<Guid> stop, Action<Guid, float> setVolume)
    {
        Id = instance.Id; _name = name; _state = instance.State.ToString(); _volume = instance.Volume;
        AudioAdjustmentText = SoundTileFormatting.FormatAdjustments(instance.PlaybackSpeed, instance.PitchSemitones, instance.Effects);
        _pause = pause; _resume = resume; _stop = stop; _setVolume = setVolume;
    }

    public Guid Id { get; }
    public string Name { get => _name; private set => SetProperty(ref _name, value); }
    public string AudioAdjustmentText { get; }
    public bool HasAudioAdjustments => !string.IsNullOrEmpty(AudioAdjustmentText);
    [ObservableProperty] private string _state;
    public string StateDisplay => HasAudioAdjustments ? $"{State} · {AudioAdjustmentText}" : State;
    public float Volume { get => _volume; set { if (SetProperty(ref _volume, Math.Clamp(value, 0, 1))) _setVolume(Id, _volume); } }
    public void Update(PlaybackInstance instance, string name)
    {
        State = instance.State.ToString();
        OnPropertyChanged(nameof(StateDisplay));
        Name = name;
        if (Math.Abs(Volume - instance.Volume) > 0.0001f)
        {
            _volume = instance.Volume;
            OnPropertyChanged(nameof(Volume));
        }
    }
    [RelayCommand] private void Pause() => _pause(Id);
    [RelayCommand] private void Resume() => _resume(Id);
    [RelayCommand] private void Stop() => _stop(Id);
}

internal static class SoundTileFormatting
{
    public static string FormatAdjustments(float playbackSpeed, float pitchSemitones, SoundAudioEffects? effects = null)
    {
        var speed = SoundProcessingDefaults.ClampPlaybackSpeed(playbackSpeed);
        var pitch = SoundProcessingDefaults.ClampPitchSemitones(pitchSemitones);
        var parts = new List<string>(4);
        if (MathF.Abs(speed - SoundProcessingDefaults.DefaultPlaybackSpeed) >= 0.0001f)
        {
            parts.Add(string.Create(CultureInfo.InvariantCulture, $"{speed:0.00}×"));
        }
        if (MathF.Abs(pitch - SoundProcessingDefaults.DefaultPitchSemitones) >= 0.0001f)
        {
            parts.Add(pitch > 0
                ? string.Create(CultureInfo.InvariantCulture, $"+{pitch:0.#} st")
                : string.Create(CultureInfo.InvariantCulture, $"{pitch:0.#} st"));
        }
        if (effects is not null)
        {
            if (effects.IsDistortionActive)
            {
                parts.Add(effects.DistortionType == DistortionType.Bitcrusher ? "Bitcrusher" : "Distortion");
            }
            if (effects.IsReverbActive) parts.Add("Reverb");
            if (effects.IsDelayActive) parts.Add("Echo");
        }
        return string.Join(" · ", parts);
    }
}
