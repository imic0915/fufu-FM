using System.Windows;
using AppleMusicDesktop.Models;
using AppleMusicDesktop.Services.Interfaces;
using AppleMusicDesktop.Views;
using CommunityToolkit.Mvvm.Input;

namespace AppleMusicDesktop.ViewModels;

/// <summary>
/// Shared catalog/library navigation, playback, favorite, playlist CRUD, and local track removal actions
/// inherited by content ViewModels to avoid duplicating command handlers across screens.
/// </summary>
public abstract partial class CatalogViewModelBase : ViewModelBase
{
    protected readonly ICatalogDataService CatalogDataService;
    protected readonly IPlaybackService PlaybackService;
    protected readonly IQueueService QueueService;
    protected readonly INavigationService NavigationService;

    public bool IsPreviewMode => CatalogDataService.IsPreviewMode;

    /// <summary>
    /// Overridable confirmation hook used before destructive actions (e.g., moving a local audio file to Recycle Bin).
    /// </summary>
    internal Func<string, string, bool>? ConfirmationPromptOverride { get; set; }

    /// <summary>
    /// Overridable playlist picker hook used by AddToPlaylistCommand so headless tests can exercise playlist assignment.
    /// </summary>
    internal Func<Song, IReadOnlyList<Playlist>, (string? SelectedPlaylistId, string? NewPlaylistName)>? PlaylistPickerOverride { get; set; }

    protected CatalogViewModelBase(
        ICatalogDataService catalogDataService,
        IPlaybackService playbackService,
        IQueueService queueService,
        INavigationService navigationService)
    {
        CatalogDataService = catalogDataService;
        PlaybackService = playbackService;
        QueueService = queueService;
        NavigationService = navigationService;
    }

    protected virtual IEnumerable<Song>? GetSongPlaybackContext(Song song) => null;

    [RelayCommand]
    private async Task PlaySongAsync(Song? song)
    {
        if (song is null)
        {
            return;
        }

        await PlaybackService.PlaySongAsync(song, GetSongPlaybackContext(song));
    }

    [RelayCommand]
    private void PlayNext(Song? song)
    {
        if (song is not null)
        {
            QueueService.PlayNext(song);
        }
    }

    [RelayCommand]
    private void PlayLater(Song? song)
    {
        if (song is not null)
        {
            QueueService.PlayLater(song);
        }
    }

    [RelayCommand]
    private async Task PlayAlbumAsync(Album? album)
    {
        if (album is not null)
        {
            await PlaybackService.PlayAlbumAsync(album, shuffle: false);
        }
    }

    [RelayCommand]
    private async Task PlayPlaylistAsync(Playlist? playlist)
    {
        if (playlist is null)
        {
            return;
        }

        var target = playlist;
        if (target.Tracks.Count == 0 && !string.IsNullOrWhiteSpace(target.Id))
        {
            target = await CatalogDataService.GetPlaylistAsync(target.Id) ?? target;
        }

        if (target.Tracks.Count > 0)
        {
            await PlaybackService.PlayPlaylistAsync(target, shuffle: false);
        }
    }

    [RelayCommand]
    private void OpenAlbum(object? target)
    {
        var albumId = target switch
        {
            Album album => album.Id,
            Song song => song.AlbumId,
            _ => null
        };

        if (!string.IsNullOrWhiteSpace(albumId))
        {
            NavigationService.NavigateTo(AppSection.AlbumDetail, albumId);
        }
    }

    [RelayCommand]
    private void OpenArtist(object? target)
    {
        var artistId = target switch
        {
            Artist artist => artist.Id,
            Album album => album.ArtistId,
            Song song => song.ArtistId,
            _ => null
        };

        if (!string.IsNullOrWhiteSpace(artistId))
        {
            NavigationService.NavigateTo(AppSection.ArtistDetail, artistId);
        }
    }

    [RelayCommand]
    private void OpenPlaylist(Playlist? playlist)
    {
        if (playlist is not null && !string.IsNullOrWhiteSpace(playlist.Id))
        {
            NavigationService.NavigateTo(AppSection.PlaylistDetail, playlist.Id);
        }
    }

    [RelayCommand]
    private async Task TogglePinAsync(object? target)
    {
        var pin = target switch
        {
            Album album when !string.IsNullOrWhiteSpace(album.Id) => new PinnedSidebarItem
            {
                TargetId = album.Id,
                Title = album.Title,
                AccentHex = album.AccentHex,
                ArtworkUrl = album.ArtworkUrl,
                TargetSection = AppSection.AlbumDetail
            },
            Playlist playlist when !string.IsNullOrWhiteSpace(playlist.Id) => new PinnedSidebarItem
            {
                TargetId = playlist.Id,
                Title = playlist.Name,
                AccentHex = playlist.AccentHex,
                ArtworkUrl = playlist.ArtworkUrl,
                TargetSection = AppSection.PlaylistDetail
            },
            Artist artist when !string.IsNullOrWhiteSpace(artist.Id) => new PinnedSidebarItem
            {
                TargetId = artist.Id,
                Title = artist.Name,
                AccentHex = artist.AccentHex,
                ArtworkUrl = artist.ArtworkUrl,
                TargetSection = AppSection.ArtistDetail
            },
            _ => null
        };

        if (pin is null)
        {
            return;
        }

        await CatalogDataService.TogglePinAsync(pin);
        RefreshPinState();
    }

    public virtual void RefreshPinState()
    {
    }

    [RelayCommand]
    private async Task ToggleLoveAsync(Song? song)
    {
        if (song is null)
        {
            return;
        }

        await CatalogDataService.ToggleSongLoveStateAsync(song);
        await OnSongLoveToggledAsync(song);
    }

    [RelayCommand]
    private async Task AddToPlaylistAsync(Song? song)
    {
        if (song is null)
        {
            return;
        }

        var editable = await CatalogDataService.GetEditablePlaylistsAsync();
        var (selectedPlaylistId, newPlaylistName) = PromptPlaylistSelection(song, editable);

        if (!string.IsNullOrWhiteSpace(selectedPlaylistId))
        {
            await CatalogDataService.AddSongToPlaylistAsync(selectedPlaylistId, song);
        }
        else if (!string.IsNullOrWhiteSpace(newPlaylistName))
        {
            await CatalogDataService.CreatePlaylistAsync(newPlaylistName, initialTracks: [song]);
        }
    }

    [RelayCommand]
    private async Task AddAlbumToPlaylistAsync(Album? album)
    {
        if (album is null || album.Tracks.Count == 0)
        {
            return;
        }

        var editable = await CatalogDataService.GetEditablePlaylistsAsync();
        var summarySong = new Song
        {
            Id = album.Tracks[0].Id,
            Title = $"专辑「{album.Title}」（共 {album.Tracks.Count} 首）",
            ArtistName = album.ArtistName,
            AlbumId = album.Id,
            AlbumTitle = album.Title
        };
        var (selectedPlaylistId, newPlaylistName) = PromptPlaylistSelection(summarySong, editable);

        if (!string.IsNullOrWhiteSpace(selectedPlaylistId))
        {
            await CatalogDataService.AddAlbumToPlaylistAsync(selectedPlaylistId, album);
        }
        else if (!string.IsNullOrWhiteSpace(newPlaylistName))
        {
            await CatalogDataService.CreatePlaylistAsync(newPlaylistName, initialTracks: album.Tracks);
        }
    }

    [RelayCommand]
    private async Task RemoveFromLibraryAsync(Song? song)
    {
        if (song is null || !song.IsLocalFile)
        {
            return;
        }

        await StopPlaybackAndRemoveFromQueueAsync(song.Id);
        await CatalogDataService.RemoveLocalTrackAsync(song.Id, deleteFileToRecycleBin: false);
        await OnLocalTrackRemovedAsync(song);
    }

    [RelayCommand]
    private async Task DeleteLocalFileAsync(Song? song)
    {
        if (song is null || !song.IsLocalFile)
        {
            return;
        }

        var confirmed = ConfirmAction(
            $"确定将本地音频「{song.Title}」的源文件移至系统回收站吗？\n\n路径：{song.FilePath}",
            "删除本地音频文件");
        if (!confirmed)
        {
            return;
        }

        await StopPlaybackAndRemoveFromQueueAsync(song.Id);
        await CatalogDataService.RemoveLocalTrackAsync(song.Id, deleteFileToRecycleBin: true);
        await OnLocalTrackRemovedAsync(song);
    }

    [RelayCommand]
    private async Task DeletePlaylistAsync(Playlist? playlist)
    {
        if (playlist is null || !playlist.CanDelete)
        {
            return;
        }

        if (playlist.Origin == PlaylistOrigin.UserCustom && playlist.TrackCount > 0)
        {
            var confirmed = ConfirmAction(
                $"确定删除自建播放清单「{playlist.Name}」（共 {playlist.TrackCount} 首歌曲）吗？",
                "删除播放清单");
            if (!confirmed)
            {
                return;
            }
        }

        await CatalogDataService.DeletePlaylistAsync(playlist.Id);
        await OnPlaylistDeletedAsync(playlist);
    }

    protected async Task StopPlaybackAndRemoveFromQueueAsync(string songId)
    {
        await PlaybackService.StopIfSongActiveAsync(songId);
        for (var i = QueueService.Items.Count - 1; i >= 0; i--)
        {
            if (string.Equals(QueueService.Items[i].Song.Id, songId, StringComparison.Ordinal))
            {
                QueueService.RemoveAt(i);
            }
        }
    }

    private bool ConfirmAction(string message, string title)
    {
        if (ConfirmationPromptOverride is not null)
        {
            return ConfirmationPromptOverride(message, title);
        }

        if (Application.Current is null)
        {
            return true;
        }

        var owner = Application.Current.MainWindow;
        var result = owner is not null
            ? MessageBox.Show(owner, message, title, MessageBoxButton.YesNo, MessageBoxImage.Question)
            : MessageBox.Show(message, title, MessageBoxButton.YesNo, MessageBoxImage.Question);
        return result == MessageBoxResult.Yes;
    }

    private (string? SelectedPlaylistId, string? NewPlaylistName) PromptPlaylistSelection(
        Song song,
        IReadOnlyList<Playlist> editablePlaylists)
    {
        if (PlaylistPickerOverride is not null)
        {
            return PlaylistPickerOverride(song, editablePlaylists);
        }

        if (Application.Current is null)
        {
            return (null, null);
        }

        var dialog = new AddToPlaylistDialog(song, editablePlaylists);
        if (Application.Current.MainWindow is { IsVisible: true } mainWindow)
        {
            dialog.Owner = mainWindow;
        }

        return dialog.ShowDialog() == true
            ? (dialog.SelectedPlaylistId, dialog.NewPlaylistName)
            : (null, null);
    }

    protected virtual Task OnSongLoveToggledAsync(Song song) => Task.CompletedTask;
    protected virtual Task OnLocalTrackRemovedAsync(Song song) => Task.CompletedTask;
    protected virtual Task OnPlaylistDeletedAsync(Playlist playlist) => Task.CompletedTask;

    protected async Task ExecuteSafeAsync(Func<Task> action, string errorContext)
    {
        ErrorMessage = string.Empty;
        try
        {
            await action();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            ErrorMessage = $"{errorContext}：{ex.Message}";
        }
    }
}
