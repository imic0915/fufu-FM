using System.Collections.ObjectModel;
using AppleMusicDesktop.Helpers;
using AppleMusicDesktop.Models;
using AppleMusicDesktop.Services.Interfaces;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AppleMusicDesktop.ViewModels;

public sealed partial class SearchViewModel : CatalogViewModelBase, IDisposable
{
    private CancellationTokenSource? _debounceCts;
    private CancellationTokenSource? _searchCts;
    private bool _suppressNextDebounce;
    private bool _disposed;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasQuery))]
    private string _query = string.Empty;

    [ObservableProperty]
    private bool _hasResults;

    public bool HasQuery => !string.IsNullOrWhiteSpace(Query);

    public ObservableCollection<Song> Songs { get; } = new();
    public ObservableCollection<Album> Albums { get; } = new();
    public ObservableCollection<Artist> Artists { get; } = new();
    public ObservableCollection<Playlist> Playlists { get; } = new();

    public SearchViewModel(
        ICatalogDataService catalogDataService,
        IPlaybackService playbackService,
        IQueueService queueService,
        INavigationService navigationService)
        : base(catalogDataService, playbackService, queueService, navigationService)
    {
        CatalogDataService.SongLoveChanged += OnCatalogSongLoveChanged;
    }

    protected override IEnumerable<Song>? GetSongPlaybackContext(Song song) => Songs;

    public async Task ApplyQueryAsync(string initialQuery, CancellationToken cancellationToken = default)
    {
        _debounceCts?.Cancel();
        _suppressNextDebounce = true;
        try
        {
            Query = initialQuery;
        }
        finally
        {
            _suppressNextDebounce = false;
        }

        await ExecuteSearchAsync(initialQuery, cancellationToken);
    }

    partial void OnQueryChanged(string value)
    {
        _debounceCts?.Cancel();
        _debounceCts?.Dispose();
        _debounceCts = null;

        if (_suppressNextDebounce || _disposed)
        {
            return;
        }

        _debounceCts = new CancellationTokenSource();
        var token = _debounceCts.Token;

        _ = DebounceSearchAsync(value, token);
    }

    private async Task DebounceSearchAsync(string query, CancellationToken token)
    {
        try
        {
            await Task.Delay(550, token);
            await ExecuteSearchAsync(query, token);
        }
        catch (OperationCanceledException)
        {
            // Superseded by newer keystrokes.
        }
        catch (Exception ex)
        {
            ErrorMessage = $"搜索失败：{ex.Message}";
        }
    }

    [RelayCommand]
    private Task SubmitSearchAsync() => ExecuteSearchAsync(Query, CancellationToken.None);

    [RelayCommand]
    private void ClearQuery() => Query = string.Empty;

    private async Task ExecuteSearchAsync(string term, CancellationToken externalToken)
    {
        _searchCts?.Cancel();
        _searchCts?.Dispose();
        _searchCts = CancellationTokenSource.CreateLinkedTokenSource(externalToken);
        var token = _searchCts.Token;

        IsBusy = true;
        ErrorMessage = string.Empty;
        try
        {
            var results = await CatalogDataService.SearchAsync(term, token);
            if (_disposed || token.IsCancellationRequested)
            {
                return;
            }

            Songs.Clear();
            foreach (var s in results.Songs) Songs.Add(s);

            Albums.Clear();
            foreach (var a in results.Albums) Albums.Add(a);

            Artists.Clear();
            foreach (var a in results.Artists) Artists.Add(a);

            Playlists.Clear();
            foreach (var p in results.Playlists) Playlists.Add(p);

            HasResults = Songs.Count > 0 || Albums.Count > 0 || Artists.Count > 0 || Playlists.Count > 0;
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            ErrorMessage = $"搜索曲库失败：{ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void OnCatalogSongLoveChanged(object? sender, (string SongId, bool IsLoved) args)
    {
        UiDispatcherHelper.Run(() =>
        {
            if (_disposed)
            {
                return;
            }

            foreach (var s in Songs)
            {
                if (string.Equals(s.Id, args.SongId, StringComparison.Ordinal))
                {
                    s.IsLoved = args.IsLoved;
                }
            }
        });
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        CatalogDataService.SongLoveChanged -= OnCatalogSongLoveChanged;
        _debounceCts?.Cancel();
        _debounceCts?.Dispose();
        _debounceCts = null;
        _searchCts?.Cancel();
        _searchCts?.Dispose();
        _searchCts = null;
    }
}
