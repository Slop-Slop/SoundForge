using Microsoft.Extensions.Logging.Abstractions;
using SoundForge.App.ViewModels;
using SoundForge.Core.Interfaces;
using SoundForge.Core.Models;
using Xunit;

namespace SoundForge.App.Tests;

public sealed class MainWindowViewModelTests
{
    [Fact]
    public async Task InitializeRestoresThePersistedPageAndWindowState()
    {
        var store = new InMemorySettingsStore(new AppSettings(NavigationPage.AudioLibrary, 1500, 920, IsWindowMaximized: true));
        var viewModel = CreateViewModel(store);

        await viewModel.InitializeAsync(TestContext.Current.CancellationToken);

        Assert.Equal(NavigationPage.AudioLibrary, viewModel.CurrentPage.Page);
        Assert.Equal(1500, viewModel.WindowWidth);
        Assert.Equal(920, viewModel.WindowHeight);
        Assert.True(viewModel.IsWindowMaximized);
        Assert.Single(viewModel.NavigationItems, item => item.IsSelected && item.Page == NavigationPage.AudioLibrary);
    }

    [Fact]
    public async Task NavigationAndPersistenceSavesCurrentPageAndNormalizedWindowState()
    {
        var store = new InMemorySettingsStore(AppSettings.Default);
        var viewModel = CreateViewModel(store);
        await viewModel.InitializeAsync(TestContext.Current.CancellationToken);
        var settingsItem = viewModel.NavigationItems.Single(item => item.Page == NavigationPage.Settings);

        viewModel.NavigateCommand.Execute(settingsItem);
        await viewModel.PersistWindowStateAsync(800, 4000, isMaximized: false, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(NavigationPage.Settings, viewModel.CurrentPage.Page);
        Assert.Equal(NavigationPage.Settings, store.SavedSettings?.LastPage);
        Assert.Equal(960, store.SavedSettings?.WindowWidth);
        Assert.Equal(2160, store.SavedSettings?.WindowHeight);
    }

    [Fact]
    public async Task EveryNavigationCommandCanBeInvokedRepeatedly()
    {
        var viewModel = CreateViewModel(new InMemorySettingsStore(AppSettings.Default));
        await viewModel.InitializeAsync(TestContext.Current.CancellationToken);

        foreach (var item in viewModel.NavigationItems)
        {
            viewModel.NavigateCommand.Execute(item);
            Assert.Equal(item.Page, viewModel.CurrentPage.Page);
            viewModel.NavigateCommand.Execute(item);
            Assert.Equal(item.Page, viewModel.CurrentPage.Page);
        }
    }

    [Fact]
    public async Task ThemeSwitchPersistsSelectionAndPreservesUnrelatedSettingsAndPage()
    {
        var initial = AppSettings.Default with
        {
            LastPage = NavigationPage.AudioLibrary,
            OutputEndpointId = "speakers-id",
            OutputMode = SoundboardOutputMode.PhysicalOnly,
            Theme = AppTheme.Light
        };
        var store = new InMemorySettingsStore(initial);
        var viewModel = CreateViewModel(store);
        await viewModel.InitializeAsync(TestContext.Current.CancellationToken);

        Assert.Equal(AppTheme.Light, viewModel.CurrentTheme);
        Assert.True(viewModel.IsLightTheme);
        Assert.False(viewModel.IsDarkTheme);

        await viewModel.ToggleThemeCommand.ExecuteAsync(null);

        Assert.Equal(AppTheme.Dark, viewModel.CurrentTheme);
        Assert.True(viewModel.IsDarkTheme);
        Assert.Equal(NavigationPage.AudioLibrary, viewModel.CurrentPage.Page);
        Assert.Equal(AppTheme.Dark, store.SavedSettings?.Theme);
        Assert.Equal("speakers-id", store.SavedSettings?.OutputEndpointId);
        Assert.Equal(SoundboardOutputMode.PhysicalOnly, store.SavedSettings?.OutputMode);
    }

    private static MainWindowViewModel CreateViewModel(ISettingsStore store) => new(
        store,
        NullLogger<MainWindowViewModel>.Instance);

    private sealed class InMemorySettingsStore : ISettingsStore
    {
        private readonly AppSettings _loadedSettings;

        public InMemorySettingsStore(AppSettings loadedSettings)
        {
            _loadedSettings = loadedSettings;
        }

        public AppSettings? SavedSettings { get; private set; }

        public Task<AppSettings> LoadAsync(CancellationToken cancellationToken = default) => Task.FromResult(_loadedSettings);

        public Task SaveAsync(AppSettings settings, CancellationToken cancellationToken = default)
        {
            SavedSettings = settings;
            return Task.CompletedTask;
        }
    }
}
