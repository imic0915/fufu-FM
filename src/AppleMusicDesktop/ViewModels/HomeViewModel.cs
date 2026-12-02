using System.Collections.ObjectModel;
using AppleMusicDesktop.Helpers;
using AppleMusicDesktop.Models;
using AppleMusicDesktop.Services.Interfaces;
using CommunityToolkit.Mvvm.Input;

namespace AppleMusicDesktop.ViewModels;

public sealed partial class HomeViewModel : CatalogViewModelBase, IDisposable
{
    private bool _hasInitialized;
    private bool _disposed;

    public ObservableCollection<Album> RecentlyPlayed { get; } = new();
    public ObservableCollection<Song> RecommendedSongs { get; } = new();
    public ObservableCollection<Playlist> RecommendedPlaylists { get; } = new();
    public ObservableCollection<Album> NewReleasesForYou { get; } = new();
    public ObservableCollection<Artist> HeavyRotationArtists { get; } = new();

    public HomeViewModel(
        ICatalogDataService catalogDataService,
        IPlaybackService playbackService,
        IQueueService queueService,
        INavigationService navigationService)
        : base(catalogDataService, playbackService, queueService, navigationService)
    {
        CatalogDataService.SongLoveChanged += OnCatalogSongLoveChanged;
        CatalogDataService.CatalogChanged += OnCatalogChanged;
    }

    protected override IEnumerable<Song>? GetSongPlaybackContext(Song song) => RecommendedSongs;

    public override async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        if (IsBusy)
        {
            return;
        }

        IsBusy = true;
        ErrorMessage = string.Empty;
        try
        {
            var feed = await CatalogDataService.GetHomeFeedAsync(cancellationToken);
            if (_disposed || cancellationToken.IsCancellationRequested)
            {
                return;
            }

            RecentlyPlayed.Clear();
            foreach (var item in feed.RecentlyPlayed) RecentlyPlayed.Add(item);

            RecommendedSongs.Clear();
            if (feed.RecommendedSongs is not null)
            {
                foreach (var item in feed.RecommendedSongs) RecommendedSongs.Add(item);
            }

            RecommendedPlaylists.Clear();
            foreach (var item in feed.RecommendedPlaylists) RecommendedPlaylists.Add(item);

            NewReleasesForYou.Clear();
            foreach (var item in feed.NewReleasesForYou) NewReleasesForYou.Add(item);

            HeavyRotationArtists.Clear();
            foreach (var item in feed.HeavyRotationArtists) HeavyRotationArtists.Add(item);
            _hasInitialized = true;
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            ErrorMessage = $"加载主页推荐失败：{ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task RefreshRecommendationsAsync()
    {
        if (IsBusy)
        {
            return;
        }

        await CatalogDataService.RefreshRecommendationsAsync();
        await InitializeAsync();
    }

    private void OnCatalogSongLoveChanged(object? sender, (string SongId, bool IsLoved) args)
    {
        UiDispatcherHelper.Run(() =>
        {
            if (_disposed)
            {
                return;
            }

            foreach (var song in RecommendedSongs)
            {
                if (string.Equals(song.Id, args.SongId, StringComparison.Ordinal))
                {
                    song.IsLoved = args.IsLoved;
                }
            }
        });
    }

    private void OnCatalogChanged(object? sender, EventArgs e)
    {
        if (_disposed || !_hasInitialized || IsBusy)
        {
            return;
        }

        UiDispatcherHelper.RunAsync(() => InitializeAsync());
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        CatalogDataService.SongLoveChanged -= OnCatalogSongLoveChanged;
        CatalogDataService.CatalogChanged -= OnCatalogChanged;
    }
}
