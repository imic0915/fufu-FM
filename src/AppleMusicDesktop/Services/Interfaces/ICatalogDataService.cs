using AppleMusicDesktop.Models;

namespace AppleMusicDesktop.Services.Interfaces;

public sealed record HomeFeedData(
    IReadOnlyList<Album> RecentlyPlayed,
    IReadOnlyList<Playlist> RecommendedPlaylists,
    IReadOnlyList<Album> NewReleasesForYou,
    IReadOnlyList<Artist> HeavyRotationArtists,
    IReadOnlyList<Song>? RecommendedSongs = null);

public sealed record BrowseFeedData(
    IReadOnlyList<Playlist> FeaturedPlaylists,
    IReadOnlyList<Album> NewReleases,
    IReadOnlyList<Song> TopCharts,
    IReadOnlyList<BrowseGenre> Genres);

public sealed record SearchResultsData(
    IReadOnlyList<Song> Songs,
    IReadOnlyList<Album> Albums,
    IReadOnlyList<Artist> Artists,
    IReadOnlyList<Playlist> Playlists);

public sealed record LibrarySnapshotData(
    IReadOnlyList<Album> RecentlyAddedAlbums,
    IReadOnlyList<Artist> Artists,
    IReadOnlyList<Album> Albums,
    IReadOnlyList<Song> Songs,
    IReadOnlyList<Playlist> Playlists);

/// <summary>
/// Abstraction over catalog, user favorites, custom playlists, and local/online library data.
/// </summary>
public interface ICatalogDataService
{
    bool IsPreviewMode { get; }
    bool HasHiddenPlaylists { get; }

    event EventHandler? CatalogChanged;
    event EventHandler<(string SongId, bool IsLoved)>? SongLoveChanged;
    event EventHandler? PinnedItemsChanged;

    Task<HomeFeedData> GetHomeFeedAsync(CancellationToken cancellationToken = default);
    Task RefreshRecommendationsAsync(CancellationToken cancellationToken = default);
    Task<BrowseFeedData> GetBrowseFeedAsync(CancellationToken cancellationToken = default);
    Task<SearchResultsData> SearchAsync(string query, CancellationToken cancellationToken = default);
    Task<LibrarySnapshotData> GetLibraryAsync(CancellationToken cancellationToken = default);

    Task<Album?> GetAlbumAsync(string albumId, CancellationToken cancellationToken = default);
    Task<Artist?> GetArtistAsync(string artistId, CancellationToken cancellationToken = default);
    Task<Playlist?> GetPlaylistAsync(string playlistId, CancellationToken cancellationToken = default);

    Task ToggleAlbumLibraryStateAsync(string albumId, CancellationToken cancellationToken = default);
    Task ToggleSongLoveStateAsync(string songId, CancellationToken cancellationToken = default);
    Task ToggleSongLoveStateAsync(Song song, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<Playlist>> GetEditablePlaylistsAsync(CancellationToken cancellationToken = default);
    Task<Playlist> CreatePlaylistAsync(
        string name,
        string? description = null,
        IEnumerable<Song>? initialTracks = null,
        CancellationToken cancellationToken = default);
    Task AddSongToPlaylistAsync(string playlistId, Song song, CancellationToken cancellationToken = default);
    Task AddAlbumToPlaylistAsync(string playlistId, Album album, CancellationToken cancellationToken = default);
    Task RenamePlaylistAsync(string playlistId, string newName, string? newDescription = null, CancellationToken cancellationToken = default);
    Task MoveSongInPlaylistAsync(string playlistId, string songId, int delta, CancellationToken cancellationToken = default);
    Task RemoveSongFromPlaylistAsync(string playlistId, string songId, CancellationToken cancellationToken = default);
    Task<Playlist?> LoadMorePlaylistTracksAsync(string playlistId, CancellationToken cancellationToken = default);
    Task DeletePlaylistAsync(string playlistId, CancellationToken cancellationToken = default);
    Task RestoreHiddenPlaylistsAsync(CancellationToken cancellationToken = default);
    Task RemoveLocalTrackAsync(string songId, bool deleteFileToRecycleBin = false, CancellationToken cancellationToken = default);

    IReadOnlyList<PinnedSidebarItem> GetPinnedItems();
    bool IsPinned(string targetId, AppSection targetSection);
    Task TogglePinAsync(PinnedSidebarItem item, CancellationToken cancellationToken = default);
    Task RemovePinnedItemAsync(PinnedSidebarItem item, CancellationToken cancellationToken = default);
    Task MovePinnedItemAsync(PinnedSidebarItem item, int delta, CancellationToken cancellationToken = default);
    Task ClearPinnedItemsAsync(CancellationToken cancellationToken = default);
}
