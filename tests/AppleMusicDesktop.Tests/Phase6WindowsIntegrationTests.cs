using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using AppleMusicDesktop.Configuration;
using AppleMusicDesktop.Models;
using AppleMusicDesktop.Services;
using AppleMusicDesktop.Services.Interfaces;
using AppleMusicDesktop.ViewModels;
using AppleMusicDesktop.WindowsIntegration;
using Microsoft.Extensions.DependencyInjection;
using Windows.Media;

namespace AppleMusicDesktop.Tests;

public sealed class Phase6WindowsIntegrationTests
{
    [Fact]
    public async Task ArtworkCacheService_CachesToDisk_AndDeduplicatesConcurrentDownloads()
    {
        var cacheDir = Path.Combine(Path.GetTempPath(), "p6_art_cache_" + Guid.NewGuid().ToString("N"));
        try
        {
            var requestCount = 0;
            var payload = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

            var factory = new AsyncStubHttpClientFactory(async (_, ct) =>
            {
                Interlocked.Increment(ref requestCount);
                await gate.Task.WaitAsync(ct);
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(payload)
                };
            });

            using var service = new ArtworkCacheService(factory, cacheDir);
            const string url = "https://example.com/album/cover_512.png";

            var tasks = Enumerable.Range(0, 5)
                .Select(_ => service.GetOrFetchArtworkFileAsync(url))
                .ToArray();

            // Wait briefly so all 5 callers coalesce onto the same in-flight task, then release.
            await Task.Delay(30);
            gate.TrySetResult();

            var paths = await Task.WhenAll(tasks);

            Assert.Equal(1, Volatile.Read(ref requestCount));
            Assert.All(paths, p =>
            {
                Assert.False(string.IsNullOrWhiteSpace(p));
                Assert.True(File.Exists(p));
            });
            Assert.Single(paths.Distinct(StringComparer.OrdinalIgnoreCase));
            Assert.Equal(payload, await File.ReadAllBytesAsync(paths[0]!));

            // Subsequent fetch must hit fresh disk cache without performing any HTTP request.
            var cachedPath = await service.GetOrFetchArtworkFileAsync(url);
            Assert.Equal(paths[0], cachedPath);
            Assert.Equal(1, Volatile.Read(ref requestCount));
        }
        finally
        {
            if (Directory.Exists(cacheDir))
            {
                Directory.Delete(cacheDir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task ArtworkCacheService_ReturnsNullGracefullyOnHttpErrorAndOversizedResponse()
    {
        var cacheDir = Path.Combine(Path.GetTempPath(), "p6_art_err_" + Guid.NewGuid().ToString("N"));
        try
        {
            var factory = new AsyncStubHttpClientFactory((req, _) =>
            {
                if (req.RequestUri!.AbsolutePath.Contains("oversized", StringComparison.Ordinal))
                {
                    var content = new ByteArrayContent(new byte[] { 1, 2, 3, 4 });
                    content.Headers.ContentLength = 9L * 1024 * 1024;
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
                }

                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            });

            using var service = new ArtworkCacheService(factory, cacheDir);

            Assert.Null(await service.GetOrFetchArtworkFileAsync("https://example.com/missing.jpg"));
            Assert.Null(await service.GetOrFetchArtworkFileAsync("https://example.com/oversized.jpg"));
            Assert.Null(await service.GetOrFetchArtworkFileAsync("   "));
            Assert.Empty(Directory.EnumerateFiles(cacheDir));
        }
        finally
        {
            if (Directory.Exists(cacheDir))
            {
                Directory.Delete(cacheDir, recursive: true);
            }
        }
    }

    [Fact]
    public void SmtcService_MapsPlaybackStatus_AndGuardsRepeatedPlayPauseButtons()
    {
        Assert.Equal(MediaPlaybackStatus.Closed, SmtcService.MapPlaybackStatus(PlaybackStatus.Stopped, hasCurrentSong: false));
        Assert.Equal(MediaPlaybackStatus.Stopped, SmtcService.MapPlaybackStatus(PlaybackStatus.Stopped, hasCurrentSong: true));
        Assert.Equal(MediaPlaybackStatus.Playing, SmtcService.MapPlaybackStatus(PlaybackStatus.Playing, hasCurrentSong: true));
        Assert.Equal(MediaPlaybackStatus.Paused, SmtcService.MapPlaybackStatus(PlaybackStatus.Paused, hasCurrentSong: true));
        Assert.Equal(MediaPlaybackStatus.Changing, SmtcService.MapPlaybackStatus(PlaybackStatus.Buffering, hasCurrentSong: true));

        // Play key only toggles when not already playing/buffering; Pause key only toggles when playing/buffering.
        Assert.True(SmtcService.ShouldInvokeToggleForButton(SystemMediaTransportControlsButton.Play, PlaybackStatus.Paused));
        Assert.True(SmtcService.ShouldInvokeToggleForButton(SystemMediaTransportControlsButton.Play, PlaybackStatus.Stopped));
        Assert.False(SmtcService.ShouldInvokeToggleForButton(SystemMediaTransportControlsButton.Play, PlaybackStatus.Playing));
        Assert.False(SmtcService.ShouldInvokeToggleForButton(SystemMediaTransportControlsButton.Play, PlaybackStatus.Buffering));

        Assert.True(SmtcService.ShouldInvokeToggleForButton(SystemMediaTransportControlsButton.Pause, PlaybackStatus.Playing));
        Assert.True(SmtcService.ShouldInvokeToggleForButton(SystemMediaTransportControlsButton.Pause, PlaybackStatus.Buffering));
        Assert.False(SmtcService.ShouldInvokeToggleForButton(SystemMediaTransportControlsButton.Pause, PlaybackStatus.Paused));
        Assert.False(SmtcService.ShouldInvokeToggleForButton(SystemMediaTransportControlsButton.Pause, PlaybackStatus.Stopped));
    }

    [Fact]
    public void SmtcService_HandlesZeroWindowHandleAndToggleGracefully()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "p6_smtc_" + Guid.NewGuid().ToString("N"));
        try
        {
            var services = BuildCoreServiceCollection(tempDir);
            using var sp = services.BuildServiceProvider();
            using var smtc = new SmtcService(
                sp.GetRequiredService<IPlaybackService>(),
                sp.GetRequiredService<IArtworkCacheService>());

            smtc.Initialize(IntPtr.Zero);
            Assert.False(smtc.IsInitialized);
            Assert.True(smtc.IsEnabled);

            smtc.SetEnabled(false);
            Assert.False(smtc.IsEnabled);
            smtc.SetEnabled(true);
            Assert.True(smtc.IsEnabled);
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
    public void SystemTrayService_BuildTrayLabels_FormatsAndTruncatesTooltipAndMenu()
    {
        var idleSnapshot = new PlaybackSnapshot(
            CurrentSong: null,
            Status: PlaybackStatus.Stopped,
            Position: TimeSpan.Zero,
            Duration: TimeSpan.Zero,
            Volume: 0.75,
            IsMuted: false,
            RepeatMode: RepeatMode.Off,
            ShuffleMode: ShuffleMode.Off);

        var idleLabels = SystemTrayService.BuildTrayLabels(idleSnapshot);
        Assert.Equal("fufu FM · 准备就绪", idleLabels.Tooltip);
        Assert.Equal("当前无播放曲目", idleLabels.MenuSummary);
        Assert.Equal("播放 / 暂停", idleLabels.PlayPauseLabel);

        var longSong = new Song
        {
            Id = "long_1",
            Title = new string('A', 120),
            ArtistName = new string('B', 40)
        };

        var playingSnapshot = idleSnapshot with { CurrentSong = longSong, Status = PlaybackStatus.Playing };
        var playingLabels = SystemTrayService.BuildTrayLabels(playingSnapshot);
        Assert.True(playingLabels.Tooltip.Length <= 124);
        Assert.EndsWith("...", playingLabels.Tooltip, StringComparison.Ordinal);
        Assert.True(playingLabels.MenuSummary.Length <= 42);
        Assert.Equal("暂停播放", playingLabels.PlayPauseLabel);

        var pausedSnapshot = playingSnapshot with { Status = PlaybackStatus.Paused };
        var pausedLabels = SystemTrayService.BuildTrayLabels(pausedSnapshot);
        Assert.StartsWith("已暂停：", pausedLabels.Tooltip, StringComparison.Ordinal);
        Assert.Equal("继续播放", pausedLabels.PlayPauseLabel);
    }

    [Fact]
    public async Task YouTubeApiService_CoalescesConcurrentIdenticalGets_AndRetries429WithExponentialBackoff()
    {
        Assert.Equal(TimeSpan.FromMilliseconds(800), YouTubeApiService.CalculateRateLimitDelay(1, headers: null, jitterMs: 0));
        Assert.Equal(TimeSpan.FromMilliseconds(1600), YouTubeApiService.CalculateRateLimitDelay(2, headers: null, jitterMs: 0));
        Assert.Equal(TimeSpan.FromMilliseconds(3200), YouTubeApiService.CalculateRateLimitDelay(3, headers: null, jitterMs: 0));

        var headersShort = new HttpResponseMessage().Headers;
        headersShort.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromMilliseconds(5));
        Assert.Equal(TimeSpan.FromMilliseconds(20), YouTubeApiService.CalculateRateLimitDelay(1, headersShort));

        var headersLong = new HttpResponseMessage().Headers;
        headersLong.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(60));
        Assert.Equal(TimeSpan.FromSeconds(12), YouTubeApiService.CalculateRateLimitDelay(1, headersLong));

        var tempDir = Path.Combine(Path.GetTempPath(), "p6_yt_api_" + Guid.NewGuid().ToString("N"));
        try
        {
            using var store = new TokenConfigStore(tempDir);
            await store.SaveApiKeyAsync("AIzaSyTestKey1234567890");

            var callCount = 0;
            var firstAttemptEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var releaseFirstAttempt = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

            var factory = new AsyncStubHttpClientFactory(async (_, ct) =>
            {
                var n = Interlocked.Increment(ref callCount);
                if (n == 1)
                {
                    firstAttemptEntered.TrySetResult();
                    await releaseFirstAttempt.Task.WaitAsync(ct);
                }

                if (n <= 2)
                {
                    var resp = new HttpResponseMessage((HttpStatusCode)429);
                    resp.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromMilliseconds(25));
                    return resp;
                }

                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"status":"ok","attempt":3}""", Encoding.UTF8, "application/json")
                };
            });

            var settings = new SettingsService(tempDir);
            using var auth = new YouTubeAuthService(store, settings, factory);
            await auth.InitializeAsync();
            using var api = new YouTubeApiService(factory, auth);

            var firstCall = api.GetAsync("videos?part=snippet&id=abc123", requireOAuth: false);
            await firstAttemptEntered.Task;

            // Launch 3 additional identical concurrent requests while the first request is in-flight.
            var extraCalls = new[]
            {
                api.GetAsync("videos?part=snippet&id=abc123", requireOAuth: false),
                api.GetAsync("videos?part=snippet&id=abc123", requireOAuth: false),
                api.GetAsync("videos?part=snippet&id=abc123", requireOAuth: false)
            };

            releaseFirstAttempt.TrySetResult();

            var docs = await Task.WhenAll(firstCall, extraCalls[0], extraCalls[1], extraCalls[2]);
            try
            {
                // All 4 concurrent callers shared 1 initial 429 + 1 retry 429 + 1 success = 3 total HTTP requests.
                Assert.Equal(3, Volatile.Read(ref callCount));
                Assert.All(docs, doc =>
                {
                    Assert.Equal("ok", doc.RootElement.GetProperty("status").GetString());
                    Assert.Equal(3, doc.RootElement.GetProperty("attempt").GetInt32());
                });
            }
            finally
            {
                foreach (var d in docs)
                {
                    d.Dispose();
                }
            }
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
    public async Task SettingsViewModel_PersistsTrayAndSmtcPreferences_RoundTrip()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "p6_settings_" + Guid.NewGuid().ToString("N"));
        try
        {
            var services = BuildCoreServiceCollection(tempDir);
            services.AddSingleton<ISmtcService, SmtcService>();
            services.AddSingleton<ISystemTrayService, SystemTrayService>();
            services.AddTransient<SettingsViewModel>();

            using var sp = services.BuildServiceProvider();
            var settingsService = sp.GetRequiredService<ISettingsService>();
            await settingsService.LoadAsync();

            var smtc = sp.GetRequiredService<ISmtcService>();
            using var vm = sp.GetRequiredService<SettingsViewModel>();
            await vm.InitializeAsync();

            Assert.True(vm.MinimizeToTrayOnClose);
            Assert.True(vm.EnableSystemMediaControls);
            Assert.True(smtc.IsEnabled);

            await vm.DisableMinimizeToTrayCommand.ExecuteAsync(null);
            await vm.DisableSmtcCommand.ExecuteAsync(null);

            Assert.False(vm.MinimizeToTrayOnClose);
            Assert.False(vm.EnableSystemMediaControls);
            Assert.False(smtc.IsEnabled);

            var reloaded = new SettingsService(tempDir);
            await reloaded.LoadAsync();
            Assert.False(reloaded.Options.MinimizeToTrayOnClose);
            Assert.False(reloaded.Options.EnableSystemMediaControls);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    private static ServiceCollection BuildCoreServiceCollection(string tempDir)
    {
        var services = new ServiceCollection();
        services.AddHttpClient();
        services.AddSingleton(new TokenConfigStore(tempDir));
        services.AddSingleton<ISettingsService>(_ => new SettingsService(tempDir));
        services.AddSingleton<IArtworkCacheService>(sp =>
            new ArtworkCacheService(sp.GetRequiredService<IHttpClientFactory>(), Path.Combine(tempDir, "artwork")));
        services.AddSingleton<INavigationService, NavigationService>();
        services.AddSingleton<IQueueService, QueueService>();
        services.AddSingleton<ILocalAudioEngine, WinRtLocalAudioEngine>();
        services.AddSingleton<IPlaybackService, PlaybackService>();
        services.AddSingleton<ILyricsService, LyricsService>();
        services.AddSingleton<ILocalLibraryService>(sp =>
            new LocalLibraryService(sp.GetRequiredService<ISettingsService>(), tempDir));
        services.AddSingleton<PreviewCatalogDataService>();
        services.AddSingleton<ICatalogDataService, HybridCatalogDataService>();
        services.AddSingleton<IYouTubeBridgeService, YouTubeBridgeService>();
        services.AddSingleton<IYouTubeAuthService, YouTubeAuthService>();
        services.AddSingleton<IYouTubeApiService, YouTubeApiService>();
        return services;
    }

    private sealed class AsyncStubHttpClientFactory(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(new AsyncStubHandler(responder), disposeHandler: true);

        private sealed class AsyncStubHandler(
            Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder) : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
                => responder(request, cancellationToken);
        }
    }
}
