using System.Collections.ObjectModel;
using System.IO;
using AppleMusicDesktop.Helpers;
using AppleMusicDesktop.Models;
using AppleMusicDesktop.Services.Interfaces;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AppleMusicDesktop.ViewModels;

public sealed partial class LibraryViewModel : CatalogViewModelBase, IDisposable
{
    private const int SongPageBatchSize = 60;

    private readonly ILocalLibraryService _localLibraryService;
    private readonly SemaphoreSlim _reloadLock = new(1, 1);
    private LibrarySnapshotData? _snapshot;
    private List<Song> _filteredAllSongs = new();
    private int _songDisplayLimit = SongPageBatchSize;
    private bool _disposed;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SectionTitle))]
    [NotifyPropertyChangedFor(nameof(IsRecentlyAddedMode))]
    [NotifyPropertyChangedFor(nameof(IsArtistsMode))]
    [NotifyPropertyChangedFor(nameof(IsAlbumsMode))]
    [NotifyPropertyChangedFor(nameof(IsSongsMode))]
    [NotifyPropertyChangedFor(nameof(IsPlaylistsMode))]
    [NotifyPropertyChangedFor(nameof(IsFavoriteSongsMode))]
    private AppSection _activeLibrarySection = AppSection.LibraryRecentlyAdded;

    [ObservableProperty]
    private bool _isGridView = true;

    [ObservableProperty]
    private string _filterText = string.Empty;

    [ObservableProperty]
    private string _localLibraryStatus = string.Empty;

    [ObservableProperty]
    private bool _hasLocalMedia;

    [ObservableProperty]
    private bool _isCreatePlaylistOpen;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CreatePlaylistCommand))]
    private string _newPlaylistName = string.Empty;

    [ObservableProperty]
    private string _newPlaylistDescription = string.Empty;

    [ObservableProperty]
    private bool _hasHiddenPlaylists;

    [ObservableProperty]
    private string _selectedSourceFilter = "All";

    [ObservableProperty]
    private string _selectedSortMode = "Default";

    [ObservableProperty]
    private bool _hasMoreDisplayedSongs;

    [ObservableProperty]
    private bool _hasMoreCloudLikedSongs;

    [ObservableProperty]
    private string _loadMoreSongsLabel = string.Empty;

    [ObservableProperty]
    private int _totalFilteredSongCount;

    [ObservableProperty]
    private bool _isLoadingMoreCloud;

    public ObservableCollection<Album> DisplayedAlbums { get; } = new();
    public ObservableCollection<Artist> DisplayedArtists { get; } = new();
    public ObservableCollection<Song> DisplayedSongs { get; } = new();
    public ObservableCollection<Playlist> DisplayedPlaylists { get; } = new();

    public bool IsRecentlyAddedMode => ActiveLibrarySection == AppSection.LibraryRecentlyAdded;
    public bool IsArtistsMode => ActiveLibrarySection == AppSection.LibraryArtists;
    public bool IsAlbumsMode => ActiveLibrarySection == AppSection.LibraryAlbums;
    public bool IsSongsMode => ActiveLibrarySection is AppSection.LibrarySongs or AppSection.LibraryFavoriteSongs;
    public bool IsPlaylistsMode => ActiveLibrarySection == AppSection.LibraryPlaylists;
    public bool IsFavoriteSongsMode => ActiveLibrarySection == AppSection.LibraryFavoriteSongs;

    public string SectionTitle => ActiveLibrarySection switch
    {
        AppSection.LibraryArtists => "艺人",
        AppSection.LibraryAlbums => "专辑",
        AppSection.LibrarySongs => "歌曲",
        AppSection.LibraryPlaylists => "所有播放列表",
        AppSection.LibraryFavoriteSongs => "喜爱的歌曲",
        _ => "最近添加"
    };

    public LibraryViewModel(
        ICatalogDataService catalogDataService,
        IPlaybackService playbackService,
        IQueueService queueService,
        INavigationService navigationService,
        ILocalLibraryService localLibraryService)
        : base(catalogDataService, playbackService, queueService, navigationService)
    {
        _localLibraryService = localLibraryService;
        _localLibraryService.LibraryUpdated += OnLocalLibraryUpdated;
        SyncLocalStatus();
    }

    private void OnLocalLibraryUpdated(object? sender, EventArgs e)
    {
        if (_disposed)
        {
            return;
        }

        if (_localLibraryService.IsScanning)
        {
            UiDispatcherHelper.Run(() =>
            {
                if (!_disposed)
                {
                    SyncLocalStatus();
                }
            });
            return;
        }

        DispatchRefreshAfterScan();
    }

    protected override IEnumerable<Song>? GetSongPlaybackContext(Song song) =>
        _filteredAllSongs.Count > 0 ? _filteredAllSongs : DisplayedSongs;

    public async Task LoadSectionAsync(AppSection section, CancellationToken cancellationToken = default)
    {
        ActiveLibrarySection = section;
        _songDisplayLimit = SongPageBatchSize;
        if (section is AppSection.LibrarySongs or AppSection.LibraryFavoriteSongs)
        {
            IsGridView = false;
        }

        await ReloadSnapshotAsync(cancellationToken);
    }

    partial void OnFilterTextChanged(string value)
    {
        _songDisplayLimit = SongPageBatchSize;
        ApplyFilter();
    }

    partial void OnSelectedSourceFilterChanged(string value)
    {
        _songDisplayLimit = SongPageBatchSize;
        ApplyFilter();
    }

    partial void OnSelectedSortModeChanged(string value)
    {
        _songDisplayLimit = SongPageBatchSize;
        ApplyFilter();
    }

    [RelayCommand]
    private void SetSourceFilter(string mode)
    {
        if (!string.IsNullOrWhiteSpace(mode))
        {
            SelectedSourceFilter = mode;
        }
    }

    [RelayCommand]
    private void SetSortMode(string mode)
    {
        if (!string.IsNullOrWhiteSpace(mode))
        {
            SelectedSortMode = mode;
        }
    }

    [RelayCommand]
    private void LoadMoreDisplayedSongs()
    {
        if (_filteredAllSongs.Count <= DisplayedSongs.Count)
        {
            HasMoreDisplayedSongs = false;
            return;
        }

        _songDisplayLimit += SongPageBatchSize;
        AppendVisibleSongPage();
    }

    [RelayCommand]
    private async Task LoadMoreCloudLikedAsync()
    {
        if (IsLoadingMoreCloud || !HasMoreCloudLikedSongs)
        {
            return;
        }

        IsLoadingMoreCloud = true;
        try
        {
            await CatalogDataService.LoadMorePlaylistTracksAsync("yt_pl_liked");
            _songDisplayLimit += SongPageBatchSize;
            await ReloadSnapshotAsync();
        }
        catch (Exception ex)
        {
            ErrorMessage = $"加载更多云端喜爱歌曲失败：{ex.Message}";
        }
        finally
        {
            IsLoadingMoreCloud = false;
        }
    }

    [RelayCommand]
    private void SetGridMode(bool grid) => IsGridView = grid;

    [RelayCommand]
    private void ToggleCreatePlaylist()
    {
        IsCreatePlaylistOpen = !IsCreatePlaylistOpen;
        if (!IsCreatePlaylistOpen)
        {
            NewPlaylistName = string.Empty;
            NewPlaylistDescription = string.Empty;
        }
    }

    [RelayCommand(CanExecute = nameof(CanCreatePlaylist))]
    private async Task CreatePlaylistAsync()
    {
        var name = NewPlaylistName.Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            return;
        }

        var desc = string.IsNullOrWhiteSpace(NewPlaylistDescription) ? null : NewPlaylistDescription.Trim();
        await CatalogDataService.CreatePlaylistAsync(name, desc);

        NewPlaylistName = string.Empty;
        NewPlaylistDescription = string.Empty;
        IsCreatePlaylistOpen = false;
        await ReloadSnapshotAsync();
    }

    private bool CanCreatePlaylist() => !string.IsNullOrWhiteSpace(NewPlaylistName);

    [RelayCommand]
    private async Task RestoreHiddenPlaylistsAsync()
    {
        await CatalogDataService.RestoreHiddenPlaylistsAsync();
        await ReloadSnapshotAsync();
    }

    [RelayCommand]
    private async Task ImportLocalFolderAsync()
    {
        if (await LocalMediaPickerHelper.BrowseAndImportFolderAsync(_localLibraryService))
        {
            await ReloadSnapshotAsync();
        }
    }

    [RelayCommand]
    private async Task ImportLocalFilesAsync()
    {
        var picked = await LocalMediaPickerHelper.BrowseAndImportFilesAsync(_localLibraryService);
        if (picked.Count == 0)
        {
            return;
        }

        await ReloadSnapshotAsync();
        var fullFirst = Path.GetFullPath(picked[0]);
        var song = _localLibraryService.Songs.FirstOrDefault(s =>
            string.Equals(s.FilePath, fullFirst, StringComparison.OrdinalIgnoreCase));
        if (song is not null)
        {
            await PlaybackService.PlaySongAsync(song, DisplayedSongs.Count > 0 ? DisplayedSongs : _localLibraryService.Songs);
        }
    }

    [RelayCommand]
    private async Task RescanLibraryAsync()
    {
        await _localLibraryService.RescanAllAsync();
        await ReloadSnapshotAsync();
    }

    [RelayCommand(CanExecute = nameof(CanPlayAllLibrarySongs))]
    private async Task PlayAllLibrarySongsAsync()
    {
        var tracks = _filteredAllSongs.Count > 0 ? (IReadOnlyList<Song>)_filteredAllSongs : DisplayedSongs;
        if (tracks.Count > 0)
        {
            await PlaybackService.PlaySongAsync(tracks[0], tracks);
        }
    }

    private bool CanPlayAllLibrarySongs() => _filteredAllSongs.Count > 0 || DisplayedSongs.Count > 0;

    public async Task RefreshSnapshotAsync(CancellationToken cancellationToken = default) =>
        await ReloadSnapshotAsync(cancellationToken);

    protected override Task OnSongLoveToggledAsync(Song song)
    {
        if (ActiveLibrarySection == AppSection.LibraryFavoriteSongs && !song.IsLoved)
        {
            _filteredAllSongs.Remove(song);
            DisplayedSongs.Remove(song);
            TotalFilteredSongCount = _filteredAllSongs.Count;
            UpdatePaginationMetadata();
        }

        HasHiddenPlaylists = CatalogDataService.HasHiddenPlaylists;
        return Task.CompletedTask;
    }

    protected override async Task OnLocalTrackRemovedAsync(Song song) =>
        await ReloadSnapshotAsync();

    protected override Task OnPlaylistDeletedAsync(Playlist playlist)
    {
        var match = DisplayedPlaylists.FirstOrDefault(p => string.Equals(p.Id, playlist.Id, StringComparison.Ordinal));
        if (match is not null)
        {
            DisplayedPlaylists.Remove(match);
        }

        HasHiddenPlaylists = CatalogDataService.HasHiddenPlaylists;
        return Task.CompletedTask;
    }

    private async Task ReloadSnapshotAsync(CancellationToken cancellationToken = default)
    {
        if (_disposed)
        {
            return;
        }

        await _reloadLock.WaitAsync(cancellationToken);
        try
        {
            if (_disposed)
            {
                return;
            }

            IsBusy = true;
            SyncLocalStatus();
            HasHiddenPlaylists = CatalogDataService.HasHiddenPlaylists;
            _snapshot = await CatalogDataService.GetLibraryAsync(cancellationToken);
            if (!_disposed)
            {
                ApplyFilter();
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
        catch (Exception ex)
        {
            ErrorMessage = $"刷新资料库失败：{ex.Message}";
        }
        finally
        {
            IsBusy = false;
            _reloadLock.Release();
        }
    }

    private void DispatchRefreshAfterScan()
    {
        if (!_disposed)
        {
            UiDispatcherHelper.RunAsync(() => ReloadSnapshotAsync());
        }
    }

    private void SyncLocalStatus()
    {
        HasLocalMedia = _localLibraryService.Songs.Count > 0;
        LocalLibraryStatus = HasLocalMedia
            ? _localLibraryService.ScanStatusMessage
            : "当前显示结构预览；点击「+ 添加音乐文件夹」或直接拖入音频即可开始播放";
    }

    private void ApplyFilter()
    {
        if (_snapshot is null)
        {
            return;
        }

        var term = FilterText.Trim();
        bool Matches(string text) => string.IsNullOrEmpty(term) || text.Contains(term, StringComparison.OrdinalIgnoreCase);

        var sourceAlbums = (ActiveLibrarySection == AppSection.LibraryRecentlyAdded
            ? _snapshot.RecentlyAddedAlbums
            : _snapshot.Albums)
            .Where(x => (Matches(x.Title) || Matches(x.ArtistName)) && MatchesSourceAlbum(x));

        sourceAlbums = SelectedSortMode switch
        {
            "Title" => sourceAlbums.OrderBy(a => a.Title, StringComparer.CurrentCultureIgnoreCase),
            "Artist" => sourceAlbums.OrderBy(a => a.ArtistName, StringComparer.CurrentCultureIgnoreCase).ThenBy(a => a.Title, StringComparer.CurrentCultureIgnoreCase),
            _ => sourceAlbums
        };

        DisplayedAlbums.Clear();
        foreach (var a in sourceAlbums)
        {
            DisplayedAlbums.Add(a);
        }

        DisplayedArtists.Clear();
        var filteredArtists = _snapshot.Artists.Where(x => Matches(x.Name) && MatchesSourceArtist(x));
        if (SelectedSortMode is "Title" or "Artist")
        {
            filteredArtists = filteredArtists.OrderBy(ar => ar.Name, StringComparer.CurrentCultureIgnoreCase);
        }
        foreach (var ar in filteredArtists)
        {
            DisplayedArtists.Add(ar);
        }

        var songPool = (ActiveLibrarySection == AppSection.LibraryFavoriteSongs
            ? _snapshot.Songs.Where(x => x.IsLoved)
            : _snapshot.Songs)
            .Where(s => (Matches(s.Title) || Matches(s.ArtistName) || Matches(s.AlbumTitle)) && MatchesSourceSong(s));

        songPool = SelectedSortMode switch
        {
            "Title" => songPool.OrderBy(s => s.Title, StringComparer.CurrentCultureIgnoreCase),
            "Artist" => songPool.OrderBy(s => s.ArtistName, StringComparer.CurrentCultureIgnoreCase).ThenBy(s => s.Title, StringComparer.CurrentCultureIgnoreCase),
            _ => songPool
        };

        _filteredAllSongs = songPool.ToList();
        TotalFilteredSongCount = _filteredAllSongs.Count;
        DisplayedSongs.Clear();
        AppendVisibleSongPage();

        var filteredPlaylists = _snapshot.Playlists.Where(x => Matches(x.Name) && MatchesSourcePlaylist(x));
        if (SelectedSortMode == "Title")
        {
            filteredPlaylists = filteredPlaylists.OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase);
        }
        else if (SelectedSortMode == "Artist")
        {
            filteredPlaylists = filteredPlaylists.OrderBy(p => p.CuratorName, StringComparer.CurrentCultureIgnoreCase).ThenBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase);
        }

        DisplayedPlaylists.Clear();
        foreach (var p in filteredPlaylists)
        {
            DisplayedPlaylists.Add(p);
        }

        HasMoreCloudLikedSongs = _snapshot.Playlists.Any(p =>
            string.Equals(p.Id, "yt_pl_liked", StringComparison.Ordinal) && p.HasMoreTracks);
        PlayAllLibrarySongsCommand.NotifyCanExecuteChanged();
    }

    private void AppendVisibleSongPage()
    {
        var targetCount = Math.Min(_songDisplayLimit, _filteredAllSongs.Count);
        for (var i = DisplayedSongs.Count; i < targetCount; i++)
        {
            DisplayedSongs.Add(_filteredAllSongs[i]);
        }

        UpdatePaginationMetadata();
    }

    private void UpdatePaginationMetadata()
    {
        var remaining = Math.Max(0, _filteredAllSongs.Count - DisplayedSongs.Count);
        HasMoreDisplayedSongs = remaining > 0;
        LoadMoreSongsLabel = remaining > 0
            ? $"显示更多歌曲（已加载 {DisplayedSongs.Count}/{_filteredAllSongs.Count} 首）"
            : string.Empty;
    }

    private bool MatchesSourceSong(Song s) => SelectedSourceFilter switch
    {
        "Local" => s.IsLocalFile,
        "Online" => !s.IsLocalFile,
        _ => true
    };

    private bool MatchesSourceAlbum(Album a) => SelectedSourceFilter switch
    {
        "Local" => a.Id.StartsWith("local_alb_", StringComparison.Ordinal),
        "Online" => !a.Id.StartsWith("local_alb_", StringComparison.Ordinal),
        _ => true
    };

    private bool MatchesSourceArtist(Artist ar) => SelectedSourceFilter switch
    {
        "Local" => ar.Id.StartsWith("local_art_", StringComparison.Ordinal),
        "Online" => !ar.Id.StartsWith("local_art_", StringComparison.Ordinal),
        _ => true
    };

    private bool MatchesSourcePlaylist(Playlist p) => SelectedSourceFilter switch
    {
        "Local" => p.Origin is PlaylistOrigin.LocalSystem or PlaylistOrigin.UserCustom,
        "Online" => p.Origin is PlaylistOrigin.YouTubeSynced or PlaylistOrigin.YouTubeLiked or PlaylistOrigin.Curated,
        _ => true
    };

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _localLibraryService.LibraryUpdated -= OnLocalLibraryUpdated;
        _reloadLock.Dispose();
    }
}
