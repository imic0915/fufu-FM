using AppleMusicDesktop.Models;
using AppleMusicDesktop.Services.Interfaces;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AppleMusicDesktop.ViewModels;

public sealed partial class ArtistViewModel : CatalogViewModelBase
{
    private bool _hasAttemptedLoad;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PinActionLabel))]
    [NotifyPropertyChangedFor(nameof(CanPlayTopSongs))]
    [NotifyPropertyChangedFor(nameof(IsUnavailable))]
    private Artist? _artist;

    public bool CanPlayTopSongs => Artist is { TopSongs.Count: > 0 };
    public bool IsUnavailable => _hasAttemptedLoad && !IsBusy && Artist is null;
    public string PinActionLabel => Artist is not null && CatalogDataService.IsPinned(Artist.Id, AppSection.ArtistDetail)
        ? "已置顶"
        : "置顶到侧边栏";

    public override void RefreshPinState() => OnPropertyChanged(nameof(PinActionLabel));

    public ArtistViewModel(
        ICatalogDataService catalogDataService,
        IPlaybackService playbackService,
        IQueueService queueService,
        INavigationService navigationService)
        : base(catalogDataService, playbackService, queueService, navigationService)
    {
    }

    protected override IEnumerable<Song>? GetSongPlaybackContext(Song song) => Artist?.TopSongs;

    public async Task LoadArtistAsync(string artistId, CancellationToken cancellationToken = default)
    {
        IsBusy = true;
        _hasAttemptedLoad = false;
        ErrorMessage = string.Empty;
        OnPropertyChanged(nameof(IsUnavailable));
        try
        {
            Artist = await CatalogDataService.GetArtistAsync(artistId, cancellationToken);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Artist = null;
            ErrorMessage = $"加载艺人失败：{ex.Message}";
        }
        finally
        {
            _hasAttemptedLoad = true;
            IsBusy = false;
            OnPropertyChanged(nameof(IsUnavailable));
            PlayTopSongsCommand.NotifyCanExecuteChanged();
        }
    }

    [RelayCommand]
    private void GoBackToLibrary() => NavigationService.NavigateTo(AppSection.LibraryArtists);

    [RelayCommand(CanExecute = nameof(CanPlayTopSongs))]
    private async Task PlayTopSongsAsync()
    {
        if (Artist is not null && Artist.TopSongs.Count > 0)
        {
            await PlaybackService.PlaySongAsync(Artist.TopSongs[0], Artist.TopSongs);
        }
    }

    protected override async Task OnLocalTrackRemovedAsync(Song song)
    {
        if (Artist is not null)
        {
            Artist = await CatalogDataService.GetArtistAsync(Artist.Id);
        }
    }
}
