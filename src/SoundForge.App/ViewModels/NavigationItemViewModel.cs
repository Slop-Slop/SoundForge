using CommunityToolkit.Mvvm.ComponentModel;
using SoundForge.Core.Models;

namespace SoundForge.App.ViewModels;

public sealed partial class NavigationItemViewModel : ObservableObject
{
    public NavigationItemViewModel(NavigationPage page, string title, string glyph)
    {
        Page = page;
        Title = title;
        Glyph = glyph;
    }

    public NavigationPage Page { get; }

    public string Title { get; }

    public string Glyph { get; }

    [ObservableProperty]
    private bool _isSelected;
}
