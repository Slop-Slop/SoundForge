namespace SoundForge.Infrastructure.FileStorage;

public sealed class AppPaths
{
    public AppPaths(string? rootDirectory = null)
    {
        var configuredRoot = string.IsNullOrWhiteSpace(rootDirectory)
            ? Environment.GetEnvironmentVariable("SOUNDFORGE_DATA_ROOT")
            : null;
        RootDirectory = Path.GetFullPath(rootDirectory ?? configuredRoot ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "SoundForge"));
    }

    public string RootDirectory { get; }

    public string SettingsFilePath => Path.Combine(RootDirectory, "settings.json");

    public string LibraryDirectory => Path.Combine(RootDirectory, "Library");
    public string DatabaseFilePath => Path.Combine(RootDirectory, "soundforge.db");

    public string LogDirectory => Path.Combine(RootDirectory, "Logs");
    public string LogFilePath => Path.Combine(LogDirectory, $"soundforge-{DateTime.Now:yyyyMMdd}.log");
}
