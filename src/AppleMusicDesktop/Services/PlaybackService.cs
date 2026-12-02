using System.IO;
using System.Windows;
using System.Windows.Threading;
using AppleMusicDesktop.Helpers;
using AppleMusicDesktop.Models;
using AppleMusicDesktop.Services.Interfaces;

namespace AppleMusicDesktop.Services;

/// <summary>
/// Unified 3-mode playback orchestrator routing transparently between:
/// 1) Local audio files via ILocalAudioEngine (WinRT Media Foundation)
/// 2) YouTube Music / YouTube official tracks via IYouTubeBridgeService (WebView2 IFrame API)
/// 3) Structural UI preview tracks (when neither local path nor YouTube Video ID is present)
/// </summary>
public sealed class PlaybackService : IPlaybackService, IDisposable
{
    private readonly IQueueService _queueService;
    private readonly ISettingsService _settingsService;
    private readonly ILocalAudioEngine? _localAudioEngine;
    private readonly IYouTubeBridgeService? _youTubeBridge;
    private readonly DispatcherTimer? _progressTimer;
    private readonly object _transitionLock = new();
    private CancellationTokenSource? _transitionCts;
    private CancellationTokenSource? _volumeSaveCts;
    private long _transitionSequence;
    private int _isAdvancing;
    private DateTime _lastTickUtc;
    private double _volumeBeforeMute;

    public PlaybackSnapshot Snapshot { get; private set; }
    public event EventHandler<PlaybackSnapshot>? SnapshotChanged;

    public PlaybackService(
        IQueueService queueService,
        ISettingsService settingsService,
        ILocalAudioEngine? localAudioEngine = null,
        IYouTubeBridgeService? youTubeBridge = null)
    {
        _queueService = queueService;
        _settingsService = settingsService;
        _localAudioEngine = localAudioEngine;
        _youTubeBridge = youTubeBridge;

        var initialVol = Math.Clamp(_settingsService.Options.Volume, 0.0, 1.0);
        _volumeBeforeMute = initialVol > 0 ? initialVol : 0.75;

        Snapshot = new PlaybackSnapshot(
            CurrentSong: null,
            Status: PlaybackStatus.Stopped,
            Position: TimeSpan.Zero,
            Duration: TimeSpan.Zero,
            Volume: initialVol,
            IsMuted: initialVol <= 0.001,
            RepeatMode: RepeatMode.Off,
            ShuffleMode: ShuffleMode.Off);

        if (_localAudioEngine is not null)
        {
            _localAudioEngine.MediaOpened += OnLocalEngineMediaOpened;
            _localAudioEngine.MediaEnded += OnEngineMediaEnded;
            _localAudioEngine.MediaFailed += OnLocalEngineMediaFailed;
        }

        if (_youTubeBridge is not null)
        {
            _youTubeBridge.PlaybackStateChanged += OnYouTubeStateChanged;
            _youTubeBridge.PlaybackPositionUpdated += OnYouTubePositionUpdated;
            _youTubeBridge.PlaybackEnded += OnYouTubePlaybackEnded;
            _youTubeBridge.PlaybackErrorOccurred += OnYouTubePlaybackError;
        }

        if (UiDispatcherHelper.CanUseDispatcher(Application.Current?.Dispatcher))
        {
            _progressTimer = new DispatcherTimer(
                TimeSpan.FromMilliseconds(50),
                DispatcherPriority.Render,
                OnProgressTimerTick,
                Application.Current!.Dispatcher);
            _progressTimer.Stop();
        }
    }

    private bool IsLocalTrackActive =>
        Snapshot.CurrentSong is { IsLocalFile: true } && _localAudioEngine is not null;

    private bool IsYouTubeTrackActive =>
        Snapshot.CurrentSong is { IsYouTubeTrack: true, IsLocalFile: false } && _youTubeBridge is not null;

    public async Task PlaySongAsync(Song song, IEnumerable<Song>? contextTracks = null, CancellationToken cancellationToken = default)
    {
        var tracks = contextTracks?.ToList() ?? [song];
        var index = tracks.FindIndex(s => s.Id == song.Id);
        if (index < 0)
        {
            tracks.Insert(0, song);
            index = 0;
        }

        _queueService.SetQueue(tracks, index);
        if (Snapshot.ShuffleMode == ShuffleMode.Songs)
        {
            _queueService.ApplyShuffleMode(ShuffleMode.Songs);
        }

        await StartTrackAsync(song, cancellationToken).ConfigureAwait(false);
    }

    public async Task PlayAlbumAsync(Album album, bool shuffle = false, CancellationToken cancellationToken = default)
    {
        if (album.Tracks.Count == 0)
        {
            return;
        }

        await PlayCollectionAsync(album.Tracks, shuffle, cancellationToken).ConfigureAwait(false);
    }

    public async Task PlayPlaylistAsync(Playlist playlist, bool shuffle = false, CancellationToken cancellationToken = default)
    {
        if (playlist.Tracks.Count == 0)
        {
            return;
        }

        await PlayCollectionAsync(playlist.Tracks, shuffle, cancellationToken).ConfigureAwait(false);
    }

    private async Task PlayCollectionAsync(IReadOnlyList<Song> sourceTracks, bool shuffle, CancellationToken cancellationToken)
    {
        var startIndex = shuffle ? Random.Shared.Next(sourceTracks.Count) : 0;
        Snapshot = Snapshot with { ShuffleMode = shuffle ? ShuffleMode.Songs : ShuffleMode.Off };
        _queueService.SetQueue(sourceTracks, startIndex);
        if (shuffle)
        {
            _queueService.ApplyShuffleMode(ShuffleMode.Songs);
        }

        var firstTrack = _queueService.CurrentItem?.Song ?? sourceTracks[startIndex];
        await StartTrackAsync(firstTrack, cancellationToken).ConfigureAwait(false);
    }

    public async Task TogglePlayPauseAsync(CancellationToken cancellationToken = default)
    {
        if (Snapshot.CurrentSong is null)
        {
            return;
        }

        if (Snapshot.Status == PlaybackStatus.Playing)
        {
            if (IsLocalTrackActive)
            {
                _localAudioEngine!.Pause();
            }
            else if (IsYouTubeTrackActive)
            {
                await _youTubeBridge!.PauseAsync(cancellationToken).ConfigureAwait(false);
            }

            StopProgressTimer();
            UpdateSnapshot(Snapshot with { Status = PlaybackStatus.Paused });
            return;
        }

        if (Snapshot.Status is PlaybackStatus.Stopped or PlaybackStatus.Error)
        {
            await StartTrackAsync(Snapshot.CurrentSong, cancellationToken).ConfigureAwait(false);
            return;
        }

        if (IsLocalTrackActive)
        {
            if (!_localAudioEngine!.IsMediaLoaded)
            {
                await StartTrackAsync(Snapshot.CurrentSong, cancellationToken).ConfigureAwait(false);
                return;
            }

            _localAudioEngine.Play();
            StartProgressTimer();
        }
        else if (IsYouTubeTrackActive)
        {
            await _youTubeBridge!.PlayAsync(cancellationToken).ConfigureAwait(false);
        }
        else
        {
            _lastTickUtc = DateTime.UtcNow;
            StartProgressTimer();
        }

        UpdateSnapshot(Snapshot with { Status = PlaybackStatus.Playing });
    }

    public async Task NextAsync(CancellationToken cancellationToken = default)
    {
        if (Interlocked.Exchange(ref _isAdvancing, 1) != 0)
        {
            return;
        }

        try
        {
            StopProgressTimer();
            var nextItem = _queueService.MoveToNext(Snapshot.RepeatMode);
            if (nextItem is not null)
            {
                await StartTrackAsync(nextItem.Song, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                await StopPlaybackCoreAsync(clearCurrentSong: false, cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            Interlocked.Exchange(ref _isAdvancing, 0);
        }
    }

    public async Task PreviousAsync(CancellationToken cancellationToken = default)
    {
        if (Snapshot.Position.TotalSeconds > 3.0 && Snapshot.CurrentSong is not null)
        {
            await SeekAsync(TimeSpan.Zero, cancellationToken).ConfigureAwait(false);
            return;
        }

        var prevItem = _queueService.MoveToPrevious(Snapshot.RepeatMode);
        if (prevItem is not null)
        {
            await StartTrackAsync(prevItem.Song, cancellationToken).ConfigureAwait(false);
        }
    }

    public async Task SeekAsync(TimeSpan position, CancellationToken cancellationToken = default)
    {
        if (Snapshot.CurrentSong is null)
        {
            return;
        }

        var effectiveDuration = Snapshot.Duration > TimeSpan.Zero
            ? Snapshot.Duration
            : (_localAudioEngine?.Duration ?? TimeSpan.Zero);

        var clamped = position < TimeSpan.Zero
            ? TimeSpan.Zero
            : (effectiveDuration > TimeSpan.Zero && position > effectiveDuration)
                ? effectiveDuration
                : position;

        if (IsLocalTrackActive)
        {
            _localAudioEngine!.Seek(clamped);
        }
        else if (IsYouTubeTrackActive)
        {
            await _youTubeBridge!.SeekAsync(clamped.TotalSeconds, cancellationToken).ConfigureAwait(false);
        }

        _lastTickUtc = DateTime.UtcNow;
        UpdateSnapshot(Snapshot with { Position = clamped });
    }

    public async Task SetVolumeAsync(double volume, CancellationToken cancellationToken = default)
    {
        var clamped = Math.Clamp(volume, 0.0, 1.0);
        if (clamped > 0.001)
        {
            _volumeBeforeMute = clamped;
        }

        var muted = clamped <= 0.001;
        _settingsService.Options.Volume = clamped;
        _localAudioEngine?.SetVolume(clamped, muted);
        if (_youTubeBridge is not null)
        {
            await _youTubeBridge.SetVolumeAsync(clamped, muted, cancellationToken).ConfigureAwait(false);
        }

        UpdateSnapshot(Snapshot with { Volume = clamped, IsMuted = muted });
        ScheduleVolumeSettingsSave();
    }

    public async Task ToggleMuteAsync(CancellationToken cancellationToken = default)
    {
        if (Snapshot.IsMuted || Snapshot.Volume <= 0.001)
        {
            var restored = _volumeBeforeMute > 0.05 ? _volumeBeforeMute : 0.75;
            await SetVolumeAsync(restored, cancellationToken).ConfigureAwait(false);
            return;
        }

        _volumeBeforeMute = Snapshot.Volume;
        // Keep Options.Volume as the unmuted target so saving unrelated settings preserves user volume.
        _settingsService.Options.Volume = _volumeBeforeMute;
        _localAudioEngine?.SetVolume(0, isMuted: true);
        if (_youTubeBridge is not null)
        {
            await _youTubeBridge.SetVolumeAsync(0, isMuted: true, cancellationToken).ConfigureAwait(false);
        }

        UpdateSnapshot(Snapshot with { Volume = 0, IsMuted = true });
    }

    public Task ToggleShuffleAsync(CancellationToken cancellationToken = default)
    {
        var next = Snapshot.ShuffleMode == ShuffleMode.Off ? ShuffleMode.Songs : ShuffleMode.Off;
        _queueService.ApplyShuffleMode(next);
        UpdateSnapshot(Snapshot with { ShuffleMode = next });
        return Task.CompletedTask;
    }

    public Task CycleRepeatModeAsync(CancellationToken cancellationToken = default)
    {
        var next = Snapshot.RepeatMode switch
        {
            RepeatMode.Off => RepeatMode.All,
            RepeatMode.All => RepeatMode.One,
            _ => RepeatMode.Off
        };
        UpdateSnapshot(Snapshot with { RepeatMode = next });
        return Task.CompletedTask;
    }

    public async Task PlayQueueIndexAsync(int index, CancellationToken cancellationToken = default)
    {
        var item = _queueService.MoveToIndex(index);
        if (item is not null)
        {
            await StartTrackAsync(item.Song, cancellationToken).ConfigureAwait(false);
        }
    }

    public async Task RemoveQueueItemAsync(QueueItem item, CancellationToken cancellationToken = default)
    {
        var index = _queueService.Items.IndexOf(item);
        if (index < 0)
        {
            return;
        }

        var wasCurrent = ReferenceEquals(_queueService.CurrentItem, item);
        _queueService.RemoveAt(index);

        if (!wasCurrent)
        {
            return;
        }

        var nextItem = _queueService.CurrentItem;
        if (nextItem is not null)
        {
            await StartTrackAsync(nextItem.Song, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await StopPlaybackCoreAsync(clearCurrentSong: true, cancellationToken).ConfigureAwait(false);
        }
    }

    public async Task StopIfSongActiveAsync(string songId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(songId) ||
            !string.Equals(Snapshot.CurrentSong?.Id, songId, StringComparison.Ordinal))
        {
            return;
        }

        await StopPlaybackCoreAsync(clearCurrentSong: true, cancellationToken).ConfigureAwait(false);
    }

    private long BeginTransition(CancellationToken externalToken, out CancellationTokenSource linkedCts)
    {
        lock (_transitionLock)
        {
            _transitionCts?.Cancel();
            _transitionCts?.Dispose();
            _transitionCts = CancellationTokenSource.CreateLinkedTokenSource(externalToken);
            linkedCts = _transitionCts;
            return ++_transitionSequence;
        }
    }

    private bool IsCurrentTransition(long sequence, CancellationToken token) =>
        !token.IsCancellationRequested && sequence == Interlocked.Read(ref _transitionSequence);

    private void CancelPendingTransitions()
    {
        lock (_transitionLock)
        {
            Interlocked.Increment(ref _transitionSequence);
            _transitionCts?.Cancel();
            _transitionCts?.Dispose();
            _transitionCts = null;
        }
    }

    private async Task StopPlaybackCoreAsync(bool clearCurrentSong, CancellationToken cancellationToken)
    {
        CancelPendingTransitions();
        StopProgressTimer();
        _localAudioEngine?.Stop();

        if (_youTubeBridge is not null)
        {
            try
            {
                await _youTubeBridge.StopAsync(cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                // Best-effort bridge stop while releasing active track.
            }
        }

        if (clearCurrentSong)
        {
            _queueService.ClearCurrentSelection();
        }

        UpdateSnapshot(Snapshot with
        {
            CurrentSong = clearCurrentSong ? null : Snapshot.CurrentSong,
            Status = PlaybackStatus.Stopped,
            Position = TimeSpan.Zero,
            Duration = clearCurrentSong ? TimeSpan.Zero : Snapshot.Duration,
            StatusMessage = string.Empty
        });
    }

    private async Task StartTrackAsync(Song song, CancellationToken cancellationToken)
    {
        StopProgressTimer();
        var sequence = BeginTransition(cancellationToken, out var linkedCts);
        var token = linkedCts.Token;
        _lastTickUtc = DateTime.UtcNow;

        if (song.IsLocalFile && _localAudioEngine is not null)
        {
            UpdateSnapshot(Snapshot with
            {
                CurrentSong = song,
                Status = PlaybackStatus.Buffering,
                Position = TimeSpan.Zero,
                Duration = song.Duration,
                StatusMessage = string.Empty
            });

            if (_youTubeBridge is not null)
            {
                try
                {
                    await _youTubeBridge.StopAsync(token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch
                {
                    // Best-effort YouTube stop when switching to local track.
                }
            }

            if (!IsCurrentTransition(sequence, token))
            {
                return;
            }

            try
            {
                await _localAudioEngine.LoadAndPlayAsync(song.FilePath, Snapshot.Volume, Snapshot.IsMuted, token)
                    .ConfigureAwait(false);

                if (!IsCurrentTransition(sequence, token))
                {
                    _localAudioEngine.Stop();
                    return;
                }

                UpdateSnapshot(Snapshot with
                {
                    CurrentSong = song,
                    Status = PlaybackStatus.Playing,
                    Position = TimeSpan.Zero,
                    Duration = song.Duration > TimeSpan.Zero ? song.Duration : _localAudioEngine.Duration,
                    StatusMessage = string.Empty
                });
                StartProgressTimer();
            }
            catch (OperationCanceledException)
            {
                // Superseded by newer track transition or cancellation.
            }
            catch (Exception ex)
            {
                if (!IsCurrentTransition(sequence, token))
                {
                    return;
                }

                _localAudioEngine.Stop();
                UpdateSnapshot(Snapshot with
                {
                    CurrentSong = song,
                    Status = PlaybackStatus.Error,
                    Position = TimeSpan.Zero,
                    Duration = song.Duration,
                    StatusMessage = $"本地音频无法播放：{ex.Message}"
                });
            }

            return;
        }

        _localAudioEngine?.Stop();

        if (song.IsYouTubeTrack && _youTubeBridge is not null)
        {
            UpdateSnapshot(Snapshot with
            {
                CurrentSong = song,
                Status = PlaybackStatus.Buffering,
                Position = TimeSpan.Zero,
                Duration = song.Duration,
                StatusMessage = "正在通过 YouTube 播放器缓冲音频..."
            });

            try
            {
                await _youTubeBridge.PlayVideoAsync(song.YouTubeVideoId, Snapshot.Volume, Snapshot.IsMuted, token)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                if (IsCurrentTransition(sequence, token))
                {
                    UpdateSnapshot(Snapshot with
                    {
                        Status = PlaybackStatus.Error,
                        StatusMessage = $"YouTube 播放启动失败：{ex.Message}"
                    });
                }
            }

            return;
        }

        if (_youTubeBridge is not null)
        {
            try
            {
                await _youTubeBridge.StopAsync(token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch
            {
                // Best-effort bridge stop for structural preview tracks.
            }
        }

        if (!IsCurrentTransition(sequence, token))
        {
            return;
        }

        UpdateSnapshot(Snapshot with
        {
            CurrentSong = song,
            Status = PlaybackStatus.Playing,
            Position = TimeSpan.Zero,
            Duration = song.Duration,
            StatusMessage = "预览示例曲目（无音频文件 · 可导入本地音频或配置 YouTube Key）"
        });
        StartProgressTimer();
    }

    private void OnProgressTimerTick(object? sender, EventArgs e)
    {
        if (Snapshot.Status != PlaybackStatus.Playing || Snapshot.CurrentSong is null || IsYouTubeTrackActive)
        {
            return;
        }

        if (IsLocalTrackActive && _localAudioEngine!.IsMediaLoaded)
        {
            var pos = _localAudioEngine.Position;
            var dur = _localAudioEngine.Duration;
            UpdateSnapshot(Snapshot with
            {
                Position = pos,
                Duration = dur > TimeSpan.Zero ? dur : Snapshot.Duration
            });
            return;
        }

        var now = DateTime.UtcNow;
        var delta = now - _lastTickUtc;
        _lastTickUtc = now;

        var nextPos = Snapshot.Position + delta;
        if (Snapshot.Duration > TimeSpan.Zero && nextPos >= Snapshot.Duration)
        {
            StopProgressTimer();
            _ = AdvanceNextSafeAsync();
            return;
        }

        UpdateSnapshot(Snapshot with { Position = nextPos });
    }

    private async Task AdvanceNextSafeAsync()
    {
        try
        {
            await NextAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            UpdateSnapshot(Snapshot with
            {
                Status = PlaybackStatus.Error,
                StatusMessage = $"自动切歌失败：{ex.Message}"
            });
        }
    }

    private void OnLocalEngineMediaOpened(object? sender, TimeSpan duration)
    {
        UiDispatcherHelper.Run(() =>
        {
            if (IsLocalTrackActive && duration > TimeSpan.Zero && Snapshot.Duration != duration)
            {
                UpdateSnapshot(Snapshot with { Duration = duration });
            }
        });
    }

    private void OnEngineMediaEnded(object? sender, EventArgs e)
    {
        UiDispatcherHelper.RunAsync(async () =>
        {
            if (!IsLocalTrackActive || Snapshot.CurrentSong is null)
            {
                return;
            }

            if (Snapshot.RepeatMode == RepeatMode.One)
            {
                _localAudioEngine!.Seek(TimeSpan.Zero);
                _localAudioEngine.Play();
                UpdateSnapshot(Snapshot with { Position = TimeSpan.Zero, Status = PlaybackStatus.Playing });
                return;
            }

            await NextAsync();
        });
    }

    private void OnLocalEngineMediaFailed(object? sender, string errorMessage)
    {
        UiDispatcherHelper.Run(() =>
        {
            if (!IsLocalTrackActive)
            {
                return;
            }

            StopProgressTimer();
            UpdateSnapshot(Snapshot with { Status = PlaybackStatus.Error, StatusMessage = $"本地音频解码失败：{errorMessage}" });
        });
    }

    private void OnYouTubeStateChanged(object? sender, YouTubeBridgeStateEvent evt)
    {
        UiDispatcherHelper.Run(() =>
        {
            if (!IsYouTubeTrackActive)
            {
                return;
            }

            if (!string.IsNullOrWhiteSpace(evt.VideoId) &&
                !string.Equals(evt.VideoId, Snapshot.CurrentSong!.YouTubeVideoId, StringComparison.Ordinal))
            {
                return;
            }

            var status = evt.State switch
            {
                "playing" => PlaybackStatus.Playing,
                "paused" => PlaybackStatus.Paused,
                "buffering" => PlaybackStatus.Buffering,
                "ended" => Snapshot.Status,
                _ => Snapshot.Status
            };

            var notice = status switch
            {
                PlaybackStatus.Playing => string.Empty,
                PlaybackStatus.Buffering => "正在缓冲 YouTube 音频...",
                _ => Snapshot.StatusMessage
            };

            var dur = evt.DurationSeconds > 0 ? TimeSpan.FromSeconds(evt.DurationSeconds) : Snapshot.Duration;
            var pos = status == PlaybackStatus.Buffering && Snapshot.Position == TimeSpan.Zero
                ? TimeSpan.Zero
                : (evt.PositionSeconds >= 0 ? TimeSpan.FromSeconds(evt.PositionSeconds) : Snapshot.Position);
            UpdateSnapshot(Snapshot with { Status = status, Position = pos, Duration = dur, StatusMessage = notice });
        });
    }

    private void OnYouTubePositionUpdated(object? sender, YouTubeBridgePositionEvent info)
    {
        UiDispatcherHelper.Run(() =>
        {
            if (!IsYouTubeTrackActive)
            {
                return;
            }

            if (Snapshot.Status is not (PlaybackStatus.Playing or PlaybackStatus.Buffering))
            {
                return;
            }

            if (!string.IsNullOrWhiteSpace(info.VideoId) &&
                !string.Equals(info.VideoId, Snapshot.CurrentSong!.YouTubeVideoId, StringComparison.Ordinal))
            {
                return;
            }

            var pos = TimeSpan.FromSeconds(Math.Max(0, info.PositionSeconds));
            var dur = info.DurationSeconds > 0 ? TimeSpan.FromSeconds(info.DurationSeconds) : Snapshot.Duration;
            UpdateSnapshot(Snapshot with
            {
                Status = PlaybackStatus.Playing,
                Position = pos,
                Duration = dur,
                StatusMessage = string.Empty
            });
        });
    }

    private void OnYouTubePlaybackEnded(object? sender, string videoId)
    {
        UiDispatcherHelper.RunAsync(async () =>
        {
            if (!IsYouTubeTrackActive || Snapshot.CurrentSong is null)
            {
                return;
            }

            if (!string.IsNullOrWhiteSpace(videoId) &&
                !string.Equals(videoId, Snapshot.CurrentSong.YouTubeVideoId, StringComparison.Ordinal))
            {
                return;
            }

            if (Snapshot.RepeatMode == RepeatMode.One)
            {
                await SeekAsync(TimeSpan.Zero);
                await _youTubeBridge!.PlayAsync();
                return;
            }

            await NextAsync();
        });
    }

    private void OnYouTubePlaybackError(object? sender, BridgeErrorInfo err)
    {
        UiDispatcherHelper.Run(() =>
        {
            if (!IsYouTubeTrackActive)
            {
                return;
            }

            UpdateSnapshot(Snapshot with
            {
                Status = PlaybackStatus.Error,
                StatusMessage = err.Message
            });
        });
    }

    private void StartProgressTimer()
    {
        if (_progressTimer is not null)
        {
            UiDispatcherHelper.Run(() => _progressTimer.Start());
        }
    }

    private void StopProgressTimer()
    {
        if (_progressTimer is not null)
        {
            UiDispatcherHelper.Run(() => _progressTimer.Stop());
        }
    }

    private void UpdateSnapshot(PlaybackSnapshot snapshot)
    {
        UiDispatcherHelper.Run(() =>
        {
            Snapshot = snapshot;
            SnapshotChanged?.Invoke(this, Snapshot);
        });
    }

    private void ScheduleVolumeSettingsSave()
    {
        _volumeSaveCts?.Cancel();
        _volumeSaveCts?.Dispose();
        var cts = new CancellationTokenSource();
        _volumeSaveCts = cts;
        var token = cts.Token;

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(350, token).ConfigureAwait(false);
                await _settingsService.SaveAsync(token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
            catch (ObjectDisposedException)
            {
            }
            catch
            {
                // Best-effort volume persistence; App.OnExit performs final flush.
            }
        }, token);
    }

    public void Dispose()
    {
        CancelPendingTransitions();
        _volumeSaveCts?.Cancel();
        _volumeSaveCts?.Dispose();
        _volumeSaveCts = null;
        StopProgressTimer();
        if (_localAudioEngine is not null)
        {
            _localAudioEngine.MediaOpened -= OnLocalEngineMediaOpened;
            _localAudioEngine.MediaEnded -= OnEngineMediaEnded;
            _localAudioEngine.MediaFailed -= OnLocalEngineMediaFailed;
            _localAudioEngine.Dispose();
        }

        if (_youTubeBridge is not null)
        {
            _youTubeBridge.PlaybackStateChanged -= OnYouTubeStateChanged;
            _youTubeBridge.PlaybackPositionUpdated -= OnYouTubePositionUpdated;
            _youTubeBridge.PlaybackEnded -= OnYouTubePlaybackEnded;
            _youTubeBridge.PlaybackErrorOccurred -= OnYouTubePlaybackError;
        }
    }
}
