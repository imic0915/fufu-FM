using System.Text.Json;
using AppleMusicDesktop.Models;

namespace AppleMusicDesktop.Services.Interfaces;

public sealed record YouTubeConnectivityReport(
    string ModeLabel,
    string ChannelOrRegionSummary,
    int SampleItemCount);

public sealed record PagedSongsResult(
    IReadOnlyList<Song> Items,
    string? NextPageToken);

public interface IYouTubeApiService
{
    Task<JsonDocument> GetAsync(string relativePathAndQuery, bool requireOAuth = false, CancellationToken cancellationToken = default);
    Task<YouTubeConnectivityReport> VerifyConnectionAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<Song>> SearchMusicAsync(string query, int maxResults = 15, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<Song>> GetPopularMusicChartsAsync(
        int maxResults = 16,
        string? regionCode = null,
        bool forceRefresh = false,
        CancellationToken cancellationToken = default);
    Task<IReadOnlyList<Playlist>> GetUserPlaylistsAsync(int maxResults = 25, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<Song>> GetLikedMusicAsync(int maxResults = 25, CancellationToken cancellationToken = default);
    Task<PagedSongsResult> GetLikedMusicPageAsync(string? pageToken = null, int maxResults = 25, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<Song>> GetPlaylistTracksAsync(string playlistId, int maxResults = 40, CancellationToken cancellationToken = default);
    Task<PagedSongsResult> GetPlaylistTracksPageAsync(
        string playlistId,
        string? pageToken = null,
        int maxResults = 50,
        CancellationToken cancellationToken = default);
    void ClearCache();
}
