using System.IO;
using AppleMusicDesktop.Services.Interfaces;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Storage;

namespace AppleMusicDesktop.Services;

/// <summary>
/// Native Windows 10/11 Media Foundation audio player powered by Windows.Media.Playback.MediaPlayer.
/// Supports MP3, FLAC, WAV, M4A, AAC, WMA, OGG, and Opus without external codec packs.
/// </summary>
public sealed class WinRtLocalAudioEngine : ILocalAudioEngine
{
    private readonly object _syncLock = new();
    private MediaPlayer? _player;
    private MediaSource? _currentSource;
    private volatile bool _isMediaLoaded;
    private bool _disposed;

    public bool IsMediaLoaded => _isMediaLoaded;

    public TimeSpan Position
    {
        get
        {
            var player = _player;
            if (player is null || !IsMediaLoaded)
            {
                return TimeSpan.Zero;
            }

            try
            {
                return player.PlaybackSession.Position;
            }
            catch
            {
                return TimeSpan.Zero;
            }
        }
    }

    public TimeSpan Duration
    {
        get
        {
            var player = _player;
            if (player is null || !IsMediaLoaded)
            {
                return TimeSpan.Zero;
            }

            try
            {
                return player.PlaybackSession.NaturalDuration;
            }
            catch
            {
                return TimeSpan.Zero;
            }
        }
    }

    public event EventHandler<TimeSpan>? MediaOpened;
    public event EventHandler? MediaEnded;
    public event EventHandler<string>? MediaFailed;

    public async Task LoadAndPlayAsync(string filePath, double volume, bool isMuted, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            throw new FileNotFoundException("找不到指定的本地音频文件。", filePath);
        }

        var fullPath = Path.GetFullPath(filePath);
        StorageFile? storageFile = null;
        try
        {
            storageFile = await StorageFile.GetFileFromPathAsync(fullPath).AsTask(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            // Fall back to URI creation if StorageFile shell lookup is unavailable for special/virtual paths.
        }

        lock (_syncLock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            var player = EnsurePlayerUnsafe();
            player.Pause();
            player.Source = null;
            _currentSource?.Dispose();

            _currentSource = storageFile is not null
                ? MediaSource.CreateFromStorageFile(storageFile)
                : MediaSource.CreateFromUri(new Uri(fullPath));
            player.Volume = Math.Clamp(volume, 0.0, 1.0);
            player.IsMuted = isMuted;
            player.Source = _currentSource;
            _isMediaLoaded = true;
            player.Play();
        }
    }

    public void Play()
    {
        lock (_syncLock)
        {
            if (_player is not null && IsMediaLoaded)
            {
                _player.Play();
            }
        }
    }

    public void Pause()
    {
        lock (_syncLock)
        {
            if (_player is not null && IsMediaLoaded)
            {
                _player.Pause();
            }
        }
    }

    public void Stop()
    {
        lock (_syncLock)
        {
            _isMediaLoaded = false;
            if (_player is not null)
            {
                _player.Pause();
                _player.Source = null;
            }

            _currentSource?.Dispose();
            _currentSource = null;
        }
    }

    public void Seek(TimeSpan position)
    {
        lock (_syncLock)
        {
            if (_player is null || !IsMediaLoaded)
            {
                return;
            }

            var natural = _player.PlaybackSession.NaturalDuration;
            var target = position < TimeSpan.Zero ? TimeSpan.Zero : position;
            if (natural > TimeSpan.Zero && target > natural)
            {
                target = natural;
            }

            _player.PlaybackSession.Position = target;
        }
    }

    public void SetVolume(double volume, bool isMuted)
    {
        lock (_syncLock)
        {
            if (_player is null)
            {
                return;
            }

            _player.Volume = Math.Clamp(volume, 0.0, 1.0);
            _player.IsMuted = isMuted;
        }
    }

    private MediaPlayer EnsurePlayerUnsafe()
    {
        if (_player is not null)
        {
            return _player;
        }

        var player = new MediaPlayer
        {
            AudioCategory = MediaPlayerAudioCategory.Media,
            AutoPlay = false
        };
        player.CommandManager.IsEnabled = false;

        player.MediaOpened += OnMediaOpened;
        player.MediaEnded += OnMediaEnded;
        player.MediaFailed += OnMediaFailed;
        player.PlaybackSession.NaturalDurationChanged += OnNaturalDurationChanged;

        _player = player;
        return player;
    }

    private void OnMediaOpened(MediaPlayer sender, object args)
    {
        var duration = sender.PlaybackSession.NaturalDuration;
        if (duration > TimeSpan.Zero)
        {
            MediaOpened?.Invoke(this, duration);
        }
    }

    private void OnNaturalDurationChanged(MediaPlaybackSession sender, object args)
    {
        var duration = sender.NaturalDuration;
        if (duration > TimeSpan.Zero)
        {
            MediaOpened?.Invoke(this, duration);
        }
    }

    private void OnMediaEnded(MediaPlayer sender, object args)
    {
        MediaEnded?.Invoke(this, EventArgs.Empty);
    }

    private void OnMediaFailed(MediaPlayer sender, MediaPlayerFailedEventArgs args)
    {
        lock (_syncLock)
        {
            _isMediaLoaded = false;
        }

        var msg = string.IsNullOrWhiteSpace(args.ErrorMessage)
            ? $"音频解码或读取失败（{args.Error}）"
            : args.ErrorMessage;
        MediaFailed?.Invoke(this, msg);
    }

    public void Dispose()
    {
        lock (_syncLock)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _isMediaLoaded = false;

            if (_player is not null)
            {
                _player.MediaOpened -= OnMediaOpened;
                _player.MediaEnded -= OnMediaEnded;
                _player.MediaFailed -= OnMediaFailed;
                _player.PlaybackSession.NaturalDurationChanged -= OnNaturalDurationChanged;
                _player.Pause();
                _player.Source = null;
                _player.Dispose();
                _player = null;
            }

            _currentSource?.Dispose();
            _currentSource = null;
        }
    }
}
