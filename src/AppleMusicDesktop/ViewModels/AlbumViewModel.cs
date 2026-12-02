using AppleMusicDesktop.Models;
using AppleMusicDesktop.Services.Interfaces;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AppleMusicDesktop.ViewModels;

public sealed partial class AlbumViewModel : CatalogViewModelBase
{
    private bool _hasAttemptedLoad;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LibraryActionLabel))]
    [NotifyPropertyChangedFor(nameof(CanModifyLibrary))]
    [NotifyPropertyChangedFor(nameof(PinActionLabel))]
    [NotifyPropertyChangedFor(nameof(CanPlayTracks))]
    [NotifyPropertyChangedFor(nameof(IsUnavailable))]
    private Album? _album;

    public bool CanPlayTracks => Album is { Tracks.Count: > 0 };
    public bool CanModifyLibrary => Album is not null && !Album.Id.StartsWith("local_alb_", StringComparison.Ordinal);
    public bool IsUnavailable => _hasAttemptedLoad && !IsBusy && Album is null;
    public string LibraryActionLabel => Album switch
    {
        null => "+ 添加到资料库",
        { } a when a.Id.StartsWith("local_alb_", StringComparison.Ordinal) => "已在本地曲库中",
        { IsInLibrary: true } => "✓ 已在资料库中",
        _ => "+ 添加专辑到资料库"
    };
    public string PinActionLabel => Album is not null && CatalogDataService.IsPinned(Album.Id, AppSection.AlbumDetail)
        ? "已置顶"
        : "置顶到侧边栏";

    public override void RefreshPinState() => OnPropertyChanged(nameof(PinActionLabel));

    public AlbumViewModel(
        ICatalogDataService catalogDataService,
        IPlaybackService playbackService,
        IQueueService queueService,
        INavigationService navigationService)
        : base(catalogDataService, playbackService, queueService, navigationService)
    {
    }

    protected override IEnumerable<Song>? GetSongPlaybackContext(Song song) => Album?.Tracks;

    public async Task LoadAlbumAsync(string albumId, CancellationToken cancellationToken = default)
    {
        IsBusy = true;
        _hasAttemptedLoad = false;
        ErrorMessage = string.Empty;
        OnPropertyChanged(nameof(IsUnavailable));
        try
        {
            Album = await CatalogDataService.GetAlbumAsync(albumId, cancellationToken);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Album = null;
            ErrorMessage = $"加载专辑失败：{ex.Message}";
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

    [RelayCommand]
    private void GoBackToLibrary() => NavigationService.NavigateTo(AppSection.LibraryAlbums);

    [RelayCommand(CanExecute = nameof(CanPlayTracks))]
    private async Task PlayAllAsync()
    {
        if (Album is not null)
        {
            await PlaybackService.PlayAlbumAsync(Album, shuffle: false);
        }
    }

    [RelayCommand(CanExecute = nameof(CanPlayTracks))]
    private async Task ShuffleAllAsync()
    {
        if (Album is not null)
        {
            await PlaybackService.PlayAlbumAsync(Album, shuffle: true);
        }
    }

    [RelayCommand(CanExecute = nameof(CanModifyLibrary))]
    private async Task ToggleLibraryAsync()
    {
        if (Album is null)
        {
            return;
        }

        await ExecuteSafeAsync(async () =>
        {
            await CatalogDataService.ToggleAlbumLibraryStateAsync(Album.Id);
            OnPropertyChanged(nameof(LibraryActionLabel));
        }, "更新资料库专辑失败");
    }

    protected override async Task OnLocalTrackRemovedAsync(Song song)
    {
        if (Album is not null)
        {
            Album = await CatalogDataService.GetAlbumAsync(Album.Id);
            ToggleLibraryCommand.NotifyCanExecuteChanged();
        }
    }
}
