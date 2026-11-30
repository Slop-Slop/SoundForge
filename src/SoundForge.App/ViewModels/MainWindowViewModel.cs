using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using SoundForge.Core.Interfaces;
using SoundForge.Core.Models;
using SoundForge.App.Services;
using SoundForge.Audio.Playback;
using SoundForge.Infrastructure.FileStorage;

namespace SoundForge.App.ViewModels;

public sealed partial class MainWindowViewModel : ObservableObject, IDisposable
{
    private readonly ISettingsStore _settingsStore;
    private readonly ILogger<MainWindowViewModel> _logger;
    private AppSettings _settings = AppSettings.Default;
    private int _shutdownStarted;

    public MainWindowViewModel(ISettingsStore settingsStore, ILogger<MainWindowViewModel> logger,
        ISoundLibrary? soundLibrary = null, ISoundOrganizationService? organization = null,
        IAudioPlaybackEngine? audioEngine = null, ManagedAudioStore? files = null, ILoggerFactory? loggerFactory = null,
        IVirtualAudioRouter? virtualRouter = null, AudioSetupViewModel? audioSetup = null)
    {
        _settingsStore = settingsStore;
        _logger = logger;
        NavigationItems = new ObservableCollection<NavigationItemViewModel>
        {
            new(NavigationPage.Soundboard, "Soundboard", "▶"),
            new(NavigationPage.AudioLibrary, "Audio Library", "♫"),
            new(NavigationPage.AudioSetup, "Audio Setup", "◉"),
            new(NavigationPage.Settings, "Settings", "⚙"),
        };

        CurrentPage = CreatePage(NavigationPage.Soundboard);
        AudioTest = audioEngine is null ? null : new AudioTestViewModel(audioEngine);
        if (soundLibrary is not null && organization is not null && audioEngine is not null && files is not null)
        {
            Library = new AudioLibraryViewModel(soundLibrary, organization, audioEngine, files,
                loggerFactory?.CreateLogger<AudioLibraryViewModel>());
            Soundboard = new SoundboardViewModel(soundLibrary, organization, audioEngine, files, Library, ManageSound,
                loggerFactory?.CreateLogger<SoundboardViewModel>(), virtualRouter);
            Soundboard.PersistOutputEndpoint = PersistOutputEndpointAsync;
            Library.LibraryChanged = async () =>
            {
                await Soundboard.ReloadOrganizationAsync();
                await Soundboard.RefreshSoundsAsync();
            };
        }

        AudioSetup = audioSetup ?? (virtualRouter is not null && audioEngine is not null
            ? new AudioSetupViewModel(virtualRouter, audioEngine, settingsStore, loggerFactory?.CreateLogger<AudioSetupViewModel>())
            : null);
        if (AudioSetup is not null && Soundboard is not null)
        {
            AudioSetup.OutputModeChanged = () => Soundboard.NotifyOutputModeChanged();
        }
    }

    public ObservableCollection<NavigationItemViewModel> NavigationItems { get; }
    public AudioTestViewModel? AudioTest { get; }
    public AudioLibraryViewModel? Library { get; }
    public SoundboardViewModel? Soundboard { get; }
    public AudioSetupViewModel? AudioSetup { get; }

    [ObservableProperty]
    private PageViewModel _currentPage;

    [ObservableProperty]
    private double _windowWidth = AppSettings.Default.WindowWidth;

    [ObservableProperty]
    private double _windowHeight = AppSettings.Default.WindowHeight;

    [ObservableProperty]
    private bool _isWindowMaximized;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDarkTheme))]
    [NotifyPropertyChangedFor(nameof(IsLightTheme))]
    [NotifyPropertyChangedFor(nameof(CurrentThemeDisplayName))]
    [NotifyPropertyChangedFor(nameof(CurrentThemeShortName))]
    private AppTheme _currentTheme = AppTheme.Dark;

    private readonly SemaphoreSlim _settingsSync = new(1, 1);

    public bool IsDarkTheme
    {
        get => CurrentTheme == AppTheme.Dark;
        set { if (value && CurrentTheme != AppTheme.Dark) _ = SetThemeAsync(AppTheme.Dark); }
    }

    public bool IsLightTheme
    {
        get => CurrentTheme == AppTheme.Light;
        set { if (value && CurrentTheme != AppTheme.Light) _ = SetThemeAsync(AppTheme.Light); }
    }

    public string CurrentThemeDisplayName => CurrentTheme == AppTheme.Light
        ? "Arcade Day Shift (Light)"
        : "Arcade After Hours (Dark)";

    public string CurrentThemeShortName => CurrentTheme == AppTheme.Light
        ? "Light Mode"
        : "Dark Mode";

    partial void OnCurrentThemeChanged(AppTheme value) => ThemeManager.ApplyTheme(value);

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        _settings = (await _settingsStore.LoadAsync(cancellationToken)).Normalize();
        WindowWidth = _settings.WindowWidth;
        WindowHeight = _settings.WindowHeight;
        IsWindowMaximized = _settings.IsWindowMaximized;
        CurrentTheme = _settings.Theme;
        ThemeManager.ApplyTheme(_settings.Theme);
        NavigateTo(_settings.LastPage);
        if (AudioTest is not null) await AudioTest.RefreshAsync();
        if (Library is not null) await Library.InitializeAsync(cancellationToken);
        if (Soundboard is not null)
        {
            await Soundboard.InitializeAsync(_settings.LastCategoryId, _settings.LastSoundSetId, _settings.LastSelectionIsSoundSet, cancellationToken);
            await Soundboard.InitializeOutputAsync(_settings.OutputEndpointId, PersistOutputEndpointAsync, cancellationToken);
        }
        if (AudioSetup is not null)
        {
            await AudioSetup.InitializeAsync(cancellationToken);
        }
        LogShellInitialized(_logger, CurrentPage.Page);
    }

    public async Task PersistWindowStateAsync(
        double width,
        double height,
        bool isMaximized,
        CancellationToken cancellationToken = default)
    {
        var selection = Soundboard?.GetSelection() ?? (null, null, false);
        var updated = await PersistSettingsUpdateAsync(
            current => current with
            {
                LastPage = CurrentPage.Page,
                WindowWidth = width,
                WindowHeight = height,
                IsWindowMaximized = isMaximized,
                LastCategoryId = selection.Item1,
                LastSoundSetId = selection.Item2,
                LastSelectionIsSoundSet = selection.Item3,
                Theme = CurrentTheme
            },
            cancellationToken);

        WindowWidth = updated.WindowWidth;
        WindowHeight = updated.WindowHeight;
        IsWindowMaximized = updated.IsWindowMaximized;
    }

    [RelayCommand]
    private Task ToggleThemeAsync() =>
        SetThemeAsync(CurrentTheme == AppTheme.Dark ? AppTheme.Light : AppTheme.Dark);

    [RelayCommand]
    public async Task SetThemeAsync(AppTheme theme)
    {
        var normalized = Enum.IsDefined(theme) ? theme : AppTheme.Dark;
        if (CurrentTheme != normalized)
        {
            CurrentTheme = normalized;
        }
        else
        {
            ThemeManager.ApplyTheme(normalized);
        }

        try
        {
            await PersistSettingsUpdateAsync(current => current with { Theme = normalized });
        }
        catch (Exception exception)
        {
            LogThemePersistenceFailure(_logger, exception);
        }
    }

    private Task PersistOutputEndpointAsync(string endpointId) =>
        PersistSettingsUpdateAsync(current => current with { OutputEndpointId = endpointId });

    private async Task<AppSettings> PersistSettingsUpdateAsync(
        Func<AppSettings, AppSettings> updater,
        CancellationToken cancellationToken = default)
    {
        await _settingsSync.WaitAsync(cancellationToken);
        try
        {
            var current = (await _settingsStore.LoadAsync(cancellationToken)).Normalize();
            var updated = updater(current).Normalize();
            await _settingsStore.SaveAsync(updated, cancellationToken);
            _settings = updated;
            return updated;
        }
        finally
        {
            _settingsSync.Release();
        }
    }

    public async Task<ImportSummary?> ImportFilesAsync(IEnumerable<string> paths, CancellationToken cancellationToken = default)
    {
        if (Library is null) return null;
        if (Volatile.Read(ref _shutdownStarted) != 0) throw new InvalidOperationException("SoundForge is shutting down and cannot start an import.");
        return await Library.ImportFilesAsync(paths, cancellationToken);
    }

    public async Task ShutdownAsync()
    {
        if (Interlocked.Exchange(ref _shutdownStarted, 1) != 0) return;
        Soundboard?.PrepareForShutdown();
        AudioSetup?.Dispose();
        try
        {
            if (Library is not null) await Library.CancelAndWaitForImportAsync();
        }
        finally { Library?.Dispose(); }
    }

    public void Dispose()
    {
        Library?.Dispose();
        AudioSetup?.Dispose();
        _settingsSync.Dispose();
    }

    private void ManageSound(Sound sound)
    {
        Library?.SelectSound(sound);
        NavigateTo(NavigationPage.AudioLibrary);
    }

    [RelayCommand]
    private void Navigate(NavigationItemViewModel? item)
    {
        if (item is not null)
        {
            NavigateTo(item.Page);
        }
    }

    private void NavigateTo(NavigationPage page)
    {
        CurrentPage = CreatePage(page);
        foreach (var item in NavigationItems)
        {
            item.IsSelected = item.Page == page;
        }
        if (page == NavigationPage.AudioLibrary && Library is not null) _ = RefreshLibraryFiltersAsync();
    }

    private async Task RefreshLibraryFiltersAsync()
    {
        if (Library is null) return;
        try
        {
            await Library.ReloadFiltersAsync();
            await Library.RefreshAsync();
        }
        catch (Exception exception)
        {
            LogLibraryFilterRefreshFailure(_logger, exception);
            Library.ErrorMessage = $"Could not refresh library filters: {exception.Message}";
        }
    }

    private static PageViewModel CreatePage(NavigationPage page) => page switch
    {
        NavigationPage.Soundboard => new(page, "Soundboard", "Play and organize your local sounds.", "Soundboard ready"),
        NavigationPage.AudioLibrary => new(page, "Audio Library", "Manage imported sounds, metadata, categories and SoundSets.", "Library ready"),
        NavigationPage.AudioSetup => new(page, "Audio Setup", "Configure your physical microphone, VB-CABLE virtual output, and local speakers.", "Virtual microphone ready"),
        NavigationPage.Settings => new(page, "Settings", "Window size and your last selected section are saved locally.", "Local settings enabled"),
        _ => CreatePage(NavigationPage.Soundboard),
    };

    [LoggerMessage(
        EventId = 2001,
        Level = LogLevel.Information,
        Message = "SoundForge application shell initialized with {Page} selected.")]
    private static partial void LogShellInitialized(ILogger logger, NavigationPage page);

    [LoggerMessage(EventId = 2003, Level = LogLevel.Error, Message = "Could not refresh library filters after navigation.")]
    private static partial void LogLibraryFilterRefreshFailure(ILogger logger, Exception exception);

    [LoggerMessage(EventId = 2004, Level = LogLevel.Warning, Message = "Could not save theme preference.")]
    private static partial void LogThemePersistenceFailure(ILogger logger, Exception exception);
}
