using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Extensions.Logging;
using SoundForge.App.ViewModels;

namespace SoundForge.App;

public partial class MainWindow : Window
{
    private static readonly HashSet<string> SupportedExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".wav", ".mp3", ".flac", ".ogg", ".m4a" };
    private readonly DispatcherTimer _playbackRefresh = new() { Interval = TimeSpan.FromMilliseconds(180) };
    private readonly ILogger<MainWindow> _logger;
    private bool _isShutdownAuthorized;

    public MainWindow(ILogger<MainWindow> logger)
    {
        _logger = logger;
        InitializeComponent();
        _playbackRefresh.Tick += OnPlaybackRefreshTick;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel viewModel) return;
        Width = viewModel.WindowWidth;
        Height = viewModel.WindowHeight;
        if (viewModel.IsWindowMaximized) WindowState = WindowState.Maximized;
        _playbackRefresh.Start();
    }

    private void OnPlaybackRefreshTick(object? sender, EventArgs e) =>
        (DataContext as MainWindowViewModel)?.Soundboard?.RefreshPlaybackSnapshots();

    private async void OnClosing(object? sender, CancelEventArgs e)
    {
        if (_isShutdownAuthorized || DataContext is not MainWindowViewModel viewModel) return;
        e.Cancel = true;
        _playbackRefresh.Stop();
        IsEnabled = false;
        try
        {
            await viewModel.ShutdownAsync();
            await viewModel.PersistWindowStateAsync(ActualWidth, ActualHeight, WindowState == WindowState.Maximized);
        }
        catch (Exception exception)
        {
            LogShutdownFailure(_logger, exception);
            MessageBox.Show(this, $"SoundForge encountered an error while closing. Details were saved to the application log. {exception.Message}",
                "Shutdown error", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            try { await ((Application.Current as App)?.ShutdownHostAsync() ?? Task.CompletedTask); }
            catch (Exception exception)
            {
                LogShutdownFailure(_logger, exception);
                MessageBox.Show(this, $"SoundForge could not release all application resources. Details were saved to the application log. {exception.Message}",
                    "Shutdown error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            _isShutdownAuthorized = true;
            Close();
        }
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        _playbackRefresh.Stop();
        _playbackRefresh.Tick -= OnPlaybackRefreshTick;
        (DataContext as MainWindowViewModel)?.Dispose();
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private async void OnDrop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        if (!e.Data.GetDataPresent(DataFormats.FileDrop) || DataContext is not MainWindowViewModel viewModel) return;
        var paths = ((string[])e.Data.GetData(DataFormats.FileDrop)!).Where(path => SupportedExtensions.Contains(Path.GetExtension(path))).ToArray();
        if (paths.Length == 0) return;
        try { await viewModel.ImportFilesAsync(paths); }
        catch (Exception exception) { LogUiFailure(_logger, exception, "file drop import"); MessageBox.Show(this, exception.Message, "Import error", MessageBoxButton.OK, MessageBoxImage.Error); }
    }

    public void LogUiException(Exception exception, string operation) => LogUiFailure(_logger, exception, operation);

    private async void ConfirmDeleteCategory(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel { Soundboard.SelectedCategory: { } category } shell) return;
        var answer = MessageBox.Show(this,
            $"Delete category ‘{category.Name}’? Its sounds will remain in the library and become uncategorized.",
            "Delete category", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
        if (answer == MessageBoxResult.Yes) await shell.Soundboard!.DeleteCategoryCommand.ExecuteAsync(null);
    }

    private async void ConfirmDeleteSoundSet(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel { Soundboard.SelectedSoundSet: { } soundSet } shell) return;
        var answer = MessageBox.Show(this,
            $"Delete SoundSet ‘{soundSet.Name}’? Its sounds will remain in the library.",
            "Delete SoundSet", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
        if (answer == MessageBoxResult.Yes) await shell.Soundboard!.DeleteSoundSetCommand.ExecuteAsync(null);
    }

    [LoggerMessage(EventId = 2201, Level = LogLevel.Error, Message = "Application shutdown could not finish cleanly.")]
    private static partial void LogShutdownFailure(ILogger logger, Exception exception);

    [LoggerMessage(EventId = 2202, Level = LogLevel.Error, Message = "UI operation failed: {Operation}.")]
    private static partial void LogUiFailure(ILogger logger, Exception exception, string operation);
}
