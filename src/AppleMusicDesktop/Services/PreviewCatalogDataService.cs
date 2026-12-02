using AppleMusicDesktop.Models;
using AppleMusicDesktop.Services.Interfaces;

namespace AppleMusicDesktop.Services;

/// <summary>
/// Minimal structural UI preview provider used in Phase 2 prior to connecting live Apple Music APIs in Phase 3-5.
/// Keeps sample items concise and strictly isolated behind ICatalogDataService.
/// </summary>
public sealed class PreviewCatalogDataService : ICatalogDataService
{
    private readonly List<Album> _albums;
    private readonly List<Artist> _artists;
    private readonly List<Playlist> _playlists;
    private readonly List<BrowseGenre> _genres;
    private readonly List<Song> _allSongs;
    private readonly List<PinnedSidebarItem> _pinnedItems =
    [
        new() { TargetId = "alb_1", Title = "Midnight Horizons", AccentHex = "#FA243C", TargetSection = AppSection.AlbumDetail },
        new() { TargetId = "pl_1", Title = "Late Night Focus", AccentHex = "#5E5CE6", TargetSection = AppSection.PlaylistDetail },
        new() { TargetId = "alb_3", Title = "Velvet Frequency", AccentHex = "#9B51E0", TargetSection = AppSection.AlbumDetail }
    ];

    public bool IsPreviewMode => true;
    public bool HasHiddenPlaylists => false;

    public event EventHandler? CatalogChanged;
    public event EventHandler<(string SongId, bool IsLoved)>? SongLoveChanged;
    public event EventHandler? PinnedItemsChanged;

    public PreviewCatalogDataService()
    {
        _albums = BuildStructuralAlbums();
        _allSongs = _albums.SelectMany(a => a.Tracks).ToList();
        _artists = BuildStructuralArtists(_albums);
        _playlists = BuildStructuralPlaylists(_allSongs);
        _genres = BuildStructuralGenres();
    }

    public Task<HomeFeedData> GetHomeFeedAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(new HomeFeedData(
            RecentlyPlayed: _albums,
            RecommendedPlaylists: _playlists,
            NewReleasesForYou: _albums.AsEnumerable().Reverse().ToList(),
            HeavyRotationArtists: _artists,
            RecommendedSongs: _allSongs.Take(9).ToList()));

    public Task RefreshRecommendationsAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task<BrowseFeedData> GetBrowseFeedAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(new BrowseFeedData(
            FeaturedPlaylists: _playlists,
            NewReleases: _albums,
            TopCharts: _allSongs.Take(8).ToList(),
            Genres: _genres));

    public Task<SearchResultsData> SearchAsync(string query, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return Task.FromResult(new SearchResultsData(
                Array.Empty<Song>(), Array.Empty<Album>(), Array.Empty<Artist>(), Array.Empty<Playlist>()));
        }

        var term = query.Trim();
        return Task.FromResult(new SearchResultsData(
            Songs: _allSongs.Where(s =>
                s.Title.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                s.ArtistName.Contains(term, StringComparison.OrdinalIgnoreCase)).ToList(),
            Albums: _albums.Where(a =>
                a.Title.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                a.ArtistName.Contains(term, StringComparison.OrdinalIgnoreCase)).ToList(),
            Artists: _artists.Where(a =>
                a.Name.Contains(term, StringComparison.OrdinalIgnoreCase)).ToList(),
            Playlists: _playlists.Where(p =>
                p.Name.Contains(term, StringComparison.OrdinalIgnoreCase)).ToList()));
    }

    public Task<LibrarySnapshotData> GetLibraryAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(new LibrarySnapshotData(
            RecentlyAddedAlbums: _albums.Where(a => a.IsInLibrary).ToList(),
            Artists: _artists,
            Albums: _albums.Where(a => a.IsInLibrary).ToList(),
            Songs: _allSongs.Where(s => s.IsInLibrary).ToList(),
            Playlists: _playlists.Where(p => p.IsLibraryPlaylist).ToList()));

    public Task<Album?> GetAlbumAsync(string albumId, CancellationToken cancellationToken = default) =>
        Task.FromResult(_albums.FirstOrDefault(a => a.Id == albumId));

    public Task<Artist?> GetArtistAsync(string artistId, CancellationToken cancellationToken = default) =>
        Task.FromResult(_artists.FirstOrDefault(a => a.Id == artistId));

    public Task<Playlist?> GetPlaylistAsync(string playlistId, CancellationToken cancellationToken = default) =>
        Task.FromResult(_playlists.FirstOrDefault(p => p.Id == playlistId));

    public Task ToggleAlbumLibraryStateAsync(string albumId, CancellationToken cancellationToken = default)
    {
        var album = _albums.FirstOrDefault(a => a.Id == albumId);
        if (album is not null)
        {
            album.IsInLibrary = !album.IsInLibrary;
        }
        return Task.CompletedTask;
    }

    public Task ToggleSongLoveStateAsync(string songId, CancellationToken cancellationToken = default)
    {
        var song = _allSongs.FirstOrDefault(s => s.Id == songId);
        if (song is not null)
        {
            song.IsLoved = !song.IsLoved;
            SongLoveChanged?.Invoke(this, (song.Id, song.IsLoved));
            CatalogChanged?.Invoke(this, EventArgs.Empty);
        }
        return Task.CompletedTask;
    }

    public Task ToggleSongLoveStateAsync(Song song, CancellationToken cancellationToken = default)
    {
        var existing = _allSongs.FirstOrDefault(s => s.Id == song.Id);
        if (existing is not null)
        {
            existing.IsLoved = !existing.IsLoved;
            song.IsLoved = existing.IsLoved;
        }
        else
        {
            song.IsLoved = !song.IsLoved;
        }

        SongLoveChanged?.Invoke(this, (song.Id, song.IsLoved));
        CatalogChanged?.Invoke(this, EventArgs.Empty);
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<Playlist>> GetEditablePlaylistsAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<Playlist>>(Array.Empty<Playlist>());

    public Task<Playlist> CreatePlaylistAsync(
        string name,
        string? description = null,
        IEnumerable<Song>? initialTracks = null,
        CancellationToken cancellationToken = default)
    {
        var tracks = initialTracks?.ToList() ?? new List<Song>();
        var pl = new Playlist
        {
            Id = $"preview_custom_{Guid.NewGuid():N}"[..16],
            Name = name,
            CuratorName = "我的歌单",
            Description = description ?? string.Empty,
            ArtworkUrl = tracks.Select(t => t.ArtworkUrl).FirstOrDefault(u => !string.IsNullOrWhiteSpace(u)) ?? string.Empty,
            AccentHex = "#FA243C",
            IsLibraryPlaylist = true,
            Origin = PlaylistOrigin.UserCustom,
            CanDelete = true,
            CanEditTracks = true,
            TrackCount = tracks.Count,
            Tracks = tracks
        };
        _playlists.Insert(0, pl);
        CatalogChanged?.Invoke(this, EventArgs.Empty);
        return Task.FromResult(pl);
    }

    public Task AddSongToPlaylistAsync(string playlistId, Song song, CancellationToken cancellationToken = default) =>
        Task.CompletedTask;

    public Task AddAlbumToPlaylistAsync(string playlistId, Album album, CancellationToken cancellationToken = default) =>
        Task.CompletedTask;

    public Task RenamePlaylistAsync(string playlistId, string newName, string? newDescription = null, CancellationToken cancellationToken = default) =>
        Task.CompletedTask;

    public Task MoveSongInPlaylistAsync(string playlistId, string songId, int delta, CancellationToken cancellationToken = default) =>
        Task.CompletedTask;

    public Task RemoveSongFromPlaylistAsync(string playlistId, string songId, CancellationToken cancellationToken = default) =>
        Task.CompletedTask;

    public Task<Playlist?> LoadMorePlaylistTracksAsync(string playlistId, CancellationToken cancellationToken = default) =>
        GetPlaylistAsync(playlistId, cancellationToken);

    public Task DeletePlaylistAsync(string playlistId, CancellationToken cancellationToken = default)
    {
        if (_playlists.RemoveAll(p => string.Equals(p.Id, playlistId, StringComparison.Ordinal)) > 0)
        {
            CatalogChanged?.Invoke(this, EventArgs.Empty);
        }
        return Task.CompletedTask;
    }

    public Task RestoreHiddenPlaylistsAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task RemoveLocalTrackAsync(string songId, bool deleteFileToRecycleBin = false, CancellationToken cancellationToken = default) =>
        Task.CompletedTask;

    public IReadOnlyList<PinnedSidebarItem> GetPinnedItems() => _pinnedItems.ToList();

    public bool IsPinned(string targetId, AppSection targetSection) =>
        _pinnedItems.Any(p => string.Equals(p.TargetId, targetId, StringComparison.Ordinal) && p.TargetSection == targetSection);

    public Task TogglePinAsync(PinnedSidebarItem item, CancellationToken cancellationToken = default)
    {
        var idx = _pinnedItems.FindIndex(p => string.Equals(p.TargetId, item.TargetId, StringComparison.Ordinal) && p.TargetSection == item.TargetSection);
        if (idx >= 0)
        {
            _pinnedItems.RemoveAt(idx);
        }
        else
        {
            _pinnedItems.Add(item);
        }

        PinnedItemsChanged?.Invoke(this, EventArgs.Empty);
        return Task.CompletedTask;
    }

    public Task RemovePinnedItemAsync(PinnedSidebarItem item, CancellationToken cancellationToken = default)
    {
        if (_pinnedItems.RemoveAll(p => string.Equals(p.TargetId, item.TargetId, StringComparison.Ordinal) && p.TargetSection == item.TargetSection) > 0)
        {
            PinnedItemsChanged?.Invoke(this, EventArgs.Empty);
        }
        return Task.CompletedTask;
    }

    public Task MovePinnedItemAsync(PinnedSidebarItem item, int delta, CancellationToken cancellationToken = default)
    {
        var idx = _pinnedItems.FindIndex(p => string.Equals(p.TargetId, item.TargetId, StringComparison.Ordinal) && p.TargetSection == item.TargetSection);
        var nextIdx = idx + delta;
        if (idx >= 0 && nextIdx >= 0 && nextIdx < _pinnedItems.Count && nextIdx != idx)
        {
            var entry = _pinnedItems[idx];
            _pinnedItems.RemoveAt(idx);
            _pinnedItems.Insert(nextIdx, entry);
            PinnedItemsChanged?.Invoke(this, EventArgs.Empty);
        }
        return Task.CompletedTask;
    }

    public Task ClearPinnedItemsAsync(CancellationToken cancellationToken = default)
    {
        if (_pinnedItems.Count > 0)
        {
            _pinnedItems.Clear();
            PinnedItemsChanged?.Invoke(this, EventArgs.Empty);
        }
        return Task.CompletedTask;
    }

    public Song? FindSongById(string songId) => _allSongs.FirstOrDefault(s => s.Id == songId);

    private static List<Album> BuildStructuralAlbums()
    {
        var album1 = CreateAlbum(
            "alb_1", "Midnight Horizons", "art_1", "Clara Vance", "2025", "Electronic", "#FA243C", true,
            "结构预览专辑条目 · 接入本地音频或 YouTube Music 后将展示真实曲目、封面与歌单。",
            [
                ("s_1", "Neon Drift", 1, TimeSpan.FromMinutes(3) + TimeSpan.FromSeconds(42), false, true, true),
                ("s_2", "Glass Harbor", 2, TimeSpan.FromMinutes(4) + TimeSpan.FromSeconds(11), true, true, false),
                ("s_3", "Subway Rain", 3, TimeSpan.FromMinutes(3) + TimeSpan.FromSeconds(28), false, true, false),
                ("s_4", "Silver Dawn", 4, TimeSpan.FromMinutes(4) + TimeSpan.FromSeconds(54), false, false, false)
            ]);

        var album2 = CreateAlbum(
            "alb_2", "Quiet Geometry", "art_2", "Kento Takahashi", "2024", "Modern Classical", "#2F7CF6", true,
            "结构预览专辑条目 · 展示 macOS 风格桌面音乐客户端专辑头图与曲目表比例。",
            [
                ("s_5", "Morning Studies I", 1, TimeSpan.FromMinutes(2) + TimeSpan.FromSeconds(58), false, false, true),
                ("s_6", "Paper Lanterns", 2, TimeSpan.FromMinutes(3) + TimeSpan.FromSeconds(35), false, true, false),
                ("s_7", "Echoes in Cedar", 3, TimeSpan.FromMinutes(5) + TimeSpan.FromSeconds(12), false, false, false)
            ]);

        var album3 = CreateAlbum(
            "alb_3", "Velvet Frequency", "art_3", "Solstice Trio", "2026", "Indie R&B", "#9B51E0", true,
            "结构预览专辑条目 · 支持悬停播放按钮、双击播放与右键上下文菜单交互。",
            [
                ("s_8", "Warm Vinyl", 1, TimeSpan.FromMinutes(3) + TimeSpan.FromSeconds(19), true, true, true),
                ("s_9", "Late Signal", 2, TimeSpan.FromMinutes(3) + TimeSpan.FromSeconds(47), false, true, false),
                ("s_10", "Coastline", 3, TimeSpan.FromMinutes(4) + TimeSpan.FromSeconds(05), false, true, false)
            ]);

        var album4 = CreateAlbum(
            "alb_4", "Northern Static", "art_4", "Aether Sound", "2025", "Ambient", "#26A69A", false,
            "结构预览专辑条目 · 可点击「添加到资料库」测试界面状态切换。",
            [
                ("s_11", "Aurora Field", 1, TimeSpan.FromMinutes(4) + TimeSpan.FromSeconds(30), false, false, false),
                ("s_12", "Glacier Pulse", 2, TimeSpan.FromMinutes(3) + TimeSpan.FromSeconds(52), false, true, false)
            ]);

        return [album1, album2, album3, album4];
    }

    private static Album CreateAlbum(
        string id,
        string title,
        string artistId,
        string artistName,
        string year,
        string genre,
        string accentHex,
        bool inLibrary,
        string notes,
        (string id, string title, int trackNo, TimeSpan dur, bool isExplicit, bool hasLyrics, bool isLoved)[] tracks)
    {
        var list = tracks.Select(t => new Song
        {
            Id = t.id,
            CatalogId = t.id,
            Title = t.title,
            ArtistId = artistId,
            ArtistName = artistName,
            AlbumId = id,
            AlbumTitle = title,
            TrackNumber = t.trackNo,
            Duration = t.dur,
            AccentHex = accentHex,
            IsExplicit = t.isExplicit,
            HasLyrics = t.hasLyrics,
            IsInLibrary = inLibrary,
            IsLoved = t.isLoved
        }).ToList();

        return new Album
        {
            Id = id,
            Title = title,
            ArtistId = artistId,
            ArtistName = artistName,
            ReleaseYear = year,
            Genre = genre,
            TrackCount = list.Count,
            AccentHex = accentHex,
            EditorialNotes = notes,
            IsExplicit = list.Any(x => x.IsExplicit),
            IsInLibrary = inLibrary,
            Tracks = list
        };
    }

    private static List<Artist> BuildStructuralArtists(List<Album> albums) =>
    [
        new Artist
        {
            Id = "art_1",
            Name = "Clara Vance",
            Genre = "Electronic",
            AccentHex = "#1ED760",
            Bio = "界面结构预览艺人条目 · 导入本地音频或连接 YouTube Music 后将展示真实艺人曲目与作品。",
            TopSongs = albums[0].Tracks,
            Albums = [albums[0]],
            SinglesAndEps = [albums[3]],
            RelatedArtists = []
        },
        new Artist
        {
            Id = "art_2",
            Name = "Kento Takahashi",
            Genre = "Modern Classical",
            AccentHex = "#2F7CF6",
            Bio = "界面结构预览艺人条目 · 展示 macOS 风格桌面音乐客户端艺人主页头图与作品分类布局。",
            TopSongs = albums[1].Tracks,
            Albums = [albums[1]],
            SinglesAndEps = [],
            RelatedArtists = []
        },
        new Artist
        {
            Id = "art_3",
            Name = "Solstice Trio",
            Genre = "Indie R&B",
            AccentHex = "#9B51E0",
            Bio = "界面结构预览艺人条目。",
            TopSongs = albums[2].Tracks,
            Albums = [albums[2]],
            SinglesAndEps = [],
            RelatedArtists = []
        }
    ];

    private static List<Playlist> BuildStructuralPlaylists(List<Song> songs) =>
    [
        new Playlist
        {
            Id = "pl_1",
            Name = "Late Night Focus",
            CuratorName = "fufu FM 预览精选",
            Description = "界面预览歌单 · 用于验证歌单详情头图、播放全部与曲目列表。",
            AccentHex = "#FA243C",
            IsLibraryPlaylist = true,
            TrackCount = Math.Min(6, songs.Count),
            Tracks = songs.Take(6).ToList()
        },
        new Playlist
        {
            Id = "pl_2",
            Name = "Minimal Acoustics",
            CuratorName = "fufu FM 预览精选",
            Description = "界面预览歌单 · 接入本地目录或 YouTube 账号后可同步真实个人歌单。",
            AccentHex = "#FF9F0A",
            IsLibraryPlaylist = false,
            TrackCount = Math.Min(5, songs.Count),
            Tracks = songs.Skip(2).Take(5).ToList()
        },
        new Playlist
        {
            Id = "pl_3",
            Name = "Favorites Mix (Preview)",
            CuratorName = "为你推荐",
            Description = "每周个性化推荐卡片布局预览。",
            AccentHex = "#5E5CE6",
            IsLibraryPlaylist = true,
            TrackCount = Math.Min(6, songs.Count),
            Tracks = songs.Where(s => s.IsLoved).Concat(songs.Take(3)).DistinctBy(s => s.Id).ToList()
        }
    ];

    private static List<BrowseGenre> BuildStructuralGenres() =>
    [
        new BrowseGenre { Id = "g_pop", Name = "流行", AccentHex = "#1ED760" },
        new BrowseGenre { Id = "g_elec", Name = "电子", AccentHex = "#0A84FF" },
        new BrowseGenre { Id = "g_indie", Name = "独立音乐", AccentHex = "#BF5AF2" },
        new BrowseGenre { Id = "g_rnb", Name = "R&B / 灵魂乐", AccentHex = "#FF9F0A" },
        new BrowseGenre { Id = "g_classical", Name = "古典", AccentHex = "#30B0C7" },
        new BrowseGenre { Id = "g_jazz", Name = "爵士", AccentHex = "#5E5CE6" }
    ];
}
