using AppleMusicDesktop.Configuration;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AppleMusicDesktop.Models;

/// <summary>
/// Represents an audio track in the catalog, library, or active playback queue.
/// </summary>
public sealed partial class Song : ObservableObject
{
    public string Id { get; init; } = string.Empty;
    public string CatalogId { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public string ArtistId { get; init; } = string.Empty;
    public string ArtistName { get; init; } = string.Empty;
    public string AlbumId { get; init; } = string.Empty;
    public string AlbumTitle { get; init; } = string.Empty;
    public TimeSpan Duration { get; init; }
    public int TrackNumber { get; init; }
    public string FilePath { get; init; } = string.Empty;
    public string YouTubeVideoId { get; init; } = string.Empty;
    public string ArtworkUrl { get; init; } = string.Empty;
    public string AccentHex { get; init; } = "#FA243C";
    public bool IsExplicit { get; init; }
    public bool HasLyrics { get; init; }

    [ObservableProperty]
    private bool _isInLibrary;

    [ObservableProperty]
    private bool _isLoved;

    public bool IsLocalFile => !string.IsNullOrWhiteSpace(FilePath);
    public bool IsYouTubeTrack => !string.IsNullOrWhiteSpace(YouTubeVideoId);

    public string DurationText => Duration.TotalHours >= 1
        ? Duration.ToString(@"h\:mm\:ss")
        : Duration.ToString(@"m\:ss");

    public SavedTrackMetadata ToSavedMetadata() => new()
    {
        Id = Id,
        CatalogId = CatalogId,
        Title = Title,
        ArtistId = ArtistId,
        ArtistName = ArtistName,
        AlbumId = AlbumId,
        AlbumTitle = AlbumTitle,
        DurationSeconds = Math.Max(0, Duration.TotalSeconds),
        FilePath = FilePath,
        YouTubeVideoId = YouTubeVideoId,
        ArtworkUrl = ArtworkUrl,
        AccentHex = AccentHex
    };

    public static Song FromSavedMetadata(SavedTrackMetadata saved, bool isLoved) => new()
    {
        Id = saved.Id,
        CatalogId = saved.CatalogId,
        Title = saved.Title,
        ArtistId = saved.ArtistId,
        ArtistName = saved.ArtistName,
        AlbumId = saved.AlbumId,
        AlbumTitle = saved.AlbumTitle,
        Duration = TimeSpan.FromSeconds(Math.Max(0, saved.DurationSeconds)),
        FilePath = saved.FilePath,
        YouTubeVideoId = saved.YouTubeVideoId,
        ArtworkUrl = saved.ArtworkUrl,
        AccentHex = string.IsNullOrWhiteSpace(saved.AccentHex) ? "#FA243C" : saved.AccentHex,
        IsInLibrary = true,
        IsLoved = isLoved
    };
}
