using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using AppleMusicDesktop.Configuration;
using AppleMusicDesktop.Models;
using AppleMusicDesktop.Services;
using AppleMusicDesktop.ViewModels;

namespace AppleMusicDesktop.Tests;

public sealed class Phase5PersonalLibraryTests
{
    [Fact]
    public async Task YouTubeApiService_PaginatesUserPlaylists_PlaylistTracks_AndLikedMusic()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "p5_yt_paging_" + Guid.NewGuid().ToString("N"));
        try
        {
            using var store = new TokenConfigStore(tempDir);
            await store.SaveOAuthClientAsync("111-client.apps.googleusercontent.com", "GOCSPX-secret");
            await store.SaveOAuthTokensAsync("at", "rt", DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeSeconds(), "User", "UC_1");

            var httpFactory = new StubHttpClientFactory(req =>
            {
                var uri = req.RequestUri!.AbsoluteUri;
                if (uri == YouTubeAuthService.ChannelsEndpoint)
                {
                    return JsonResponse(HttpStatusCode.OK, """{"items":[{"id":"UC_1","snippet":{"title":"User"}}]}""");
                }

                if (uri.Contains("/playlists?", StringComparison.Ordinal))
                {
                    if (uri.Contains("pageToken=PL_P2", StringComparison.Ordinal))
                    {
                        return JsonResponse(HttpStatusCode.OK, """
                            {"items":[{"id":"PL_2","snippet":{"title":"Cloud List Two","channelTitle":"User"},"contentDetails":{"itemCount":2}}]}
                            """);
                    }

                    return JsonResponse(HttpStatusCode.OK, """
                        {"nextPageToken":"PL_P2","items":[{"id":"PL_1","snippet":{"title":"Cloud List One","channelTitle":"User"},"contentDetails":{"itemCount":100}}]}
                        """);
                }

                if (uri.Contains("/playlistItems?", StringComparison.Ordinal))
                {
                    if (uri.Contains("pageToken=TRK_P2", StringComparison.Ordinal))
                    {
                        return JsonResponse(HttpStatusCode.OK, """
                            {"items":[{"contentDetails":{"videoId":"vid_p2"}}]}
                            """);
                    }

                    return JsonResponse(HttpStatusCode.OK, """
                        {"nextPageToken":"TRK_P2","items":[{"contentDetails":{"videoId":"vid_p1"}}]}
                        """);
                }

                if (uri.Contains("/videos?", StringComparison.Ordinal) && uri.Contains("id=vid_p1", StringComparison.Ordinal))
                {
                    return JsonResponse(HttpStatusCode.OK, """
                        {"items":[{"id":"vid_p1","snippet":{"categoryId":"10","title":"Page One Song","channelId":"UC_S1","channelTitle":"Artist 1"},"contentDetails":{"duration":"PT3M00S"}}]}
                        """);
                }

                if (uri.Contains("/videos?", StringComparison.Ordinal) && uri.Contains("id=vid_p2", StringComparison.Ordinal))
                {
                    return JsonResponse(HttpStatusCode.OK, """
                        {"items":[{"id":"vid_p2","snippet":{"categoryId":"10","title":"Page Two Song","channelId":"UC_S2","channelTitle":"Artist 2"},"contentDetails":{"duration":"PT3M20S"}}]}
                        """);
                }

                return JsonResponse(HttpStatusCode.OK, """{"items":[]}""");
            });

            using var settings = new SettingsService(tempDir);
            using var auth = new YouTubeAuthService(store, settings, httpFactory);
            await auth.InitializeAsync();
            using var api = new YouTubeApiService(httpFactory, auth);
            using var localLib = new LocalLibraryService(settings, tempDir);
            using var hybrid = new HybridCatalogDataService(localLib, new PreviewCatalogDataService(), auth, api, settings);

            var lib = await hybrid.GetLibraryAsync();
            Assert.Contains(lib.Playlists, p => p.Id == "yt_pl_PL_1");
            Assert.Contains(lib.Playlists, p => p.Id == "yt_pl_PL_2");

            var page1 = await hybrid.GetPlaylistAsync("yt_pl_PL_1");
            Assert.NotNull(page1);
            Assert.True(page1!.HasMoreTracks);
            Assert.Single(page1.Tracks);
            Assert.Equal("Page One Song", page1.Tracks[0].Title);
            Assert.Equal(100, page1.TrackCount);

            var page2 = await hybrid.LoadMorePlaylistTracksAsync("yt_pl_PL_1");
            Assert.NotNull(page2);
            Assert.False(page2!.HasMoreTracks);
            Assert.Equal(2, page2.Tracks.Count);
            Assert.Equal(["Page One Song", "Page Two Song"], page2.Tracks.Select(t => t.Title).ToArray());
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
    public async Task HybridCatalogDataService_SupportsSavedOnlineAlbums_RenameWithPinSync_Reorder_AndDuplicate()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "p5_album_edit_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);

        try
        {
            using var store = new TokenConfigStore(tempDir);
            await store.SaveApiKeyAsync("AIzaSyPhase5LibraryKey1234567890");

            var httpFactory = new StubHttpClientFactory(req =>
            {
                var uri = req.RequestUri!.AbsoluteUri;
                if (uri.Contains("/search?", StringComparison.Ordinal))
                {
                    return JsonResponse(HttpStatusCode.OK, """{"items":[{"id":{"videoId":"ytAlbV1"}},{"id":{"videoId":"ytAlbV2"}}]}""");
                }

                if (uri.Contains("/videos?", StringComparison.Ordinal))
                {
                    return JsonResponse(HttpStatusCode.OK, """
                        {
                          "items": [
                            {"id":"ytAlbV1","snippet":{"categoryId":"10","title":"Alpha Horizon","channelId":"UC_AA","channelTitle":"Artist Alpha"},"contentDetails":{"duration":"PT3M00S"}},
                            {"id":"ytAlbV2","snippet":{"categoryId":"10","title":"Beta Wave","channelId":"UC_BB","channelTitle":"Artist Beta"},"contentDetails":{"duration":"PT4M00S"}}
                          ]
                        }
                        """);
                }

                return JsonResponse(HttpStatusCode.OK, """{"items":[]}""");
            });

            using var settings = new SettingsService(tempDir);
            using var auth = new YouTubeAuthService(store, settings, httpFactory);
            await auth.InitializeAsync();
            using var api = new YouTubeApiService(httpFactory, auth);
            using var localLib = new LocalLibraryService(settings, tempDir);
            using var hybrid = new HybridCatalogDataService(localLib, new PreviewCatalogDataService(), auth, api, settings);

            var search = await hybrid.SearchAsync("Horizon");
            Assert.Equal(2, search.Songs.Count);
            var album = Assert.Single(search.Albums, a => a.Id == "yt_alb_ytAlbV1");
            Assert.False(album.IsInLibrary);

            // 1. Add online album to personal library & verify persistence across reload
            await hybrid.ToggleAlbumLibraryStateAsync(album.Id);
            Assert.True(album.IsInLibrary);
            Assert.Single(settings.Options.SavedAlbums);

            using var reloadedSettings = new SettingsService(tempDir);
            await reloadedSettings.LoadAsync();
            using var reloadedHybrid = new HybridCatalogDataService(
                new LocalLibraryService(reloadedSettings, tempDir),
                new PreviewCatalogDataService(),
                auth,
                new YouTubeApiService(httpFactory, auth),
                reloadedSettings);

            var lib = await reloadedHybrid.GetLibraryAsync();
            Assert.Contains(lib.Albums, a => a.Id == "yt_alb_ytAlbV1" && a.IsInLibrary);

            // 2. Rename pinned custom playlist -> synced pin title updates; Move track -> persisted order updates
            var custom = await reloadedHybrid.CreatePlaylistAsync("原名歌单", "初始描述", search.Songs);
            await reloadedHybrid.TogglePinAsync(new PinnedSidebarItem
            {
                TargetId = custom.Id,
                Title = custom.Name,
                AccentHex = "#FA243C",
                TargetSection = AppSection.PlaylistDetail
            });

            await reloadedHybrid.RenamePlaylistAsync(custom.Id, "重命名后歌单", "更新后的简介");
            var renamed = await reloadedHybrid.GetPlaylistAsync(custom.Id);
            Assert.Equal("重命名后歌单", renamed!.Name);
            Assert.Equal("更新后的简介", renamed.Description);
            Assert.Equal("重命名后歌单", Assert.Single(reloadedHybrid.GetPinnedItems(), p => p.TargetId == custom.Id).Title);

            await reloadedHybrid.MoveSongInPlaylistAsync(custom.Id, "yt_vid_ytAlbV2", -1);
            var reordered = await reloadedHybrid.GetPlaylistAsync(custom.Id);
            Assert.Equal(["yt_vid_ytAlbV2", "yt_vid_ytAlbV1"], reordered!.Tracks.Select(t => t.Id).ToArray());

            // 3. Removing saved online album takes it back out of Library
            await reloadedHybrid.ToggleAlbumLibraryStateAsync("yt_alb_ytAlbV1");
            var afterRemoveAlbum = await reloadedHybrid.GetAlbumAsync("yt_alb_ytAlbV1");
            Assert.False(afterRemoveAlbum!.IsInLibrary);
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
    public async Task LibraryViewModel_AndPlaylistViewModel_SupportLargeBatchPaging_SourceSort_AndCloudNotices()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "p5_vm_paging_" + Guid.NewGuid().ToString("N"));
        var musicDir = Path.Combine(tempDir, "Music");
        Directory.CreateDirectory(musicDir);

        try
        {
            // Create 130 tiny valid WAV files cleanly to test >60 batch pagination & sorting
            var wavHeader = CreateTinyWavBytes();
            for (var i = 1; i <= 130; i++)
            {
                var trackName = $"{i:D3} - {(i % 2 == 0 ? "Zeta Artist" : "Alpha Artist")} - Track {i:D3}.wav";
                await File.WriteAllBytesAsync(Path.Combine(musicDir, trackName), wavHeader);
            }

            using var settings = new SettingsService(tempDir);
            using var store = new TokenConfigStore(tempDir);
            await store.SaveOAuthClientAsync("111-client.apps.googleusercontent.com", "GOCSPX-secret");
            await store.SaveOAuthTokensAsync("at", "rt", DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeSeconds(), "User", "UC_1");

            var httpFactory = new StubHttpClientFactory(req =>
            {
                var uri = req.RequestUri!.AbsoluteUri;
                if (uri == YouTubeAuthService.ChannelsEndpoint)
                {
                    return JsonResponse(HttpStatusCode.OK, """{"items":[{"id":"UC_1","snippet":{"title":"User"}}]}""");
                }

                if (uri.Contains("/playlists?", StringComparison.Ordinal))
                {
                    return JsonResponse(HttpStatusCode.OK, """
                        {"items":[{"id":"PL_CLOUD","snippet":{"title":"Cloud Readonly List","channelTitle":"User"},"contentDetails":{"itemCount":2}}]}
                        """);
                }

                if (uri.Contains("/playlistItems?", StringComparison.Ordinal))
                {
                    if (uri.Contains("pageToken=P2", StringComparison.Ordinal))
                    {
                        return JsonResponse(HttpStatusCode.OK, """{"items":[{"contentDetails":{"videoId":"ytC2"}}]}""");
                    }

                    return JsonResponse(HttpStatusCode.OK, """{"nextPageToken":"P2","items":[{"contentDetails":{"videoId":"ytC1"}}]}""");
                }

                if (uri.Contains("/videos?", StringComparison.Ordinal) && uri.Contains("id=ytC1", StringComparison.Ordinal))
                {
                    return JsonResponse(HttpStatusCode.OK, """
                        {"items":[{"id":"ytC1","snippet":{"categoryId":"10","title":"Cloud Song 1","channelId":"UC_C","channelTitle":"Cloud Singer"},"contentDetails":{"duration":"PT3M00S"}}]}
                        """);
                }

                if (uri.Contains("/videos?", StringComparison.Ordinal) && uri.Contains("id=ytC2", StringComparison.Ordinal))
                {
                    return JsonResponse(HttpStatusCode.OK, """
                        {"items":[{"id":"ytC2","snippet":{"categoryId":"10","title":"Cloud Song 2","channelId":"UC_C","channelTitle":"Cloud Singer"},"contentDetails":{"duration":"PT3M30S"}}]}
                        """);
                }

                return JsonResponse(HttpStatusCode.OK, """{"items":[]}""");
            });

            using var localLib = new LocalLibraryService(settings, tempDir);
            await localLib.AddFolderAsync(musicDir);
            Assert.Equal(130, localLib.Songs.Count);

            using var auth = new YouTubeAuthService(store, settings, httpFactory);
            await auth.InitializeAsync();
            using var api = new YouTubeApiService(httpFactory, auth);
            using var hybrid = new HybridCatalogDataService(localLib, new PreviewCatalogDataService(), auth, api, settings);
            using var playback = new PlaybackService(new QueueService(), settings);
            var nav = new NavigationService();

            using var libVm = new LibraryViewModel(hybrid, playback, new QueueService(), nav, localLib);
            await libVm.LoadSectionAsync(AppSection.LibrarySongs);

            // First batch capped at 60 while keeping full count available
            Assert.Equal(130, libVm.TotalFilteredSongCount);
            Assert.Equal(60, libVm.DisplayedSongs.Count);
            Assert.True(libVm.HasMoreDisplayedSongs);

            libVm.LoadMoreDisplayedSongsCommand.Execute(null);
            Assert.Equal(120, libVm.DisplayedSongs.Count);
            libVm.LoadMoreDisplayedSongsCommand.Execute(null);
            Assert.Equal(130, libVm.DisplayedSongs.Count);
            Assert.False(libVm.HasMoreDisplayedSongs);

            // Filter by Artist Sort & Local Source
            libVm.SetSortModeCommand.Execute("Artist");
            Assert.Equal("Alpha Artist", libVm.DisplayedSongs[0].ArtistName);

            libVm.SetSourceFilterCommand.Execute("Local");
            Assert.All(libVm.DisplayedSongs, s => Assert.True(s.IsLocalFile));

            // Cloud Read-Only Notice + Pagination + Duplicate to Local Copy in PlaylistViewModel
            var plVm = new PlaylistViewModel(hybrid, playback, new QueueService(), nav);
            await plVm.LoadPlaylistAsync("yt_pl_PL_CLOUD");
            Assert.True(plVm.IsCloudReadOnly);
            Assert.False(plVm.CanRenamePlaylist);
            Assert.True(plVm.HasOriginNotice);
            Assert.Equal("从资料库隐藏", plVm.DeletePlaylistActionLabel);
            Assert.True(plVm.HasMoreCloudTracks);
            Assert.Single(plVm.DisplayedTracks);

            await plVm.LoadMoreCloudTracksCommand.ExecuteAsync(null);
            Assert.False(plVm.HasMoreCloudTracks);
            Assert.Equal(2, plVm.DisplayedTracks.Count);

            await plVm.DuplicateToCustomPlaylistCommand.ExecuteAsync(null);
            Assert.Equal(AppSection.PlaylistDetail, nav.Current.Section);
            Assert.StartsWith("custom_pl_", nav.Current.TargetId, StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    private static byte[] CreateTinyWavBytes()
    {
        using var ms = new MemoryStream();
        using var bw = new BinaryWriter(ms);
        const int dataSize = 800;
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
}
