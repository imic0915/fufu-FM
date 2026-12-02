using AppleMusicDesktop.Models;

namespace AppleMusicDesktop.Configuration;

public sealed class SavedTrackMetadata
{
    public string Id { get; set; } = string.Empty;
    public string CatalogId { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string ArtistId { get; set; } = string.Empty;
    public string ArtistName { get; set; } = string.Empty;
    public string AlbumId { get; set; } = string.Empty;
    public string AlbumTitle { get; set; } = string.Empty;
    public double DurationSeconds { get; set; }
    public string FilePath { get; set; } = string.Empty;
    public string YouTubeVideoId { get; set; } = string.Empty;
    public string ArtworkUrl { get; set; } = string.Empty;
    public string AccentHex { get; set; } = "#FA243C";
}

public sealed class CustomPlaylistRecord
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string AccentHex { get; set; } = "#FA243C";
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
    public List<SavedTrackMetadata> Tracks { get; set; } = new();
}

public sealed class PinnedItemRecord
{
    public string TargetId { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string AccentHex { get; set; } = "#FA243C";
    public string ArtworkUrl { get; set; } = string.Empty;
    public AppSection TargetSection { get; set; } = AppSection.AlbumDetail;
}

public sealed class SavedAlbumRecord
{
    public string Id { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string ArtistId { get; set; } = string.Empty;
    public string ArtistName { get; set; } = string.Empty;
    public string ReleaseYear { get; set; } = string.Empty;
    public string Genre { get; set; } = string.Empty;
    public string ArtworkUrl { get; set; } = string.Empty;
    public string AccentHex { get; set; } = "#FA243C";
    public string EditorialNotes { get; set; } = string.Empty;
    public DateTime SavedUtc { get; set; } = DateTime.UtcNow;
    public List<SavedTrackMetadata> Tracks { get; set; } = new();
}

/// <summary>
/// Persisted non-sensitive user preferences for fufu FM.
/// </summary>
public sealed class AppOptions
{
    public AppThemeMode Theme { get; set; } = AppThemeMode.Dark;
    public double LyricsFontSize { get; set; } = 22.0;
    public bool SidebarCollapsed { get; set; }
    public bool MinimizeToTrayOnClose { get; set; } = true;
    public bool EnableSystemMediaControls { get; set; } = true;
    public int RedirectPort { get; set; } = 8888;
    public double Volume { get; set; } = 0.75;
    public List<string> LocalMusicFolders { get; set; } = new();
    public List<string> LocalMusicFiles { get; set; } = new();
    public List<string> ExcludedLocalFiles { get; set; } = new();
    public List<string> LovedSongIds { get; set; } = new();
    public List<SavedTrackMetadata> LovedTracks { get; set; } = new();
    public List<string> ExcludedLikedSongIds { get; set; } = new();
    public List<CustomPlaylistRecord> CustomPlaylists { get; set; } = new();
    public List<SavedAlbumRecord> SavedAlbums { get; set; } = new();
    public List<string> HiddenPlaylistIds { get; set; } = new();
    public bool HasCustomizedPins { get; set; }
    public List<PinnedItemRecord> PinnedItems { get; set; } = new();
}
