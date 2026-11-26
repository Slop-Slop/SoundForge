using SoundForge.Core.Models;
using Xunit;

namespace SoundForge.Core.Tests;

public sealed class AppSettingsTests
{
    [Fact]
    public void NormalizeClampsWindowBoundsAndFallsBackForUnknownPage()
    {
        var settings = new AppSettings((NavigationPage)999, double.NaN, 99999, IsWindowMaximized: true);

        var normalized = settings.Normalize();

        Assert.Equal(NavigationPage.Soundboard, normalized.LastPage);
        Assert.Equal(AppSettings.Default.WindowWidth, normalized.WindowWidth);
        Assert.Equal(2160, normalized.WindowHeight);
        Assert.True(normalized.IsWindowMaximized);
    }
}
