using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using AppleMusicDesktop.Configuration;
using AppleMusicDesktop.Models;
using AppleMusicDesktop.Services;
using AppleMusicDesktop.Services.Interfaces;
using Microsoft.Web.WebView2.Wpf;

namespace AppleMusicDesktop.Tests;

public sealed class YouTubeMusicAccessTests
{
    [Fact]
    public void BuildAuthorizeUrl_ContainsGoogleOAuthPkceOfflineAndYouTubeScope()
    {
        var url = YouTubeAuthService.BuildAuthorizeUrl(
            clientId: "123456-abc.apps.googleusercontent.com",
            redirectUri: "http://127.0.0.1:8888/callback",
            codeChallenge: "challenge_xyz",
            state: "state_123");

        Assert.StartsWith("https://accounts.google.com/o/oauth2/v2/auth?", url, StringComparison.Ordinal);
        Assert.Contains("response_type=code", url, StringComparison.Ordinal);
        Assert.Contains("code_challenge_method=S256", url, StringComparison.Ordinal);
        Assert.Contains("code_challenge=challenge_xyz", url, StringComparison.Ordinal);
        Assert.Contains("access_type=offline", url, StringComparison.Ordinal);
        Assert.Contains("prompt=consent", url, StringComparison.Ordinal);
        Assert.Contains("state=state_123", url, StringComparison.Ordinal);
        Assert.Contains(Uri.EscapeDataString("http://127.0.0.1:8888/callback"), url, StringComparison.Ordinal);
        Assert.Contains(Uri.EscapeDataString(YouTubeAuthService.RequiredScopes), url, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SaveCredentials_PersistsEncryptedSessionViaDpapi()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "yt_dpapi_test_" + Guid.NewGuid().ToString("N"));
        try
        {
            const string apiKey = "AIzaSyTestExampleKey1234567890";
            const string clientId = "987654-test.apps.googleusercontent.com";
            const string clientSecret = "GOCSPX-secret-example-value";

            var store = new TokenConfigStore(tempDir);
            var settings = new SettingsService(tempDir);
            var httpFactory = new StubHttpClientFactory(_ => new HttpResponseMessage(HttpStatusCode.OK));

            var auth = new YouTubeAuthService(store, settings, httpFactory);
            await auth.SaveApiKeyAsync(apiKey);
            await auth.SaveOAuthClientAsync(clientId, clientSecret);

            var rawEncrypted = await File.ReadAllTextAsync(Path.Combine(tempDir, "yt_session.dat"), Encoding.UTF8);
            Assert.DoesNotContain(apiKey, rawEncrypted, StringComparison.Ordinal);
            Assert.DoesNotContain(clientSecret, rawEncrypted, StringComparison.Ordinal);

            var reloaded = new YouTubeAuthService(store, settings, httpFactory);
            await reloaded.InitializeAsync();

            Assert.True(reloaded.HasApiKey);
            Assert.True(reloaded.HasOAuthClient);
            Assert.True(reloaded.IsCatalogConfigured);
            Assert.Equal(apiKey, reloaded.ApiKey);
            Assert.Equal(clientId, reloaded.ClientId);
            Assert.Equal(AuthSessionState.NeedsUserAuth, reloaded.State);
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
    public async Task InitializeAndRefresh_SendsClientSecretAndHandlesInvalidGrant()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "yt_refresh_test_" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new TokenConfigStore(tempDir);
            await store.SaveOAuthClientAsync("111-client.apps.googleusercontent.com", "GOCSPX-mysecret");
            await store.SaveOAuthTokensAsync(
                accessToken: "expired-at",
                refreshToken: "initial-rt",
                expiresAtUnixSeconds: DateTimeOffset.UtcNow.ToUnixTimeSeconds() - 300);

            var failRefresh = false;
            var httpFactory = new StubHttpClientFactory(req =>
            {
                if (req.RequestUri!.AbsoluteUri == YouTubeAuthService.TokenEndpoint)
                {
                    if (failRefresh)
                    {
                        return JsonResponse(HttpStatusCode.BadRequest, """{"error":"invalid_grant"}""");
                    }

                    var formBody = req.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
                    Assert.Contains("client_secret=GOCSPX-mysecret", formBody, StringComparison.Ordinal);
                    return JsonResponse(HttpStatusCode.OK, """
                        {"access_token":"fresh-google-at","expires_in":3600}
                        """);
                }

                if (req.RequestUri.AbsoluteUri == YouTubeAuthService.ChannelsEndpoint)
                {
                    Assert.Equal("fresh-google-at", req.Headers.Authorization?.Parameter);
                    return JsonResponse(HttpStatusCode.OK, """
                        {"items":[{"id":"UC_123","snippet":{"title":"Fufu Listener","customUrl":"@fufulistener"}}]}
                        """);
                }

                return new HttpResponseMessage(HttpStatusCode.NotFound);
            });

            var auth = new YouTubeAuthService(store, new SettingsService(tempDir), httpFactory);
            await auth.InitializeAsync();

            Assert.True(auth.IsAuthorized);
            Assert.Equal(AuthSessionState.Authorized, auth.State);
            Assert.Equal("Fufu Listener", auth.CurrentUser?.DisplayName);
            Assert.Equal("@fufulistener", auth.CurrentUser?.CustomHandle);

            failRefresh = true;
            await Assert.ThrowsAsync<InvalidOperationException>(() => auth.GetValidAccessTokenAsync(forceRefresh: true));
            Assert.Equal(AuthSessionState.Expired, auth.State);
            Assert.False(auth.IsAuthorized);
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
    public async Task YouTubeApiService_SearchesDecodesHtmlParsesDurationAndVerifiesApiKey()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "yt_api_test_" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new TokenConfigStore(tempDir);
            await store.SaveApiKeyAsync("AIzaSyValidApiKey12345678901234");

            var httpFactory = new StubHttpClientFactory(req =>
            {
                var uri = req.RequestUri!.AbsoluteUri;
                Assert.Contains("key=AIzaSyValidApiKey12345678901234", uri, StringComparison.Ordinal);

                if (uri.Contains("/search?", StringComparison.Ordinal))
                {
                    return JsonResponse(HttpStatusCode.OK, """
                        {"items":[{"id":{"videoId":"dQw4w9WgXcQ"}}]}
                        """);
                }

                if (uri.Contains("/videos?", StringComparison.Ordinal) && uri.Contains("chart=mostPopular", StringComparison.Ordinal))
                {
                    return JsonResponse(HttpStatusCode.OK, """
                        {"items":[{"id":"chartVid1","snippet":{"title":"Chart Song","channelId":"UC1","channelTitle":"Artist - Topic","thumbnails":{"high":{"url":"https://i.ytimg.com/vi/chartVid1/hqdefault.jpg"}}},"contentDetails":{"duration":"PT4M05S"}}]}
                        """);
                }

                if (uri.Contains("/videos?", StringComparison.Ordinal))
                {
                    return JsonResponse(HttpStatusCode.OK, """
                        {"items":[{"id":"dQw4w9WgXcQ","snippet":{"title":"Tom &amp; Jerry - Theme","channelId":"UC_topic","channelTitle":"Composer Name - Topic","thumbnails":{"maxres":{"url":"https://i.ytimg.com/vi/dQw4w9WgXcQ/maxresdefault.jpg"}}},"contentDetails":{"duration":"PT3M42S"}}]}
                        """);
                }

                return new HttpResponseMessage(HttpStatusCode.NotFound);
            });

            var auth = new YouTubeAuthService(store, new SettingsService(tempDir), httpFactory);
            await auth.InitializeAsync();
            Assert.Equal(AuthSessionState.ApiKeyReady, auth.State);

            var api = new YouTubeApiService(httpFactory, auth);
            var results = await api.SearchMusicAsync("Tom");

            var track = Assert.Single(results);
            Assert.True(track.IsYouTubeTrack);
            Assert.Equal("dQw4w9WgXcQ", track.YouTubeVideoId);
            Assert.Equal("Tom & Jerry - Theme", track.Title);
            Assert.Equal("Composer Name", track.ArtistName);
            Assert.Equal(TimeSpan.FromMinutes(3) + TimeSpan.FromSeconds(42), track.Duration);
            Assert.Equal("https://i.ytimg.com/vi/dQw4w9WgXcQ/maxresdefault.jpg", track.ArtworkUrl);

            var report = await api.VerifyConnectionAsync();
            Assert.Equal(1, report.SampleItemCount);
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
    public async Task HybridCatalogDataService_LoadsMultiRegionHomeRecommendationsAndArtists()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "yt_home_rec_test_" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new TokenConfigStore(tempDir);
            await store.SaveApiKeyAsync("AIzaSyHomeRecommendationKey123456");

            var chartCalls = 0;
            var httpFactory = new StubHttpClientFactory(req =>
            {
                var uri = req.RequestUri!.AbsoluteUri;
                if (uri.Contains("chart=mostPopular", StringComparison.Ordinal))
                {
                    Interlocked.Increment(ref chartCalls);
                    var regionTag = uri.Contains("regionCode=TW", StringComparison.Ordinal) ? "TW"
                        : uri.Contains("regionCode=US", StringComparison.Ordinal) ? "US"
                        : uri.Contains("regionCode=JP", StringComparison.Ordinal) ? "JP"
                        : "KR";
                    var json = """
                        {"items":[{"id":"vid_{R}","snippet":{"title":"Hit {R}","channelId":"UC_{R}","channelTitle":"Artist {R} - Topic","thumbnails":{"high":{"url":"https://i.ytimg.com/vi/vid_{R}/hqdefault.jpg"}}},"contentDetails":{"duration":"PT3M15S"}}]}
                        """.Replace("{R}", regionTag, StringComparison.Ordinal);
                    return JsonResponse(HttpStatusCode.OK, json);
                }

                return new HttpResponseMessage(HttpStatusCode.NotFound);
            });

            var settings = new SettingsService(tempDir);
            var auth = new YouTubeAuthService(store, settings, httpFactory);
            await auth.InitializeAsync();
            var api = new YouTubeApiService(httpFactory, auth);
            var localLib = new LocalLibraryService(settings, tempDir);
            var hybrid = new HybridCatalogDataService(localLib, new PreviewCatalogDataService(), auth, api);

            Assert.False(hybrid.IsPreviewMode);

            var home = await hybrid.GetHomeFeedAsync();
            Assert.Equal(4, home.RecommendedPlaylists.Count);
            Assert.Equal(4, home.RecommendedSongs!.Count);
            Assert.Equal(4, home.HeavyRotationArtists.Count);

            var artist = await hybrid.GetArtistAsync("yt_ch_UC_TW");
            Assert.NotNull(artist);
            Assert.Equal("Artist TW", artist!.Name);
            Assert.Single(artist.TopSongs);

            // Second call uses cache; RefreshRecommendationsAsync clears cache and triggers fresh fetch
            await hybrid.GetHomeFeedAsync();
            Assert.Equal(4, chartCalls);

            await hybrid.RefreshRecommendationsAsync();
            await hybrid.GetHomeFeedAsync();
            Assert.Equal(8, chartCalls);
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
    public async Task PlaybackService_RoutesBetweenYouTubeBridgeAndLocalAudioEngine()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "yt_playback_test_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);

        try
        {
            var localWav = Path.Combine(tempDir, "local.wav");
            await File.WriteAllBytesAsync(localWav, [0x52, 0x49, 0x46, 0x46]);

            var ytSong = new Song
            {
                Id = "yt_vid_1",
                YouTubeVideoId = "abc123xyz",
                Title = "YouTube Track",
                ArtistName = "Online Artist",
                Duration = TimeSpan.FromSeconds(180)
            };
            var localSong = new Song
            {
                Id = "local_1",
                FilePath = localWav,
                Title = "Local Track",
                ArtistName = "Local Artist",
                Duration = TimeSpan.FromSeconds(90)
            };

            var ytBridge = new FakeYouTubeBridgeService();
            var localEngine = new FakeLocalEngine();
            using var playback = new PlaybackService(new QueueService(), new SettingsService(tempDir), localEngine, ytBridge);

            await playback.PlaySongAsync(ytSong, [ytSong, localSong]);
            Assert.Equal("abc123xyz", ytBridge.ActiveVideoId);
            Assert.True(ytBridge.IsPlaying);
            Assert.Equal(PlaybackStatus.Buffering, playback.Snapshot.Status);

            ytBridge.SimulatePlaying(12.5, 180.0);
            Assert.Equal(PlaybackStatus.Playing, playback.Snapshot.Status);
            Assert.Equal(string.Empty, playback.Snapshot.StatusMessage);

            await playback.TogglePlayPauseAsync();
            Assert.False(ytBridge.IsPlaying);
            Assert.Equal(PlaybackStatus.Paused, playback.Snapshot.Status);

            await playback.SeekAsync(TimeSpan.FromSeconds(45));
            Assert.Equal(45.0, ytBridge.LastSeekSeconds, 2);

            await playback.NextAsync();
            Assert.Equal(localWav, localEngine.LoadedPath);
            Assert.True(ytBridge.WasStopped);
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
    public async Task GetLikedMusicAsync_FiltersOutNonMusicVideosAndPagesCorrectly()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "yt_liked_filter_test_" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new TokenConfigStore(tempDir);
            await store.SaveOAuthClientAsync("111-client.apps.googleusercontent.com", "GOCSPX-mysecret");
            await store.SaveOAuthTokensAsync("at", "rt", DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeSeconds());

            var httpFactory = new StubHttpClientFactory(req =>
            {
                var uri = req.RequestUri!.AbsoluteUri;
                if (uri.Contains("channels?part=snippet&mine=true", StringComparison.Ordinal))
                {
                    return JsonResponse(HttpStatusCode.OK, """{"items":[{"id":"UC_ME","snippet":{"title":"Listener"}}]}""");
                }

                if (uri.Contains("myRating=like", StringComparison.Ordinal))
                {
                    if (uri.Contains("pageToken=PAGE2", StringComparison.Ordinal))
                    {
                        return JsonResponse(HttpStatusCode.OK, """
                            {
                              "items": [
                                {"id":"music2","snippet":{"categoryId":"10","title":"Liked Song Two","channelId":"UC_M2","channelTitle":"Artist 2","thumbnails":{"high":{"url":"https://i.ytimg.com/vi/music2/hqdefault.jpg"}}},"contentDetails":{"duration":"PT4M00S"}},
                                {"id":"tech1","snippet":{"categoryId":"28","title":"GPU Review","channelId":"UC_T1","channelTitle":"Tech Channel","thumbnails":{"high":{"url":"https://i.ytimg.com/vi/tech1/hqdefault.jpg"}}},"contentDetails":{"duration":"PT12M00S"}}
                              ]
                            }
                            """);
                    }

                    return JsonResponse(HttpStatusCode.OK, """
                        {
                          "nextPageToken": "PAGE2",
                          "items": [
                            {"id":"vlog1","snippet":{"categoryId":"22","title":"Weekend Vlog","channelId":"UC_V1","channelTitle":"Vloggers","thumbnails":{"high":{"url":"https://i.ytimg.com/vi/vlog1/hqdefault.jpg"}}},"contentDetails":{"duration":"PT8M10S"}},
                            {"id":"music1","snippet":{"categoryId":"10","title":"Liked Song One","channelId":"UC_M1","channelTitle":"Artist 1 - Topic","thumbnails":{"high":{"url":"https://i.ytimg.com/vi/music1/hqdefault.jpg"}}},"contentDetails":{"duration":"PT3M20S"}},
                            {"id":"game1","snippet":{"categoryId":"20","title":"Game Walkthrough","channelId":"UC_G1","channelTitle":"Gamer","thumbnails":{"high":{"url":"https://i.ytimg.com/vi/game1/hqdefault.jpg"}}},"contentDetails":{"duration":"PT25M00S"}}
                          ]
                        }
                        """);
                }

                return new HttpResponseMessage(HttpStatusCode.NotFound);
            });

            var auth = new YouTubeAuthService(store, new SettingsService(tempDir), httpFactory);
            await auth.InitializeAsync();
            var api = new YouTubeApiService(httpFactory, auth);

            var likedMusic = await api.GetLikedMusicAsync(10);
            Assert.Equal(2, likedMusic.Count);
            Assert.Equal(["music1", "music2"], likedMusic.Select(s => s.YouTubeVideoId).ToArray());
            Assert.All(likedMusic, s => Assert.True(s.IsLoved));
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
    public async Task HybridCatalogDataService_PersistsYouTubeFavoritesCustomPlaylistsAndPlaylistDeletion()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "yt_fav_custom_test_" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new TokenConfigStore(tempDir);
            await store.SaveOAuthClientAsync("111-client.apps.googleusercontent.com", "GOCSPX-mysecret");
            await store.SaveOAuthTokensAsync("at", "rt", DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeSeconds());
            await store.SaveApiKeyAsync("AIzaSyFavoritePlaylistTestKey12345");

            var httpFactory = new StubHttpClientFactory(req =>
            {
                var uri = req.RequestUri!.AbsoluteUri;
                if (uri.Contains("channels?part=snippet&mine=true", StringComparison.Ordinal))
                {
                    return JsonResponse(HttpStatusCode.OK, """{"items":[{"id":"UC_ME","snippet":{"title":"Listener"}}]}""");
                }

                if (uri.Contains("/search?", StringComparison.Ordinal))
                {
                    return JsonResponse(HttpStatusCode.OK, """{"items":[{"id":{"videoId":"ytFav01"}}]}""");
                }

                if (uri.Contains("/videos?", StringComparison.Ordinal) && uri.Contains("id=ytFav01", StringComparison.Ordinal))
                {
                    return JsonResponse(HttpStatusCode.OK, """
                        {"items":[{"id":"ytFav01","snippet":{"categoryId":"10","title":"Starlight Stream","channelId":"UC_S1","channelTitle":"Singer - Topic","thumbnails":{"high":{"url":"https://i.ytimg.com/vi/ytFav01/hqdefault.jpg"}}},"contentDetails":{"duration":"PT3M45S"}}]}
                        """);
                }

                if (uri.Contains("/playlists?", StringComparison.Ordinal))
                {
                    return JsonResponse(HttpStatusCode.OK, """
                        {"items":[{"id":"PL_REMOTE_1","snippet":{"title":"Remote Channel List","channelTitle":"Listener"},"contentDetails":{"itemCount":2}}]}
                        """);
                }

                if (uri.Contains("myRating=like", StringComparison.Ordinal))
                {
                    return JsonResponse(HttpStatusCode.OK, """
                        {"items":[{"id":"ytLiked01","snippet":{"categoryId":"10","title":"Liked Music Track","channelId":"UC_L1","channelTitle":"Musician","thumbnails":{"high":{"url":"https://i.ytimg.com/vi/ytLiked01/hqdefault.jpg"}}},"contentDetails":{"duration":"PT3M00S"}}]}
                        """);
                }

                return JsonResponse(HttpStatusCode.OK, """{"items":[]}""");
            });

            var settings = new SettingsService(tempDir);
            var auth = new YouTubeAuthService(store, settings, httpFactory);
            await auth.InitializeAsync();
            var api = new YouTubeApiService(httpFactory, auth);
            var localLib = new LocalLibraryService(settings, tempDir);
            var hybrid = new HybridCatalogDataService(localLib, new PreviewCatalogDataService(), auth, api, settings);

            // 1. Search result track -> favorite raises PropertyChanged, persists in LovedTracks & Library
            var search = await hybrid.SearchAsync("Starlight");
            var song = Assert.Single(search.Songs);
            var notified = false;
            song.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(Song.IsLoved))
                {
                    notified = true;
                }
            };

            await hybrid.ToggleSongLoveStateAsync(song);
            Assert.True(song.IsLoved);
            Assert.True(notified);
            Assert.Contains(song.Id, settings.Options.LovedSongIds);
            Assert.Contains(settings.Options.LovedTracks, t => t.Id == song.Id);

            // Re-instantiate service from persisted settings and verify state propagates onto fresh search result
            var reloadedSettings = new SettingsService(tempDir);
            await reloadedSettings.LoadAsync();
            var hybridReloaded = new HybridCatalogDataService(
                new LocalLibraryService(reloadedSettings, tempDir),
                new PreviewCatalogDataService(),
                auth,
                new YouTubeApiService(httpFactory, auth),
                reloadedSettings);

            var searchReloaded = await hybridReloaded.SearchAsync("Starlight");
            Assert.True(Assert.Single(searchReloaded.Songs).IsLoved);

            var libBeforeUnlove = await hybridReloaded.GetLibraryAsync();
            Assert.Contains(libBeforeUnlove.Songs, s => s.Id == "yt_vid_ytFav01" && s.IsLoved);
            Assert.Contains(libBeforeUnlove.Playlists, p => p.Id == "yt_pl_PL_REMOTE_1");

            // 2. Unloving a YouTube liked video removes it from yt_pl_liked & records exclusion
            var likedSong = Assert.Single(libBeforeUnlove.Songs, s => s.Id == "yt_vid_ytLiked01");
            await hybridReloaded.ToggleSongLoveStateAsync(likedSong);
            Assert.False(likedSong.IsLoved);
            Assert.Contains("yt_vid_ytLiked01", reloadedSettings.Options.ExcludedLikedSongIds);

            // 3. Create custom playlist, add song, remove song, delete custom playlist, hide synced playlist & restore
            var created = await hybridReloaded.CreatePlaylistAsync("深夜循环", "个人收藏");
            await hybridReloaded.AddSongToPlaylistAsync(created.Id, song);

            var loadedCustom = await hybridReloaded.GetPlaylistAsync(created.Id);
            Assert.NotNull(loadedCustom);
            Assert.Equal(PlaylistOrigin.UserCustom, loadedCustom!.Origin);
            Assert.Single(loadedCustom.Tracks);

            await hybridReloaded.RemoveSongFromPlaylistAsync(created.Id, song.Id);
            var afterTrackRemoved = await hybridReloaded.GetPlaylistAsync(created.Id);
            Assert.Empty(afterTrackRemoved!.Tracks);

            await hybridReloaded.DeletePlaylistAsync(created.Id);
            Assert.Null(await hybridReloaded.GetPlaylistAsync(created.Id));

            await hybridReloaded.DeletePlaylistAsync("yt_pl_PL_REMOTE_1");
            Assert.True(hybridReloaded.HasHiddenPlaylists);
            var libHidden = await hybridReloaded.GetLibraryAsync();
            Assert.DoesNotContain(libHidden.Playlists, p => p.Id == "yt_pl_PL_REMOTE_1");

            await hybridReloaded.RestoreHiddenPlaylistsAsync();
            Assert.False(hybridReloaded.HasHiddenPlaylists);
            var libRestored = await hybridReloaded.GetLibraryAsync();
            Assert.Contains(libRestored.Playlists, p => p.Id == "yt_pl_PL_REMOTE_1");

            // 4. Pin management persists across reloads, supports removal/clearing, and auto-unpins deleted playlists
            Assert.Equal(3, hybridReloaded.GetPinnedItems().Count);
            var playlistToPin = await hybridReloaded.CreatePlaylistAsync("置顶测试歌单");
            await hybridReloaded.TogglePinAsync(new PinnedSidebarItem
            {
                TargetId = playlistToPin.Id,
                Title = playlistToPin.Name,
                AccentHex = "#FA243C",
                TargetSection = AppSection.PlaylistDetail
            });
            Assert.True(hybridReloaded.IsPinned(playlistToPin.Id, AppSection.PlaylistDetail));

            // Deleting a pinned playlist automatically removes its pin
            await hybridReloaded.DeletePlaylistAsync(playlistToPin.Id);
            Assert.False(hybridReloaded.IsPinned(playlistToPin.Id, AppSection.PlaylistDetail));

            // Removing all pins keeps PinnedItems permanently empty after reloading settings from disk
            await hybridReloaded.ClearPinnedItemsAsync();
            Assert.Empty(hybridReloaded.GetPinnedItems());
            Assert.True(reloadedSettings.Options.HasCustomizedPins);

            var thirdSettings = new SettingsService(tempDir);
            await thirdSettings.LoadAsync();
            var hybridThird = new HybridCatalogDataService(
                new LocalLibraryService(thirdSettings, tempDir),
                new PreviewCatalogDataService(),
                auth,
                new YouTubeApiService(httpFactory, auth),
                thirdSettings);
            Assert.Empty(hybridThird.GetPinnedItems());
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
    public async Task PlaybackService_ResetsProgressOnTrackSwitchAndIgnoresStaleYouTubeEvents()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "yt_switch_progress_test_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);

        try
        {
            var songA = new Song
            {
                Id = "yt_vid_A",
                YouTubeVideoId = "vid_A",
                Title = "Track A",
                ArtistName = "Artist A",
                Duration = TimeSpan.FromSeconds(180)
            };
            var songB = new Song
            {
                Id = "yt_vid_B",
                YouTubeVideoId = "vid_B",
                Title = "Track B",
                ArtistName = "Artist B",
                Duration = TimeSpan.FromSeconds(225)
            };

            var ytBridge = new FakeYouTubeBridgeService();
            var localEngine = new FakeLocalEngine();
            using var playback = new PlaybackService(new QueueService(), new SettingsService(tempDir), localEngine, ytBridge);

            await playback.PlaySongAsync(songA, [songA, songB]);
            ytBridge.SimulatePositionUpdate("vid_A", 142.0, 180.0);
            Assert.Equal(TimeSpan.FromSeconds(142), playback.Snapshot.Position);

            // Switching to Song B must immediately reset position to Zero
            await playback.PlaySongAsync(songB, [songA, songB]);
            Assert.Equal("vid_B", playback.Snapshot.CurrentSong?.YouTubeVideoId);
            Assert.Equal(TimeSpan.Zero, playback.Snapshot.Position);

            // Late position, state, and ended events belonging to Song A must all be ignored
            ytBridge.SimulatePositionUpdate("vid_A", 143.0, 180.0);
            ytBridge.SimulateStateForVideo("vid_A", "playing", 144.0, 180.0);
            ytBridge.SimulateEnded("vid_A");

            Assert.Equal("vid_B", playback.Snapshot.CurrentSong?.YouTubeVideoId);
            Assert.Equal(TimeSpan.Zero, playback.Snapshot.Position);

            // Authentic events for Song B update progress cleanly
            ytBridge.SimulatePositionUpdate("vid_B", 4.0, 225.0);
            Assert.Equal(TimeSpan.FromSeconds(4), playback.Snapshot.Position);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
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

    private sealed class FakeYouTubeBridgeService : IYouTubeBridgeService
    {
        public bool IsWebViewInitialized => true;
        public bool IsPlayerReady => true;
        public string ActiveVideoId { get; private set; } = string.Empty;
        public bool IsPlaying { get; private set; }
        public bool WasStopped { get; private set; }
        public double LastSeekSeconds { get; private set; }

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
            IsPlaying = true;
            WasStopped = false;
            return Task.CompletedTask;
        }

        public Task PlayAsync(CancellationToken cancellationToken = default)
        {
            IsPlaying = true;
            return Task.CompletedTask;
        }

        public Task PauseAsync(CancellationToken cancellationToken = default)
        {
            IsPlaying = false;
            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken cancellationToken = default)
        {
            IsPlaying = false;
            WasStopped = true;
            ActiveVideoId = string.Empty;
            return Task.CompletedTask;
        }

        public Task SeekAsync(double seconds, CancellationToken cancellationToken = default)
        {
            LastSeekSeconds = seconds;
            return Task.CompletedTask;
        }

        public void SimulatePlaying(double posSeconds, double durationSeconds) =>
            PlaybackStateChanged?.Invoke(this, new YouTubeBridgeStateEvent("playing", ActiveVideoId, posSeconds, durationSeconds));

        public void SimulateStateForVideo(string videoId, string state, double posSeconds, double durationSeconds) =>
            PlaybackStateChanged?.Invoke(this, new YouTubeBridgeStateEvent(state, videoId, posSeconds, durationSeconds));

        public void SimulatePositionUpdate(string videoId, double posSeconds, double durationSeconds) =>
            PlaybackPositionUpdated?.Invoke(this, new YouTubeBridgePositionEvent(videoId, posSeconds, durationSeconds));

        public void SimulateEnded(string videoId) =>
            PlaybackEnded?.Invoke(this, videoId);

        public Task SetVolumeAsync(double volume, bool isMuted, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task<JsonElement?> SendCommandAsync(string action, object? payload = null, TimeSpan? timeout = null, CancellationToken cancellationToken = default)
            => Task.FromResult<JsonElement?>(null);
    }

    private sealed class FakeLocalEngine : ILocalAudioEngine
    {
        public bool IsMediaLoaded { get; private set; }
        public string LoadedPath { get; private set; } = string.Empty;
        public TimeSpan Position => TimeSpan.Zero;
        public TimeSpan Duration => TimeSpan.FromSeconds(90);

#pragma warning disable CS0067
        public event EventHandler<TimeSpan>? MediaOpened;
        public event EventHandler? MediaEnded;
        public event EventHandler<string>? MediaFailed;
#pragma warning restore CS0067

        public Task LoadAndPlayAsync(string filePath, double volume, bool isMuted, CancellationToken cancellationToken = default)
        {
            LoadedPath = filePath;
            IsMediaLoaded = true;
            return Task.CompletedTask;
        }

        public void Play() { }
        public void Pause() { }
        public void Stop() => IsMediaLoaded = false;
        public void Seek(TimeSpan position) { }
        public void SetVolume(double volume, bool isMuted) { }
        public void Dispose() { }
    }
}
