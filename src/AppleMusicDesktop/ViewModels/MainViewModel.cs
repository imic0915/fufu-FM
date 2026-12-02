using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using AppleMusicDesktop.Helpers;
using AppleMusicDesktop.Models;
using AppleMusicDesktop.Services;
using AppleMusicDesktop.Services.Interfaces;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;

namespace AppleMusicDesktop.ViewModels;

public sealed partial class MainViewModel : ViewModelBase, IDisposable
{
    private readonly INavigationService _navigationService;
    private readonly ISettingsService _settingsService;
    private readonly IServiceProvider _serviceProvider;
    private readonly IYouTubeAuthService _authService;
    private readonly ILocalLibraryService _localLibraryService;
    private readonly IPlaybackService _playbackService;
    private readonly ICatalogDataService? _catalogDataService;
    private bool _manualSidebarPreference;
    private CancellationTokenSource? _navCts;
    private long _navSequence;
    private bool _disposed;

    public PlayerViewModel Player { get; }
    public LyricsViewModel Lyrics { get; }

    public IReadOnlyList<SidebarNavItem> AppleMusicNavItems { get; } =
    [
        new() { Title = "主页", Section = AppSection.ListenNow, IconKey = "IconHome", Group = SidebarGroup.AppleMusic },
        new() { Title = "新发现", Section = AppSection.Browse, IconKey = "IconBrowse", Group = SidebarGroup.AppleMusic },
        new() { Title = "搜索", Section = AppSection.Search, IconKey = "IconSearch", Group = SidebarGroup.AppleMusic }
    ];

    public IReadOnlyList<SidebarNavItem> LibraryNavItems { get; } =
    [
        new() { Title = "最近添加", Section = AppSection.LibraryRecentlyAdded, IconKey = "IconRecentlyAdded", Group = SidebarGroup.Library },
        new() { Title = "艺人", Section = AppSection.LibraryArtists, IconKey = "IconArtist", Group = SidebarGroup.Library },
        new() { Title = "专辑", Section = AppSection.LibraryAlbums, IconKey = "IconAlbum", Group = SidebarGroup.Library },
        new() { Title = "歌曲", Section = AppSection.LibrarySongs, IconKey = "IconSong", Group = SidebarGroup.Library }
    ];

    public IReadOnlyList<SidebarNavItem> PlaylistNavItems { get; } =
    [
        new() { Title = "所有播放列表", Section = AppSection.LibraryPlaylists, IconKey = "IconPlaylist", Group = SidebarGroup.Playlists },
        new() { Title = "喜爱的歌曲", Section = AppSection.LibraryFavoriteSongs, IconKey = "IconStar", Group = SidebarGroup.Playlists }
    ];

    public ObservableCollection<PinnedSidebarItem> PinnedItems { get; } = new();

    [ObservableProperty]
    private bool _hasPinnedItems;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SidebarWidth))]
    private bool _isSidebarCollapsed;

    [ObservableProperty]
    private bool _isDarkTheme = true;

    [ObservableProperty]
    private AppSection _activeSection = AppSection.ListenNow;

    [ObservableProperty]
    private ViewModelBase? _currentViewModel;

    [ObservableProperty]
    private string _quickSearchQuery = string.Empty;

    [ObservableProperty]
    private Thickness _contentMargin = new(32, 62, 32, 98);

    [ObservableProperty]
    private string _accountStatusTitle = "配置 YouTube / 曲库";

    public double SidebarWidth => IsSidebarCollapsed ? 64.0 : 216.0;

    public MainViewModel(
        INavigationService navigationService,
        ISettingsService settingsService,
        IServiceProvider serviceProvider,
        IYouTubeAuthService authService,
        ILocalLibraryService localLibraryService,
        IPlaybackService playbackService,
        PlayerViewModel playerViewModel,
        LyricsViewModel lyricsViewModel,
        ICatalogDataService? catalogDataService = null)
    {
        _navigationService = navigationService;
        _settingsService = settingsService;
        _serviceProvider = serviceProvider;
        _authService = authService;
        _localLibraryService = localLibraryService;
        _playbackService = playbackService;
        _catalogDataService = catalogDataService;
        Player = playerViewModel;
        Lyrics = lyricsViewModel;

        _manualSidebarPreference = _settingsService.Options.SidebarCollapsed;
        _isSidebarCollapsed = _manualSidebarPreference;
        _isDarkTheme = _settingsService.Options.Theme == AppThemeMode.Dark;

        _navigationService.Navigated += OnNavigated;
        _settingsService.ThemeChanged += OnThemeChanged;
        _authService.AuthStateChanged += OnAuthStateChanged;

        if (_catalogDataService is not null)
        {
            _catalogDataService.CatalogChanged += OnCatalogChanged;
            _catalogDataService.PinnedItemsChanged += OnPinnedItemsChanged;
        }

        ReloadPinnedItems();
        SyncAccountBadge();
    }

    private void OnNavigated(object? sender, NavigationRequest req)
    {
        _ = HandleNavigatedSafeAsync(req);
    }

    private async Task HandleNavigatedSafeAsync(NavigationRequest req)
    {
        try
        {
            await HandleNavigatedAsync(req);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            ReportRuntimeError($"页面加载失败：{ex.Message}");
        }
    }

    private void OnThemeChanged(object? sender, AppThemeMode theme)
    {
        IsDarkTheme = theme == AppThemeMode.Dark;
    }

    private void OnAuthStateChanged(object? sender, AuthSessionState state)
    {
        DispatchSyncAccountBadge();
        if (state is AuthSessionState.Authorized or AuthSessionState.ApiKeyReady)
        {
            UiDispatcherHelper.RunAsync(RefreshCatalogViewsIfActiveAsync);
        }
    }

    private void OnCatalogChanged(object? sender, EventArgs e)
    {
        UiDispatcherHelper.RunAsync(RefreshLibraryOrPlaylistAfterMutationAsync);
    }

    private void OnPinnedItemsChanged(object? sender, EventArgs e)
    {
        UiDispatcherHelper.Run(() =>
        {
            ReloadPinnedItems();
            (CurrentViewModel as CatalogViewModelBase)?.RefreshPinState();
        });
    }

    public void ReportRuntimeError(string message)
    {
        ErrorMessage = message;
        if (string.IsNullOrWhiteSpace(Player.StatusNotice))
        {
            Player.StatusNotice = message;
        }
    }

    private void DispatchSyncAccountBadge() =>
        UiDispatcherHelper.Run(SyncAccountBadge);

    private async Task RefreshCatalogViewsIfActiveAsync()
    {
        if (CurrentViewModel is HomeViewModel or BrowseViewModel)
        {
            await CurrentViewModel.InitializeAsync();
        }
        else if (CurrentViewModel is LibraryViewModel libraryVm)
        {
            await libraryVm.LoadSectionAsync(ActiveSection);
        }
    }

    private async Task RefreshLibraryOrPlaylistAfterMutationAsync()
    {
        if (CurrentViewModel is LibraryViewModel libraryVm)
        {
            await libraryVm.RefreshSnapshotAsync();
        }
        else if (CurrentViewModel is HomeViewModel homeVm && !homeVm.IsBusy)
        {
            await homeVm.InitializeAsync();
        }
        else if (CurrentViewModel is PlaylistViewModel { Playlist: { } currentPl } playlistVm)
        {
            await playlistVm.LoadPlaylistAsync(currentPl.Id);
            if (playlistVm.Playlist is null)
            {
                _navigationService.NavigateTo(AppSection.LibraryPlaylists);
            }
        }
    }

    private void SyncAccountBadge()
    {
        AccountStatusTitle = _authService.State switch
        {
            AuthSessionState.Authorized when _authService.CurrentUser is { } user =>
                string.IsNullOrWhiteSpace(user.DisplayName) ? "已登录 Google" : user.DisplayName,
            AuthSessionState.Authorized => "已登录 Google",
            AuthSessionState.ApiKeyReady => "YouTube API 已就绪",
            AuthSessionState.NeedsUserAuth => "点击登录 Google",
            AuthSessionState.Authorizing => "正在等待浏览器授权...",
            AuthSessionState.Expired => "授权已过期 · 请重登",
            AuthSessionState.Error => "连接异常 · 查看设置",
            _ => "fufu FM · 本地 / YouTube"
        };
    }

    public override async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        await _localLibraryService.InitializeAsync(cancellationToken);
        await HandleNavigatedAsync(_navigationService.Current);
    }

    [RelayCommand]
    private async Task ImportLocalFolderAsync()
    {
        if (await LocalMediaPickerHelper.BrowseAndImportFolderAsync(_localLibraryService))
        {
            _navigationService.NavigateTo(AppSection.LibrarySongs);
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

        var firstTrack = _localLibraryService.Songs.FirstOrDefault(s =>
            string.Equals(s.FilePath, Path.GetFullPath(picked[0]), StringComparison.OrdinalIgnoreCase));

        if (firstTrack is not null)
        {
            await _playbackService.PlaySongAsync(firstTrack, _localLibraryService.Songs);
        }

        _navigationService.NavigateTo(AppSection.LibrarySongs);
    }

    public async Task HandleDroppedPathsAsync(string[] droppedPaths)
    {
        var dirs = droppedPaths.Where(Directory.Exists).ToList();
        var files = droppedPaths.Where(LocalMediaMetadataReader.IsSupportedAudioFile).ToList();

        foreach (var dir in dirs)
        {
            await _localLibraryService.AddFolderAsync(dir);
        }

        if (files.Count > 0)
        {
            await _localLibraryService.AddFilesAsync(files);
            var firstFull = Path.GetFullPath(files[0]);
            var track = _localLibraryService.Songs.FirstOrDefault(s =>
                string.Equals(s.FilePath, firstFull, StringComparison.OrdinalIgnoreCase));
            if (track is not null)
            {
                await _playbackService.PlaySongAsync(track, _localLibraryService.Songs);
            }
        }

        if (dirs.Count > 0 || files.Count > 0)
        {
            _navigationService.NavigateTo(AppSection.LibrarySongs);
        }
    }

    public void UpdateResponsiveLayout(double windowWidth)
    {
        if (windowWidth < 820)
        {
            IsSidebarCollapsed = true;
            ContentMargin = new Thickness(18, 60, 18, 92);
        }
        else if (windowWidth < 1100)
        {
            IsSidebarCollapsed = _manualSidebarPreference;
            ContentMargin = new Thickness(24, 62, 24, 96);
        }
        else
        {
            IsSidebarCollapsed = _manualSidebarPreference;
            ContentMargin = new Thickness(32, 62, 32, 98);
        }
    }

    [RelayCommand]
    private void OpenPinnedItem(PinnedSidebarItem? item)
    {
        if (item is not null)
        {
            _navigationService.NavigateTo(item.TargetSection, item.TargetId);
        }
    }

    [RelayCommand]
    private async Task PlayPinnedItemAsync(PinnedSidebarItem? item)
    {
        if (item is null || _catalogDataService is null)
        {
            return;
        }

        switch (item.TargetSection)
        {
            case AppSection.AlbumDetail:
                var album = await _catalogDataService.GetAlbumAsync(item.TargetId);
                if (album is not null)
                {
                    await _playbackService.PlayAlbumAsync(album, shuffle: false);
                }
                break;

            case AppSection.PlaylistDetail:
                var playlist = await _catalogDataService.GetPlaylistAsync(item.TargetId);
                if (playlist is not null)
                {
                    await _playbackService.PlayPlaylistAsync(playlist, shuffle: false);
                }
                break;

            case AppSection.ArtistDetail:
                var artist = await _catalogDataService.GetArtistAsync(item.TargetId);
                if (artist is { TopSongs.Count: > 0 })
                {
                    await _playbackService.PlaySongAsync(artist.TopSongs[0], artist.TopSongs);
                }
                break;
        }
    }

    [RelayCommand]
    private async Task MovePinnedItemUpAsync(PinnedSidebarItem? item)
    {
        if (item is not null && _catalogDataService is not null)
        {
            await _catalogDataService.MovePinnedItemAsync(item, -1);
        }
    }

    [RelayCommand]
    private async Task MovePinnedItemDownAsync(PinnedSidebarItem? item)
    {
        if (item is not null && _catalogDataService is not null)
        {
            await _catalogDataService.MovePinnedItemAsync(item, 1);
        }
    }

    [RelayCommand]
    private async Task RemovePinnedItemAsync(PinnedSidebarItem? item)
    {
        if (item is not null && _catalogDataService is not null)
        {
            await _catalogDataService.RemovePinnedItemAsync(item);
        }
    }

    [RelayCommand]
    private async Task ClearAllPinnedItemsAsync()
    {
        if (_catalogDataService is not null)
        {
            await _catalogDataService.ClearPinnedItemsAsync();
        }
    }

    private void ReloadPinnedItems()
    {
        PinnedItems.Clear();
        if (_catalogDataService is not null)
        {
            foreach (var pin in _catalogDataService.GetPinnedItems())
            {
                PinnedItems.Add(pin);
            }
        }

        HasPinnedItems = PinnedItems.Count > 0;
    }

    [RelayCommand(CanExecute = nameof(CanGoBack))]
    private void GoBack() => _navigationService.GoBack();
    private bool CanGoBack() => _navigationService.CanGoBack;

    [RelayCommand(CanExecute = nameof(CanGoForward))]
    private void GoForward() => _navigationService.GoForward();
    private bool CanGoForward() => _navigationService.CanGoForward;

    [RelayCommand]
    private void NavigateSection(AppSection section) => _navigationService.NavigateTo(section);

    [RelayCommand]
    private void OpenSettings() => _navigationService.NavigateTo(AppSection.Settings);

    [RelayCommand]
    private async Task ToggleSidebarAsync()
    {
        IsSidebarCollapsed = !IsSidebarCollapsed;
        _manualSidebarPreference = IsSidebarCollapsed;
        _settingsService.Options.SidebarCollapsed = IsSidebarCollapsed;
        await _settingsService.SaveAsync();
    }

    [RelayCommand]
    private async Task ToggleThemeAsync()
    {
        var next = IsDarkTheme ? AppThemeMode.Light : AppThemeMode.Dark;
        await _settingsService.SetThemeAsync(next);
    }

    public void SubmitQuickSearch(string query)
    {
        QuickSearchQuery = query;
        _navigationService.NavigateTo(AppSection.Search, parameter: query);
    }

    private async Task HandleNavigatedAsync(NavigationRequest request)
    {
        if (_disposed)
        {
            return;
        }

        _navCts?.Cancel();
        _navCts?.Dispose();
        _navCts = new CancellationTokenSource();
        var token = _navCts.Token;
        var seq = Interlocked.Increment(ref _navSequence);

        ActiveSection = request.Section;
        GoBackCommand.NotifyCanExecuteChanged();
        GoForwardCommand.NotifyCanExecuteChanged();

        var previousViewModel = CurrentViewModel;
        ViewModelBase targetVm = request.Section switch
        {
            AppSection.ListenNow => _serviceProvider.GetRequiredService<HomeViewModel>(),
            AppSection.Browse => _serviceProvider.GetRequiredService<BrowseViewModel>(),
            AppSection.Search => _serviceProvider.GetRequiredService<SearchViewModel>(),
            AppSection.LibraryRecentlyAdded or AppSection.LibraryArtists or AppSection.LibraryAlbums
                or AppSection.LibrarySongs or AppSection.LibraryPlaylists or AppSection.LibraryFavoriteSongs
                => _serviceProvider.GetRequiredService<LibraryViewModel>(),
            AppSection.AlbumDetail => _serviceProvider.GetRequiredService<AlbumViewModel>(),
            AppSection.ArtistDetail => _serviceProvider.GetRequiredService<ArtistViewModel>(),
            AppSection.PlaylistDetail => _serviceProvider.GetRequiredService<PlaylistViewModel>(),
            AppSection.Settings => _serviceProvider.GetRequiredService<SettingsViewModel>(),
            _ => _serviceProvider.GetRequiredService<HomeViewModel>()
        };

        CurrentViewModel = targetVm;
        if (!ReferenceEquals(previousViewModel, targetVm))
        {
            (previousViewModel as IDisposable)?.Dispose();
        }

        if (token.IsCancellationRequested || seq != Interlocked.Read(ref _navSequence))
        {
            return;
        }

        if (targetVm is LibraryViewModel libraryVm)
        {
            await libraryVm.LoadSectionAsync(request.Section, token);
        }
        else if (targetVm is SearchViewModel searchVm && request.Parameter is string q)
        {
            await searchVm.ApplyQueryAsync(q, token);
        }
        else if (targetVm is AlbumViewModel albumVm && !string.IsNullOrWhiteSpace(request.TargetId))
        {
            await albumVm.LoadAlbumAsync(request.TargetId, token);
        }
        else if (targetVm is ArtistViewModel artistVm && !string.IsNullOrWhiteSpace(request.TargetId))
        {
            await artistVm.LoadArtistAsync(request.TargetId, token);
        }
        else if (targetVm is PlaylistViewModel playlistVm && !string.IsNullOrWhiteSpace(request.TargetId))
        {
            await playlistVm.LoadPlaylistAsync(request.TargetId, token);
        }
        else
        {
            await targetVm.InitializeAsync(token);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _navCts?.Cancel();
        _navCts?.Dispose();
        _navCts = null;

        _navigationService.Navigated -= OnNavigated;
        _settingsService.ThemeChanged -= OnThemeChanged;
        _authService.AuthStateChanged -= OnAuthStateChanged;

        if (_catalogDataService is not null)
        {
            _catalogDataService.CatalogChanged -= OnCatalogChanged;
            _catalogDataService.PinnedItemsChanged -= OnPinnedItemsChanged;
        }

        (CurrentViewModel as IDisposable)?.Dispose();
        CurrentViewModel = null;
    }
}
