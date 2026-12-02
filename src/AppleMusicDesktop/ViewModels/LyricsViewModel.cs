using System.Collections.ObjectModel;
using AppleMusicDesktop.Models;
using AppleMusicDesktop.Services.Interfaces;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;

namespace AppleMusicDesktop.ViewModels;

public sealed partial class LyricLineViewModel : ObservableObject
{
    public TimeSpan? Timestamp { get; }
    public string Text { get; }

    [ObservableProperty]
    private bool _isActive;

    public LyricLineViewModel(LyricLine line)
    {
        Timestamp = line.Timestamp;
        Text = line.Text;
    }
}

public sealed partial class LyricsViewModel : ViewModelBase, IDisposable
{
    private readonly ILyricsService _lyricsService;
    private readonly IPlaybackService _playbackService;
    private readonly ISettingsService _settingsService;
    private CancellationTokenSource? _loadCts;
    private long _loadSequence;
    private string _loadedSongId = string.Empty;
    private bool _disposed;

    [ObservableProperty]
    private bool _hasLyricsContent;

    [ObservableProperty]
    private bool _isSynced;

    [ObservableProperty]
    private string _sourceLabel = string.Empty;

    [ObservableProperty]
    private string _statusMessage = string.Empty;

    [ObservableProperty]
    private int _activeLineIndex = -1;

    [ObservableProperty]
    private double _fontSize = 22.0;

    public ObservableCollection<LyricLineViewModel> Lines { get; } = new();

    public LyricsViewModel(
        ILyricsService lyricsService,
        IPlaybackService playbackService,
        ISettingsService settingsService)
    {
        _lyricsService = lyricsService;
        _playbackService = playbackService;
        _settingsService = settingsService;
        _fontSize = Math.Clamp(_settingsService.Options.LyricsFontSize, 16.0, 34.0);

        _playbackService.SnapshotChanged += OnPlaybackSnapshotChanged;
        _ = LoadLyricsForSongAsync(_playbackService.Snapshot.CurrentSong);
    }

    private void OnPlaybackSnapshotChanged(object? sender, PlaybackSnapshot snapshot)
    {
        _ = HandleSnapshotChangedSafeAsync(snapshot);
    }

    private async Task HandleSnapshotChangedSafeAsync(PlaybackSnapshot snapshot)
    {
        try
        {
            await OnSnapshotChangedAsync(snapshot);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            StatusMessage = $"歌词同步异常：{ex.Message}";
        }
    }

    [RelayCommand]
    private async Task IncreaseFontSizeAsync()
    {
        FontSize = Math.Min(34.0, FontSize + 2.0);
        _settingsService.Options.LyricsFontSize = FontSize;
        await SaveSettingsSafeAsync();
    }

    [RelayCommand]
    private async Task DecreaseFontSizeAsync()
    {
        FontSize = Math.Max(16.0, FontSize - 2.0);
        _settingsService.Options.LyricsFontSize = FontSize;
        await SaveSettingsSafeAsync();
    }

    private async Task SaveSettingsSafeAsync()
    {
        try
        {
            await _settingsService.SaveAsync();
        }
        catch
        {
            // Non-critical font preference persistence failure should not crash UI commands.
        }
    }

    [RelayCommand]
    private async Task ImportLocalLrcAsync()
    {
        var song = _playbackService.Snapshot.CurrentSong;
        if (song is null)
        {
            StatusMessage = "请先选择一首歌曲后再导入本地 .lrc 歌词。";
            return;
        }

        var originalSongId = song.Id;
        var dialog = new OpenFileDialog
        {
            Title = "选择本地歌词文件 (.lrc / .txt)",
            Filter = "歌词文件 (*.lrc;*.txt)|*.lrc;*.txt|所有文件 (*.*)|*.*"
        };

        if (dialog.ShowDialog() != true)
        {
            return;
        }

        try
        {
            // Cancel in-flight auto-load so it cannot overwrite the manually imported .lrc document.
            var sequence = BeginLoadSequence(out var token);
            var doc = await _lyricsService.LoadLocalLrcAsync(song, dialog.FileName, token);
            if (_disposed || token.IsCancellationRequested || sequence != Interlocked.Read(ref _loadSequence))
            {
                return;
            }

            if (!string.Equals(_playbackService.Snapshot.CurrentSong?.Id, originalSongId, StringComparison.Ordinal))
            {
                return;
            }

            _loadedSongId = originalSongId;
            ApplyDocument(doc);
            UpdateActiveLine(_playbackService.Snapshot.Position);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            StatusMessage = $"导入本地歌词失败：{ex.Message}";
        }
    }

    [RelayCommand]
    private async Task SeekToLyricLineAsync(LyricLineViewModel? line)
    {
        if (line?.Timestamp is TimeSpan ts)
        {
            await _playbackService.SeekAsync(ts);
        }
    }

    private async Task OnSnapshotChangedAsync(PlaybackSnapshot snapshot)
    {
        var currentId = snapshot.CurrentSong?.Id ?? string.Empty;
        if (!string.Equals(_loadedSongId, currentId, StringComparison.Ordinal))
        {
            await LoadLyricsForSongAsync(snapshot.CurrentSong);
        }

        UpdateActiveLine(snapshot.Position);
    }

    private long BeginLoadSequence(out CancellationToken cancellationToken)
    {
        _loadCts?.Cancel();
        _loadCts?.Dispose();
        _loadCts = new CancellationTokenSource();
        cancellationToken = _loadCts.Token;
        return Interlocked.Increment(ref _loadSequence);
    }

    private async Task LoadLyricsForSongAsync(Song? song)
    {
        var targetId = song?.Id ?? string.Empty;
        _loadedSongId = targetId;
        var sequence = BeginLoadSequence(out var token);

        try
        {
            var doc = await _lyricsService.GetLyricsForSongAsync(song, token);
            if (_disposed ||
                token.IsCancellationRequested ||
                sequence != Interlocked.Read(ref _loadSequence))
            {
                return;
            }

            ApplyDocument(doc);
            UpdateActiveLine(_playbackService.Snapshot.Position);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            if (!_disposed && sequence == Interlocked.Read(ref _loadSequence))
            {
                Lines.Clear();
                HasLyricsContent = false;
                IsSynced = false;
                ActiveLineIndex = -1;
                StatusMessage = $"歌词加载失败：{ex.Message}";
            }
        }
    }

    private void ApplyDocument(LyricsDocument doc)
    {
        Lines.Clear();
        foreach (var line in doc.Lines)
        {
            Lines.Add(new LyricLineViewModel(line));
        }

        HasLyricsContent = doc.HasContent;
        IsSynced = doc.IsSynced;
        SourceLabel = doc.SourceLabel;
        StatusMessage = doc.StatusMessage;
        ActiveLineIndex = -1;
    }

    private void UpdateActiveLine(TimeSpan position)
    {
        if (!IsSynced || Lines.Count == 0)
        {
            return;
        }

        var nextIndex = -1;
        for (var i = 0; i < Lines.Count; i++)
        {
            if (Lines[i].Timestamp is TimeSpan ts && ts <= position)
            {
                nextIndex = i;
            }
            else
            {
                break;
            }
        }

        if (nextIndex == ActiveLineIndex)
        {
            return;
        }

        if (ActiveLineIndex >= 0 && ActiveLineIndex < Lines.Count)
        {
            Lines[ActiveLineIndex].IsActive = false;
        }

        ActiveLineIndex = nextIndex;
        if (ActiveLineIndex >= 0 && ActiveLineIndex < Lines.Count)
        {
            Lines[ActiveLineIndex].IsActive = true;
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _playbackService.SnapshotChanged -= OnPlaybackSnapshotChanged;
        _loadCts?.Cancel();
        _loadCts?.Dispose();
        _loadCts = null;
    }
}
