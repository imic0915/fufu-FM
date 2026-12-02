namespace AppleMusicDesktop.Models;

public enum AppSection
{
    ListenNow,
    Browse,
    Search,
    LibraryRecentlyAdded,
    LibraryArtists,
    LibraryAlbums,
    LibrarySongs,
    LibraryPlaylists,
    LibraryFavoriteSongs,
    AlbumDetail,
    ArtistDetail,
    PlaylistDetail,
    Settings
}

public enum SidebarGroup
{
    AppleMusic,
    Library,
    Playlists
}

public sealed class SidebarNavItem
{
    public required string Title { get; init; }
    public required AppSection Section { get; init; }
    public required string IconKey { get; init; }
    public required SidebarGroup Group { get; init; }
}

public sealed class PinnedSidebarItem
{
    public required string TargetId { get; init; }
    public required string Title { get; init; }
    public required string AccentHex { get; init; }
    public string ArtworkUrl { get; init; } = string.Empty;
    public required AppSection TargetSection { get; init; }
}

public sealed class BrowseGenre
{
    public string Id { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string AccentHex { get; init; } = "#FA243C";
}
