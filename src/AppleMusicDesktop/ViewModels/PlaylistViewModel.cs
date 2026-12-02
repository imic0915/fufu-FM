using System.Collections.ObjectModel;
using AppleMusicDesktop.Models;
using AppleMusicDesktop.Services.Interfaces;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AppleMusicDesktop.ViewModels;

public sealed partial class PlaylistViewModel : CatalogViewModelBase
{
    private const int TrackBatchSize = 60;

    private string? _activePlaylistId;
    private bool _hasAttemptedLoad;
    private int _trackDisplayLimit = TrackBatchSize;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanDeletePlaylist))]
    [NotifyPropertyChangedFor(nameof(CanEditPlaylistTracks))]
    [NotifyPropertyChangedFor(nameof(CanReorderTracks))]
    [NotifyPropertyChangedFor(nameof(CanRenamePlaylist))]
    [NotifyPropertyChangedFor(nameof(IsCloudReadOnly))]
    [NotifyPropertyChangedFor(nameof(HasOriginNotice))]
    [NotifyPropertyChangedFor(nameof(OriginNoticeText))]
    [NotifyPropertyChangedFor(nameof(DeletePlaylistActionLabel))]
    [NotifyPropertyChangedFor(nameof(PinActionLabel))]
    [NotifyPropertyChangedFor(nameof(CanPlayTracks))]
    [NotifyPropertyChangedFor(nameof(IsUnavailable))]
    [NotifyPropertyChangedFor(nameof(HasMoreCloudTracks))]
    private Playlist? _playlist;

    [ObservableProperty]
    private bool _isEditingInfo;

    [ObservableProperty]
    private string _editPlaylistName = string.Empty;

    [ObservableProperty]
    private string _editPlaylistDescription = string.Empty;

    [ObservableProperty]
    private bool _hasMoreLocalSlice;

    [ObservableProperty]
    private string _showMoreTracksLabel = string.Empty;

    [ObservableProperty]
    private bool _isLoadingMoreCloud;

    public ObservableCollection<Song> DisplayedTracks { get; } = new();

    public bool CanDeletePlaylist => Playlist?.CanDelete == true;
    public bool CanEditPlaylistTracks => Playlist?.CanEditTracks == true;
    public bool CanReorderTracks => Playlist?.Origin == PlaylistOrigin.UserCustom;
    public bool CanRenamePlaylist => Playlist?.CanRename == true;
    public bool IsCloudReadOnly => Playlist?.IsCloudReadOnly == true;
    public bool HasMoreCloudTracks => Playlist?.HasMoreTracks == true;
    public bool CanPlayTracks => Playlist is { Tracks.Count: > 0 };
    public bool IsUnavailable => _hasAttemptedLoad && !IsBusy && Playlist is null;

    public string OriginNoticeText => Playlist?.Origin switch
    {
        PlaylistOrigin.YouTubeSynced => "云端只读歌单（youtube.readonly）：不可删除或修改 YouTube 账号上的原曲目；支持「从本应用隐藏」或「另存为可编辑副本」。",
        PlaylistOrigin.YouTubeLiked => "云端同步列表：取消红心仅在本应用内取消收藏并移出列表，不会改动 YouTube 账号上的原点赞状态。",
        PlaylistOrigin.LocalSystem => "本地自动汇总清单：从此列表移除歌曲仅移出软件索引（右键可将源文件移至系统回收站）。",
        PlaylistOrigin.Curated => "官方/推荐只读歌单：不可直接改动原榜单曲目，可点击「另存为本地歌单」后自由增删排序。",
        _ => string.Empty
    };

    public bool HasOriginNotice => !string.IsNullOrWhiteSpace(OriginNoticeText);

    public string DeletePlaylistActionLabel => Playlist?.Origin switch
    {
        PlaylistOrigin.YouTubeSynced or PlaylistOrigin.YouTubeLiked or PlaylistOrigin.LocalSystem => "从资料库隐藏",
        _ => "删除播放清单"
    };

    public string PinActionLabel => Playlist is not null && CatalogDataService.IsPinned(Playlist.Id, AppSection.PlaylistDetail)
        ? "已置顶"
        : "置顶到侧边栏";

    public override void RefreshPinState() => OnPropertyChanged(nameof(PinActionLabel));

    public PlaylistViewModel(
        ICatalogDataService catalogDataService,
        IPlaybackService playbackService,
        IQueueService queueService,
        INavigationService navigationService)
        : base(catalogDataService, playbackService, queueService, navigationService)
    {
    }

    protected override IEnumerable<Song>? GetSongPlaybackContext(Song song) => Playlist?.Tracks;

    public async Task LoadPlaylistAsync(string playlistId, CancellationToken cancellationToken = default)
    {
        _activePlaylistId = playlistId;
        _trackDisplayLimit = TrackBatchSize;
        IsEditingInfo = false;
        IsBusy = true;
        _hasAttemptedLoad = false;
        ErrorMessage = string.Empty;
        OnPropertyChanged(nameof(IsUnavailable));
        try
        {
            Playlist = await CatalogDataService.GetPlaylistAsync(playlistId, cancellationToken);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Playlist = null;
            ErrorMessage = $"加载播放列表失败：{ex.Message}";
        }
        finally
        {
            _hasAttemptedLoad = true;
            IsBusy = false;
            OnPropertyChanged(nameof(IsUnavailable));
            PlayAllCommand.NotifyCanExecuteChanged();
            ShuffleAllCommand.NotifyCanExecuteChanged();
        }
    }

    partial void OnPlaylistChanged(Playlist? value) => RebuildDisplayedTracksSlice();

    [RelayCommand]
    private void GoBackToLibrary() => NavigationService.NavigateTo(AppSection.LibraryPlaylists);

    [RelayCommand(CanExecute = nameof(CanPlayTracks))]
    private async Task PlayAllAsync()
    {
        if (Playlist is not null)
        {
            await PlaybackService.PlayPlaylistAsync(Playlist, shuffle: false);
        }
    }

    [RelayCommand(CanExecute = nameof(CanPlayTracks))]
    private async Task ShuffleAllAsync()
    {
        if (Playlist is not null)
        {
            await PlaybackService.PlayPlaylistAsync(Playlist, shuffle: true);
        }
    }

    [RelayCommand]
    private void ShowMoreLocalTracks()
    {
        if (Playlist is null || Playlist.Tracks.Count <= DisplayedTracks.Count)
        {
            HasMoreLocalSlice = false;
            return;
        }

        _trackDisplayLimit += TrackBatchSize;
        AppendDisplayedTrackBatch();
    }

    [RelayCommand]
    private async Task LoadMoreCloudTracksAsync()
    {
        if (Playlist is null || !Playlist.HasMoreTracks || IsLoadingMoreCloud)
        {
            return;
        }

        IsLoadingMoreCloud = true;
        ErrorMessage = string.Empty;
        try
        {
            var previousCount = Playlist.Tracks.Count;
            var updated = await CatalogDataService.LoadMorePlaylistTracksAsync(Playlist.Id);
            if (updated is not null)
            {
                _trackDisplayLimit = Math.Max(_trackDisplayLimit, Math.Max(previousCount, updated.Tracks.Count));
                Playlist = updated;
            }
        }
        catch (Exception ex)
        {
            ErrorMessage = $"加载更多云端曲目失败：{ex.Message}";
        }
        finally
        {
            IsLoadingMoreCloud = false;
        }
    }

    [RelayCommand]
    private void ToggleEditInfo()
    {
        if (!CanRenamePlaylist || Playlist is null)
        {
            return;
        }

        IsEditingInfo = !IsEditingInfo;
        if (IsEditingInfo)
        {
            EditPlaylistName = Playlist.Name;
            EditPlaylistDescription = Playlist.Description;
        }
    }

    [RelayCommand]
    private async Task SavePlaylistInfoAsync()
    {
        if (Playlist is null || !CanRenamePlaylist || string.IsNullOrWhiteSpace(EditPlaylistName))
        {
            return;
        }

        var playlistId = Playlist.Id;
        await CatalogDataService.RenamePlaylistAsync(playlistId, EditPlaylistName, EditPlaylistDescription);
        IsEditingInfo = false;
        Playlist = await CatalogDataService.GetPlaylistAsync(playlistId);
    }

    [RelayCommand]
    private async Task DuplicateToCustomPlaylistAsync()
    {
        if (Playlist is null)
        {
            return;
        }

        var copy = await CatalogDataService.CreatePlaylistAsync(
            $"{Playlist.Name}（本地副本）",
            Playlist.Description,
            Playlist.Tracks);
        NavigationService.NavigateTo(AppSection.PlaylistDetail, copy.Id);
    }

    [RelayCommand]
    private async Task MoveSongUpAsync(Song? song)
    {
        if (Playlist is null || song is null || !CanReorderTracks)
        {
            return;
        }

        var playlistId = Playlist.Id;
        await CatalogDataService.MoveSongInPlaylistAsync(playlistId, song.Id, -1);
        Playlist = await CatalogDataService.GetPlaylistAsync(playlistId);
    }

    [RelayCommand]
    private async Task MoveSongDownAsync(Song? song)
    {
        if (Playlist is null || song is null || !CanReorderTracks)
        {
            return;
        }

        var playlistId = Playlist.Id;
        await CatalogDataService.MoveSongInPlaylistAsync(playlistId, song.Id, 1);
        Playlist = await CatalogDataService.GetPlaylistAsync(playlistId);
    }

    private void RebuildDisplayedTracksSlice()
    {
        DisplayedTracks.Clear();
        if (Playlist is null)
        {
            HasMoreLocalSlice = false;
            ShowMoreTracksLabel = string.Empty;
            return;
        }

        AppendDisplayedTrackBatch();
    }

    private void AppendDisplayedTrackBatch()
    {
        if (Playlist is null)
        {
            return;
        }

        var tracks = Playlist.Tracks;
        var targetCount = Math.Min(_trackDisplayLimit, tracks.Count);
        for (var i = DisplayedTracks.Count; i < targetCount; i++)
        {
            DisplayedTracks.Add(tracks[i]);
        }

        var remaining = Math.Max(0, tracks.Count - DisplayedTracks.Count);
        HasMoreLocalSlice = remaining > 0;
        ShowMoreTracksLabel = remaining > 0
            ? $"展开更多曲目（已显示 {DisplayedTracks.Count}/{tracks.Count} 首）"
            : string.Empty;
    }

    [RelayCommand]
    private async Task RemoveSongFromPlaylistAsync(Song? song)
    {
        if (Playlist is null || song is null)
        {
            return;
        }

        if (string.Equals(Playlist.Id, "local_pl_all", StringComparison.Ordinal))
        {
            await StopPlaybackAndRemoveFromQueueAsync(song.Id);
        }

        var playlistId = Playlist.Id;
        await CatalogDataService.RemoveSongFromPlaylistAsync(playlistId, song.Id);
        Playlist = await CatalogDataService.GetPlaylistAsync(playlistId);
    }

    protected override async Task OnSongLoveToggledAsync(Song song)
    {
        if (Playlist is { Id: "local_pl_fav" or "yt_pl_liked" })
        {
            Playlist = await CatalogDataService.GetPlaylistAsync(Playlist.Id);
        }
    }

    protected override async Task OnLocalTrackRemovedAsync(Song song)
    {
        if (Playlist is not null)
        {
            Playlist = await CatalogDataService.GetPlaylistAsync(Playlist.Id);
        }
    }

    protected override Task OnPlaylistDeletedAsync(Playlist playlist)
    {
        if (string.Equals(Playlist?.Id ?? _activePlaylistId, playlist.Id, StringComparison.Ordinal))
        {
            Playlist = null;
            NavigationService.NavigateTo(AppSection.LibraryPlaylists);
        }

        return Task.CompletedTask;
    }
}
