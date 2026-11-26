using System.Windows;
using System.Windows.Controls;
using System.IO;
using Microsoft.Win32;
using SoundForge.App.ViewModels;

namespace SoundForge.App.Views;

public partial class SoundboardView : UserControl
{
    private static readonly HashSet<string> SupportedExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".wav", ".mp3", ".flac", ".ogg", ".m4a" };

    public SoundboardView() => InitializeComponent();

    private async void BrowseImport(object sender, RoutedEventArgs e)
    {
        var owner = Window.GetWindow(this);
        try
        {
            var dialog = new OpenFileDialog
            {
                Title = "Add sounds to SoundForge",
                Filter = "Supported audio|*.wav;*.mp3;*.flac;*.ogg;*.m4a|WAV|*.wav|MP3|*.mp3|FLAC|*.flac|Ogg Vorbis|*.ogg|M4A (AAC)|*.m4a|All files|*.*",
                Multiselect = true,
                CheckFileExists = true,
            };
            if (dialog.ShowDialog(owner) == true && owner?.DataContext is MainWindowViewModel shell)
                await shell.ImportFilesAsync(dialog.FileNames);
        }
        catch (Exception exception)
        {
            if (owner is MainWindow mainWindow) mainWindow.LogUiException(exception, "Soundboard file picker");
            MessageBox.Show(owner, $"Could not open or import the selected audio files. {exception.Message}", "Import error", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async void OnDrop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        if (!e.Data.GetDataPresent(DataFormats.FileDrop) || Window.GetWindow(this)?.DataContext is not MainWindowViewModel shell) return;
        var paths = ((string[])e.Data.GetData(DataFormats.FileDrop)!).Where(path => SupportedExtensions.Contains(Path.GetExtension(path))).ToArray();
        if (paths.Length > 0)
        {
            try { await shell.ImportFilesAsync(paths); }
            catch (Exception exception)
            {
                if (Window.GetWindow(this) is MainWindow mainWindow) mainWindow.LogUiException(exception, "Soundboard drop import");
                MessageBox.Show(Window.GetWindow(this), exception.Message, "Import error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }
}
