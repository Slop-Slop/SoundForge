using System.Windows;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using System.Diagnostics;
using System.Windows.Data;
using System.Windows.Threading;
using SoundForge.App.Diagnostics;
using SoundForge.App.Services;
using SoundForge.App.ViewModels;
using SoundForge.Infrastructure.Configuration;
using SoundForge.Infrastructure.FileStorage;
using SoundForge.Audio.Playback;
using SoundForge.Audio.Devices;
using SoundForge.Infrastructure.Persistence;
using SoundForge.Core.Interfaces;
using SoundForge.Core.Models;

namespace SoundForge.App;

public partial class App : Application
{
    private IHost? _host;
    private AsyncHostShutdown? _hostShutdown;
    private ILogger<App>? _logger;
    private readonly object _shutdownSync = new();
    private Task? _shutdownTask;
    private static BindingTraceListener? _bindingTraceListener;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        try
        {
            var builder = Host.CreateApplicationBuilder();
            builder.Logging.ClearProviders();
            builder.Logging.AddDebug();

            var paths = new AppPaths();
            System.IO.Directory.CreateDirectory(paths.RootDirectory);
            System.IO.Directory.CreateDirectory(paths.LibraryDirectory);
            System.IO.Directory.CreateDirectory(paths.LogDirectory);
            builder.Services.AddSingleton(paths);
            builder.Logging.AddProvider(new LocalFileLoggerProvider(paths.LogFilePath));
            builder.Services.AddSingleton<ISettingsStore, JsonSettingsStore>();
            builder.Services.AddSingleton<SoundForgeDatabase>();
            builder.Services.AddSingleton<ManagedAudioStore>();
            builder.Services.AddSingleton<ISoundLibrary, SqliteSoundLibrary>();
            builder.Services.AddSingleton<ISoundOrganizationService, SqliteSoundOrganizationService>();
            var ringBufferCapacity = SpscFloatRingBuffer.CalculateCapacity(
                SoundForge.Audio.Playback.DecodedAudio.InternalSampleRate,
                SoundForge.Audio.Playback.DecodedAudio.InternalChannels,
                TimeSpan.FromSeconds(1.0));
            builder.Services.AddSingleton(new SpscFloatRingBuffer(ringBufferCapacity));
            builder.Services.AddSingleton<VirtualMicMixer>();
            builder.Services.AddSingleton<IWasapiCaptureDeviceService, WasapiCaptureDeviceService>();
            builder.Services.AddSingleton<IAudioCaptureDeviceService>(sp => sp.GetRequiredService<IWasapiCaptureDeviceService>());
            builder.Services.AddSingleton<IVirtualAudioRouter, VirtualAudioRouter>();
            builder.Services.AddSingleton<IAudioDecoder, AudioFileDecoder>();
            builder.Services.AddSingleton<IAudioFileInspector, AudioFileInspector>();
            builder.Services.AddSingleton<IOutputDeviceService, WasapiOutputDeviceService>();
            builder.Services.AddSingleton<IAudioPlaybackEngine, AudioPlaybackEngine>();
            builder.Services.AddSingleton<AudioSetupViewModel>();
            builder.Services.AddSingleton<MainWindowViewModel>();

            _host = builder.Build();
            _hostShutdown = new AsyncHostShutdown(_host);
            await _host.StartAsync();
            _logger = _host.Services.GetRequiredService<ILogger<App>>();
            DispatcherUnhandledException += OnDispatcherUnhandledException;
            TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
            AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
            _bindingTraceListener = new BindingTraceListener(_logger);
            PresentationTraceSources.DataBindingSource.Listeners.Add(_bindingTraceListener);
            PresentationTraceSources.DataBindingSource.Switch.Level = SourceLevels.Warning;

            var settingsStore = _host.Services.GetRequiredService<ISettingsStore>();
            var initialSettings = (await settingsStore.LoadAsync()).Normalize();
            ThemeManager.ApplyTheme(initialSettings.Theme);

            var viewModel = _host.Services.GetRequiredService<MainWindowViewModel>();
            var window = new MainWindow(_host.Services.GetRequiredService<ILogger<MainWindow>>()) { DataContext = viewModel };
            MainWindow = window;
            window.Show();
            await viewModel.InitializeAsync();
        }
        catch (Exception exception)
        {
            if (_logger is not null) LogStartupFailure(_logger, exception);
            MessageBox.Show(
                $"SoundForge could not start. {exception.Message}",
                "SoundForge startup error",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            try { await ShutdownHostAsync(); }
            catch (Exception shutdownException) { if (_logger is not null) LogHostShutdownFailure(_logger, shutdownException); }
            Shutdown(-1);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (_host is not null && _shutdownTask is not { IsCompletedSuccessfully: true })
        {
            if (_logger is not null)
                LogExitBypassedGracefulShutdown(_logger);
        }
        DispatcherUnhandledException -= OnDispatcherUnhandledException;
        TaskScheduler.UnobservedTaskException -= OnUnobservedTaskException;
        AppDomain.CurrentDomain.UnhandledException -= OnDomainUnhandledException;
        if (_bindingTraceListener is not null)
        {
            PresentationTraceSources.DataBindingSource.Listeners.Remove(_bindingTraceListener);
            _bindingTraceListener.Dispose();
            _bindingTraceListener = null;
        }
        base.OnExit(e);
    }

    public Task ShutdownHostAsync()
    {
        lock (_shutdownSync) return _shutdownTask ??= ShutdownHostCoreAsync();
    }

    private async Task ShutdownHostCoreAsync()
    {
        var shutdown = _hostShutdown;
        if (shutdown is null) return;
        try { await shutdown.ShutdownAsync(); }
        catch (Exception exception)
        {
            if (_logger is not null) LogHostShutdownFailure(_logger, exception);
            throw;
        }
        finally { _host = null; }
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        if (_logger is not null) LogDispatcherException(_logger, e.Exception);
    }

    private void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        if (_logger is not null) LogUnobservedTaskException(_logger, e.Exception);
    }

    private void OnDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        if (e.ExceptionObject is Exception exception)
        {
            if (_logger is not null) LogDomainException(_logger, exception, e.IsTerminating);
        }
        else
        {
            if (_logger is not null) LogDomainExceptionObject(_logger, e.ExceptionObject, e.IsTerminating);
        }
    }

    [LoggerMessage(EventId = 2000, Level = LogLevel.Critical, Message = "SoundForge startup failed.")]
    private static partial void LogStartupFailure(ILogger logger, Exception exception);

    [LoggerMessage(EventId = 2001, Level = LogLevel.Critical, Message = "Unhandled WPF dispatcher exception; application will not suppress this failure.")]
    private static partial void LogDispatcherException(ILogger logger, Exception exception);

    [LoggerMessage(EventId = 2002, Level = LogLevel.Critical, Message = "Unobserved task exception surfaced by the runtime.")]
    private static partial void LogUnobservedTaskException(ILogger logger, AggregateException exception);

    [LoggerMessage(EventId = 2003, Level = LogLevel.Critical, Message = "Unhandled AppDomain exception. IsTerminating={IsTerminating}.")]
    private static partial void LogDomainException(ILogger logger, Exception exception, bool isTerminating);

    [LoggerMessage(EventId = 2004, Level = LogLevel.Critical, Message = "Unhandled AppDomain exception object: {ExceptionObject}. IsTerminating={IsTerminating}.")]
    private static partial void LogDomainExceptionObject(ILogger logger, object? exceptionObject, bool isTerminating);

    [LoggerMessage(EventId = 2005, Level = LogLevel.Critical, Message = "Application host shutdown failed.")]
    private static partial void LogHostShutdownFailure(ILogger logger, Exception exception);

    [LoggerMessage(EventId = 2008, Level = LogLevel.Critical, Message = "Application exit bypassed the asynchronous MainWindow closing shutdown sequence; host resources may not have completed disposal.")]
    private static partial void LogExitBypassedGracefulShutdown(ILogger logger);

}
