using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using SoundForge.Core.Interfaces;
using SoundForge.Core.Models;
using SoundForge.Infrastructure.FileStorage;

namespace SoundForge.Infrastructure.Configuration;

public sealed partial class JsonSettingsStore : ISettingsStore
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly AppPaths _paths;
    private readonly ILogger<JsonSettingsStore> _logger;

    public JsonSettingsStore(AppPaths paths, ILogger<JsonSettingsStore> logger)
    {
        _paths = paths;
        _logger = logger;
    }

    public async Task<AppSettings> LoadAsync(CancellationToken cancellationToken = default)
    {
        if (!File.Exists(_paths.SettingsFilePath))
        {
            return AppSettings.Default;
        }

        try
        {
            await using var stream = File.OpenRead(_paths.SettingsFilePath);
            var settings = await JsonSerializer.DeserializeAsync<AppSettings>(stream, SerializerOptions, cancellationToken);
            return (settings ?? AppSettings.Default).Normalize();
        }
        catch (Exception exception) when (exception is IOException or JsonException or UnauthorizedAccessException)
        {
            LogLoadFailure(_logger, exception, _paths.SettingsFilePath);
            return AppSettings.Default;
        }
    }

    public async Task SaveAsync(AppSettings settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);

        Directory.CreateDirectory(_paths.RootDirectory);
        var temporaryPath = Path.Combine(_paths.RootDirectory, $"settings.{Guid.NewGuid():N}.tmp");

        try
        {
            await using (var stream = File.Create(temporaryPath))
            {
                await JsonSerializer.SerializeAsync(stream, settings.Normalize(), SerializerOptions, cancellationToken);
                await stream.FlushAsync(cancellationToken);
            }

            File.Move(temporaryPath, _paths.SettingsFilePath, overwrite: true);
            LogSettingsSaved(_logger, _paths.SettingsFilePath);
        }
        finally
        {
            if (File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
            }
        }
    }

    [LoggerMessage(
        EventId = 1001,
        Level = LogLevel.Warning,
        Message = "Unable to load SoundForge settings from {SettingsFilePath}; defaults will be used.")]
    private static partial void LogLoadFailure(ILogger logger, Exception exception, string settingsFilePath);

    [LoggerMessage(
        EventId = 1002,
        Level = LogLevel.Debug,
        Message = "Saved SoundForge settings to {SettingsFilePath}.")]
    private static partial void LogSettingsSaved(ILogger logger, string settingsFilePath);
}
