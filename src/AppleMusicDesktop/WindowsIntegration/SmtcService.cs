using System.IO;
using System.Runtime.InteropServices;
using AppleMusicDesktop.Models;
using AppleMusicDesktop.Services.Interfaces;
using Windows.Media;
using Windows.Storage;
using Windows.Storage.Streams;
using WinRT;

namespace AppleMusicDesktop.WindowsIntegration;

/// <summary>
/// Integrates Windows System Media Transport Controls (SMTC) via Win32 HWND interop
/// so the Windows 11 media flyout and hardware media keys control the active playback pipeline.
/// </summary>
public sealed class SmtcService : ISmtcService
{
    private readonly IPlaybackService _playbackService;
    private readonly IArtworkCacheService _artworkCacheService;
    private readonly object _sync = new();

    private SystemMediaTransportControls? _smtc;
    private CancellationTokenSource? _artworkCts;
    private string _lastSongKey = string.Empty;
    private string _lastArtworkUrl = string.Empty;
    private DateTime _lastTimelineUpdateUtc = DateTime.MinValue;
    private TimeSpan _lastTimelinePosition = TimeSpan.MinValue;
    private bool _isEnabled = true;
    private bool _disposed;

    public SmtcService(IPlaybackService playbackService, IArtworkCacheService artworkCacheService)
    {
        _playbackService = playbackService;
        _artworkCacheService = artworkCacheService;
    }

    public bool IsInitialized => _smtc is not null;
    public bool IsEnabled => _isEnabled;
    public string StatusMessage { get; private set; } = "SMTC 尚未初始化。";

    public void Initialize(IntPtr windowHandle)
    {
        if (_disposed || _smtc is not null)
        {
            return;
        }

        if (windowHandle == IntPtr.Zero)
        {
            StatusMessage = "未提供有效窗口句柄，SMTC 未启用。";
            return;
        }

        try
        {
            _smtc = SystemMediaTransportControlsInterop.GetForWindow(windowHandle);

            _smtc.IsEnabled = _isEnabled;
            _smtc.IsPlayEnabled = true;
            _smtc.IsPauseEnabled = true;
            _smtc.IsStopEnabled = true;
            _smtc.IsNextEnabled = false;
            _smtc.IsPreviousEnabled = false;

            _smtc.ButtonPressed += OnButtonPressed;
            _smtc.PlaybackPositionChangeRequested += OnPlaybackPositionChangeRequested;
            _playbackService.SnapshotChanged += OnPlaybackSnapshotChanged;

            StatusMessage = _isEnabled ? "Windows SMTC 已连接。" : "Windows SMTC 已连接（当前在设置中关闭）。";
            ApplySnapshot(_playbackService.Snapshot);
        }
        catch (Exception ex)
        {
            _smtc = null;
            StatusMessage = $"SMTC 初始化失败: {ex.Message}";
        }
    }

    public void SetEnabled(bool enabled)
    {
        _isEnabled = enabled;
        if (_disposed || _smtc is null)
        {
            StatusMessage = enabled ? "Windows SMTC 将在窗口就绪后启用。" : "Windows SMTC 已在设置中关闭。";
            return;
        }

        try
        {
            _smtc.IsEnabled = enabled;
            if (enabled)
            {
                _lastSongKey = string.Empty;
                ApplySnapshot(_playbackService.Snapshot);
                StatusMessage = "Windows SMTC 已启用。";
            }
            else
            {
                StatusMessage = "Windows SMTC 已在设置中关闭。";
            }
        }
        catch (Exception ex)
        {
            StatusMessage = $"更新 SMTC 状态失败: {ex.Message}";
        }
    }

    internal static MediaPlaybackStatus MapPlaybackStatus(PlaybackStatus status, bool hasCurrentSong = true)
    {
        if (!hasCurrentSong && status == PlaybackStatus.Stopped)
        {
            return MediaPlaybackStatus.Closed;
        }

        return status switch
        {
            PlaybackStatus.Playing => MediaPlaybackStatus.Playing,
            PlaybackStatus.Paused => MediaPlaybackStatus.Paused,
            PlaybackStatus.Buffering => MediaPlaybackStatus.Changing,
            _ => MediaPlaybackStatus.Stopped
        };
    }

    internal static bool ShouldInvokeToggleForButton(SystemMediaTransportControlsButton button, PlaybackStatus currentStatus)
    {
        return button switch
        {
            SystemMediaTransportControlsButton.Play =>
                currentStatus != PlaybackStatus.Playing && currentStatus != PlaybackStatus.Buffering,
            SystemMediaTransportControlsButton.Pause =>
                currentStatus == PlaybackStatus.Playing || currentStatus == PlaybackStatus.Buffering,
            _ => false
        };
    }

    private void OnPlaybackSnapshotChanged(object? sender, PlaybackSnapshot snapshot)
    {
        ApplySnapshot(snapshot);
    }

    private void ApplySnapshot(PlaybackSnapshot snapshot)
    {
        if (_disposed || _smtc is null)
        {
            return;
        }

        try
        {
            _smtc.IsEnabled = _isEnabled;
            if (!_isEnabled)
            {
                return;
            }

            var currentSong = snapshot.CurrentSong;
            var hasSong = currentSong is not null;

            _smtc.PlaybackStatus = MapPlaybackStatus(snapshot.Status, hasSong);
            _smtc.IsPlayEnabled = hasSong;
            _smtc.IsPauseEnabled = hasSong;
            _smtc.IsStopEnabled = hasSong;
            _smtc.IsNextEnabled = hasSong;
            _smtc.IsPreviousEnabled = hasSong;

            var songKey = currentSong is null
                ? string.Empty
                : $"{currentSong.Id}|{currentSong.Title}|{currentSong.ArtistName}|{currentSong.AlbumTitle}|{currentSong.ArtworkUrl}";
            var songChanged = !string.Equals(_lastSongKey, songKey, StringComparison.Ordinal);

            if (songChanged)
            {
                _lastSongKey = songKey;
                UpdateDisplayMetadata(currentSong);
            }

            UpdateTimelineThrottled(snapshot, songChanged);
        }
        catch
        {
            // Keep playback resilient even if Windows Shell / SMTC session restarts temporarily.
        }
    }

    private void UpdateDisplayMetadata(Song? song)
    {
        if (_smtc is null || _disposed)
        {
            return;
        }

        var updater = _smtc.DisplayUpdater;
        if (song is null)
        {
            CancelPendingArtworkUpdate();
            _lastArtworkUrl = string.Empty;
            updater.ClearAll();
            updater.Update();
            return;
        }

        updater.Type = MediaPlaybackType.Music;
        updater.MusicProperties.Title = song.Title ?? string.Empty;
        updater.MusicProperties.Artist = song.ArtistName ?? string.Empty;
        updater.MusicProperties.AlbumTitle = string.IsNullOrWhiteSpace(song.AlbumTitle)
            ? song.ArtistName ?? string.Empty
            : song.AlbumTitle;

        var artworkUrl = song.ArtworkUrl ?? string.Empty;
        var artworkChanged = !string.Equals(_lastArtworkUrl, artworkUrl, StringComparison.Ordinal);
        if (artworkChanged)
        {
            _lastArtworkUrl = artworkUrl;
            updater.Thumbnail = null;
            updater.Update();

            CancelPendingArtworkUpdate();
            if (!string.IsNullOrWhiteSpace(artworkUrl))
            {
                var cts = new CancellationTokenSource();
                lock (_sync)
                {
                    _artworkCts = cts;
                }

                var expectedSongKey = _lastSongKey;
                _ = UpdateArtworkThumbnailAsync(artworkUrl, expectedSongKey, cts.Token);
            }
        }
        else
        {
            updater.Update();
        }
    }

    private async Task UpdateArtworkThumbnailAsync(
        string artworkUrl,
        string expectedSongKey,
        CancellationToken cancellationToken)
    {
        try
        {
            var localPath = await _artworkCacheService.GetOrFetchArtworkFileAsync(artworkUrl, cancellationToken)
                .ConfigureAwait(false);
            if (cancellationToken.IsCancellationRequested ||
                _disposed ||
                _smtc is null ||
                string.IsNullOrWhiteSpace(localPath) ||
                !File.Exists(localPath) ||
                !string.Equals(_lastSongKey, expectedSongKey, StringComparison.Ordinal))
            {
                return;
            }

            var storageFile = await StorageFile.GetFileFromPathAsync(localPath);
            if (cancellationToken.IsCancellationRequested ||
                _disposed ||
                _smtc is null ||
                !string.Equals(_lastSongKey, expectedSongKey, StringComparison.Ordinal))
            {
                return;
            }

            var updater = _smtc.DisplayUpdater;
            updater.Thumbnail = RandomAccessStreamReference.CreateFromFile(storageFile);
            updater.Update();
        }
        catch
        {
            // Artwork fetch or WinRT stream failures are non-fatal for SMTC playback state.
        }
    }

    private void UpdateTimelineThrottled(PlaybackSnapshot snapshot, bool force)
    {
        if (_smtc is null || _disposed)
        {
            return;
        }

        var now = DateTime.UtcNow;
        var positionJump = Math.Abs((snapshot.Position - _lastTimelinePosition).TotalSeconds) >= 1.5;
        if (!force && !positionJump && (now - _lastTimelineUpdateUtc) < TimeSpan.FromMilliseconds(500))
        {
            return;
        }

        _lastTimelineUpdateUtc = now;
        _lastTimelinePosition = snapshot.Position;

        var endTime = snapshot.Duration > TimeSpan.Zero
            ? snapshot.Duration
            : (snapshot.CurrentSong?.Duration ?? TimeSpan.Zero);
        var position = snapshot.Position < TimeSpan.Zero ? TimeSpan.Zero : snapshot.Position;
        if (endTime > TimeSpan.Zero && position > endTime)
        {
            position = endTime;
        }

        var timeline = new SystemMediaTransportControlsTimelineProperties
        {
            StartTime = TimeSpan.Zero,
            MinSeekTime = TimeSpan.Zero,
            Position = position,
            EndTime = endTime,
            MaxSeekTime = endTime
        };

        _smtc.UpdateTimelineProperties(timeline);
    }

    private async void OnButtonPressed(SystemMediaTransportControls sender, SystemMediaTransportControlsButtonPressedEventArgs args)
    {
        if (_disposed || !_isEnabled)
        {
            return;
        }

        try
        {
            var snapshot = _playbackService.Snapshot;
            switch (args.Button)
            {
                case SystemMediaTransportControlsButton.Play:
                    if (ShouldInvokeToggleForButton(SystemMediaTransportControlsButton.Play, snapshot.Status))
                    {
                        await _playbackService.TogglePlayPauseAsync().ConfigureAwait(false);
                    }
                    break;

                case SystemMediaTransportControlsButton.Pause:
                    if (ShouldInvokeToggleForButton(SystemMediaTransportControlsButton.Pause, snapshot.Status))
                    {
                        await _playbackService.TogglePlayPauseAsync().ConfigureAwait(false);
                    }
                    break;

                case SystemMediaTransportControlsButton.Next:
                    await _playbackService.NextAsync().ConfigureAwait(false);
                    break;

                case SystemMediaTransportControlsButton.Previous:
                    await _playbackService.PreviousAsync().ConfigureAwait(false);
                    break;

                case SystemMediaTransportControlsButton.Stop:
                    if (snapshot.CurrentSong is not null)
                    {
                        await _playbackService.StopIfSongActiveAsync(snapshot.CurrentSong.Id).ConfigureAwait(false);
                    }
                    break;
            }
        }
        catch
        {
            // Ignore transient playback command exceptions triggered by system hotkeys.
        }
    }

    private async void OnPlaybackPositionChangeRequested(
        SystemMediaTransportControls sender,
        PlaybackPositionChangeRequestedEventArgs args)
    {
        if (_disposed || !_isEnabled)
        {
            return;
        }

        try
        {
            await _playbackService.SeekAsync(args.RequestedPlaybackPosition).ConfigureAwait(false);
        }
        catch
        {
            // Ignore transient seek failures from Windows media overlay.
        }
    }

    private void CancelPendingArtworkUpdate()
    {
        lock (_sync)
        {
            _artworkCts?.Cancel();
            _artworkCts?.Dispose();
            _artworkCts = null;
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        CancelPendingArtworkUpdate();

        _playbackService.SnapshotChanged -= OnPlaybackSnapshotChanged;
        if (_smtc is not null)
        {
            try
            {
                _smtc.ButtonPressed -= OnButtonPressed;
                _smtc.PlaybackPositionChangeRequested -= OnPlaybackPositionChangeRequested;
                _smtc.PlaybackStatus = MediaPlaybackStatus.Closed;
                _smtc.IsEnabled = false;
            }
            catch
            {
                // Best-effort SMTC teardown.
            }

            _smtc = null;
        }
    }
}
