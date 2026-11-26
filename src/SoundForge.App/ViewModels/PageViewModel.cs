using SoundForge.Core.Models;

namespace SoundForge.App.ViewModels;

public sealed record PageViewModel(NavigationPage Page, string Title, string Description, string Status);
