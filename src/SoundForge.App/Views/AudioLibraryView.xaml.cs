using System.Windows;
using System.Windows.Controls;
using System.IO;
using Microsoft.Win32;
using SoundForge.App.ViewModels;
using SoundForge.Core.Models;

namespace SoundForge.App.Views;

public partial class AudioLibraryView : UserControl
{
    private static readonly HashSet<string> SupportedExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".wav", ".mp3", ".flac", ".ogg", ".m4a" };

    public AudioLibraryView() => InitializeComponent();

    private async void BrowseImport(object sender, RoutedEventArgs e)
    {
        var owner = Window.GetWindow(this);
        try
        {
            var dialog = new OpenFileDialog
            {
                Title = "Import audio into SoundForge",
                Filter = "Supported audio|*.wav;*.mp3;*.flac;*.ogg;*.m4a|WAV|*.wav|MP3|*.mp3|FLAC|*.flac|Ogg Vorbis|*.ogg|M4A (AAC)|*.m4a|All files|*.*",
                Multiselect = true,
                CheckFileExists = true,
            };
            if (dialog.ShowDialog(owner) == true && owner?.DataContext is MainWindowViewModel shell)
                await shell.ImportFilesAsync(dialog.FileNames);
        }
        catch (Exception exception)
        {
            if (owner is MainWindow mainWindow) mainWindow.LogUiException(exception, "Audio Library file picker");
            MessageBox.Show(owner, $"Could not open or import the selected audio files. {exception.Message}", "Import error", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async void OnDrop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        if (!e.Data.GetDataPresent(DataFormats.FileDrop) || Window.GetWindow(this)?.DataContext is not MainWindowViewModel shell) return;
        var paths = ((string[])e.Data.GetData(DataFormats.FileDrop)!).Where(IsSupportedAudio).ToArray();
        if (paths.Length > 0) await shell.ImportFilesAsync(paths);
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private async void ConfirmDelete(object sender, RoutedEventArgs e)
    {
        if (DataContext is not AudioLibraryViewModel library || library.SelectedSound is null) return;
        var answer = MessageBox.Show(Window.GetWindow(this),
            $"Delete ‘{library.SelectedSound.DisplayName}’ from the SoundForge library? The original imported file will not be touched.",
            "Delete sound", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
        if (answer == MessageBoxResult.Yes) await library.DeleteSelectedCommand.ExecuteAsync(null);
    }

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (DataContext is AudioLibraryViewModel library && SoundGrid.SelectedItem is Sound sound)
            library.SelectSound(sound);
    }

    private static bool IsSupportedAudio(string path) => SupportedExtensions.Contains(Path.GetExtension(path));
}
