using System.IO;
using AppleMusicDesktop.Models;
using AppleMusicDesktop.Services.Interfaces;
using Microsoft.VisualBasic.FileIO;

namespace AppleMusicDesktop.Services;

/// <summary>
/// Scans and indexes local music folders and imported audio files,
/// persists library paths in AppOptions, and groups tracks into Albums, Artists, and Playlists.
/// </summary>
public sealed class LocalLibraryService : ILocalLibraryService, IDisposable
{
    private readonly ISettingsService _settingsService;
    private readonly string _artworkCacheDir;
    private readonly SemaphoreSlim _scanLock = new(1, 1);

    private List<Song> _songs = new();
    private List<Album> _albums = new();
    private List<Artist> _artists = new();
    private Playlist _allPlaylist = CreateEmptyPlaylist("local_pl_all", "本地全部歌曲", "#1ED760");
    private Playlist _favoritesPlaylist = CreateEmptyPlaylist("local_pl_fav", "本地喜爱的歌曲", "#FF375F");
    private bool _initialized;
    private bool _disposed;

    public IReadOnlyList<string> WatchedFolders => _settingsService.Options.LocalMusicFolders;
    public IReadOnlyList<string> ImportedFiles => _settingsService.Options.LocalMusicFiles;
    public IReadOnlyList<Song> Songs => _songs;
    public IReadOnlyList<Album> Albums => _albums;
    public IReadOnlyList<Artist> Artists => _artists;
    public Playlist AllLocalPlaylist => _allPlaylist;
    public Playlist FavoritesPlaylist => _favoritesPlaylist;
    public bool IsScanning { get; private set; }
    public string ScanStatusMessage { get; private set; } = "尚未导入本地音乐文件夹或音频文件。";

    public event EventHandler? LibraryUpdated;

    public LocalLibraryService(ISettingsService settingsService, string? artworkCacheDirectory = null)
    {
        _settingsService = settingsService;
        _artworkCacheDir = artworkCacheDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "AppleMusicDesktop",
            "LocalArtworkCache");
    }

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        if (_initialized)
        {
            return;
        }

        _initialized = true;
        if (_settingsService.Options.LocalMusicFolders.Count > 0 ||
            _settingsService.Options.LocalMusicFiles.Count > 0)
        {
            await RescanAllAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    public async Task<int> AddFolderAsync(string folderPath, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(folderPath) || !Directory.Exists(folderPath))
        {
            return 0;
        }

        var fullFolder = NormalizeFolderPath(folderPath);
        var folders = _settingsService.Options.LocalMusicFolders;
        var prefix = fullFolder.EndsWith(Path.DirectorySeparatorChar)
            ? fullFolder
            : fullFolder + Path.DirectorySeparatorChar;
        var unexcluded = _settingsService.Options.ExcludedLocalFiles.RemoveAll(f =>
            f.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(f, fullFolder, StringComparison.OrdinalIgnoreCase)) > 0;

        if (!folders.Any(f => string.Equals(NormalizeFolderPathSafe(f), fullFolder, StringComparison.OrdinalIgnoreCase)))
        {
            folders.Add(fullFolder);
            await _settingsService.SaveAsync(cancellationToken).ConfigureAwait(false);
        }
        else if (unexcluded)
        {
            await _settingsService.SaveAsync(cancellationToken).ConfigureAwait(false);
        }

        await RescanAllAsync(cancellationToken).ConfigureAwait(false);
        return _songs.Count;
    }

    public async Task<int> AddFilesAsync(IEnumerable<string> filePaths, CancellationToken cancellationToken = default)
    {
        var files = _settingsService.Options.LocalMusicFiles;
        var excluded = _settingsService.Options.ExcludedLocalFiles;
        var changed = false;

        foreach (var rawPath in filePaths)
        {
            if (!LocalMediaMetadataReader.IsSupportedAudioFile(rawPath) || !File.Exists(rawPath))
            {
                continue;
            }

            var fullPath = Path.GetFullPath(rawPath);
            if (excluded.RemoveAll(f => string.Equals(f, fullPath, StringComparison.OrdinalIgnoreCase)) > 0)
            {
                changed = true;
            }

            if (!files.Any(f => string.Equals(f, fullPath, StringComparison.OrdinalIgnoreCase)))
            {
                files.Add(fullPath);
                changed = true;
            }
        }

        if (changed)
        {
            await _settingsService.SaveAsync(cancellationToken).ConfigureAwait(false);
            await RescanAllAsync(cancellationToken).ConfigureAwait(false);
        }

        return _songs.Count;
    }

    public async Task RemoveFolderAsync(string folderPath, CancellationToken cancellationToken = default)
    {
        var normalizedTarget = NormalizeFolderPathSafe(folderPath);
        var folders = _settingsService.Options.LocalMusicFolders;
        var removed = folders.RemoveAll(f =>
            string.Equals(f, folderPath, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(NormalizeFolderPathSafe(f), normalizedTarget, StringComparison.OrdinalIgnoreCase));
        if (removed > 0)
        {
            var previousIds = _songs.Select(s => s.Id).ToHashSet(StringComparer.Ordinal);
            await _settingsService.SaveAsync(cancellationToken).ConfigureAwait(false);
            await RescanAllAsync(cancellationToken).ConfigureAwait(false);

            var currentIds = _songs.Select(s => s.Id).ToHashSet(StringComparer.Ordinal);
            var orphanedIds = previousIds.Except(currentIds, StringComparer.Ordinal).ToHashSet(StringComparer.Ordinal);
            if (PruneOrphanedLocalReferences(orphanedIds))
            {
                await _settingsService.SaveAsync(cancellationToken).ConfigureAwait(false);
                LibraryUpdated?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    public async Task RemoveTrackAsync(
        string songId,
        bool deleteFileToRecycleBin = false,
        CancellationToken cancellationToken = default)
    {
        var song = _songs.FirstOrDefault(s => string.Equals(s.Id, songId, StringComparison.Ordinal));
        if (song is null || !song.IsLocalFile)
        {
            return;
        }

        var fullPath = Path.GetFullPath(song.FilePath);
        if (deleteFileToRecycleBin && File.Exists(fullPath))
        {
            FileSystem.DeleteFile(
                fullPath,
                UIOption.OnlyErrorDialogs,
                RecycleOption.SendToRecycleBin);
        }

        _settingsService.Options.LocalMusicFiles.RemoveAll(f =>
            string.Equals(f, fullPath, StringComparison.OrdinalIgnoreCase));

        if (deleteFileToRecycleBin)
        {
            _settingsService.Options.ExcludedLocalFiles.RemoveAll(f =>
                string.Equals(f, fullPath, StringComparison.OrdinalIgnoreCase));
        }
        else if (!_settingsService.Options.ExcludedLocalFiles.Any(f =>
                     string.Equals(f, fullPath, StringComparison.OrdinalIgnoreCase)))
        {
            _settingsService.Options.ExcludedLocalFiles.Add(fullPath);
        }

        var orphaned = new HashSet<string>(StringComparer.Ordinal) { song.Id };
        PruneOrphanedLocalReferences(orphaned);
        await _settingsService.SaveAsync(cancellationToken).ConfigureAwait(false);
        await RescanAllAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task ClearAllLocalMediaAsync(CancellationToken cancellationToken = default)
    {
        _settingsService.Options.LocalMusicFolders.Clear();
        _settingsService.Options.LocalMusicFiles.Clear();
        _settingsService.Options.ExcludedLocalFiles.Clear();
        PruneOrphanedLocalReferences(removeAllLocalPrefix: true);
        await _settingsService.SaveAsync(cancellationToken).ConfigureAwait(false);
        await RescanAllAsync(cancellationToken).ConfigureAwait(false);
    }

    private bool PruneOrphanedLocalReferences(HashSet<string>? orphanedIds = null, bool removeAllLocalPrefix = false)
    {
        static bool ShouldRemove(string id, HashSet<string>? specificIds, bool allLocal)
            => (allLocal && id.StartsWith("local_trk_", StringComparison.Ordinal)) ||
               (specificIds is not null && specificIds.Contains(id));

        var changed = _settingsService.Options.LovedSongIds.RemoveAll(id => ShouldRemove(id, orphanedIds, removeAllLocalPrefix)) > 0;

        foreach (var customPl in _settingsService.Options.CustomPlaylists)
        {
            if (customPl.Tracks.RemoveAll(t => ShouldRemove(t.Id, orphanedIds, removeAllLocalPrefix)) > 0)
            {
                changed = true;
            }
        }

        return changed;
    }

    private static string NormalizeFolderPath(string path)
    {
        var full = Path.GetFullPath(path);
        var root = Path.GetPathRoot(full);
        if (!string.IsNullOrEmpty(root) && string.Equals(full, root, StringComparison.OrdinalIgnoreCase))
        {
            return full;
        }

        return full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }

    private static string NormalizeFolderPathSafe(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return string.Empty;
        }

        try
        {
            return NormalizeFolderPath(path);
        }
        catch
        {
            return path.Trim();
        }
    }

    public async Task RescanAllAsync(CancellationToken cancellationToken = default)
    {
        await _scanLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            IsScanning = true;
            ScanStatusMessage = "正在扫描本地音频文件...";
            LibraryUpdated?.Invoke(this, EventArgs.Empty);

            var uniqueFiles = CollectUniqueAudioPaths();
            var lovedSet = new HashSet<string>(_settingsService.Options.LovedSongIds, StringComparer.Ordinal);
            var scannedSongs = new List<Song>(uniqueFiles.Count);

            foreach (var file in uniqueFiles)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var previewId = $"local_trk_{LocalMediaMetadataReader.ComputeShortHash(file.ToLowerInvariant())}";
                var song = await LocalMediaMetadataReader.ReadSongMetadataAsync(
                    file,
                    _artworkCacheDir,
                    lovedSet.Contains(previewId),
                    cancellationToken).ConfigureAwait(false);
                scannedSongs.Add(song);
            }

            RebuildGroupedCollections(scannedSongs);

            ScanStatusMessage = _songs.Count > 0
                ? $"已索引 {_songs.Count} 首本地曲目（{_albums.Count} 张专辑 · {_artists.Count} 位艺人）"
                : "已配置目录中暂未发现支持的音频文件（MP3/FLAC/WAV/M4A/AAC/OGG）。";
        }
        finally
        {
            IsScanning = false;
            LibraryUpdated?.Invoke(this, EventArgs.Empty);
            _scanLock.Release();
        }
    }

    public async Task ToggleLoveAsync(string songId, CancellationToken cancellationToken = default)
    {
        var song = _songs.FirstOrDefault(s => s.Id == songId);
        if (song is null)
        {
            return;
        }

        song.IsLoved = !song.IsLoved;
        var lovedIds = _settingsService.Options.LovedSongIds;
        if (song.IsLoved)
        {
            if (!lovedIds.Contains(song.Id, StringComparer.Ordinal))
            {
                lovedIds.Add(song.Id);
            }
        }
        else
        {
            lovedIds.RemoveAll(id => string.Equals(id, song.Id, StringComparison.Ordinal));
        }

        RebuildPlaylists(_songs);
        await _settingsService.SaveAsync(cancellationToken).ConfigureAwait(false);
        LibraryUpdated?.Invoke(this, EventArgs.Empty);
    }

    private List<string> CollectUniqueAudioPaths()
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var excluded = new HashSet<string>(_settingsService.Options.ExcludedLocalFiles, StringComparer.OrdinalIgnoreCase);
        var result = new List<string>();

        foreach (var file in _settingsService.Options.LocalMusicFiles)
        {
            if (LocalMediaMetadataReader.IsSupportedAudioFile(file) && File.Exists(file))
            {
                var full = Path.GetFullPath(file);
                if (!excluded.Contains(full) && seen.Add(full))
                {
                    result.Add(full);
                }
            }
        }

        foreach (var folder in _settingsService.Options.LocalMusicFolders)
        {
            if (!Directory.Exists(folder))
            {
                continue;
            }

            try
            {
                var enumOptions = new EnumerationOptions
                {
                    RecurseSubdirectories = true,
                    IgnoreInaccessible = true,
                    AttributesToSkip = FileAttributes.Hidden | FileAttributes.System
                };

                foreach (var file in Directory.EnumerateFiles(folder, "*.*", enumOptions))
                {
                    if (LocalMediaMetadataReader.IsSupportedAudioFile(file))
                    {
                        var full = Path.GetFullPath(file);
                        if (!excluded.Contains(full) && seen.Add(full))
                        {
                            result.Add(full);
                        }
                    }
                }
            }
            catch
            {
                // Skip unreadable folders without interrupting remaining library scan.
            }
        }

        return result;
    }

    private void RebuildGroupedCollections(List<Song> songs)
    {
        var orderedSongs = songs
            .OrderBy(s => s.AlbumTitle, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(s => s.TrackNumber == 0 ? int.MaxValue : s.TrackNumber)
            .ThenBy(s => s.Title, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        var albums = orderedSongs
            .GroupBy(s => s.AlbumId, StringComparer.Ordinal)
            .Select(group =>
            {
                var tracks = group
                    .OrderBy(t => t.TrackNumber == 0 ? int.MaxValue : t.TrackNumber)
                    .ThenBy(t => t.Title, StringComparer.CurrentCultureIgnoreCase)
                    .ToList();
                var first = tracks[0];
                var cover = tracks.Select(t => t.ArtworkUrl).FirstOrDefault(u => !string.IsNullOrWhiteSpace(u)) ?? string.Empty;

                return new Album
                {
                    Id = first.AlbumId,
                    Title = first.AlbumTitle,
                    ArtistId = first.ArtistId,
                    ArtistName = first.ArtistName,
                    ReleaseYear = "本地曲库",
                    Genre = "Local Audio",
                    TrackCount = tracks.Count,
                    ArtworkUrl = cover,
                    AccentHex = first.AccentHex,
                    EditorialNotes = $"本地音频专辑 · 共 {tracks.Count} 首音轨。",
                    IsInLibrary = true,
                    Tracks = tracks
                };
            })
            .OrderBy(a => a.Title, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        var artists = orderedSongs
            .GroupBy(s => s.ArtistId, StringComparer.Ordinal)
            .Select(group =>
            {
                var artistTracks = group.ToList();
                var first = artistTracks[0];
                var artistAlbums = albums.Where(a => a.ArtistId == first.ArtistId).ToList();
                var cover = artistTracks.Select(t => t.ArtworkUrl).FirstOrDefault(u => !string.IsNullOrWhiteSpace(u)) ?? string.Empty;

                return new Artist
                {
                    Id = first.ArtistId,
                    Name = first.ArtistName,
                    Genre = "本地艺人",
                    ArtworkUrl = cover,
                    AccentHex = first.AccentHex,
                    Bio = $"本地资料库共收录 {artistAlbums.Count} 张专辑 / {artistTracks.Count} 首歌曲。",
                    TopSongs = artistTracks,
                    Albums = artistAlbums,
                    SinglesAndEps = Array.Empty<Album>(),
                    RelatedArtists = Array.Empty<Artist>()
                };
            })
            .OrderBy(ar => ar.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        _songs = orderedSongs;
        _albums = albums;
        _artists = artists;
        RebuildPlaylists(orderedSongs);
    }

    private void RebuildPlaylists(List<Song> orderedSongs)
    {
        var firstCover = orderedSongs.Select(s => s.ArtworkUrl).FirstOrDefault(u => !string.IsNullOrWhiteSpace(u)) ?? string.Empty;
        _allPlaylist = new Playlist
        {
            Id = "local_pl_all",
            Name = "本地全部歌曲",
            CuratorName = "本机音乐库",
            Description = $"共收录 {orderedSongs.Count} 首本地音频文件。",
            ArtworkUrl = firstCover,
            AccentHex = "#1ED760",
            IsLibraryPlaylist = true,
            Origin = PlaylistOrigin.LocalSystem,
            CanDelete = true,
            CanEditTracks = true,
            TrackCount = orderedSongs.Count,
            Tracks = orderedSongs
        };

        var loved = orderedSongs.Where(s => s.IsLoved).ToList();
        var favCover = loved.Select(s => s.ArtworkUrl).FirstOrDefault(u => !string.IsNullOrWhiteSpace(u)) ?? firstCover;
        _favoritesPlaylist = new Playlist
        {
            Id = "local_pl_fav",
            Name = "本地喜爱的歌曲",
            CuratorName = "红心收藏",
            Description = $"共 {loved.Count} 首标记为喜爱的本地歌曲。",
            ArtworkUrl = favCover,
            AccentHex = "#FF375F",
            IsLibraryPlaylist = true,
            Origin = PlaylistOrigin.LocalSystem,
            CanDelete = true,
            CanEditTracks = true,
            TrackCount = loved.Count,
            Tracks = loved
        };
    }

    private static Playlist CreateEmptyPlaylist(string id, string name, string accentHex) =>
        new()
        {
            Id = id,
            Name = name,
            CuratorName = "本机音乐库",
            Description = "导入本地音频文件夹后自动生成。",
            AccentHex = accentHex,
            IsLibraryPlaylist = true,
            Origin = PlaylistOrigin.LocalSystem,
            CanDelete = true,
            CanEditTracks = true,
            TrackCount = 0,
            Tracks = Array.Empty<Song>()
        };

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _scanLock.Dispose();
    }
}
