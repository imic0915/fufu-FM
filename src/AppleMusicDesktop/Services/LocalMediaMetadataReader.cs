using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using AppleMusicDesktop.Models;
using Windows.Storage;
using Windows.Storage.FileProperties;

namespace AppleMusicDesktop.Services;

/// <summary>
/// Extracts audio metadata, embedded/folder artwork, and sidecar .lrc availability
/// from local audio files with safe filename fallbacks.
/// </summary>
public static partial class LocalMediaMetadataReader
{
    public static readonly HashSet<string> SupportedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp3", ".flac", ".wav", ".m4a", ".aac", ".wma", ".ogg", ".opus", ".alac"
    };

    private static readonly string[] CoverFilePrefixes =
    [
        "cover", "folder", "front", "album", "artwork"
    ];

    private static readonly string[] CoverExtensions =
    [
        ".jpg", ".jpeg", ".png", ".webp", ".bmp"
    ];

    private static readonly string[] AccentPalette =
    [
        "#1ED760", "#0A84FF", "#5E5CE6", "#BF5AF2", "#FF9F0A", "#30B0C7", "#32D74B", "#FF375F"
    ];

    [GeneratedRegex(@"^(?<num>\d{1,3})\s*[\.\-_]\s*(?<rest>.+)$", RegexOptions.Compiled)]
    private static partial Regex TrackPrefixRegex();

    public static bool IsSupportedAudioFile(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        var ext = Path.GetExtension(path);
        return !string.IsNullOrEmpty(ext) && SupportedExtensions.Contains(ext);
    }

    public static async Task<Song> ReadSongMetadataAsync(
        string filePath,
        string artworkCacheDir,
        bool isLoved,
        CancellationToken cancellationToken = default)
    {
        var fullPath = Path.GetFullPath(filePath);
        var (fallbackTrackNo, fallbackArtist, fallbackTitle) = ParseFilenameFallback(fullPath);

        var title = string.Empty;
        var artist = string.Empty;
        var albumArtist = string.Empty;
        var album = string.Empty;
        var trackNumber = 0;
        var duration = TimeSpan.Zero;
        var artworkPath = string.Empty;

        var trackHash = ComputeShortHash(fullPath.ToLowerInvariant());
        var songId = $"local_trk_{trackHash}";

        try
        {
            var storageFile = await StorageFile.GetFileFromPathAsync(fullPath).AsTask(cancellationToken).ConfigureAwait(false);
            var musicProps = await storageFile.Properties.GetMusicPropertiesAsync().AsTask(cancellationToken).ConfigureAwait(false);

            title = musicProps.Title?.Trim() ?? string.Empty;
            albumArtist = musicProps.AlbumArtist?.Trim() ?? string.Empty;
            artist = !string.IsNullOrWhiteSpace(musicProps.Artist)
                ? musicProps.Artist.Trim()
                : albumArtist;
            album = musicProps.Album?.Trim() ?? string.Empty;
            trackNumber = (int)musicProps.TrackNumber;
            duration = musicProps.Duration;

            var groupingArtist = !string.IsNullOrWhiteSpace(albumArtist) ? albumArtist : artist;
            var albumKeyForArt = string.IsNullOrWhiteSpace(album)
                ? trackHash
                : ComputeShortHash($"{groupingArtist.ToLowerInvariant()}|{album.ToLowerInvariant()}");
            artworkPath = await TryExtractOrFindArtworkAsync(
                storageFile,
                fullPath,
                album,
                artworkCacheDir,
                albumKeyForArt,
                cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            // Fall back cleanly to filename metadata and folder cover image if WinRT shell tags fail.
            artworkPath = FindFolderArtwork(Path.GetDirectoryName(fullPath), album);
        }

        if (string.IsNullOrWhiteSpace(title))
        {
            title = fallbackTitle;
        }

        if (string.IsNullOrWhiteSpace(artist))
        {
            artist = string.IsNullOrWhiteSpace(fallbackArtist) ? "未知艺人" : fallbackArtist;
        }

        if (string.IsNullOrWhiteSpace(album))
        {
            var parentName = Path.GetFileName(Path.GetDirectoryName(fullPath));
            album = string.IsNullOrWhiteSpace(parentName) ? "本地单曲" : parentName;
        }

        if (trackNumber <= 0)
        {
            trackNumber = fallbackTrackNo;
        }

        var effectiveAlbumArtist = !string.IsNullOrWhiteSpace(albumArtist) ? albumArtist : artist;
        var artistId = $"local_art_{ComputeShortHash(artist.ToLowerInvariant())}";
        var albumId = $"local_alb_{ComputeShortHash($"{effectiveAlbumArtist.ToLowerInvariant()}|{album.ToLowerInvariant()}")}";
        var accentHex = PickAccentHex(albumId);
        var hasLyrics = FindSidecarLyricsPath(fullPath) is not null;

        return new Song
        {
            Id = songId,
            CatalogId = fullPath,
            Title = title,
            ArtistId = artistId,
            ArtistName = artist,
            AlbumId = albumId,
            AlbumTitle = album,
            Duration = duration,
            TrackNumber = trackNumber,
            FilePath = fullPath,
            ArtworkUrl = artworkPath,
            AccentHex = accentHex,
            HasLyrics = hasLyrics,
            IsInLibrary = true,
            IsLoved = isLoved
        };
    }

    public static (int TrackNumber, string Artist, string Title) ParseFilenameFallback(string filePath)
    {
        var raw = Path.GetFileNameWithoutExtension(filePath)?.Trim() ?? "未知曲目";
        var trackNo = 0;

        var prefixMatch = TrackPrefixRegex().Match(raw);
        if (prefixMatch.Success)
        {
            _ = int.TryParse(prefixMatch.Groups["num"].Value, out trackNo);
            raw = prefixMatch.Groups["rest"].Value.Trim();
        }

        var separatorIndex = raw.IndexOf(" - ", StringComparison.Ordinal);
        if (separatorIndex > 0 && separatorIndex < raw.Length - 3)
        {
            var artist = raw[..separatorIndex].Trim();
            var title = raw[(separatorIndex + 3)..].Trim();
            if (!string.IsNullOrWhiteSpace(title))
            {
                return (trackNo, artist, title);
            }
        }

        return (trackNo, string.Empty, raw);
    }

    public static string FindFolderArtwork(string? directoryPath, string? albumTitle)
    {
        if (string.IsNullOrWhiteSpace(directoryPath) || !Directory.Exists(directoryPath))
        {
            return string.Empty;
        }

        var names = new List<string>(CoverFilePrefixes);
        if (!string.IsNullOrWhiteSpace(albumTitle))
        {
            names.Add(albumTitle.Trim());
        }

        foreach (var baseName in names)
        {
            foreach (var ext in CoverExtensions)
            {
                var candidate = Path.Combine(directoryPath, baseName + ext);
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
        }

        return string.Empty;
    }

    public static string? FindSidecarLyricsPath(string? audioFilePath)
    {
        if (string.IsNullOrWhiteSpace(audioFilePath))
        {
            return null;
        }

        var lrcPath = Path.ChangeExtension(audioFilePath, ".lrc");
        return !string.IsNullOrEmpty(lrcPath) && File.Exists(lrcPath) ? lrcPath : null;
    }

    private static async Task<string> TryExtractOrFindArtworkAsync(
        StorageFile storageFile,
        string fullPath,
        string album,
        string cacheDir,
        string cacheKey,
        CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(cacheDir);
        var cachedFile = Path.Combine(cacheDir, $"{cacheKey}.jpg");
        if (File.Exists(cachedFile))
        {
            return cachedFile;
        }

        try
        {
            using var thumbnail = await storageFile
                .GetThumbnailAsync(ThumbnailMode.MusicView, 600, ThumbnailOptions.UseCurrentScale)
                .AsTask(cancellationToken)
                .ConfigureAwait(false);

            if (thumbnail is { Size: > 0 } && thumbnail.Type == ThumbnailType.Image)
            {
                await using var inputStream = thumbnail.AsStreamForRead();
                var tempFile = cachedFile + ".tmp";
                await using (var output = File.Create(tempFile))
                {
                    await inputStream.CopyToAsync(output, cancellationToken).ConfigureAwait(false);
                }

                if (!File.Exists(cachedFile))
                {
                    File.Move(tempFile, cachedFile);
                }
                else
                {
                    File.Delete(tempFile);
                }

                return cachedFile;
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            // Ignore thumbnail extraction failure and fall back to folder cover art.
        }

        return FindFolderArtwork(Path.GetDirectoryName(fullPath), album);
    }

    public static string ComputeShortHash(string input)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(input));
        return Convert.ToHexString(bytes.AsSpan(0, 8)).ToLowerInvariant();
    }

    private static string PickAccentHex(string seed)
    {
        var hash = seed.Aggregate(17, (acc, ch) => unchecked(acc * 31 + ch));
        var idx = Math.Abs(hash) % AccentPalette.Length;
        return AccentPalette[idx];
    }
}
