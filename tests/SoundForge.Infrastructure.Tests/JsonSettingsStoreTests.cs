using Microsoft.Extensions.Logging.Abstractions;
using SoundForge.Core.Models;
using SoundForge.Infrastructure.Configuration;
using SoundForge.Infrastructure.FileStorage;
using Xunit;

namespace SoundForge.Infrastructure.Tests;

public sealed class JsonSettingsStoreTests : IDisposable
{
    private readonly string _temporaryDirectory = Path.Combine(Path.GetTempPath(), $"SoundForge.Tests.{Guid.NewGuid():N}");

    [Fact]
    public async Task SaveThenLoadRoundTripsNormalizedSettings()
    {
        var store = CreateStore();
        var settings = new AppSettings(NavigationPage.AudioSetup, 1440, 900, IsWindowMaximized: true);

        await store.SaveAsync(settings, TestContext.Current.CancellationToken);
        var loaded = await store.LoadAsync(TestContext.Current.CancellationToken);

        Assert.Equal(settings, loaded);
    }

    [Fact]
    public async Task LoadWhenJsonIsInvalidReturnsDefaults()
    {
        Directory.CreateDirectory(_temporaryDirectory);
        var paths = new AppPaths(_temporaryDirectory);
        await File.WriteAllTextAsync(paths.SettingsFilePath, "not valid json", TestContext.Current.CancellationToken);

        var settings = await CreateStore().LoadAsync(TestContext.Current.CancellationToken);

        Assert.Equal(AppSettings.Default, settings);
    }

    [Fact]
    public async Task OlderSettingsWithoutEndpointOrOutputModeMigrateToBothByDefault()
    {
        Directory.CreateDirectory(_temporaryDirectory);
        var paths = new AppPaths(_temporaryDirectory);
        await File.WriteAllTextAsync(paths.SettingsFilePath, "{\"lastPage\":\"Soundboard\",\"windowWidth\":1280,\"windowHeight\":800,\"isWindowMaximized\":false}", TestContext.Current.CancellationToken);
        var loaded = await CreateStore().LoadAsync(TestContext.Current.CancellationToken);
        Assert.Null(loaded.OutputEndpointId);
        Assert.Equal(SoundboardOutputMode.Both, loaded.OutputMode);
        Assert.Equal(AppTheme.Dark, loaded.Theme);
    }

    [Fact]
    public async Task SaveAndLoadPreservesLightThemeWithoutDroppingOtherSettings()
    {
        var store = CreateStore();
        var original = AppSettings.Default with
        {
            LastPage = NavigationPage.AudioSetup,
            OutputEndpointId = "endpoint-123",
            OutputMode = SoundboardOutputMode.VirtualOnly,
            Theme = AppTheme.Light
        };

        await store.SaveAsync(original, TestContext.Current.CancellationToken);
        var loaded = await store.LoadAsync(TestContext.Current.CancellationToken);

        Assert.Equal(AppTheme.Light, loaded.Theme);
        Assert.Equal(NavigationPage.AudioSetup, loaded.LastPage);
        Assert.Equal("endpoint-123", loaded.OutputEndpointId);
        Assert.Equal(SoundboardOutputMode.VirtualOnly, loaded.OutputMode);
    }

    [Fact]
    public void AppPathsUsesOptionalIsolatedRootAndKeepsExplicitRootPrecedence()
    {
        var prior = Environment.GetEnvironmentVariable("SOUNDFORGE_DATA_ROOT");
        var isolated = Path.Combine(_temporaryDirectory, "acceptance-profile");
        try
        {
            Environment.SetEnvironmentVariable("SOUNDFORGE_DATA_ROOT", isolated);
            Assert.Equal(Path.GetFullPath(isolated), new AppPaths().RootDirectory);
            Assert.Equal(Path.GetFullPath(_temporaryDirectory), new AppPaths(_temporaryDirectory).RootDirectory);
            Assert.Equal(Path.Combine(Path.GetFullPath(isolated), "soundforge.db"), new AppPaths().DatabaseFilePath);
        }
        finally { Environment.SetEnvironmentVariable("SOUNDFORGE_DATA_ROOT", prior); }
    }

    public void Dispose()
    {
        if (Directory.Exists(_temporaryDirectory))
        {
            Directory.Delete(_temporaryDirectory, recursive: true);
        }
    }

    private JsonSettingsStore CreateStore() => new(
        new AppPaths(_temporaryDirectory),
        NullLogger<JsonSettingsStore>.Instance);
}
