namespace AppleMusicDesktop.Models;

public enum PlaylistOrigin
{
    Curated,
    LocalSystem,
    UserCustom,
    YouTubeSynced,
    YouTubeLiked
}

/// <summary>
/// Represents a curated or personal library playlist.
/// </summary>
public sealed class Playlist
{
    public string Id { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string CuratorName { get; init; } = string.Empty;
    public string Description { get; init; } = string.Empty;
    public string ArtworkUrl { get; init; } = string.Empty;
    public string AccentHex { get; init; } = "#FA243C";
    public bool IsLibraryPlaylist { get; init; }
    public PlaylistOrigin Origin { get; init; } = PlaylistOrigin.Curated;
    public bool CanDelete { get; init; }
    public bool CanEditTracks { get; init; }
    public int TrackCount { get; init; }
    public string NextPageToken { get; init; } = string.Empty;
    public IReadOnlyList<Song> Tracks { get; init; } = Array.Empty<Song>();

    public bool HasMoreTracks => !string.IsNullOrWhiteSpace(NextPageToken);
    public bool IsCloudReadOnly => Origin is PlaylistOrigin.YouTubeSynced or PlaylistOrigin.YouTubeLiked;
    public bool CanRename => Origin == PlaylistOrigin.UserCustom;
}
