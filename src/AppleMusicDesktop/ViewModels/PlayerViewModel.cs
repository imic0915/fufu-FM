using System.Collections.ObjectModel;
using AppleMusicDesktop.Helpers;
using AppleMusicDesktop.Models;
using AppleMusicDesktop.Services.Interfaces;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AppleMusicDesktop.ViewModels;

public sealed partial class PlayerViewModel : ViewModelBase, IDisposable
{
    private readonly IPlaybackService _playbackService;
    private readonly IQueueService _queueService;
    private readonly ICatalogDataService _catalogDataService;
    private bool _disposed;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCurrentSong))]
    [NotifyPropertyChangedFor(nameof(CanSeek))]
    private Song? _currentSong;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPlaying))]
    private PlaybackStatus _status = PlaybackStatus.Stopped;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PositionSeconds))]
    private TimeSpan _position = TimeSpan.Zero;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DurationSeconds))]
    [NotifyPropertyChangedFor(nameof(CanSeek))]
    private TimeSpan _duration = TimeSpan.Zero;

    [ObservableProperty]
    private double _volume = 0.75;

    [ObservableProperty]
    private bool _isMuted;

    [ObservableProperty]
    private RepeatMode _repeatMode = RepeatMode.Off;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsShuffleEnabled))]
    private ShuffleMode _shuffleMode = ShuffleMode.Off;

    [ObservableProperty]
    private bool _isQueueDrawerOpen;

    [ObservableProperty]
    private bool _isLyricsDrawerOpen;

    [ObservableProperty]
    private bool _isNowPlayingOpen;

    [ObservableProperty]
    private bool _isNowPlayingLyricsVisible = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStatusNotice))]
    private string _statusNotice = string.Empty;

    public bool HasStatusNotice => !string.IsNullOrWhiteSpace(StatusNotice);

    public ObservableCollection<QueueItem> QueueItems => _queueService.Items;
    public bool HasQueueItems => QueueItems.Count > 0;
    public bool HasCurrentSong => CurrentSong is not null;
    public bool CanSeek => HasCurrentSong && Duration > TimeSpan.Zero;
    public bool IsPlaying => Status == PlaybackStatus.Playing;
    public bool IsShuffleEnabled => ShuffleMode == ShuffleMode.Songs;
    public double PositionSeconds => Position.TotalSeconds;
    public double DurationSeconds => Math.Max(1.0, Duration.TotalSeconds);

    public PlayerViewModel(
        IPlaybackService playbackService,
        IQueueService queueService,
        ICatalogDataService catalogDataService)
    {
        _playbackService = playbackService;
        _queueService = queueService;
        _catalogDataService = catalogDataService;

        _playbackService.SnapshotChanged += OnPlaybackSnapshotChanged;
        _queueService.QueueChanged += OnQueueChanged;
        _catalogDataService.SongLoveChanged += OnCatalogSongLoveChanged;

        ApplySnapshot(_playbackService.Snapshot);
    }

    private void OnPlaybackSnapshotChanged(object? sender, PlaybackSnapshot snapshot) => ApplySnapshot(snapshot);
    private void OnQueueChanged(object? sender, EventArgs e) => OnPropertyChanged(nameof(HasQueueItems));
    private void OnCatalogSongLoveChanged(object? sender, (string SongId, bool IsLoved) args) =>
        SyncSongLoveAcrossPlayer(args.SongId, args.IsLoved);

    [RelayCommand]
    private Task TogglePlayPauseAsync() => _playbackService.TogglePlayPauseAsync();

    [RelayCommand]
    private Task NextAsync() => _playbackService.NextAsync();

    [RelayCommand]
    private Task PreviousAsync() => _playbackService.PreviousAsync();

    [RelayCommand]
    private Task SeekSecondsAsync(double seconds) =>
        _playbackService.SeekAsync(TimeSpan.FromSeconds(Math.Max(0, seconds)));

    [RelayCommand]
    private Task SetVolumeAsync(double value) => _playbackService.SetVolumeAsync(value);

    [RelayCommand]
    private Task ToggleMuteAsync() => _playbackService.ToggleMuteAsync();

    [RelayCommand]
    private Task ToggleShuffleAsync() => _playbackService.ToggleShuffleAsync();

    [RelayCommand]
    private Task CycleRepeatAsync() => _playbackService.CycleRepeatModeAsync();

    [RelayCommand]
    private async Task ToggleCurrentLoveAsync()
    {
        if (CurrentSong is null)
        {
            return;
        }

        try
        {
            await _catalogDataService.ToggleSongLoveStateAsync(CurrentSong);
        }
        catch (Exception ex)
        {
            StatusNotice = $"更新喜爱状态失败：{ex.Message}";
        }
    }

    private void SyncSongLoveAcrossPlayer(string songId, bool isLoved)
    {
        UiDispatcherHelper.Run(() =>
        {
            if (CurrentSong is not null && string.Equals(CurrentSong.Id, songId, StringComparison.Ordinal))
            {
                CurrentSong.IsLoved = isLoved;
            }

            foreach (var item in QueueItems)
            {
                if (string.Equals(item.Song.Id, songId, StringComparison.Ordinal))
                {
                    item.Song.IsLoved = isLoved;
                }
            }
        });
    }

    [RelayCommand]
    private void ToggleQueueDrawer()
    {
        IsQueueDrawerOpen = !IsQueueDrawerOpen;
        if (IsQueueDrawerOpen)
        {
            IsLyricsDrawerOpen = false;
        }
    }

    [RelayCommand]
    private void ToggleLyricsDrawer()
    {
        IsLyricsDrawerOpen = !IsLyricsDrawerOpen;
        if (IsLyricsDrawerOpen)
        {
            IsQueueDrawerOpen = false;
        }
    }

    [RelayCommand]
    private void OpenNowPlaying()
    {
        IsNowPlayingOpen = true;
    }

    [RelayCommand]
    private void CloseNowPlaying()
    {
        IsNowPlayingOpen = false;
    }

    [RelayCommand]
    private Task RemoveQueueItemAsync(QueueItem? item)
        => item is null ? Task.CompletedTask : _playbackService.RemoveQueueItemAsync(item);

    [RelayCommand]
    private void ClearUpcomingQueue() => _queueService.ClearUpcoming();

    [RelayCommand]
    private Task PlayQueueIndexAsync(int index) => _playbackService.PlayQueueIndexAsync(index);

    [RelayCommand]
    private void DismissStatusNotice() => StatusNotice = string.Empty;

    public void MoveQueueItem(int oldIndex, int newIndex) => _queueService.MoveItem(oldIndex, newIndex);

    private void ApplySnapshot(PlaybackSnapshot snapshot)
    {
        CurrentSong = snapshot.CurrentSong;
        Status = snapshot.Status;
        Position = snapshot.Position;
        Duration = snapshot.Duration;
        Volume = snapshot.Volume;
        IsMuted = snapshot.IsMuted;
        RepeatMode = snapshot.RepeatMode;
        ShuffleMode = snapshot.ShuffleMode;
        StatusNotice = snapshot.StatusMessage;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _playbackService.SnapshotChanged -= OnPlaybackSnapshotChanged;
        _queueService.QueueChanged -= OnQueueChanged;
        _catalogDataService.SongLoveChanged -= OnCatalogSongLoveChanged;
    }
}
