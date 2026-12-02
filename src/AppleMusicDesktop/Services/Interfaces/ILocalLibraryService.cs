using AppleMusicDesktop.Models;

namespace AppleMusicDesktop.Services.Interfaces;

public interface ILocalLibraryService
{
    IReadOnlyList<string> WatchedFolders { get; }
    IReadOnlyList<string> ImportedFiles { get; }
    IReadOnlyList<Song> Songs { get; }
    IReadOnlyList<Album> Albums { get; }
    IReadOnlyList<Artist> Artists { get; }
    Playlist AllLocalPlaylist { get; }
    Playlist FavoritesPlaylist { get; }
    bool IsScanning { get; }
    string ScanStatusMessage { get; }

    event EventHandler? LibraryUpdated;

    Task InitializeAsync(CancellationToken cancellationToken = default);
    Task<int> AddFolderAsync(string folderPath, CancellationToken cancellationToken = default);
    Task<int> AddFilesAsync(IEnumerable<string> filePaths, CancellationToken cancellationToken = default);
    Task RemoveFolderAsync(string folderPath, CancellationToken cancellationToken = default);
    Task RemoveTrackAsync(string songId, bool deleteFileToRecycleBin = false, CancellationToken cancellationToken = default);
    Task ClearAllLocalMediaAsync(CancellationToken cancellationToken = default);
    Task RescanAllAsync(CancellationToken cancellationToken = default);
    Task ToggleLoveAsync(string songId, CancellationToken cancellationToken = default);
}
