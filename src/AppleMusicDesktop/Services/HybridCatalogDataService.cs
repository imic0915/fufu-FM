using System.Collections.Concurrent;
using AppleMusicDesktop.Configuration;
using AppleMusicDesktop.Models;
using AppleMusicDesktop.Services.Interfaces;

namespace AppleMusicDesktop.Services;

/// <summary>
/// Unified catalog orchestrator combining Local Audio Library, official YouTube Data API v3,
/// user favorites & custom playlists persisted in settings, and structural preview fallback.
/// </summary>
public sealed class HybridCatalogDataService : ICatalogDataService, IDisposable
{
    private readonly ILocalLibraryService _localLibrary;
    private readonly PreviewCatalogDataService _previewFallback;
    private readonly IYouTubeAuthService? _youTubeAuth;
    private readonly IYouTubeApiService? _youTubeApi;
    private readonly ISettingsService? _settingsService;
    private readonly AppOptions _fallbackOptions = new();

    private readonly ConcurrentDictionary<string, Album> _ytAlbumsById = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, Playlist> _ytPlaylistsById = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, Artist> _ytArtistsById = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, Song> _knownSongsById = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, byte> _ytLikedSongIds = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, Song> _ytLikedSongsById = new(StringComparer.Ordinal);
    private string _cachedAuthChannelId = string.Empty;
    private bool _disposed;

    private static readonly (string? RegionCode, string PlaylistId, string Title, string Curator, string AccentHex)[] HomeRegionPresets =
    [
        ("TW", "yt_pl_mandarin", "华语流行推荐", "YouTube 华语热榜", "#FA243C"),
        ("US", "yt_pl_global", "欧美流行精选", "YouTube 欧美热榜", "#0A84FF"),
        ("JP", "yt_pl_jpop", "日语 / ACG 热榜", "YouTube 日本区", "#BF5AF2"),
        ("KR", "yt_pl_kpop", "K-Pop 精选热榜", "YouTube 韩国区", "#FF9F0A")
    ];

    private AppOptions Options => _settingsService?.Options ?? _fallbackOptions;

    public bool IsPreviewMode =>
        _localLibrary.Songs.Count == 0 && !(_youTubeAuth?.IsCatalogConfigured ?? false);

    public bool HasHiddenPlaylists => Options.HiddenPlaylistIds.Count > 0;

    public event EventHandler? CatalogChanged;
    public event EventHandler<(string SongId, bool IsLoved)>? SongLoveChanged;
    public event EventHandler? PinnedItemsChanged;

    private static readonly PinnedItemRecord[] DefaultPinnedRecords =
    [
        new() { TargetId = "alb_1", Title = "Midnight Horizons", AccentHex = "#FA243C", TargetSection = AppSection.AlbumDetail },
        new() { TargetId = "pl_1", Title = "Late Night Focus", AccentHex = "#5E5CE6", TargetSection = AppSection.PlaylistDetail },
        new() { TargetId = "alb_3", Title = "Velvet Frequency", AccentHex = "#9B51E0", TargetSection = AppSection.AlbumDetail }
    ];

    public HybridCatalogDataService(
        ILocalLibraryService localLibrary,
        PreviewCatalogDataService previewFallback,
        IYouTubeAuthService? youTubeAuth = null,
        IYouTubeApiService? youTubeApi = null,
        ISettingsService? settingsService = null)
    {
        _localLibrary = localLibrary;
        _previewFallback = previewFallback;
        _youTubeAuth = youTubeAuth;
        _youTubeApi = youTubeApi;
        _settingsService = settingsService;
        _cachedAuthChannelId = _youTubeAuth?.CurrentUser?.ChannelId ?? string.Empty;

        _localLibrary.LibraryUpdated += OnLocalLibraryUpdated;
        if (_youTubeAuth is not null)
        {
            _youTubeAuth.AuthStateChanged += OnYouTubeAuthStateChanged;
        }
    }

    private void OnLocalLibraryUpdated(object? sender, EventArgs e)
    {
        if (_localLibrary.IsScanning)
        {
            return;
        }

        if (PruneDeadLocalPins())
        {
            _ = SaveOptionsAsync(CancellationToken.None);
            PinnedItemsChanged?.Invoke(this, EventArgs.Empty);
        }

        CatalogChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnYouTubeAuthStateChanged(object? sender, AuthSessionState state)
    {
        var currentChannelId = _youTubeAuth?.CurrentUser?.ChannelId ?? string.Empty;
        var accountChanged = !string.Equals(_cachedAuthChannelId, currentChannelId, StringComparison.Ordinal);
        if (accountChanged ||
            state is AuthSessionState.Unconfigured or AuthSessionState.NeedsUserAuth or AuthSessionState.Expired)
        {
            _cachedAuthChannelId = currentChannelId;
            _ytAlbumsById.Clear();
            _ytPlaylistsById.Clear();
            _ytArtistsById.Clear();
            _ytLikedSongIds.Clear();
            _ytLikedSongsById.Clear();
            foreach (var key in _knownSongsById.Keys)
            {
                if (!key.StartsWith("local_trk_", StringComparison.Ordinal))
                {
                    _knownSongsById.TryRemove(key, out _);
                }
            }

            CatalogChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public Task RefreshRecommendationsAsync(CancellationToken cancellationToken = default)
    {
        _youTubeApi?.ClearCache();
        return Task.CompletedTask;
    }

    public async Task<HomeFeedData> GetHomeFeedAsync(CancellationToken cancellationToken = default)
    {
        var hasLocal = _localLibrary.Songs.Count > 0;
        var hasYouTube = _youTubeAuth?.IsCatalogConfigured == true && _youTubeApi is not null;
        var hidden = new HashSet<string>(Options.HiddenPlaylistIds, StringComparer.Ordinal);

        if (!hasLocal && !hasYouTube)
        {
            var preview = await _previewFallback.GetHomeFeedAsync(cancellationToken).ConfigureAwait(false);
            if (Options.CustomPlaylists.Count > 0)
            {
                var customPls = Options.CustomPlaylists.Select(MaterializeCustomPlaylist).ToList();
                return preview with { RecommendedPlaylists = customPls.Concat(preview.RecommendedPlaylists).ToList() };
            }

            return preview;
        }

        var albums = new List<Album>();
        var playlists = new List<Playlist>();
        var artists = new List<Artist>();
        var recommendedSongs = new List<Song>();

        foreach (var rec in Options.CustomPlaylists)
        {
            playlists.Add(MaterializeCustomPlaylist(rec));
        }

        if (hasLocal)
        {
            ApplyPersistedStates(_localLibrary.Songs);
            albums.AddRange(_localLibrary.Albums.Take(8));
            if (!hidden.Contains(_localLibrary.AllLocalPlaylist.Id))
            {
                playlists.Add(_localLibrary.AllLocalPlaylist);
            }

            if (_localLibrary.FavoritesPlaylist.Tracks.Count > 0 && !hidden.Contains(_localLibrary.FavoritesPlaylist.Id))
            {
                playlists.Add(_localLibrary.FavoritesPlaylist);
            }

            artists.AddRange(_localLibrary.Artists.Take(8));
            recommendedSongs.AddRange(_localLibrary.Songs.Take(6));
        }

        if (hasYouTube)
        {
            var ytTracksPool = new List<Song>();
            var regionTasks = HomeRegionPresets.Select(async preset =>
                (Preset: preset, Tracks: await SafeFetchPopularChartAsync(10, preset.RegionCode, cancellationToken).ConfigureAwait(false)));

            var regionResults = await Task.WhenAll(regionTasks).ConfigureAwait(false);
            foreach (var (preset, tracks) in regionResults)
            {
                if (tracks.Count == 0)
                {
                    continue;
                }

                ApplyPersistedStates(tracks);
                ytTracksPool.AddRange(tracks);
                var pl = new Playlist
                {
                    Id = preset.PlaylistId,
                    Name = preset.Title,
                    CuratorName = preset.Curator,
                    Description = $"来自 {preset.Curator} 的实时官方热门音乐推荐。",
                    ArtworkUrl = tracks[0].ArtworkUrl,
                    AccentHex = preset.AccentHex,
                    Origin = PlaylistOrigin.Curated,
                    TrackCount = tracks.Count,
                    Tracks = tracks
                };
                _ytPlaylistsById[pl.Id] = pl;
                playlists.Add(pl);
            }

            if (ytTracksPool.Count == 0)
            {
                var globalCharts = await SafeFetchPopularChartAsync(16, null, cancellationToken).ConfigureAwait(false);
                if (globalCharts.Count > 0)
                {
                    ApplyPersistedStates(globalCharts);
                    ytTracksPool.AddRange(globalCharts);
                    var globalPl = new Playlist
                    {
                        Id = "yt_pl_trending",
                        Name = "YouTube 热门音乐榜",
                        CuratorName = "YouTube Music",
                        Description = "来自 YouTube 官方音乐分类热门榜单，点击即可在线播放。",
                        ArtworkUrl = globalCharts[0].ArtworkUrl,
                        AccentHex = "#FA243C",
                        Origin = PlaylistOrigin.Curated,
                        TrackCount = globalCharts.Count,
                        Tracks = globalCharts
                    };
                    _ytPlaylistsById[globalPl.Id] = globalPl;
                    playlists.Add(globalPl);
                }
            }

            var distinctYtSongs = ytTracksPool
                .DistinctBy(s => s.YouTubeVideoId, StringComparer.Ordinal)
                .ToList();

            recommendedSongs.AddRange(distinctYtSongs.Take(12));

            foreach (var track in distinctYtSongs.Take(10))
            {
                var singleAlbum = WrapYouTubeTrackAsAlbum(track);
                _ytAlbumsById[singleAlbum.Id] = singleAlbum;
                albums.Add(singleAlbum);
            }

            BuildAndRegisterYouTubeArtists(distinctYtSongs, artists);

            if (_youTubeAuth!.IsAuthorized)
            {
                try
                {
                    var ytPlaylists = await _youTubeApi!.GetUserPlaylistsAsync(6, cancellationToken).ConfigureAwait(false);
                    foreach (var pl in ytPlaylists)
                    {
                        _ytPlaylistsById[pl.Id] = pl;
                        if (!hidden.Contains(pl.Id))
                        {
                            playlists.Add(pl);
                        }
                    }

                    var likedPage = await _youTubeApi.GetLikedMusicPageAsync(null, 25, cancellationToken).ConfigureAwait(false);
                    var filteredLiked = ProcessYouTubeLikedTracks(likedPage.Items);
                    if (filteredLiked.Count > 0)
                    {
                        var likedPl = BuildYouTubeLikedPlaylist(filteredLiked, likedPage.NextPageToken);
                        _ytPlaylistsById[likedPl.Id] = likedPl;
                        if (!hidden.Contains(likedPl.Id))
                        {
                            playlists.Add(likedPl);
                        }
                    }
                }
                catch
                {
                    // Keep public regional charts intact if OAuth personal feed fails transiently.
                }
            }
        }

        if (albums.Count == 0 && playlists.Count == 0 && recommendedSongs.Count == 0)
        {
            return await _previewFallback.GetHomeFeedAsync(cancellationToken).ConfigureAwait(false);
        }

        return new HomeFeedData(
            RecentlyPlayed: albums.Take(10).ToList(),
            RecommendedPlaylists: playlists,
            NewReleasesForYou: albums.AsEnumerable().Reverse().Take(10).ToList(),
            HeavyRotationArtists: artists.Take(12).ToList(),
            RecommendedSongs: recommendedSongs.Take(15).ToList());
    }

    public async Task<BrowseFeedData> GetBrowseFeedAsync(CancellationToken cancellationToken = default)
    {
        var fallback = await _previewFallback.GetBrowseFeedAsync(cancellationToken).ConfigureAwait(false);
        var hasLocal = _localLibrary.Songs.Count > 0;
        var hasYouTube = _youTubeAuth?.IsCatalogConfigured == true && _youTubeApi is not null;
        var hidden = new HashSet<string>(Options.HiddenPlaylistIds, StringComparer.Ordinal);

        if (!hasLocal && !hasYouTube)
        {
            var customPls = Options.CustomPlaylists
                .Where(rec => !hidden.Contains(rec.Id))
                .Select(MaterializeCustomPlaylist);
            var previewPls = fallback.FeaturedPlaylists.Where(p => !hidden.Contains(p.Id));
            return fallback with { FeaturedPlaylists = customPls.Concat(previewPls).ToList() };
        }

        var playlists = new List<Playlist>();
        var albums = new List<Album>();
        var topSongs = new List<Song>();

        foreach (var rec in Options.CustomPlaylists)
        {
            if (!hidden.Contains(rec.Id))
            {
                playlists.Add(MaterializeCustomPlaylist(rec));
            }
        }

        if (hasLocal)
        {
            ApplyPersistedStates(_localLibrary.Songs);
            if (!hidden.Contains(_localLibrary.AllLocalPlaylist.Id))
            {
                playlists.Add(_localLibrary.AllLocalPlaylist);
            }

            if (_localLibrary.FavoritesPlaylist.Tracks.Count > 0 &&
                !hidden.Contains(_localLibrary.FavoritesPlaylist.Id))
            {
                playlists.Add(_localLibrary.FavoritesPlaylist);
            }
            albums.AddRange(_localLibrary.Albums.Take(12));
            topSongs.AddRange(_localLibrary.Songs.Take(20));
        }

        if (hasYouTube)
        {
            try
            {
                var charts = await _youTubeApi!.GetPopularMusicChartsAsync(20, regionCode: null, forceRefresh: false, cancellationToken).ConfigureAwait(false);
                if (charts.Count > 0)
                {
                    ApplyPersistedStates(charts);
                    topSongs.AddRange(charts);
                    var chartPl = new Playlist
                    {
                        Id = "yt_pl_trending",
                        Name = "YouTube 热门音乐榜",
                        CuratorName = "YouTube Music",
                        Description = "YouTube 官方音乐区实时热门单曲。",
                        ArtworkUrl = charts[0].ArtworkUrl,
                        AccentHex = "#FA243C",
                        Origin = PlaylistOrigin.Curated,
                        TrackCount = charts.Count,
                        Tracks = charts
                    };
                    _ytPlaylistsById[chartPl.Id] = chartPl;
                    if (!hidden.Contains(chartPl.Id))
                    {
                        playlists.Add(chartPl);
                    }

                    foreach (var t in charts.Take(8))
                    {
                        var alb = WrapYouTubeTrackAsAlbum(t);
                        _ytAlbumsById[alb.Id] = alb;
                        albums.Add(alb);
                    }
                }
            }
            catch
            {
                // Preserve local results cleanly on YouTube API error.
            }
        }

        return new BrowseFeedData(playlists, albums, topSongs, fallback.Genres);
    }

    public async Task<SearchResultsData> SearchAsync(string query, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return new SearchResultsData(
                Array.Empty<Song>(), Array.Empty<Album>(), Array.Empty<Artist>(), Array.Empty<Playlist>());
        }

        var hasLocal = _localLibrary.Songs.Count > 0;
        var hasYouTube = _youTubeAuth?.IsCatalogConfigured == true && _youTubeApi is not null;
        var term = query.Trim();

        if (!hasLocal && !hasYouTube)
        {
            var previewResults = await _previewFallback.SearchAsync(query, cancellationToken).ConfigureAwait(false);
            var matchedCustom = Options.CustomPlaylists
                .Where(p => p.Name.Contains(term, StringComparison.OrdinalIgnoreCase))
                .Select(MaterializeCustomPlaylist)
                .ToList();
            ApplyPersistedStates(previewResults.Songs);
            if (matchedCustom.Count == 0)
            {
                return previewResults;
            }

            return previewResults with
            {
                Playlists = matchedCustom.Concat(previewResults.Playlists).ToList()
            };
        }

        var songs = new List<Song>();
        var albums = new List<Album>();
        var artists = new List<Artist>();
        var playlists = new List<Playlist>();

        if (hasLocal)
        {
            ApplyPersistedStates(_localLibrary.Songs);
            songs.AddRange(_localLibrary.Songs.Where(s =>
                s.Title.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                s.ArtistName.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                s.AlbumTitle.Contains(term, StringComparison.OrdinalIgnoreCase)));
            albums.AddRange(_localLibrary.Albums.Where(a =>
                a.Title.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                a.ArtistName.Contains(term, StringComparison.OrdinalIgnoreCase)));
            artists.AddRange(_localLibrary.Artists.Where(ar =>
                ar.Name.Contains(term, StringComparison.OrdinalIgnoreCase)));

            if (_localLibrary.AllLocalPlaylist.Name.Contains(term, StringComparison.OrdinalIgnoreCase))
            {
                playlists.Add(_localLibrary.AllLocalPlaylist);
            }
        }

        foreach (var customPl in Options.CustomPlaylists)
        {
            if (customPl.Name.Contains(term, StringComparison.OrdinalIgnoreCase))
            {
                playlists.Add(MaterializeCustomPlaylist(customPl));
            }
        }

        if (hasYouTube)
        {
            try
            {
                var ytSongs = await _youTubeApi!.SearchMusicAsync(term, 15, cancellationToken).ConfigureAwait(false);
                ApplyPersistedStates(ytSongs);
                songs.AddRange(ytSongs);
                foreach (var s in ytSongs.Take(6))
                {
                    var alb = WrapYouTubeTrackAsAlbum(s);
                    _ytAlbumsById[alb.Id] = alb;
                    albums.Add(alb);
                }
            }
            catch
            {
                // Keep local matches cleanly if YouTube API fails or quota exhausted.
            }
        }

        return new SearchResultsData(songs, albums, artists, playlists);
    }

    public async Task<LibrarySnapshotData> GetLibraryAsync(CancellationToken cancellationToken = default)
    {
        var hasLocal = _localLibrary.Songs.Count > 0;
        var hasYouTubeOAuth = _youTubeAuth?.IsAuthorized == true && _youTubeApi is not null;
        var hasUserSavedLibraryData = Options.CustomPlaylists.Count > 0 || Options.LovedTracks.Count > 0 || Options.SavedAlbums.Count > 0;

        if (!hasLocal && !hasYouTubeOAuth && !hasUserSavedLibraryData)
        {
            return await _previewFallback.GetLibraryAsync(cancellationToken).ConfigureAwait(false);
        }

        var hidden = new HashSet<string>(Options.HiddenPlaylistIds, StringComparer.Ordinal);
        var albums = new List<Album>(_localLibrary.Albums);
        var seenAlbumIds = new HashSet<string>(albums.Select(a => a.Id), StringComparer.Ordinal);
        foreach (var savedAlbumRec in Options.SavedAlbums)
        {
            var materializedAlbum = MaterializeSavedAlbum(savedAlbumRec);
            _ytAlbumsById[materializedAlbum.Id] = materializedAlbum;
            if (seenAlbumIds.Add(materializedAlbum.Id))
            {
                albums.Insert(0, materializedAlbum);
            }
        }

        var artists = new List<Artist>(_localLibrary.Artists);
        var songs = new List<Song>();
        var playlists = new List<Playlist>();
        var seenSongIds = new HashSet<string>(StringComparer.Ordinal);

        void AppendDistinctSongs(IEnumerable<Song> items)
        {
            foreach (var item in items)
            {
                if (seenSongIds.Add(item.Id))
                {
                    songs.Add(item);
                }
            }
        }

        // Always list user-created playlists first
        foreach (var rec in Options.CustomPlaylists)
        {
            playlists.Add(MaterializeCustomPlaylist(rec));
        }

        if (hasLocal)
        {
            ApplyPersistedStates(_localLibrary.Songs);
            AppendDistinctSongs(_localLibrary.Songs);

            if (!hidden.Contains(_localLibrary.AllLocalPlaylist.Id))
            {
                playlists.Add(_localLibrary.AllLocalPlaylist);
            }

            if (_localLibrary.FavoritesPlaylist.Tracks.Count > 0 && !hidden.Contains(_localLibrary.FavoritesPlaylist.Id))
            {
                playlists.Add(_localLibrary.FavoritesPlaylist);
            }
        }

        if (hasYouTubeOAuth)
        {
            try
            {
                var ytPlaylists = await _youTubeApi!.GetUserPlaylistsAsync(25, cancellationToken).ConfigureAwait(false);
                foreach (var pl in ytPlaylists)
                {
                    _ytPlaylistsById[pl.Id] = pl;
                    if (!hidden.Contains(pl.Id))
                    {
                        playlists.Add(pl);
                    }
                }

                if (_ytPlaylistsById.TryGetValue("yt_pl_liked", out var existingLiked) && existingLiked.Tracks.Count > 0)
                {
                    var excluded = new HashSet<string>(Options.ExcludedLikedSongIds, StringComparer.Ordinal);
                    var currentLiked = existingLiked.Tracks.Where(t => !excluded.Contains(t.Id)).ToList();
                    ApplyPersistedStates(currentLiked);
                    AppendDistinctSongs(currentLiked);
                    var rebuiltLiked = BuildYouTubeLikedPlaylist(currentLiked, existingLiked.NextPageToken);
                    _ytPlaylistsById[rebuiltLiked.Id] = rebuiltLiked;
                    if (!hidden.Contains(rebuiltLiked.Id))
                    {
                        playlists.Add(rebuiltLiked);
                    }
                }
                else
                {
                    var likedPage = await _youTubeApi.GetLikedMusicPageAsync(null, 25, cancellationToken).ConfigureAwait(false);
                    var filteredLiked = ProcessYouTubeLikedTracks(likedPage.Items);
                    AppendDistinctSongs(filteredLiked);
                    if (filteredLiked.Count > 0)
                    {
                        var likedPl = BuildYouTubeLikedPlaylist(filteredLiked, likedPage.NextPageToken);
                        _ytPlaylistsById[likedPl.Id] = likedPl;
                        if (!hidden.Contains(likedPl.Id))
                        {
                            playlists.Add(likedPl);
                        }
                    }
                }
            }
            catch
            {
                // Fall back to local/saved items cleanly on network error.
            }
        }

        // Ensure saved favorite non-local songs (e.g., YouTube tracks loved via Search / Home / API Key)
        // always appear in Library -> Songs & Favorite Songs even without OAuth.
        var lovedIds = new HashSet<string>(Options.LovedSongIds, StringComparer.Ordinal);
        var savedLovedSongs = Options.LovedTracks
            .Where(t => lovedIds.Contains(t.Id))
            .Select(t => Song.FromSavedMetadata(t, isLoved: true))
            .ToList();
        ApplyPersistedStates(savedLovedSongs);
        AppendDistinctSongs(savedLovedSongs);

        // Register artists for any saved online albums so Library -> Artists includes them cleanly
        if (albums.Count > _localLibrary.Albums.Count)
        {
            var albumTracks = albums
                .Where(a => !a.Id.StartsWith("local_alb_", StringComparison.Ordinal))
                .SelectMany(a => a.Tracks)
                .ToList();
            BuildAndRegisterYouTubeArtists(albumTracks, artists);
        }

        if (songs.Count == 0 && playlists.Count == 0 && albums.Count == 0 && Options.HiddenPlaylistIds.Count == 0)
        {
            return await _previewFallback.GetLibraryAsync(cancellationToken).ConfigureAwait(false);
        }

        if (!hasLocal && !hasYouTubeOAuth && albums.Count == 0 && artists.Count == 0)
        {
            var previewLib = await _previewFallback.GetLibraryAsync(cancellationToken).ConfigureAwait(false);
            albums.AddRange(previewLib.Albums);
            artists.AddRange(previewLib.Artists);
        }

        return new LibrarySnapshotData(albums, artists, albums, songs, playlists);
    }

    public async Task<Album?> GetAlbumAsync(string albumId, CancellationToken cancellationToken = default)
    {
        var local = _localLibrary.Albums.FirstOrDefault(a => a.Id == albumId);
        if (local is not null)
        {
            local.IsInLibrary = true;
            ApplyPersistedStates(local.Tracks);
            return local;
        }

        if (_ytAlbumsById.TryGetValue(albumId, out var ytAlbum))
        {
            ytAlbum.IsInLibrary = IsAlbumSaved(albumId);
            ApplyPersistedStates(ytAlbum.Tracks);
            return ytAlbum;
        }

        var savedRecord = Options.SavedAlbums.FirstOrDefault(a => string.Equals(a.Id, albumId, StringComparison.Ordinal));
        if (savedRecord is not null)
        {
            var materialized = MaterializeSavedAlbum(savedRecord);
            _ytAlbumsById[materialized.Id] = materialized;
            return materialized;
        }

        return await _previewFallback.GetAlbumAsync(albumId, cancellationToken).ConfigureAwait(false);
    }

    public async Task<Artist?> GetArtistAsync(string artistId, CancellationToken cancellationToken = default)
    {
        var local = _localLibrary.Artists.FirstOrDefault(a => a.Id == artistId);
        if (local is not null)
        {
            ApplyPersistedStates(local.TopSongs);
            return local;
        }

        if (_ytArtistsById.TryGetValue(artistId, out var ytArtist))
        {
            ApplyPersistedStates(ytArtist.TopSongs);
            return ytArtist;
        }

        if (!string.IsNullOrWhiteSpace(artistId) && artistId.StartsWith("yt_ch_", StringComparison.Ordinal))
        {
            var matchingTracks = _knownSongsById.Values
                .Where(s => string.Equals(s.ArtistId, artistId, StringComparison.Ordinal))
                .ToList();
            if (matchingTracks.Count > 0)
            {
                ApplyPersistedStates(matchingTracks);
                var reconstructed = new List<Artist>();
                BuildAndRegisterYouTubeArtists(matchingTracks, reconstructed);
                if (reconstructed.Count > 0)
                {
                    return reconstructed[0];
                }
            }
        }

        return await _previewFallback.GetArtistAsync(artistId, cancellationToken).ConfigureAwait(false);
    }

    public async Task<Playlist?> GetPlaylistAsync(string playlistId, CancellationToken cancellationToken = default)
    {
        var customRecord = Options.CustomPlaylists.FirstOrDefault(p => string.Equals(p.Id, playlistId, StringComparison.Ordinal));
        if (customRecord is not null)
        {
            return MaterializeCustomPlaylist(customRecord);
        }

        if (_localLibrary.AllLocalPlaylist.Id == playlistId)
        {
            ApplyPersistedStates(_localLibrary.AllLocalPlaylist.Tracks);
            return _localLibrary.AllLocalPlaylist;
        }

        if (_localLibrary.FavoritesPlaylist.Id == playlistId)
        {
            ApplyPersistedStates(_localLibrary.FavoritesPlaylist.Tracks);
            return _localLibrary.FavoritesPlaylist;
        }

        if (_ytPlaylistsById.TryGetValue(playlistId, out var cachedPl))
        {
            if (string.Equals(playlistId, "yt_pl_liked", StringComparison.Ordinal))
            {
                var excluded = new HashSet<string>(Options.ExcludedLikedSongIds, StringComparer.Ordinal);
                var filteredTracks = cachedPl.Tracks.Where(t => !excluded.Contains(t.Id)).ToList();
                ApplyPersistedStates(filteredTracks);
                var refreshed = BuildYouTubeLikedPlaylist(filteredTracks, cachedPl.NextPageToken);
                _ytPlaylistsById[playlistId] = refreshed;
                return refreshed;
            }

            if (cachedPl.Tracks.Count == 0 && _youTubeApi is not null && playlistId.StartsWith("yt_pl_", StringComparison.Ordinal))
            {
                try
                {
                    var page = await _youTubeApi.GetPlaylistTracksPageAsync(playlistId, pageToken: null, 50, cancellationToken).ConfigureAwait(false);
                    ApplyPersistedStates(page.Items);
                    var hydrated = new Playlist
                    {
                        Id = cachedPl.Id,
                        Name = cachedPl.Name,
                        CuratorName = cachedPl.CuratorName,
                        Description = cachedPl.Description,
                        ArtworkUrl = cachedPl.ArtworkUrl,
                        AccentHex = cachedPl.AccentHex,
                        IsLibraryPlaylist = cachedPl.IsLibraryPlaylist,
                        Origin = cachedPl.Origin,
                        CanDelete = cachedPl.CanDelete,
                        CanEditTracks = cachedPl.CanEditTracks,
                        TrackCount = Math.Max(cachedPl.TrackCount, page.Items.Count),
                        NextPageToken = page.NextPageToken ?? string.Empty,
                        Tracks = page.Items
                    };
                    _ytPlaylistsById[playlistId] = hydrated;
                    return hydrated;
                }
                catch
                {
                    return cachedPl;
                }
            }

            ApplyPersistedStates(cachedPl.Tracks);
            return cachedPl;
        }

        return await _previewFallback.GetPlaylistAsync(playlistId, cancellationToken).ConfigureAwait(false);
    }

    public async Task<Playlist?> LoadMorePlaylistTracksAsync(string playlistId, CancellationToken cancellationToken = default)
    {
        if (!_ytPlaylistsById.TryGetValue(playlistId, out var existing) ||
            !existing.HasMoreTracks ||
            _youTubeApi is null)
        {
            return await GetPlaylistAsync(playlistId, cancellationToken).ConfigureAwait(false);
        }

        if (string.Equals(playlistId, "yt_pl_liked", StringComparison.Ordinal))
        {
            var nextPage = await _youTubeApi.GetLikedMusicPageAsync(existing.NextPageToken, 25, cancellationToken).ConfigureAwait(false);
            var newlyFiltered = ProcessYouTubeLikedTracks(nextPage.Items);
            var merged = existing.Tracks.ToList();
            var seen = new HashSet<string>(merged.Select(t => t.Id), StringComparer.Ordinal);
            foreach (var song in newlyFiltered)
            {
                if (seen.Add(song.Id))
                {
                    merged.Add(song);
                }
            }

            var updatedLiked = BuildYouTubeLikedPlaylist(merged, nextPage.NextPageToken);
            _ytPlaylistsById[playlistId] = updatedLiked;
            CatalogChanged?.Invoke(this, EventArgs.Empty);
            return updatedLiked;
        }

        var nextPlPage = await _youTubeApi.GetPlaylistTracksPageAsync(playlistId, existing.NextPageToken, 50, cancellationToken)
            .ConfigureAwait(false);
        ApplyPersistedStates(nextPlPage.Items);

        var mergedTracks = existing.Tracks.ToList();
        var existingIds = new HashSet<string>(mergedTracks.Select(t => t.Id), StringComparer.Ordinal);
        foreach (var song in nextPlPage.Items)
        {
            if (existingIds.Add(song.Id))
            {
                mergedTracks.Add(song);
            }
        }

        var updatedPl = new Playlist
        {
            Id = existing.Id,
            Name = existing.Name,
            CuratorName = existing.CuratorName,
            Description = existing.Description,
            ArtworkUrl = existing.ArtworkUrl,
            AccentHex = existing.AccentHex,
            IsLibraryPlaylist = existing.IsLibraryPlaylist,
            Origin = existing.Origin,
            CanDelete = existing.CanDelete,
            CanEditTracks = existing.CanEditTracks,
            TrackCount = Math.Max(existing.TrackCount, mergedTracks.Count),
            NextPageToken = nextPlPage.NextPageToken ?? string.Empty,
            Tracks = mergedTracks
        };
        _ytPlaylistsById[playlistId] = updatedPl;
        return updatedPl;
    }

    public async Task ToggleAlbumLibraryStateAsync(string albumId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(albumId))
        {
            return;
        }

        if (_localLibrary.Albums.Any(a => string.Equals(a.Id, albumId, StringComparison.Ordinal)))
        {
            throw new InvalidOperationException("本地文件夹专辑由曲库自动管理，如需移除请删除本地曲目或在设置中移除对应文件夹。");
        }

        var savedIdx = Options.SavedAlbums.FindIndex(a => string.Equals(a.Id, albumId, StringComparison.Ordinal));
        if (savedIdx >= 0)
        {
            Options.SavedAlbums.RemoveAt(savedIdx);
            if (_ytAlbumsById.TryGetValue(albumId, out var existingSavedYt))
            {
                existingSavedYt.IsInLibrary = false;
            }

            await SaveOptionsAsync(cancellationToken).ConfigureAwait(false);
            CatalogChanged?.Invoke(this, EventArgs.Empty);
            return;
        }

        if (_ytAlbumsById.TryGetValue(albumId, out var ytAlbum))
        {
            Options.SavedAlbums.Insert(0, new SavedAlbumRecord
            {
                Id = ytAlbum.Id,
                Title = ytAlbum.Title,
                ArtistId = ytAlbum.ArtistId,
                ArtistName = ytAlbum.ArtistName,
                ReleaseYear = ytAlbum.ReleaseYear,
                Genre = ytAlbum.Genre,
                ArtworkUrl = ytAlbum.ArtworkUrl,
                AccentHex = ytAlbum.AccentHex,
                EditorialNotes = ytAlbum.EditorialNotes,
                SavedUtc = DateTime.UtcNow,
                Tracks = ytAlbum.Tracks.Select(t => t.ToSavedMetadata()).ToList()
            });
            ytAlbum.IsInLibrary = true;
            await SaveOptionsAsync(cancellationToken).ConfigureAwait(false);
            CatalogChanged?.Invoke(this, EventArgs.Empty);
            return;
        }

        await _previewFallback.ToggleAlbumLibraryStateAsync(albumId, cancellationToken).ConfigureAwait(false);
        CatalogChanged?.Invoke(this, EventArgs.Empty);
    }

    public async Task ToggleSongLoveStateAsync(string songId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(songId))
        {
            return;
        }

        _knownSongsById.TryGetValue(songId, out var knownSong);
        await ToggleSongLoveCoreAsync(songId, knownSong, cancellationToken).ConfigureAwait(false);
    }

    public async Task ToggleSongLoveStateAsync(Song song, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(song.Id))
        {
            return;
        }

        _knownSongsById[song.Id] = song;
        await ToggleSongLoveCoreAsync(song.Id, song, cancellationToken).ConfigureAwait(false);
    }

    public Task<IReadOnlyList<Playlist>> GetEditablePlaylistsAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<Playlist>>(Options.CustomPlaylists.Select(MaterializeCustomPlaylist).ToList());

    public async Task<Playlist> CreatePlaylistAsync(
        string name,
        string? description = null,
        IEnumerable<Song>? initialTracks = null,
        CancellationToken cancellationToken = default)
    {
        var cleanName = string.IsNullOrWhiteSpace(name) ? "未命名播放清单" : name.Trim();
        var tracks = (initialTracks ?? Array.Empty<Song>())
            .GroupBy(s => s.Id, StringComparer.Ordinal)
            .Select(g => g.First().ToSavedMetadata())
            .ToList();

        var record = new CustomPlaylistRecord
        {
            Id = $"custom_pl_{Guid.NewGuid():N}"[..20],
            Name = cleanName,
            Description = description?.Trim() ?? string.Empty,
            AccentHex = "#FA243C",
            CreatedUtc = DateTime.UtcNow,
            Tracks = tracks
        };

        Options.CustomPlaylists.Insert(0, record);
        await SaveOptionsAsync(cancellationToken).ConfigureAwait(false);
        CatalogChanged?.Invoke(this, EventArgs.Empty);
        return MaterializeCustomPlaylist(record);
    }

    public async Task AddSongToPlaylistAsync(string playlistId, Song song, CancellationToken cancellationToken = default)
    {
        var record = Options.CustomPlaylists.FirstOrDefault(p => string.Equals(p.Id, playlistId, StringComparison.Ordinal));
        if (record is null || string.IsNullOrWhiteSpace(song.Id))
        {
            return;
        }

        if (!record.Tracks.Any(t => string.Equals(t.Id, song.Id, StringComparison.Ordinal)))
        {
            record.Tracks.Add(song.ToSavedMetadata());
            await SaveOptionsAsync(cancellationToken).ConfigureAwait(false);
            CatalogChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public async Task AddAlbumToPlaylistAsync(string playlistId, Album album, CancellationToken cancellationToken = default)
    {
        var record = Options.CustomPlaylists.FirstOrDefault(p => string.Equals(p.Id, playlistId, StringComparison.Ordinal));
        if (record is null || album.Tracks.Count == 0)
        {
            return;
        }

        var existingIds = new HashSet<string>(record.Tracks.Select(t => t.Id), StringComparer.Ordinal);
        var added = 0;
        foreach (var song in album.Tracks)
        {
            if (!string.IsNullOrWhiteSpace(song.Id) && existingIds.Add(song.Id))
            {
                record.Tracks.Add(song.ToSavedMetadata());
                added++;
            }
        }

        if (added > 0)
        {
            await SaveOptionsAsync(cancellationToken).ConfigureAwait(false);
            CatalogChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public async Task RenamePlaylistAsync(
        string playlistId,
        string newName,
        string? newDescription = null,
        CancellationToken cancellationToken = default)
    {
        var trimmedName = newName?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(playlistId) || string.IsNullOrWhiteSpace(trimmedName))
        {
            return;
        }

        var record = Options.CustomPlaylists.FirstOrDefault(p => string.Equals(p.Id, playlistId, StringComparison.Ordinal));
        if (record is null)
        {
            return;
        }

        record.Name = trimmedName;
        if (newDescription is not null)
        {
            record.Description = newDescription.Trim();
        }

        var pinUpdated = false;
        foreach (var pin in Options.PinnedItems)
        {
            if (pin.TargetSection == AppSection.PlaylistDetail &&
                string.Equals(pin.TargetId, playlistId, StringComparison.Ordinal) &&
                !string.Equals(pin.Title, trimmedName, StringComparison.Ordinal))
            {
                pin.Title = trimmedName;
                pinUpdated = true;
            }
        }

        await SaveOptionsAsync(cancellationToken).ConfigureAwait(false);
        if (pinUpdated)
        {
            PinnedItemsChanged?.Invoke(this, EventArgs.Empty);
        }

        CatalogChanged?.Invoke(this, EventArgs.Empty);
    }

    public async Task MoveSongInPlaylistAsync(string playlistId, string songId, int delta, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(playlistId) || string.IsNullOrWhiteSpace(songId) || delta == 0)
        {
            return;
        }

        var record = Options.CustomPlaylists.FirstOrDefault(p => string.Equals(p.Id, playlistId, StringComparison.Ordinal));
        if (record is null)
        {
            return;
        }

        var index = record.Tracks.FindIndex(t => string.Equals(t.Id, songId, StringComparison.Ordinal));
        var nextIndex = index + delta;
        if (index < 0 || nextIndex < 0 || nextIndex >= record.Tracks.Count || nextIndex == index)
        {
            return;
        }

        var item = record.Tracks[index];
        record.Tracks.RemoveAt(index);
        record.Tracks.Insert(nextIndex, item);
        await SaveOptionsAsync(cancellationToken).ConfigureAwait(false);
        CatalogChanged?.Invoke(this, EventArgs.Empty);
    }

    public async Task RemoveSongFromPlaylistAsync(string playlistId, string songId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(playlistId) || string.IsNullOrWhiteSpace(songId))
        {
            return;
        }

        var record = Options.CustomPlaylists.FirstOrDefault(p => string.Equals(p.Id, playlistId, StringComparison.Ordinal));
        if (record is not null)
        {
            if (record.Tracks.RemoveAll(t => string.Equals(t.Id, songId, StringComparison.Ordinal)) > 0)
            {
                await SaveOptionsAsync(cancellationToken).ConfigureAwait(false);
                CatalogChanged?.Invoke(this, EventArgs.Empty);
            }

            return;
        }

        if (string.Equals(playlistId, "local_pl_fav", StringComparison.Ordinal) ||
            string.Equals(playlistId, "yt_pl_liked", StringComparison.Ordinal))
        {
            await ToggleSongLoveStateAsync(songId, cancellationToken).ConfigureAwait(false);
            return;
        }

        if (string.Equals(playlistId, "local_pl_all", StringComparison.Ordinal))
        {
            await RemoveLocalTrackAsync(songId, deleteFileToRecycleBin: false, cancellationToken).ConfigureAwait(false);
        }
    }

    public async Task DeletePlaylistAsync(string playlistId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(playlistId))
        {
            return;
        }

        var pinRemoved = EnsurePinnedListMaterialized()
            .RemoveAll(p => string.Equals(p.TargetId, playlistId, StringComparison.Ordinal) &&
                            p.TargetSection == AppSection.PlaylistDetail) > 0;

        var customRemoved = Options.CustomPlaylists.RemoveAll(p => string.Equals(p.Id, playlistId, StringComparison.Ordinal)) > 0;
        if (customRemoved)
        {
            await SaveOptionsAsync(cancellationToken).ConfigureAwait(false);
            if (pinRemoved)
            {
                PinnedItemsChanged?.Invoke(this, EventArgs.Empty);
            }
            CatalogChanged?.Invoke(this, EventArgs.Empty);
            return;
        }

        if (!Options.HiddenPlaylistIds.Contains(playlistId, StringComparer.Ordinal))
        {
            Options.HiddenPlaylistIds.Add(playlistId);
            await SaveOptionsAsync(cancellationToken).ConfigureAwait(false);
            if (pinRemoved)
            {
                PinnedItemsChanged?.Invoke(this, EventArgs.Empty);
            }
            CatalogChanged?.Invoke(this, EventArgs.Empty);
        }
        else if (pinRemoved)
        {
            await SaveOptionsAsync(cancellationToken).ConfigureAwait(false);
            PinnedItemsChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public async Task RestoreHiddenPlaylistsAsync(CancellationToken cancellationToken = default)
    {
        if (Options.HiddenPlaylistIds.Count == 0)
        {
            return;
        }

        Options.HiddenPlaylistIds.Clear();
        await SaveOptionsAsync(cancellationToken).ConfigureAwait(false);
        CatalogChanged?.Invoke(this, EventArgs.Empty);
    }

    public async Task RemoveLocalTrackAsync(
        string songId,
        bool deleteFileToRecycleBin = false,
        CancellationToken cancellationToken = default)
    {
        await _localLibrary.RemoveTrackAsync(songId, deleteFileToRecycleBin, cancellationToken).ConfigureAwait(false);

        var cleanedCustom = false;
        foreach (var rec in Options.CustomPlaylists)
        {
            if (rec.Tracks.RemoveAll(t => string.Equals(t.Id, songId, StringComparison.Ordinal)) > 0)
            {
                cleanedCustom = true;
            }
        }

        var deadPinRemoved = PruneDeadLocalPins();
        if (cleanedCustom || deadPinRemoved)
        {
            await SaveOptionsAsync(cancellationToken).ConfigureAwait(false);
        }

        if (deadPinRemoved)
        {
            PinnedItemsChanged?.Invoke(this, EventArgs.Empty);
        }

        CatalogChanged?.Invoke(this, EventArgs.Empty);
    }

    private bool PruneDeadLocalPins()
    {
        if (Options.PinnedItems.Count == 0)
        {
            return false;
        }

        var localAlbumIds = _localLibrary.Albums.Select(a => a.Id).ToHashSet(StringComparer.Ordinal);
        var localArtistIds = _localLibrary.Artists.Select(a => a.Id).ToHashSet(StringComparer.Ordinal);

        return Options.PinnedItems.RemoveAll(pin =>
            (pin.TargetId.StartsWith("local_alb_", StringComparison.Ordinal) && !localAlbumIds.Contains(pin.TargetId)) ||
            (pin.TargetId.StartsWith("local_art_", StringComparison.Ordinal) && !localArtistIds.Contains(pin.TargetId)) ||
            (string.Equals(pin.TargetId, "local_pl_all", StringComparison.Ordinal) && _localLibrary.Songs.Count == 0) ||
            (string.Equals(pin.TargetId, "local_pl_fav", StringComparison.Ordinal) && _localLibrary.FavoritesPlaylist.Tracks.Count == 0)) > 0;
    }

    public IReadOnlyList<PinnedSidebarItem> GetPinnedItems() =>
        GetEffectivePinnedRecords()
            .Select(r => new PinnedSidebarItem
            {
                TargetId = r.TargetId,
                Title = r.Title,
                AccentHex = string.IsNullOrWhiteSpace(r.AccentHex) ? "#FA243C" : r.AccentHex,
                ArtworkUrl = r.ArtworkUrl,
                TargetSection = r.TargetSection
            })
            .ToList();

    public bool IsPinned(string targetId, AppSection targetSection) =>
        GetEffectivePinnedRecords().Any(p =>
            string.Equals(p.TargetId, targetId, StringComparison.Ordinal) &&
            p.TargetSection == targetSection);

    public async Task TogglePinAsync(PinnedSidebarItem item, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(item.TargetId))
        {
            return;
        }

        var list = EnsurePinnedListMaterialized();
        var existingIdx = list.FindIndex(p =>
            string.Equals(p.TargetId, item.TargetId, StringComparison.Ordinal) &&
            p.TargetSection == item.TargetSection);

        if (existingIdx >= 0)
        {
            list.RemoveAt(existingIdx);
        }
        else
        {
            list.Add(new PinnedItemRecord
            {
                TargetId = item.TargetId,
                Title = item.Title,
                AccentHex = string.IsNullOrWhiteSpace(item.AccentHex) ? "#FA243C" : item.AccentHex,
                ArtworkUrl = item.ArtworkUrl,
                TargetSection = item.TargetSection
            });
        }

        Options.HasCustomizedPins = true;
        await SaveOptionsAsync(cancellationToken).ConfigureAwait(false);
        PinnedItemsChanged?.Invoke(this, EventArgs.Empty);
    }

    public async Task RemovePinnedItemAsync(PinnedSidebarItem item, CancellationToken cancellationToken = default)
    {
        var list = EnsurePinnedListMaterialized();
        var removed = list.RemoveAll(p =>
            string.Equals(p.TargetId, item.TargetId, StringComparison.Ordinal) &&
            p.TargetSection == item.TargetSection);

        Options.HasCustomizedPins = true;
        if (removed > 0)
        {
            await SaveOptionsAsync(cancellationToken).ConfigureAwait(false);
            PinnedItemsChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public async Task MovePinnedItemAsync(PinnedSidebarItem item, int delta, CancellationToken cancellationToken = default)
    {
        if (delta == 0)
        {
            return;
        }

        var list = EnsurePinnedListMaterialized();
        var idx = list.FindIndex(p =>
            string.Equals(p.TargetId, item.TargetId, StringComparison.Ordinal) &&
            p.TargetSection == item.TargetSection);
        var nextIdx = idx + delta;
        if (idx < 0 || nextIdx < 0 || nextIdx >= list.Count || nextIdx == idx)
        {
            return;
        }

        var record = list[idx];
        list.RemoveAt(idx);
        list.Insert(nextIdx, record);
        Options.HasCustomizedPins = true;
        await SaveOptionsAsync(cancellationToken).ConfigureAwait(false);
        PinnedItemsChanged?.Invoke(this, EventArgs.Empty);
    }

    public async Task ClearPinnedItemsAsync(CancellationToken cancellationToken = default)
    {
        var list = EnsurePinnedListMaterialized();
        Options.HasCustomizedPins = true;
        list.Clear();
        await SaveOptionsAsync(cancellationToken).ConfigureAwait(false);
        PinnedItemsChanged?.Invoke(this, EventArgs.Empty);
    }

    private IEnumerable<PinnedItemRecord> GetEffectivePinnedRecords() =>
        !Options.HasCustomizedPins && Options.PinnedItems.Count == 0
            ? DefaultPinnedRecords
            : Options.PinnedItems;

    private List<PinnedItemRecord> EnsurePinnedListMaterialized()
    {
        if (!Options.HasCustomizedPins && Options.PinnedItems.Count == 0)
        {
            Options.PinnedItems.AddRange(DefaultPinnedRecords.Select(r => new PinnedItemRecord
            {
                TargetId = r.TargetId,
                Title = r.Title,
                AccentHex = r.AccentHex,
                ArtworkUrl = r.ArtworkUrl,
                TargetSection = r.TargetSection
            }));
            Options.HasCustomizedPins = true;
        }

        return Options.PinnedItems;
    }

    private async Task ToggleSongLoveCoreAsync(string songId, Song? providedSong, CancellationToken cancellationToken)
    {
        var localMatch = _localLibrary.Songs.FirstOrDefault(s => string.Equals(s.Id, songId, StringComparison.Ordinal));
        if (localMatch is not null)
        {
            await _localLibrary.ToggleLoveAsync(songId, cancellationToken).ConfigureAwait(false);
            var isNowLoved = localMatch.IsLoved;
            if (providedSong is not null)
            {
                providedSong.IsLoved = isNowLoved;
            }

            PropagateLovedState(songId, isNowLoved);
            SongLoveChanged?.Invoke(this, (songId, isNowLoved));
            CatalogChanged?.Invoke(this, EventArgs.Empty);
            return;
        }

        var previewMatch = _previewFallback.FindSongById(songId);
        if (previewMatch is not null && IsPreviewMode)
        {
            await _previewFallback.ToggleSongLoveStateAsync(songId, cancellationToken).ConfigureAwait(false);
            var previewLoved = previewMatch.IsLoved;
            if (providedSong is not null)
            {
                providedSong.IsLoved = previewLoved;
            }

            PropagateLovedState(songId, previewLoved);
            SongLoveChanged?.Invoke(this, (songId, previewLoved));
            CatalogChanged?.Invoke(this, EventArgs.Empty);
            return;
        }

        var target = providedSong ?? (_knownSongsById.TryGetValue(songId, out var cachedSong) ? cachedSong : null);
        var wasLoved = target?.IsLoved ?? IsTrackLovedInStore(songId);
        var nowLoved = !wasLoved;

        if (nowLoved)
        {
            if (!Options.LovedSongIds.Contains(songId, StringComparer.Ordinal))
            {
                Options.LovedSongIds.Add(songId);
            }

            Options.ExcludedLikedSongIds.RemoveAll(id => string.Equals(id, songId, StringComparison.Ordinal));

            if (target is not null && !target.IsLocalFile)
            {
                UpsertLovedTrack(target.ToSavedMetadata());
            }
        }
        else
        {
            Options.LovedSongIds.RemoveAll(id => string.Equals(id, songId, StringComparison.Ordinal));
            Options.LovedTracks.RemoveAll(t => string.Equals(t.Id, songId, StringComparison.Ordinal));

            if (_ytLikedSongIds.ContainsKey(songId) &&
                !Options.ExcludedLikedSongIds.Contains(songId, StringComparer.Ordinal))
            {
                Options.ExcludedLikedSongIds.Add(songId);
            }
        }

        if (target is not null)
        {
            target.IsLoved = nowLoved;
        }

        PropagateLovedState(songId, nowLoved);
        await SaveOptionsAsync(cancellationToken).ConfigureAwait(false);
        SongLoveChanged?.Invoke(this, (songId, nowLoved));
        CatalogChanged?.Invoke(this, EventArgs.Empty);
    }

    private void UpsertLovedTrack(SavedTrackMetadata metadata)
    {
        var idx = Options.LovedTracks.FindIndex(t => string.Equals(t.Id, metadata.Id, StringComparison.Ordinal));
        if (idx >= 0)
        {
            Options.LovedTracks[idx] = metadata;
        }
        else
        {
            Options.LovedTracks.Insert(0, metadata);
        }
    }

    private bool IsTrackLovedInStore(string songId)
    {
        if (Options.LovedSongIds.Contains(songId, StringComparer.Ordinal))
        {
            return true;
        }

        return _ytLikedSongIds.ContainsKey(songId) &&
               !Options.ExcludedLikedSongIds.Contains(songId, StringComparer.Ordinal);
    }

    private void ApplyPersistedStates(IEnumerable<Song> songs)
    {
        var lovedIds = new HashSet<string>(Options.LovedSongIds, StringComparer.Ordinal);
        var excludedLikedIds = new HashSet<string>(Options.ExcludedLikedSongIds, StringComparer.Ordinal);

        foreach (var song in songs)
        {
            if (string.IsNullOrWhiteSpace(song.Id))
            {
                continue;
            }

            if (!song.IsLocalFile && !song.Id.StartsWith("s_", StringComparison.Ordinal))
            {
                if (lovedIds.Contains(song.Id))
                {
                    song.IsLoved = true;
                }
                else if (_ytLikedSongIds.ContainsKey(song.Id) && !excludedLikedIds.Contains(song.Id))
                {
                    song.IsLoved = true;
                }
                else
                {
                    song.IsLoved = false;
                }
            }

            _knownSongsById[song.Id] = song;
        }
    }

    private void PropagateLovedState(string songId, bool isLoved)
    {
        if (_knownSongsById.TryGetValue(songId, out var known))
        {
            known.IsLoved = isLoved;
        }

        foreach (var alb in _ytAlbumsById.Values)
        {
            foreach (var track in alb.Tracks)
            {
                if (string.Equals(track.Id, songId, StringComparison.Ordinal))
                {
                    track.IsLoved = isLoved;
                }
            }
        }

        foreach (var art in _ytArtistsById.Values)
        {
            foreach (var track in art.TopSongs)
            {
                if (string.Equals(track.Id, songId, StringComparison.Ordinal))
                {
                    track.IsLoved = isLoved;
                }
            }
        }

        foreach (var pl in _ytPlaylistsById.Values)
        {
            foreach (var track in pl.Tracks)
            {
                if (string.Equals(track.Id, songId, StringComparison.Ordinal))
                {
                    track.IsLoved = isLoved;
                }
            }
        }

        if (_ytPlaylistsById.TryGetValue("yt_pl_liked", out var likedPl))
        {
            if (!isLoved)
            {
                var remaining = likedPl.Tracks
                    .Where(t => !string.Equals(t.Id, songId, StringComparison.Ordinal))
                    .ToList();
                _ytPlaylistsById["yt_pl_liked"] = BuildYouTubeLikedPlaylist(remaining, likedPl.NextPageToken);
            }
            else if (_ytLikedSongsById.TryGetValue(songId, out var restoredTrack) &&
                     !likedPl.Tracks.Any(t => string.Equals(t.Id, songId, StringComparison.Ordinal)))
            {
                restoredTrack.IsLoved = true;
                var restoredList = new List<Song>(likedPl.Tracks.Count + 1) { restoredTrack };
                restoredList.AddRange(likedPl.Tracks);
                _ytPlaylistsById["yt_pl_liked"] = BuildYouTubeLikedPlaylist(restoredList, likedPl.NextPageToken);
            }
        }
    }

    private List<Song> ProcessYouTubeLikedTracks(IReadOnlyList<Song> rawLiked)
    {
        var excluded = new HashSet<string>(Options.ExcludedLikedSongIds, StringComparer.Ordinal);
        var filtered = new List<Song>(rawLiked.Count);

        foreach (var song in rawLiked)
        {
            _ytLikedSongIds[song.Id] = 1;
            _ytLikedSongsById[song.Id] = song;
            if (excluded.Contains(song.Id))
            {
                continue;
            }

            song.IsLoved = true;
            _knownSongsById[song.Id] = song;
            filtered.Add(song);
        }

        return filtered;
    }

    private Playlist BuildYouTubeLikedPlaylist(IReadOnlyList<Song> tracks, string? nextPageToken = null) => new()
    {
        Id = "yt_pl_liked",
        Name = "YouTube 顶过的音乐",
        CuratorName = _youTubeAuth?.CurrentUser?.DisplayName ?? "YouTube",
        Description = "已过滤仅保留 YouTube 音乐分类 (Music) 的点赞曲目，可点击红心移除。",
        ArtworkUrl = tracks.Count > 0 ? tracks[0].ArtworkUrl : string.Empty,
        AccentHex = "#FA243C",
        IsLibraryPlaylist = true,
        Origin = PlaylistOrigin.YouTubeLiked,
        CanDelete = true,
        CanEditTracks = true,
        TrackCount = tracks.Count,
        NextPageToken = nextPageToken ?? string.Empty,
        Tracks = tracks
    };

    private bool IsAlbumSaved(string albumId) =>
        Options.SavedAlbums.Any(a => string.Equals(a.Id, albumId, StringComparison.Ordinal));

    private Album MaterializeSavedAlbum(SavedAlbumRecord rec)
    {
        var tracks = new List<Song>(rec.Tracks.Count);
        foreach (var saved in rec.Tracks)
        {
            var localMatch = _localLibrary.Songs.FirstOrDefault(s => string.Equals(s.Id, saved.Id, StringComparison.Ordinal));
            tracks.Add(localMatch ?? (_knownSongsById.TryGetValue(saved.Id, out var known)
                ? known
                : Song.FromSavedMetadata(saved, isLoved: IsTrackLovedInStore(saved.Id))));
        }

        ApplyPersistedStates(tracks);
        return new Album
        {
            Id = rec.Id,
            Title = rec.Title,
            ArtistId = rec.ArtistId,
            ArtistName = rec.ArtistName,
            ReleaseYear = string.IsNullOrWhiteSpace(rec.ReleaseYear) ? "已加入资料库" : rec.ReleaseYear,
            Genre = rec.Genre,
            TrackCount = tracks.Count,
            ArtworkUrl = rec.ArtworkUrl,
            AccentHex = string.IsNullOrWhiteSpace(rec.AccentHex) ? "#FA243C" : rec.AccentHex,
            EditorialNotes = rec.EditorialNotes,
            IsInLibrary = true,
            Tracks = tracks
        };
    }

    private Playlist MaterializeCustomPlaylist(CustomPlaylistRecord rec)
    {
        var liveTracks = new List<Song>(rec.Tracks.Count);
        foreach (var saved in rec.Tracks)
        {
            var localMatch = _localLibrary.Songs.FirstOrDefault(s => string.Equals(s.Id, saved.Id, StringComparison.Ordinal));
            if (localMatch is not null)
            {
                liveTracks.Add(localMatch);
            }
            else if (_knownSongsById.TryGetValue(saved.Id, out var known))
            {
                known.IsLoved = IsTrackLovedInStore(known.Id) || known.IsLoved;
                liveTracks.Add(known);
            }
            else
            {
                liveTracks.Add(Song.FromSavedMetadata(saved, isLoved: IsTrackLovedInStore(saved.Id)));
            }
        }

        ApplyPersistedStates(liveTracks);
        var cover = liveTracks.Select(t => t.ArtworkUrl).FirstOrDefault(u => !string.IsNullOrWhiteSpace(u)) ?? string.Empty;

        return new Playlist
        {
            Id = rec.Id,
            Name = rec.Name,
            CuratorName = "自建播放清单",
            Description = string.IsNullOrWhiteSpace(rec.Description)
                ? $"本地保存的个人歌单 · 共 {liveTracks.Count} 首曲目。"
                : rec.Description,
            ArtworkUrl = cover,
            AccentHex = string.IsNullOrWhiteSpace(rec.AccentHex) ? "#FA243C" : rec.AccentHex,
            IsLibraryPlaylist = true,
            Origin = PlaylistOrigin.UserCustom,
            CanDelete = true,
            CanEditTracks = true,
            TrackCount = liveTracks.Count,
            Tracks = liveTracks
        };
    }

    private Task SaveOptionsAsync(CancellationToken cancellationToken) =>
        _settingsService is not null
            ? _settingsService.SaveAsync(cancellationToken)
            : Task.CompletedTask;

    private async Task<IReadOnlyList<Song>> SafeFetchPopularChartAsync(
        int maxResults,
        string? regionCode,
        CancellationToken cancellationToken)
    {
        if (_youTubeApi is null)
        {
            return Array.Empty<Song>();
        }

        try
        {
            return await _youTubeApi.GetPopularMusicChartsAsync(maxResults, regionCode, forceRefresh: false, cancellationToken)
                .ConfigureAwait(false);
        }
        catch
        {
            return Array.Empty<Song>();
        }
    }

    private void BuildAndRegisterYouTubeArtists(List<Song> tracks, List<Artist> target)
    {
        var grouped = tracks
            .Where(s => !string.IsNullOrWhiteSpace(s.ArtistId) && !string.IsNullOrWhiteSpace(s.ArtistName))
            .GroupBy(s => s.ArtistId, StringComparer.Ordinal);

        foreach (var g in grouped)
        {
            var topSongs = g.ToList();
            var artistAlbums = topSongs.Select(WrapYouTubeTrackAsAlbum).ToList();
            var first = topSongs[0];
            var artist = new Artist
            {
                Id = first.ArtistId,
                Name = first.ArtistName,
                Genre = "YouTube Music",
                ArtworkUrl = first.ArtworkUrl,
                AccentHex = "#FA243C",
                Bio = $"来自 YouTube 官方频道「{first.ArtistName}」的在线推荐曲目。",
                TopSongs = topSongs,
                Albums = artistAlbums,
                SinglesAndEps = Array.Empty<Album>(),
                RelatedArtists = Array.Empty<Artist>()
            };
            _ytArtistsById[artist.Id] = artist;
            if (!target.Any(existing => existing.Id == artist.Id))
            {
                target.Add(artist);
            }
        }
    }

    private Album WrapYouTubeTrackAsAlbum(Song track) =>
        new()
        {
            Id = $"yt_alb_{track.YouTubeVideoId}",
            Title = track.Title,
            ArtistId = track.ArtistId,
            ArtistName = track.ArtistName,
            ReleaseYear = "YouTube Music",
            Genre = "Online Stream",
            TrackCount = 1,
            ArtworkUrl = track.ArtworkUrl,
            AccentHex = "#FA243C",
            EditorialNotes = "来自 YouTube 官方频道音轨，点击即可通过 WebView2 嵌入式播放器播放。",
            IsInLibrary = IsAlbumSaved($"yt_alb_{track.YouTubeVideoId}"),
            Tracks = [track]
        };

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _localLibrary.LibraryUpdated -= OnLocalLibraryUpdated;
        if (_youTubeAuth is not null)
        {
            _youTubeAuth.AuthStateChanged -= OnYouTubeAuthStateChanged;
        }
    }
}
