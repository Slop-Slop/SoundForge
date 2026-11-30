using System.Windows;
using SoundForge.Core.Models;

namespace SoundForge.App.Services;

public static class ThemeManager
{
    private static readonly Uri DarkThemeUri = new("Resources/Theme.Dark.xaml", UriKind.Relative);
    private static readonly Uri LightThemeUri = new("Resources/Theme.Light.xaml", UriKind.Relative);

    public static AppTheme CurrentTheme { get; private set; } = AppTheme.Dark;

    public static void ApplyTheme(AppTheme theme)
    {
        CurrentTheme = Enum.IsDefined(theme) ? theme : AppTheme.Dark;

        var app = Application.Current;
        if (app is null)
        {
            return;
        }

        var merged = app.Resources.MergedDictionaries;
        var nextUri = CurrentTheme == AppTheme.Light ? LightThemeUri : DarkThemeUri;
        var nextDictionary = new ResourceDictionary { Source = nextUri };

        var existingThemeIndex = -1;
        for (var i = 0; i < merged.Count; i++)
        {
            var source = merged[i].Source?.OriginalString;
            if (source is not null &&
                (source.EndsWith("Theme.Dark.xaml", StringComparison.OrdinalIgnoreCase) ||
                 source.EndsWith("Theme.Light.xaml", StringComparison.OrdinalIgnoreCase) ||
                 source.EndsWith("Theme.xaml", StringComparison.OrdinalIgnoreCase)))
            {
                existingThemeIndex = i;
                break;
            }
        }

        if (existingThemeIndex >= 0)
        {
            merged[existingThemeIndex] = nextDictionary;
        }
        else
        {
            merged.Insert(0, nextDictionary);
        }
    }
}
