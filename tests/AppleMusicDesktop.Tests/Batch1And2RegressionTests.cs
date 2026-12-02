using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using AppleMusicDesktop.Configuration;
using AppleMusicDesktop.Helpers;
using AppleMusicDesktop.Models;
using AppleMusicDesktop.Services;
using AppleMusicDesktop.Services.Interfaces;
using AppleMusicDesktop.ViewModels;
using Microsoft.Web.WebView2.Wpf;

namespace AppleMusicDesktop.Tests;

public sealed class Batch1And2RegressionTests
{
    private static Song MakeSong(string id, string? filePath = null, string? ytId = null) => new()
    {
        Id = id,
        Title = $"Track {id}",
        ArtistId = $"art_{id}",
        ArtistName = $"Artist {id}",
        AlbumId = $"alb_{id}",
        AlbumTitle = $"Album {id}",
        Duration = TimeSpan.FromSeconds(180),
        FilePath = filePath ?? string.Empty,
        YouTubeVideoId = ytId ?? string.Empty
    };

    [Fact]
    public void QueueService_ShuffleAndUnshuffle_PreservesOriginalOrderAndNotifiesIsCurrent()
    {
        var queue = new QueueService();
        queue.SetQueue([MakeSong("1"), MakeSong("2"), MakeSong("3"), MakeSong("4"), MakeSong("5")], startIndex: 2);

        var targetItem = queue.CurrentItem!;
        var isCurrentChanges = 0;
        targetItem.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(QueueItem.IsCurrent))
            {
                isCurrentChanges++;
            }
        };

        queue.ApplyShuffleMode(ShuffleMode.Songs);
        Assert.Equal(5, queue.Items.Count);
        Assert.Equal(0, queue.CurrentIndex);
        Assert.Equal("3", queue.CurrentItem?.Song.Id);
        Assert.Equal(1, queue.Items.Count(i => i.IsCurrent));

        queue.ApplyShuffleMode(ShuffleMode.Off);
        Assert.Equal(["1", "2", "3", "4", "5"], queue.Items.Select(i => i.Song.Id).ToArray());
        Assert.Equal(2, queue.CurrentIndex);
        Assert.Equal("3", queue.CurrentItem?.Song.Id);

        queue.ClearCurrentSelection();
        Assert.Equal(-1, queue.CurrentIndex);
        Assert.All(queue.Items, i => Assert.False(i.IsCurrent));
        Assert.True(isCurrentChanges >= 1);
    }

    [Fact]
    public async Task PlaybackService_ResumesFromStopped_RemovesActiveItem_AndPreservesVolumeOnMute()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "b1_playback_test_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);

        try
        {
            var wav1 = Path.Combine(tempRoot, "one.wav");
            var wav2 = Path.Combine(tempRoot, "two.wav");
            await File.WriteAllBytesAsync(wav1, [0x52, 0x49, 0x46, 0x46]);
            await File.WriteAllBytesAsync(wav2, [0x52, 0x49, 0x46, 0x46]);

            var song1 = MakeSong("s1", filePath: wav1);
            var song2 = MakeSong("s2", filePath: wav2);

            var queue = new QueueService();
            var settings = new SettingsService(tempRoot);
            var engine = new StubLocalAudioEngine();
            using var playback = new PlaybackService(queue, settings, engine);

            await playback.PlaySongAsync(song1, [song1, song2]);
            await playback.NextAsync(); // Now on s2
            await playback.NextAsync(); // Past end -> Stopped with CurrentSong still set to s2
            Assert.Equal(PlaybackStatus.Stopped, playback.Snapshot.Status);
            Assert.Equal("s2", playback.Snapshot.CurrentSong?.Id);

            // Pressing play while Stopped must reload/restart the track cleanly
            var loadCountBefore = engine.LoadCount;
            await playback.TogglePlayPauseAsync();
            Assert.Equal(PlaybackStatus.Playing, playback.Snapshot.Status);
            Assert.Equal(loadCountBefore + 1, engine.LoadCount);

            // Muting must keep Options.Volume intact at non-muted level and restore cleanly
            await playback.SetVolumeAsync(0.42);
            await playback.ToggleMuteAsync();
            Assert.True(playback.Snapshot.IsMuted);
            Assert.Equal(0.0, playback.Snapshot.Volume, 2);
            Assert.Equal(0.42, settings.Options.Volume, 2);

            await playback.ToggleMuteAsync();
            Assert.False(playback.Snapshot.IsMuted);
            Assert.Equal(0.42, playback.Snapshot.Volume, 2);

            // Reset queue to [s1, s2] playing s1 -> remove active item s1 -> advances cleanly to s2
            await playback.PlaySongAsync(song1, [song1, song2]);
            var activeFirst = queue.CurrentItem!;
            await playback.RemoveQueueItemAsync(activeFirst);
            Assert.Single(queue.Items);
            Assert.Equal("s2", playback.Snapshot.CurrentSong?.Id);
            Assert.Equal(PlaybackStatus.Playing, playback.Snapshot.Status);

            // Remove final active item -> stops and clears selection
            await playback.RemoveQueueItemAsync(queue.CurrentItem!);
            Assert.Empty(queue.Items);
            Assert.Null(playback.Snapshot.CurrentSong);
            Assert.Equal(PlaybackStatus.Stopped, playback.Snapshot.Status);
            Assert.Equal(-1, queue.CurrentIndex);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    [Fact]
    public async Task PlaybackService_IgnoresPositionUpdateWhenPaused_AndCancelsSupersededLocalTransition()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "b1_race_test_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);

        try
        {
            var wav1 = Path.Combine(tempRoot, "slow.wav");
            await File.WriteAllBytesAsync(wav1, [0x52, 0x49, 0x46, 0x46]);

            var localSong = MakeSong("l1", filePath: wav1);
            var ytSong = MakeSong("y1", ytId: "vid_race_01");

            var engine = new StubLocalAudioEngine { BlockNextLoad = true };
            var ytBridge = new StubYouTubeBridgeService();
            using var playback = new PlaybackService(new QueueService(), new SettingsService(tempRoot), engine, ytBridge);

            // Start slow local load, wait until inside LoadAndPlayAsync, then supersede immediately with YouTube track
            var firstTask = playback.PlaySongAsync(localSong, [localSong, ytSong]);
            await engine.LoadStartedTask.WaitAsync(TimeSpan.FromSeconds(2));

            await playback.PlaySongAsync(ytSong, [localSong, ytSong]);
            engine.ReleaseBlockedLoad();
            await firstTask;

            Assert.Equal("vid_race_01", ytBridge.ActiveVideoId);
            Assert.Equal("y1", playback.Snapshot.CurrentSong?.Id);
            Assert.NotEqual(PlaybackStatus.Error, playback.Snapshot.Status);

            // Verify YouTube time update does NOT unpause a paused track
            ytBridge.SimulateState("vid_race_01", "playing", 5, 180);
            await playback.TogglePlayPauseAsync();
            Assert.Equal(PlaybackStatus.Paused, playback.Snapshot.Status);

            ytBridge.SimulatePosition("vid_race_01", 6, 180);
            Assert.Equal(PlaybackStatus.Paused, playback.Snapshot.Status);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    [Fact]
    public async Task TokenStoreAndSettings_WriteAtomically_AndClearTokensWhenOAuthClientChanges()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "b2_atomic_test_" + Guid.NewGuid().ToString("N"));
        try
        {
            using var store = new TokenConfigStore(tempDir);
            await store.SaveApiKeyAsync("AIzaSyValidTestApiKey1234567890");
            await store.SaveOAuthClientAsync("client-one.apps.googleusercontent.com", "GOCSPX-secret-one");
            await store.SaveOAuthTokensAsync("at_1", "rt_1", DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeSeconds(), "User One", "UC_ONE");

            await store.SaveOAuthClientAsync("client-two.apps.googleusercontent.com", "GOCSPX-secret-two");
            var session = await store.LoadSessionAsync();
            Assert.Equal("AIzaSyValidTestApiKey1234567890", session.ApiKey);
            Assert.Equal("client-two.apps.googleusercontent.com", session.ClientId);
            Assert.Equal(string.Empty, session.AccessToken);
            Assert.Equal(string.Empty, session.RefreshToken);
            Assert.Empty(Directory.GetFiles(tempDir, "*.tmp"));

            using var settings = new SettingsService(tempDir);
            settings.Options.Volume = 0.66;
            await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => settings.SaveAsync()));
            Assert.Empty(Directory.GetFiles(tempDir, "*.tmp"));

            using var reloaded = new SettingsService(tempDir);
            await reloaded.LoadAsync();
            Assert.Equal(0.66, reloaded.Options.Volume, 2);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task YouTubeAuthService_PreservesOfflineSession_Retries401OnInit_AndValidatesPkceBounds()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => PkceHelper.GenerateCodeVerifier(16));
        Assert.Throws<ArgumentOutOfRangeException>(() => PkceHelper.GenerateCodeVerifier(128));

        var tempDir = Path.Combine(Path.GetTempPath(), "b2_auth_resilience_" + Guid.NewGuid().ToString("N"));
        try
        {
            using var store = new TokenConfigStore(tempDir);
            await store.SaveOAuthClientAsync("111-client.apps.googleusercontent.com", "GOCSPX-secret");
            await store.SaveOAuthTokensAsync(
                "stale-at",
                "valid-rt",
                DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeSeconds(),
                displayName: "Cached Listener",
                channelId: "UC_CACHED",
                handle: "@cached");

            // Case A: Offline at startup preserves Authorized cached state
            var offlineFactory = new StubHttpClientFactory(_ => throw new HttpRequestException("Network unreachable"));
            using var offlineAuth = new YouTubeAuthService(store, new SettingsService(tempDir), offlineFactory);
            await offlineAuth.InitializeAsync();
            Assert.Equal(AuthSessionState.Authorized, offlineAuth.State);
            Assert.True(offlineAuth.IsAuthorized);
            Assert.Equal("Cached Listener", offlineAuth.CurrentUser?.DisplayName);

            // Case B: Startup access token returns 401 before expiry -> retries once with forceRefresh=true
            var channelCalls = 0;
            var retryFactory = new StubHttpClientFactory(req =>
            {
                if (req.RequestUri!.AbsoluteUri == YouTubeAuthService.ChannelsEndpoint)
                {
                    channelCalls++;
                    if (channelCalls == 1)
                    {
                        return new HttpResponseMessage(HttpStatusCode.Unauthorized);
                    }

                    Assert.Equal("fresh-at", req.Headers.Authorization?.Parameter);
                    return JsonResponse(HttpStatusCode.OK, """{"items":[{"id":"UC_LIVE","snippet":{"title":"Live User"}}]}""");
                }

                if (req.RequestUri.AbsoluteUri == YouTubeAuthService.TokenEndpoint)
                {
                    return JsonResponse(HttpStatusCode.OK, """{"access_token":"fresh-at","expires_in":3600}""");
                }

                return new HttpResponseMessage(HttpStatusCode.NotFound);
            });

            using var recoveredAuth = new YouTubeAuthService(store, new SettingsService(tempDir), retryFactory);
            await recoveredAuth.InitializeAsync();
            Assert.Equal(2, channelCalls);
            Assert.Equal(AuthSessionState.Authorized, recoveredAuth.State);
            Assert.Equal("Live User", recoveredAuth.CurrentUser?.DisplayName);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task YouTubeApiService_Handles429Then401Refresh_PopulatesAlbumId_AndClearsCacheOnSignOut()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "b2_api_resilience_" + Guid.NewGuid().ToString("N"));
        try
        {
            using var store = new TokenConfigStore(tempDir);
            await store.SaveOAuthClientAsync("111-client.apps.googleusercontent.com", "GOCSPX-secret");
            await store.SaveOAuthTokensAsync("at_1", "rt_1", DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeSeconds(), "User", "UC_1");

            var chartAttempts = 0;
            var httpFactory = new StubHttpClientFactory(req =>
            {
                var uri = req.RequestUri!.AbsoluteUri;
                if (uri == YouTubeAuthService.ChannelsEndpoint)
                {
                    return JsonResponse(HttpStatusCode.OK, """{"items":[{"id":"UC_1","snippet":{"title":"User"}}]}""");
                }

                if (uri == YouTubeAuthService.TokenEndpoint)
                {
                    return JsonResponse(HttpStatusCode.OK, """{"access_token":"at_refreshed","expires_in":3600}""");
                }

                if (uri.Contains("chart=mostPopular", StringComparison.Ordinal))
                {
                    chartAttempts++;
                    if (chartAttempts <= 2)
                    {
                        var r429 = new HttpResponseMessage((HttpStatusCode)429);
                        r429.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromMilliseconds(50));
                        return r429;
                    }

                    if (chartAttempts == 3)
                    {
                        return new HttpResponseMessage(HttpStatusCode.Unauthorized);
                    }

                    Assert.Equal("at_refreshed", req.Headers.Authorization?.Parameter);
                    return JsonResponse(HttpStatusCode.OK, """
                        {"items":[{"id":"v99","snippet":{"title":"Resilient Hit","channelId":"UC_H","channelTitle":"Artist H"},"contentDetails":{"duration":"PT3M00S"}}]}
                        """);
                }

                return new HttpResponseMessage(HttpStatusCode.NotFound);
            });

            using var settings = new SettingsService(tempDir);
            using var auth = new YouTubeAuthService(store, settings, httpFactory);
            await auth.InitializeAsync();
            using var api = new YouTubeApiService(httpFactory, auth);

            var tracks = await api.GetPopularMusicChartsAsync(10, "US");
            Assert.Equal(4, chartAttempts);
            var song = Assert.Single(tracks);
            Assert.Equal("yt_alb_v99", song.AlbumId);

            // Second call uses cache (no extra HTTP call)
            var cached = await api.GetPopularMusicChartsAsync(10, "US");
            Assert.Single(cached);
            Assert.Equal(4, chartAttempts);

            // SignOut invalidates API cache immediately
            await auth.SignOutAsync();
            Assert.Empty(await api.GetPopularMusicChartsAsync(10, "US"));
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task LoopbackOAuthListener_IgnoresTruncatedPreconnect_AndDecodesPlusQueryValues()
    {
        using var portProbe = new TcpListener(IPAddress.Loopback, 0);
        portProbe.Start();
        var port = ((IPEndPoint)portProbe.LocalEndpoint).Port;
        portProbe.Stop();

        var waitTask = LoopbackOAuthListener.WaitForCallbackAsync(port, "/callback", TimeSpan.FromSeconds(5));

        // Simulate Chrome/Edge speculative pre-connect closing without sending data
        using (var dummyClient = new TcpClient())
        {
            await dummyClient.ConnectAsync(IPAddress.Loopback, port);
        }

        // Send actual OAuth callback with '+' in query string
        using (var realClient = new TcpClient())
        {
            await realClient.ConnectAsync(IPAddress.Loopback, port);
            await using var stream = realClient.GetStream();
            var req = Encoding.ASCII.GetBytes("GET /callback?code=abc+def&state=st+1 HTTP/1.1\r\nHost: 127.0.0.1\r\nConnection: close\r\n\r\n");
            await stream.WriteAsync(req);
            await stream.FlushAsync();
        }

        var result = await waitTask;
        Assert.Equal("abc def", result.Code);
        Assert.Equal("st 1", result.State);
        Assert.Null(result.Error);
    }

    [Fact]
    public async Task HybridCatalogAndLocalLibrary_HandleTrailingSlashes_BrowseHidden_PreviewSearch_AndReLoveLiked()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "b2_catalog_test_" + Guid.NewGuid().ToString("N"));
        var folder = Path.Combine(tempRoot, "Music");
        Directory.CreateDirectory(folder);

        try
        {
            var wav = Path.Combine(folder, "01 - Tester - Sunny Song.wav");
            await File.WriteAllBytesAsync(wav, CreateTinyValidWav());

            using var settings = new SettingsService(tempRoot);
            using var localLib = new LocalLibraryService(settings, tempRoot);
            using var store = new TokenConfigStore(tempRoot);
            await store.SaveOAuthClientAsync("111-client.apps.googleusercontent.com", "GOCSPX-secret");
            await store.SaveOAuthTokensAsync("at", "rt", DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeSeconds(), "User", "UC_1");

            var httpFactory = new StubHttpClientFactory(req =>
            {
                var uri = req.RequestUri!.AbsoluteUri;
                if (uri == YouTubeAuthService.ChannelsEndpoint)
                {
                    return JsonResponse(HttpStatusCode.OK, """{"items":[{"id":"UC_1","snippet":{"title":"User"}}]}""");
                }

                if (uri.Contains("myRating=like", StringComparison.Ordinal))
                {
                    return JsonResponse(HttpStatusCode.OK, """
                        {"items":[{"id":"ytLikeA","snippet":{"categoryId":"10","title":"Liked A","channelId":"UC_A","channelTitle":"Artist A"},"contentDetails":{"duration":"PT3M10S"}}]}
                        """);
                }

                return JsonResponse(HttpStatusCode.OK, """{"items":[]}""");
            });

            using var auth = new YouTubeAuthService(store, settings, httpFactory);
            await auth.InitializeAsync();
            using var api = new YouTubeApiService(httpFactory, auth);
            using var hybrid = new HybridCatalogDataService(localLib, new PreviewCatalogDataService(), auth, api, settings);

            // 1. Add folder -> create custom playlist -> remove folder WITH trailing separator -> orphaned loved/custom tracks pruned
            await localLib.AddFolderAsync(folder);
            var localSong = Assert.Single(localLib.Songs);
            await hybrid.ToggleSongLoveStateAsync(localSong);
            var customPl = await hybrid.CreatePlaylistAsync("Mixed", initialTracks: [localSong]);
            Assert.Single(settings.Options.CustomPlaylists[0].Tracks);

            await localLib.RemoveFolderAsync(folder + Path.DirectorySeparatorChar);
            Assert.Empty(localLib.Songs);
            Assert.DoesNotContain(localSong.Id, settings.Options.LovedSongIds);
            Assert.Empty(settings.Options.CustomPlaylists[0].Tracks);

            // 2. Re-loving an unloved YouTube liked video restores it to yt_pl_liked & reconstructs artist lazily
            var lib = await hybrid.GetLibraryAsync();
            var liked = Assert.Single(lib.Songs, s => s.Id == "yt_vid_ytLikeA");
            await hybrid.ToggleSongLoveStateAsync(liked);
            Assert.False(liked.IsLoved);
            Assert.Empty((await hybrid.GetPlaylistAsync("yt_pl_liked"))!.Tracks);

            await hybrid.ToggleSongLoveStateAsync(liked);
            Assert.True(liked.IsLoved);
            Assert.Single((await hybrid.GetPlaylistAsync("yt_pl_liked"))!.Tracks);

            var lazyArtist = await hybrid.GetArtistAsync("yt_ch_UC_A");
            Assert.NotNull(lazyArtist);
            Assert.Equal("Artist A", lazyArtist!.Name);

            // 3. Preview search includes custom playlists & browse honors HiddenPlaylistIds
            await auth.ClearSessionAsync(clearApiKey: true, clearOAuthClient: true);
            Assert.True(hybrid.IsPreviewMode);
            var previewSearch = await hybrid.SearchAsync("Mixed");
            Assert.Contains(previewSearch.Playlists, p => p.Id == customPl.Id);

            await hybrid.DeletePlaylistAsync("pl_1");
            var browseAfterHide = await hybrid.GetBrowseFeedAsync();
            Assert.DoesNotContain(browseAfterHide.FeaturedPlaylists, p => p.Id == "pl_1");
            Assert.Contains(browseAfterHide.FeaturedPlaylists, p => p.Id == customPl.Id);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    [Fact]
    public void NavigationService_AndBrowseViewModel_SupportRepeatedSearchAndGenreNavigation()
    {
        var nav = new NavigationService();
        var navigatedCount = 0;
        nav.Navigated += (_, _) => navigatedCount++;

        nav.NavigateTo(AppSection.Search, parameter: "Pop");
        nav.NavigateTo(AppSection.Search, parameter: "Pop");
        Assert.Equal(2, navigatedCount);

        using var settings = new SettingsService(Path.Combine(Path.GetTempPath(), "b1_nav_" + Guid.NewGuid().ToString("N")));
        using var playback = new PlaybackService(new QueueService(), settings);
        var browse = new BrowseViewModel(
            new PreviewCatalogDataService(),
            playback,
            new QueueService(),
            nav);
        browse.SelectGenreCommand.Execute(new BrowseGenre { Id = "g_edm", Name = "电子节拍", AccentHex = "#0A84FF" });
        Assert.Equal("电子节拍", browse.SelectedGenreName);
        Assert.Equal(AppSection.Search, nav.Current.Section);
        Assert.Equal("电子节拍", nav.Current.Parameter);
    }

    [Fact]
    public async Task TransientCatalogViewModels_UnsubscribeOnDispose_SoSingletonEventsDoNotTouchDisposedInstances()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "b2_dispose_test_" + Guid.NewGuid().ToString("N"));
        try
        {
            using var settings = new SettingsService(tempDir);
            using var store = new TokenConfigStore(tempDir);
            using var localLib = new LocalLibraryService(settings, tempDir);
            var preview = new PreviewCatalogDataService();
            using var auth = new YouTubeAuthService(store, settings, new StubHttpClientFactory(_ => new HttpResponseMessage(HttpStatusCode.OK)));
            using var api = new YouTubeApiService(new StubHttpClientFactory(_ => new HttpResponseMessage(HttpStatusCode.OK)), auth);
            using var hybrid = new HybridCatalogDataService(localLib, preview, auth, api, settings);
            using var playback = new PlaybackService(new QueueService(), settings);
            var nav = new NavigationService();

            var homeVm = new HomeViewModel(hybrid, playback, new QueueService(), nav);
            var searchVm = new SearchViewModel(hybrid, playback, new QueueService(), nav);
            var settingsVm = new SettingsViewModel(settings, auth, new StubYouTubeBridgeService(), api, localLib);

            homeVm.Dispose();
            searchVm.Dispose();
            settingsVm.Dispose();

            // Raising singleton events after disposal must not mutate disposed VMs or throw
            var song = preview.FindSongById("s_1");
            if (song is not null)
            {
                await hybrid.ToggleSongLoveStateAsync(song);
            }

            Assert.Empty(searchVm.Songs);
            Assert.Empty(homeVm.RecommendedSongs);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    private static byte[] CreateTinyValidWav()
    {
        using var ms = new MemoryStream();
        using var bw = new BinaryWriter(ms);
        const int dataSize = 8000;
        bw.Write(Encoding.ASCII.GetBytes("RIFF"));
        bw.Write(36 + dataSize);
        bw.Write(Encoding.ASCII.GetBytes("WAVE"));
        bw.Write(Encoding.ASCII.GetBytes("fmt "));
        bw.Write(16);
        bw.Write((short)1);
        bw.Write((short)1);
        bw.Write(8000);
        bw.Write(8000);
        bw.Write((short)1);
        bw.Write((short)8);
        bw.Write(Encoding.ASCII.GetBytes("data"));
        bw.Write(dataSize);
        bw.Write(new byte[dataSize]);
        bw.Flush();
        return ms.ToArray();
    }

    private static HttpResponseMessage JsonResponse(HttpStatusCode code, string json) =>
        new(code) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private sealed class StubHttpClientFactory(Func<HttpRequestMessage, HttpResponseMessage> responder) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(new StubHandler(responder), disposeHandler: true);

        private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
                => Task.FromResult(responder(request));
        }
    }

    private sealed class StubLocalAudioEngine : ILocalAudioEngine
    {
        private TaskCompletionSource<bool> _loadStartedTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private TaskCompletionSource<bool>? _loadBlocker;

        public bool BlockNextLoad { get; set; }
        public int LoadCount { get; private set; }
        public bool IsMediaLoaded { get; private set; }
        public TimeSpan Position => TimeSpan.Zero;
        public TimeSpan Duration => TimeSpan.FromSeconds(180);
        public Task LoadStartedTask => _loadStartedTcs.Task;

#pragma warning disable CS0067
        public event EventHandler<TimeSpan>? MediaOpened;
        public event EventHandler? MediaEnded;
        public event EventHandler<string>? MediaFailed;
#pragma warning restore CS0067

        public void ReleaseBlockedLoad() => _loadBlocker?.TrySetResult(true);

        public async Task LoadAndPlayAsync(string filePath, double volume, bool isMuted, CancellationToken cancellationToken = default)
        {
            LoadCount++;
            _loadStartedTcs.TrySetResult(true);

            if (BlockNextLoad)
            {
                BlockNextLoad = false;
                _loadBlocker = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                using var reg = cancellationToken.Register(() => _loadBlocker.TrySetCanceled(cancellationToken));
                await _loadBlocker.Task.ConfigureAwait(false);
            }

            cancellationToken.ThrowIfCancellationRequested();
            IsMediaLoaded = true;
        }

        public void Play() { }
        public void Pause() { }
        public void Stop() => IsMediaLoaded = false;
        public void Seek(TimeSpan position) { }
        public void SetVolume(double volume, bool isMuted) { }
        public void Dispose() { }
    }

    private sealed class StubYouTubeBridgeService : IYouTubeBridgeService
    {
        public bool IsWebViewInitialized => true;
        public bool IsPlayerReady => true;
        public string ActiveVideoId { get; private set; } = string.Empty;

#pragma warning disable CS0067
        public event EventHandler? SdkReady;
        public event EventHandler<string>? SdkLoadFailed;
        public event EventHandler<YouTubeBridgeStateEvent>? PlaybackStateChanged;
        public event EventHandler<YouTubeBridgePositionEvent>? PlaybackPositionUpdated;
        public event EventHandler<string>? PlaybackEnded;
        public event EventHandler<BridgeErrorInfo>? PlaybackErrorOccurred;
#pragma warning restore CS0067

        public Task InitializeHostAsync(WebView2 webView, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task WaitForSdkReadyAsync(TimeSpan timeout, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task PlayVideoAsync(string videoId, double volume = 0.75, bool isMuted = false, CancellationToken cancellationToken = default)
        {
            ActiveVideoId = videoId;
            return Task.CompletedTask;
        }

        public Task PlayAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task PauseAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task StopAsync(CancellationToken cancellationToken = default)
        {
            ActiveVideoId = string.Empty;
            return Task.CompletedTask;
        }

        public Task SeekAsync(double seconds, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task SetVolumeAsync(double volume, bool isMuted, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<JsonElement?> SendCommandAsync(string action, object? payload = null, TimeSpan? timeout = null, CancellationToken cancellationToken = default)
            => Task.FromResult<JsonElement?>(null);

        public void SimulateState(string videoId, string state, double pos, double dur) =>
            PlaybackStateChanged?.Invoke(this, new YouTubeBridgeStateEvent(state, videoId, pos, dur));

        public void SimulatePosition(string videoId, double pos, double dur) =>
            PlaybackPositionUpdated?.Invoke(this, new YouTubeBridgePositionEvent(videoId, pos, dur));
    }
}
