using System.Collections.ObjectModel;
using AppleMusicDesktop.Models;
using AppleMusicDesktop.Services.Interfaces;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AppleMusicDesktop.ViewModels;

public sealed partial class BrowseViewModel : CatalogViewModelBase
{
    [ObservableProperty]
    private string _selectedGenreName = "全部推荐";

    public ObservableCollection<Playlist> FeaturedPlaylists { get; } = new();
    public ObservableCollection<Album> NewReleases { get; } = new();
    public ObservableCollection<Song> TopCharts { get; } = new();
    public ObservableCollection<BrowseGenre> Genres { get; } = new();

    public BrowseViewModel(
        ICatalogDataService catalogDataService,
        IPlaybackService playbackService,
        IQueueService queueService,
        INavigationService navigationService)
        : base(catalogDataService, playbackService, queueService, navigationService)
    {
    }

    protected override IEnumerable<Song>? GetSongPlaybackContext(Song song) => TopCharts;

    public override async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        IsBusy = true;
        try
        {
            var feed = await CatalogDataService.GetBrowseFeedAsync(cancellationToken);
            FeaturedPlaylists.Clear();
            foreach (var item in feed.FeaturedPlaylists) FeaturedPlaylists.Add(item);

            NewReleases.Clear();
            foreach (var item in feed.NewReleases) NewReleases.Add(item);

            TopCharts.Clear();
            foreach (var item in feed.TopCharts) TopCharts.Add(item);

            Genres.Clear();
            foreach (var item in feed.Genres) Genres.Add(item);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void SelectGenre(BrowseGenre? genre)
    {
        if (genre is not null)
        {
            SelectedGenreName = genre.Name;
            NavigationService.NavigateTo(AppSection.Search, parameter: genre.Name);
        }
    }
}
