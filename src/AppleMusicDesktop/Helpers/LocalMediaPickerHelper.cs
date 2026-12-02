using AppleMusicDesktop.Services.Interfaces;
using Microsoft.Win32;

namespace AppleMusicDesktop.Helpers;

/// <summary>
/// Shared WPF folder/file picker helpers for importing local audio tracks without duplicating dialog logic across ViewModels.
/// </summary>
public static class LocalMediaPickerHelper
{
    public const string AudioFileDialogFilter =
        "所有支持音频 (*.mp3;*.flac;*.wav;*.m4a;*.aac;*.wma;*.ogg;*.opus)|*.mp3;*.flac;*.wav;*.m4a;*.aac;*.wma;*.ogg;*.opus|" +
        "无损音轨 (*.flac;*.wav;*.alac)|*.flac;*.wav;*.alac|" +
        "常用有损音频 (*.mp3;*.m4a;*.aac;*.ogg;*.opus;*.wma)|*.mp3;*.m4a;*.aac;*.ogg;*.opus;*.wma|" +
        "所有文件 (*.*)|*.*";

    public static async Task<bool> BrowseAndImportFolderAsync(
        ILocalLibraryService localLibrary,
        CancellationToken cancellationToken = default)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "选择本地音乐文件夹",
            Multiselect = false
        };

        if (dialog.ShowDialog() != true || string.IsNullOrWhiteSpace(dialog.FolderName))
        {
            return false;
        }

        await localLibrary.AddFolderAsync(dialog.FolderName, cancellationToken).ConfigureAwait(false);
        return true;
    }

    public static async Task<IReadOnlyList<string>> BrowseAndImportFilesAsync(
        ILocalLibraryService localLibrary,
        CancellationToken cancellationToken = default)
    {
        var dialog = new OpenFileDialog
        {
            Title = "选择本地音频文件",
            Filter = AudioFileDialogFilter,
            Multiselect = true
        };

        if (dialog.ShowDialog() != true || dialog.FileNames.Length == 0)
        {
            return Array.Empty<string>();
        }

        await localLibrary.AddFilesAsync(dialog.FileNames, cancellationToken).ConfigureAwait(false);
        return dialog.FileNames;
    }
}
