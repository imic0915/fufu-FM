using System.IO;
using System.Windows;
using AppleMusicDesktop.Configuration;
using AppleMusicDesktop.Models;
using AppleMusicDesktop.Services;
using AppleMusicDesktop.ViewModels;
using AppleMusicDesktop.Views;
using Microsoft.Extensions.DependencyInjection;

namespace AppleMusicDesktop.Tests;

public sealed class ViewModelAndThemeSmokeTests
{
    [Fact]
    public void AppResources_MainWindow_And_AllViews_ShouldLoadAndMeasureWithoutErrors()
    {
        RunOnStaThread(() =>
        {
            var tempDir = Path.Combine(Path.GetTempPath(), "am_desktop_ui_test_" + Guid.NewGuid().ToString("N"));
            try
            {
                if (Application.Current is null)
                {
                    var app = new App();
                    app.InitializeComponent();
                }

                var services = new ServiceCollection();
                services.AddHttpClient();
                services.AddSingleton(new TokenConfigStore(tempDir));
                services.AddSingleton<Services.Interfaces.ISettingsService>(_ => new SettingsService(tempDir));
                services.AddSingleton<Services.Interfaces.INavigationService, NavigationService>();
                services.AddSingleton<Services.Interfaces.IQueueService, QueueService>();
                services.AddSingleton<Services.Interfaces.ILocalAudioEngine, WinRtLocalAudioEngine>();
                services.AddSingleton<Services.Interfaces.IPlaybackService, PlaybackService>();
                services.AddSingleton<Services.Interfaces.ILyricsService, LyricsService>();
                services.AddSingleton<Services.Interfaces.ILocalLibraryService>(sp =>
                    new LocalLibraryService(sp.GetRequiredService<Services.Interfaces.ISettingsService>(), tempDir));
                services.AddSingleton<PreviewCatalogDataService>();
                services.AddSingleton<Services.Interfaces.ICatalogDataService, HybridCatalogDataService>();
                services.AddSingleton<Services.Interfaces.IYouTubeBridgeService, YouTubeBridgeService>();
                services.AddSingleton<Services.Interfaces.IYouTubeAuthService, YouTubeAuthService>();
                services.AddSingleton<Services.Interfaces.IYouTubeApiService, YouTubeApiService>();

                services.AddSingleton<PlayerViewModel>();
                services.AddSingleton<LyricsViewModel>();
                services.AddSingleton<MainViewModel>();

                services.AddTransient<HomeViewModel>();
                services.AddTransient<BrowseViewModel>();
                services.AddTransient<SearchViewModel>();
                services.AddTransient<LibraryViewModel>();
                services.AddTransient<AlbumViewModel>();
                services.AddTransient<ArtistViewModel>();
                services.AddTransient<PlaylistViewModel>();
                services.AddTransient<SettingsViewModel>();
                services.AddSingleton<MainWindow>();

                using var sp = services.BuildServiceProvider();
                var settings = sp.GetRequiredService<Services.Interfaces.ISettingsService>();
                var mainWindow = sp.GetRequiredService<MainWindow>();

                // Test Dark and Light theme switching at runtime
                settings.ApplyTheme(AppThemeMode.Light);
                settings.ApplyTheme(AppThemeMode.Dark);

                // Measure & arrange MainWindow at default and minimum compact dimensions without displaying an interactive window
                mainWindow.Measure(new Size(1220, 780));
                mainWindow.Arrange(new Rect(0, 0, 1220, 780));
                mainWindow.UpdateLayout();

                mainWindow.Measure(new Size(mainWindow.MinWidth, mainWindow.MinHeight));
                mainWindow.Arrange(new Rect(0, 0, mainWindow.MinWidth, mainWindow.MinHeight));
                mainWindow.UpdateLayout();

                // Verify top-right Maximize/Restore button click toggles WindowState cleanly
                Assert.Equal(WindowState.Normal, mainWindow.WindowState);
                mainWindow.TitleBar.MaximizeButtonElement.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                Assert.Equal(WindowState.Maximized, mainWindow.WindowState);
                mainWindow.TitleBar.MaximizeButtonElement.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                Assert.Equal(WindowState.Normal, mainWindow.WindowState);

                // Exercise animated sidebar, drawers, and NowPlaying transitions
                var mainVm = sp.GetRequiredService<MainViewModel>();
                mainVm.InitializeAsync().GetAwaiter().GetResult();
                mainVm.ToggleSidebarCommand.ExecuteAsync(null).GetAwaiter().GetResult();
                mainVm.Player.ToggleQueueDrawerCommand.Execute(null);
                mainVm.Player.ToggleLyricsDrawerCommand.Execute(null);
                mainVm.Player.OpenNowPlayingCommand.Execute(null);
                mainVm.Player.CloseNowPlayingCommand.Execute(null);
                mainWindow.UpdateLayout();

                // Instantiate every View with its ViewModel to verify all XAML StaticResources/Templates

                var views = new FrameworkElement[]
                {
                    new HomeView { DataContext = sp.GetRequiredService<HomeViewModel>() },
                    new BrowseView { DataContext = sp.GetRequiredService<BrowseViewModel>() },
                    new SearchView { DataContext = sp.GetRequiredService<SearchViewModel>() },
                    new LibraryView { DataContext = sp.GetRequiredService<LibraryViewModel>() },
                    new AlbumView { DataContext = sp.GetRequiredService<AlbumViewModel>() },
                    new ArtistView { DataContext = sp.GetRequiredService<ArtistViewModel>() },
                    new PlaylistView { DataContext = sp.GetRequiredService<PlaylistViewModel>() },
                    new SettingsView { DataContext = sp.GetRequiredService<SettingsViewModel>() },
                    new LyricsView { DataContext = sp.GetRequiredService<LyricsViewModel>() },
                    new NowPlayingView { DataContext = mainVm }
                };

                var dialog = new AddToPlaylistDialog(
                    new Song { Id = "dlg_1", Title = "Dialog Track", ArtistName = "fufu FM" },
                    Array.Empty<Playlist>());
                dialog.Measure(new Size(380, 420));
                dialog.Arrange(new Rect(0, 0, 380, 420));
                dialog.UpdateLayout();
                dialog.Close();

                foreach (var view in views)
                {
                    view.Measure(new Size(960, 640));
                    view.Arrange(new Rect(0, 0, 960, 640));
                    view.UpdateLayout();
                }

                // Also measure NowPlayingView at minimum window height/width to verify responsive Viewbox scaling
                var compactNowPlaying = views[^1];
                compactNowPlaying.Measure(new Size(776, 576));
                compactNowPlaying.Arrange(new Rect(0, 0, 776, 576));
                compactNowPlaying.UpdateLayout();

                // Exercise AnimationHelper collapsed-height reset on unloaded element
                var collapseProbe = new System.Windows.Controls.Border { Height = 60 };
                Helpers.AnimationHelper.SetCollapseMaxHeight(collapseProbe, 120);
                Helpers.AnimationHelper.SetIsCollapsedHeight(collapseProbe, true);
                Assert.Equal(0.0, collapseProbe.MaxHeight);
                Helpers.AnimationHelper.SetIsCollapsedHeight(collapseProbe, false);
                Assert.True(double.IsPositiveInfinity(collapseProbe.MaxHeight));

                // Verify InteractiveProgressBar keeps OneWay binding after user pointer seek and resets cleanly on track switch
                var testBar = new Controls.InteractiveProgressBar { Width = 200 };
                System.Windows.Data.BindingOperations.SetBinding(
                    testBar,
                    Controls.InteractiveProgressBar.ValueProperty,
                    new System.Windows.Data.Binding(nameof(PlayerViewModel.PositionSeconds))
                    {
                        Source = mainVm.Player,
                        Mode = System.Windows.Data.BindingMode.OneWay
                    });
                System.Windows.Data.BindingOperations.SetBinding(
                    testBar,
                    Controls.InteractiveProgressBar.MaximumProperty,
                    new System.Windows.Data.Binding(nameof(PlayerViewModel.DurationSeconds))
                    {
                        Source = mainVm.Player,
                        Mode = System.Windows.Data.BindingMode.OneWay
                    });
                testBar.Measure(new Size(200, 16));
                testBar.Arrange(new Rect(0, 0, 200, 16));
                testBar.UpdateLayout();

                var song1 = new Song { Id = "p1", Title = "First", Duration = TimeSpan.FromSeconds(200) };
                var song2 = new Song { Id = "p2", Title = "Second", Duration = TimeSpan.FromSeconds(180) };
                sp.GetRequiredService<Services.Interfaces.IPlaybackService>().PlaySongAsync(song1).GetAwaiter().GetResult();
                sp.GetRequiredService<Services.Interfaces.IPlaybackService>().SeekAsync(TimeSpan.FromSeconds(120)).GetAwaiter().GetResult();
                Assert.Equal(120.0, testBar.Value, 1);

                // Pointer scrub must keep Mode=OneWay binding alive (regression check against local SetValue detach)
                var downArgs = new System.Windows.Input.MouseButtonEventArgs(
                    System.Windows.Input.Mouse.PrimaryDevice, 0, System.Windows.Input.MouseButton.Left)
                {
                    RoutedEvent = UIElement.PreviewMouseLeftButtonDownEvent
                };
                testBar.RaiseEvent(downArgs);
                var upArgs = new System.Windows.Input.MouseButtonEventArgs(
                    System.Windows.Input.Mouse.PrimaryDevice, 0, System.Windows.Input.MouseButton.Left)
                {
                    RoutedEvent = UIElement.PreviewMouseLeftButtonUpEvent
                };
                testBar.RaiseEvent(upArgs);
                Assert.True(System.Windows.Data.BindingOperations.IsDataBound(testBar, Controls.InteractiveProgressBar.ValueProperty));

                sp.GetRequiredService<Services.Interfaces.IPlaybackService>().PlaySongAsync(song2).GetAwaiter().GetResult();
                Assert.Equal(0.0, testBar.Value, 1);
            }
            finally
            {
                if (Directory.Exists(tempDir))
                {
                    Directory.Delete(tempDir, recursive: true);
                }
            }
        });
    }

    [Fact]
    public void MainViewModel_NavigationAcrossAllSections_ShouldLoadWithoutErrors()
    {
        RunOnStaThread(() =>
        {
            var tempDir = Path.Combine(Path.GetTempPath(), "am_desktop_test_" + Guid.NewGuid().ToString("N"));
            try
            {
                var services = new ServiceCollection();
                services.AddHttpClient();
                services.AddSingleton(new TokenConfigStore(tempDir));
                services.AddSingleton<Services.Interfaces.ISettingsService>(_ => new SettingsService(tempDir));
                services.AddSingleton<Services.Interfaces.INavigationService, NavigationService>();
                services.AddSingleton<Services.Interfaces.IQueueService, QueueService>();
                services.AddSingleton<Services.Interfaces.ILocalAudioEngine, WinRtLocalAudioEngine>();
                services.AddSingleton<Services.Interfaces.IPlaybackService, PlaybackService>();
                services.AddSingleton<Services.Interfaces.ILyricsService, LyricsService>();
                services.AddSingleton<Services.Interfaces.ILocalLibraryService>(sp =>
                    new LocalLibraryService(sp.GetRequiredService<Services.Interfaces.ISettingsService>(), tempDir));
                services.AddSingleton<PreviewCatalogDataService>();
                services.AddSingleton<Services.Interfaces.ICatalogDataService, HybridCatalogDataService>();
                services.AddSingleton<Services.Interfaces.IYouTubeBridgeService, YouTubeBridgeService>();
                services.AddSingleton<Services.Interfaces.IYouTubeAuthService, YouTubeAuthService>();
                services.AddSingleton<Services.Interfaces.IYouTubeApiService, YouTubeApiService>();

                services.AddSingleton<PlayerViewModel>();
                services.AddSingleton<LyricsViewModel>();
                services.AddSingleton<MainViewModel>();

                services.AddTransient<HomeViewModel>();
                services.AddTransient<BrowseViewModel>();
                services.AddTransient<SearchViewModel>();
                services.AddTransient<LibraryViewModel>();
                services.AddTransient<AlbumViewModel>();
                services.AddTransient<ArtistViewModel>();
                services.AddTransient<PlaylistViewModel>();
                services.AddTransient<SettingsViewModel>();

                using var sp = services.BuildServiceProvider();
                var mainVm = sp.GetRequiredService<MainViewModel>();
                var nav = sp.GetRequiredService<Services.Interfaces.INavigationService>();

                mainVm.InitializeAsync().GetAwaiter().GetResult();
                Assert.IsType<HomeViewModel>(mainVm.CurrentViewModel);

                // Verify top sidebar group order: 主页, 新发现, 搜索 (Radio removed)
                Assert.Equal(
                    [AppSection.ListenNow, AppSection.Browse, AppSection.Search],
                    mainVm.AppleMusicNavItems.Select(x => x.Section).ToArray());

                mainVm.NavigateSectionCommand.Execute(AppSection.Browse);
                Assert.IsType<BrowseViewModel>(mainVm.CurrentViewModel);

                mainVm.SubmitQuickSearch("Midnight");
                var searchVm = Assert.IsType<SearchViewModel>(mainVm.CurrentViewModel);
                Assert.True(searchVm.HasResults);

                mainVm.NavigateSectionCommand.Execute(AppSection.LibrarySongs);
                var libVm = Assert.IsType<LibraryViewModel>(mainVm.CurrentViewModel);
                Assert.NotEmpty(libVm.DisplayedSongs);

                mainVm.NavigateSectionCommand.Execute(AppSection.LibraryFavoriteSongs);
                var favVm = Assert.IsType<LibraryViewModel>(mainVm.CurrentViewModel);
                Assert.True(favVm.IsFavoriteSongsMode);
                Assert.NotEmpty(favVm.DisplayedSongs);

                mainVm.OpenPinnedItemCommand.Execute(mainVm.PinnedItems[0]);
                Assert.IsType<AlbumViewModel>(mainVm.CurrentViewModel);

                nav.NavigateTo(AppSection.AlbumDetail, "alb_1");
                var albumVm = Assert.IsType<AlbumViewModel>(mainVm.CurrentViewModel);
                Assert.NotNull(albumVm.Album);
                albumVm.PlayAllCommand.ExecuteAsync(null).GetAwaiter().GetResult();
                Assert.NotNull(mainVm.Player.CurrentSong);
                Assert.True(mainVm.Player.IsPlaying);

                nav.NavigateTo(AppSection.ArtistDetail, "art_1");
                Assert.IsType<ArtistViewModel>(mainVm.CurrentViewModel);

                nav.NavigateTo(AppSection.PlaylistDetail, "pl_1");
                Assert.IsType<PlaylistViewModel>(mainVm.CurrentViewModel);

                mainVm.OpenSettingsCommand.Execute(null);
                Assert.IsType<SettingsViewModel>(mainVm.CurrentViewModel);

                mainVm.UpdateResponsiveLayout(780);
                Assert.True(mainVm.IsSidebarCollapsed);
                mainVm.UpdateResponsiveLayout(1280);
                Assert.False(mainVm.IsSidebarCollapsed);

                // Exercise custom playlist creation, song add/remove, favorite toggle sync, and playlist deletion
                mainVm.NavigateSectionCommand.Execute(AppSection.LibraryPlaylists);
                var playlistsLibVm = Assert.IsType<LibraryViewModel>(mainVm.CurrentViewModel);
                playlistsLibVm.NewPlaylistName = "Smoke Test Playlist";
                playlistsLibVm.CreatePlaylistCommand.ExecuteAsync(null).GetAwaiter().GetResult();
                var customPl = Assert.Single(playlistsLibVm.DisplayedPlaylists, p => p.Name == "Smoke Test Playlist");

                mainVm.NavigateSectionCommand.Execute(AppSection.Search);
                var searchForAdd = Assert.IsType<SearchViewModel>(mainVm.CurrentViewModel);
                searchForAdd.ApplyQueryAsync("Neon").GetAwaiter().GetResult();
                Assert.NotEmpty(searchForAdd.Songs);
                var neonSong = searchForAdd.Songs[0];
                searchForAdd.PlaylistPickerOverride = (_, _) => (customPl.Id, null);
                searchForAdd.AddToPlaylistCommand.ExecuteAsync(neonSong).GetAwaiter().GetResult();

                nav.NavigateTo(AppSection.PlaylistDetail, customPl.Id);
                var customPlVm = Assert.IsType<PlaylistViewModel>(mainVm.CurrentViewModel);
                Assert.True(customPlVm.CanDeletePlaylist);
                Assert.True(customPlVm.CanEditPlaylistTracks);
                Assert.Single(customPlVm.Playlist!.Tracks);

                customPlVm.RemoveSongFromPlaylistCommand.ExecuteAsync(neonSong).GetAwaiter().GetResult();
                Assert.Empty(customPlVm.Playlist!.Tracks);

                customPlVm.DeletePlaylistCommand.ExecuteAsync(customPlVm.Playlist).GetAwaiter().GetResult();
                Assert.IsType<LibraryViewModel>(mainVm.CurrentViewModel);

                // Exercise sidebar pinned item move / play / remove / clear commands
                Assert.Equal(3, mainVm.PinnedItems.Count);
                var firstPin = mainVm.PinnedItems[0];
                mainVm.MovePinnedItemDownCommand.ExecuteAsync(firstPin).GetAwaiter().GetResult();
                Assert.Equal(firstPin.TargetId, mainVm.PinnedItems[1].TargetId);

                mainVm.PlayPinnedItemCommand.ExecuteAsync(mainVm.PinnedItems[1]).GetAwaiter().GetResult();
                Assert.True(mainVm.Player.IsPlaying);

                mainVm.RemovePinnedItemCommand.ExecuteAsync(mainVm.PinnedItems[1]).GetAwaiter().GetResult();
                Assert.Equal(2, mainVm.PinnedItems.Count);

                mainVm.ClearAllPinnedItemsCommand.ExecuteAsync(null).GetAwaiter().GetResult();
                Assert.Empty(mainVm.PinnedItems);
                Assert.False(mainVm.HasPinnedItems);
            }
            finally
            {
                if (Directory.Exists(tempDir))
                {
                    Directory.Delete(tempDir, recursive: true);
                }
            }
        });
    }

    private static void RunOnStaThread(Action action)
    {
        Exception? captured = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                captured = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        if (captured is not null)
        {
            throw new InvalidOperationException("STA test execution failed.", captured);
        }
    }

    [Fact]
    public void Batch3Converters_ShouldFormatAndComputeExpectedValues()
    {
        var subtitleConverter = new Converters.ArtistAlbumSubtitleConverter();
        Assert.Equal("Clara Vance — Midnight Horizons", subtitleConverter.Convert(["Clara Vance", "Midnight Horizons"], typeof(string), "Fallback", System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal("Clara Vance", subtitleConverter.Convert(["Clara Vance", ""], typeof(string), "Fallback", System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal("Midnight Horizons", subtitleConverter.Convert(["", "Midnight Horizons"], typeof(string), "Fallback", System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal("Fallback", subtitleConverter.Convert([null!, "  "], typeof(string), "Fallback", System.Globalization.CultureInfo.InvariantCulture));

        var multiplyConverter = new Converters.MultiplyDoubleConverter();
        Assert.Equal(28.4, (double)multiplyConverter.Convert(20.0, typeof(double), "1.42", System.Globalization.CultureInfo.InvariantCulture), 3);
        Assert.Equal(System.Windows.Data.Binding.DoNothing, multiplyConverter.Convert("not-a-double", typeof(double), "1.42", System.Globalization.CultureInfo.InvariantCulture));

        var positiveCountConverter = new Converters.PositiveCountToVisibilityConverter();
        Assert.Equal(Visibility.Visible, positiveCountConverter.Convert(3, typeof(Visibility), null, System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(Visibility.Collapsed, positiveCountConverter.Convert(0, typeof(Visibility), null, System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(Visibility.Visible, positiveCountConverter.Convert(0, typeof(Visibility), "Invert", System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(Visibility.Collapsed, positiveCountConverter.Convert(2, typeof(Visibility), "Invert", System.Globalization.CultureInfo.InvariantCulture));
    }
}
