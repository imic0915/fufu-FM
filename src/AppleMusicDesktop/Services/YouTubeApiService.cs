using System.Collections.Concurrent;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Xml;
using AppleMusicDesktop.Models;
using AppleMusicDesktop.Services.Interfaces;

namespace AppleMusicDesktop.Services;

/// <summary>
/// Typed client wrapper over official YouTube Data API v3 (https://www.googleapis.com/youtube/v3/).
/// Supports both OAuth 2.0 Bearer tokens and API Keys, batches video duration lookups,
/// decodes HTML-encoded titles, and caches catalog/search responses to preserve daily free quota.
/// </summary>
public sealed class YouTubeApiService : IYouTubeApiService, IDisposable
{
    public static readonly Uri ApiBaseUri = new("https://www.googleapis.com/youtube/v3/");

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IYouTubeAuthService _authService;
    private readonly ConcurrentDictionary<string, (DateTime ExpiresUtc, IReadOnlyList<Song> Items)> _songListCache =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, (DateTime ExpiresUtc, PagedSongsResult Page)> _pagedCache =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, Lazy<Task<string>>> _inFlightRawGets =
        new(StringComparer.Ordinal);
    private readonly object _rateLimitSync = new();
    private readonly CancellationTokenSource _disposeCts = new();
    private DateTime _rateLimitedUntilUtc = DateTime.MinValue;
    private string _cachedChannelId = string.Empty;
    private bool _disposed;

    public YouTubeApiService(IHttpClientFactory httpClientFactory, IYouTubeAuthService authService)
    {
        _httpClientFactory = httpClientFactory;
        _authService = authService;
        _cachedChannelId = _authService.CurrentUser?.ChannelId ?? string.Empty;
        _authService.AuthStateChanged += OnAuthStateChanged;
    }

    private void OnAuthStateChanged(object? sender, AuthSessionState state)
    {
        var currentChannelId = _authService.CurrentUser?.ChannelId ?? string.Empty;
        if (state is AuthSessionState.Unconfigured or AuthSessionState.NeedsUserAuth or AuthSessionState.Expired ||
            !string.Equals(_cachedChannelId, currentChannelId, StringComparison.Ordinal))
        {
            _cachedChannelId = currentChannelId;
            ClearCache();
        }
    }

    public async Task<JsonDocument> GetAsync(
        string relativePathAndQuery,
        bool requireOAuth = false,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        cancellationToken.ThrowIfCancellationRequested();

        var normalized = relativePathAndQuery.TrimStart('/');
        var useOAuth = requireOAuth || _authService.IsAuthorized;
        var coalesceKey = $"{useOAuth}:{normalized}";

        Lazy<Task<string>>? created = null;
        var entry = _inFlightRawGets.GetOrAdd(coalesceKey, _ =>
        {
            created = new Lazy<Task<string>>(ExecuteAndRemoveAsync, LazyThreadSafetyMode.ExecutionAndPublication);
            return created;

            async Task<string> ExecuteAndRemoveAsync()
            {
                try
                {
                    return await ExecuteRawGetAsync(normalized, useOAuth).ConfigureAwait(false);
                }
                finally
                {
                    _inFlightRawGets.TryRemove(new KeyValuePair<string, Lazy<Task<string>>>(coalesceKey, created!));
                }
            }
        });

        var rawBody = cancellationToken.CanBeCanceled
            ? await entry.Value.WaitAsync(cancellationToken).ConfigureAwait(false)
            : await entry.Value.ConfigureAwait(false);

        try
        {
            return string.IsNullOrWhiteSpace(rawBody) ? JsonDocument.Parse("{}") : JsonDocument.Parse(rawBody);
        }
        catch (JsonException ex)
        {
            throw new HttpRequestException($"YouTube Data API 返回了无效的 JSON 响应：{ex.Message}", ex);
        }
    }

    internal static TimeSpan CalculateRateLimitDelay(int attempt, HttpResponseHeaders? headers, int jitterMs = -1)
    {
        TimeSpan? headerDelay = headers?.RetryAfter?.Delta;
        if (!headerDelay.HasValue && headers?.RetryAfter?.Date is DateTimeOffset retryDate)
        {
            headerDelay = retryDate - DateTimeOffset.UtcNow;
        }

        if (headerDelay.HasValue)
        {
            return headerDelay.Value < TimeSpan.FromMilliseconds(20)
                ? TimeSpan.FromMilliseconds(20)
                : (headerDelay.Value > TimeSpan.FromSeconds(12) ? TimeSpan.FromSeconds(12) : headerDelay.Value);
        }

        var clampedAttempt = Math.Clamp(attempt, 1, 5);
        var baseMs = 800 * Math.Pow(2, clampedAttempt - 1);
        var jitter = jitterMs >= 0 ? jitterMs : Random.Shared.Next(40, 220);
        var computed = TimeSpan.FromMilliseconds(baseMs + jitter);
        return computed > TimeSpan.FromSeconds(12) ? TimeSpan.FromSeconds(12) : computed;
    }

    private async Task<string> ExecuteRawGetAsync(string normalized, bool useOAuth)
    {
        var serviceToken = _disposeCts.Token;
        var client = _httpClientFactory.CreateClient("YouTubeApi");
        var forceRefresh = false;
        var hasRefreshedOnUnauthorized = false;
        var rateLimitRetries = 0;
        const int maxRateLimitRetries = 3;

        while (true)
        {
            serviceToken.ThrowIfCancellationRequested();

            TimeSpan cooldownDelay;
            lock (_rateLimitSync)
            {
                cooldownDelay = _rateLimitedUntilUtc - DateTime.UtcNow;
            }

            if (cooldownDelay > TimeSpan.Zero)
            {
                if (cooldownDelay > TimeSpan.FromSeconds(12))
                {
                    cooldownDelay = TimeSpan.FromSeconds(12);
                }

                await Task.Delay(cooldownDelay, serviceToken).ConfigureAwait(false);
            }

            var requestUri = BuildRequestUri(normalized, useOAuth);
            using var request = new HttpRequestMessage(HttpMethod.Get, requestUri);

            if (useOAuth)
            {
                var token = await _authService.GetValidAccessTokenAsync(forceRefresh, serviceToken)
                    .ConfigureAwait(false);
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            }

            using var response = await client.SendAsync(request, serviceToken).ConfigureAwait(false);

            if ((int)response.StatusCode == 429 && rateLimitRetries < maxRateLimitRetries)
            {
                rateLimitRetries++;
                var delay = CalculateRateLimitDelay(rateLimitRetries, response.Headers);
                var untilUtc = DateTime.UtcNow + delay;
                lock (_rateLimitSync)
                {
                    if (untilUtc > _rateLimitedUntilUtc)
                    {
                        _rateLimitedUntilUtc = untilUtc;
                    }
                }

                await Task.Delay(delay, serviceToken).ConfigureAwait(false);
                continue;
            }

            if (response.StatusCode == HttpStatusCode.Unauthorized && useOAuth)
            {
                if (!hasRefreshedOnUnauthorized)
                {
                    hasRefreshedOnUnauthorized = true;
                    forceRefresh = true;
                    continue;
                }

                await _authService.HandleUnauthorizedAsync("Google 访问令牌失效 (401)，请重新登录。", serviceToken)
                    .ConfigureAwait(false);
                throw new HttpRequestException("YouTube Data API 授权失效 (401)。");
            }

            var rawBody = await response.Content.ReadAsStringAsync(serviceToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                if ((int)response.StatusCode == 429)
                {
                    throw new HttpRequestException("YouTube Data API 请求过于频繁 (429)，已自动退避重试仍受限，请稍后再试。");
                }

                if (response.StatusCode == HttpStatusCode.Forbidden &&
                    rawBody.Contains("quotaExceeded", StringComparison.OrdinalIgnoreCase))
                {
                    throw new HttpRequestException("YouTube Data API 今日免费配额已达上限，请明日再试（本地音频播放不受影响）。");
                }

                if (response.StatusCode == HttpStatusCode.BadRequest &&
                    rawBody.Contains("API key not valid", StringComparison.OrdinalIgnoreCase))
                {
                    throw new HttpRequestException("YouTube Data API Key 无效，请检查是否已开通 YouTube Data API v3。");
                }

                throw new HttpRequestException($"YouTube Data API 请求失败，HTTP 状态码：{(int)response.StatusCode}。");
            }

            return rawBody;
        }
    }

    public async Task<YouTubeConnectivityReport> VerifyConnectionAsync(CancellationToken cancellationToken = default)
    {
        if (_authService.IsAuthorized)
        {
            using var chDoc = await GetAsync("channels?part=snippet&mine=true", requireOAuth: true, cancellationToken)
                .ConfigureAwait(false);
            var title = "Google 账号";
            if (chDoc.RootElement.TryGetProperty("items", out var chItems) &&
                chItems.ValueKind == JsonValueKind.Array &&
                chItems.GetArrayLength() > 0 &&
                chItems[0].TryGetProperty("snippet", out var snip) &&
                snip.TryGetProperty("title", out var tProp))
            {
                title = tProp.GetString() ?? title;
            }

            var charts = await GetPopularMusicChartsAsync(5, regionCode: null, forceRefresh: true, cancellationToken).ConfigureAwait(false);
            return new YouTubeConnectivityReport("Google OAuth 2.0", $"频道：{title}", charts.Count);
        }

        var popular = await GetPopularMusicChartsAsync(5, regionCode: null, forceRefresh: true, cancellationToken).ConfigureAwait(false);
        return new YouTubeConnectivityReport("API Key 公开目录", "YouTube 热门音乐区 (Category 10)", popular.Count);
    }

    public async Task<IReadOnlyList<Song>> SearchMusicAsync(
        string query,
        int maxResults = 15,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(query) || !_authService.IsCatalogConfigured)
        {
            return Array.Empty<Song>();
        }

        var clampedMax = Math.Clamp(maxResults, 1, 50);
        var cacheKey = $"search:{query.Trim().ToLowerInvariant()}:{clampedMax}";
        if (TryGetCachedSongs(cacheKey, out var cached))
        {
            return cached;
        }

        var encodedQ = Uri.EscapeDataString(query.Trim());
        var path = $"search?part=snippet&type=video&videoCategoryId=10&videoEmbeddable=true&maxResults={clampedMax}&q={encodedQ}";
        using var searchDoc = await GetAsync(path, requireOAuth: false, cancellationToken).ConfigureAwait(false);

        var videoIds = new List<string>();
        if (searchDoc.RootElement.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in items.EnumerateArray())
            {
                if (item.TryGetProperty("id", out var idObj) &&
                    idObj.TryGetProperty("videoId", out var vidProp))
                {
                    var vid = vidProp.GetString();
                    if (!string.IsNullOrWhiteSpace(vid))
                    {
                        videoIds.Add(vid);
                    }
                }
            }
        }

        var tracks = await FetchVideosByIdsAsync(videoIds, isLoved: false, cancellationToken).ConfigureAwait(false);
        CacheSongs(cacheKey, tracks);
        return tracks;
    }

    public async Task<IReadOnlyList<Song>> GetPopularMusicChartsAsync(
        int maxResults = 16,
        string? regionCode = null,
        bool forceRefresh = false,
        CancellationToken cancellationToken = default)
    {
        if (!_authService.IsCatalogConfigured)
        {
            return Array.Empty<Song>();
        }

        var clampedMax = Math.Clamp(maxResults, 1, 50);
        var normalizedRegion = string.IsNullOrWhiteSpace(regionCode) ? "GLOBAL" : regionCode.Trim().ToUpperInvariant();
        var cacheKey = $"charts:{normalizedRegion}:{clampedMax}";
        if (!forceRefresh && TryGetCachedSongs(cacheKey, out var cached))
        {
            return cached;
        }

        var regionParam = string.IsNullOrWhiteSpace(regionCode)
            ? string.Empty
            : $"&regionCode={Uri.EscapeDataString(normalizedRegion)}";
        var path = $"videos?part=snippet,contentDetails&chart=mostPopular&videoCategoryId=10{regionParam}&maxResults={clampedMax}";
        using var doc = await GetAsync(path, requireOAuth: false, cancellationToken).ConfigureAwait(false);
        var tracks = ParseVideoListResponse(doc.RootElement, isLoved: false);
        CacheSongs(cacheKey, tracks);
        return tracks;
    }

    public void ClearCache()
    {
        _songListCache.Clear();
        _pagedCache.Clear();
    }

    public async Task<IReadOnlyList<Playlist>> GetUserPlaylistsAsync(
        int maxResults = 25,
        CancellationToken cancellationToken = default)
    {
        if (!_authService.IsAuthorized)
        {
            return Array.Empty<Playlist>();
        }

        var clampedTotal = Math.Clamp(maxResults, 1, 100);
        var playlists = new List<Playlist>();
        var seenIds = new HashSet<string>(StringComparer.Ordinal);
        string? pageToken = null;

        while (playlists.Count < clampedTotal)
        {
            var pageSize = Math.Min(50, clampedTotal - playlists.Count);
            var tokenParam = string.IsNullOrWhiteSpace(pageToken)
                ? string.Empty
                : $"&pageToken={Uri.EscapeDataString(pageToken)}";
            var path = $"playlists?part=snippet,contentDetails&mine=true&maxResults={pageSize}{tokenParam}";
            using var doc = await GetAsync(path, requireOAuth: true, cancellationToken).ConfigureAwait(false);

            if (doc.RootElement.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in items.EnumerateArray())
                {
                    var id = item.TryGetProperty("id", out var idProp) ? idProp.GetString() ?? string.Empty : string.Empty;
                    if (string.IsNullOrWhiteSpace(id) || !seenIds.Add(id))
                    {
                        continue;
                    }

                    var snippet = item.TryGetProperty("snippet", out var snipProp) ? snipProp : default;
                    var title = snippet.ValueKind == JsonValueKind.Object && snippet.TryGetProperty("title", out var tp)
                        ? WebUtility.HtmlDecode(tp.GetString() ?? "我的歌单")
                        : "我的歌单";
                    var desc = snippet.ValueKind == JsonValueKind.Object && snippet.TryGetProperty("description", out var dp)
                        ? WebUtility.HtmlDecode(dp.GetString() ?? string.Empty)
                        : string.Empty;
                    var owner = snippet.ValueKind == JsonValueKind.Object && snippet.TryGetProperty("channelTitle", out var cp)
                        ? CleanChannelName(cp.GetString())
                        : "YouTube";
                    var thumb = ExtractThumbnailUrl(snippet);
                    var count = item.TryGetProperty("contentDetails", out var cd) &&
                                cd.TryGetProperty("itemCount", out var icProp) &&
                                icProp.TryGetInt32(out var icVal)
                        ? icVal
                        : 0;

                    playlists.Add(new Playlist
                    {
                        Id = $"yt_pl_{id}",
                        Name = title,
                        CuratorName = owner,
                        Description = string.IsNullOrWhiteSpace(desc) ? "来自您的 YouTube 账号歌单。" : desc,
                        ArtworkUrl = thumb,
                        AccentHex = "#FA243C",
                        IsLibraryPlaylist = true,
                        Origin = PlaylistOrigin.YouTubeSynced,
                        CanDelete = true,
                        CanEditTracks = false,
                        TrackCount = count,
                        Tracks = Array.Empty<Song>()
                    });
                }
            }

            if (!doc.RootElement.TryGetProperty("nextPageToken", out var nextProp))
            {
                break;
            }

            pageToken = nextProp.GetString();
            if (string.IsNullOrWhiteSpace(pageToken))
            {
                break;
            }
        }

        return playlists;
    }

    public async Task<IReadOnlyList<Song>> GetLikedMusicAsync(
        int maxResults = 25,
        CancellationToken cancellationToken = default)
    {
        var page = await GetLikedMusicPageAsync(pageToken: null, maxResults, cancellationToken).ConfigureAwait(false);
        return page.Items;
    }

    public async Task<PagedSongsResult> GetLikedMusicPageAsync(
        string? pageToken = null,
        int maxResults = 25,
        CancellationToken cancellationToken = default)
    {
        if (!_authService.IsAuthorized)
        {
            return new PagedSongsResult(Array.Empty<Song>(), null);
        }

        var clampedMax = Math.Clamp(maxResults, 1, 150);
        var normalizedToken = pageToken ?? string.Empty;
        var cacheKey = $"liked:mine:music:{normalizedToken}:{clampedMax}";
        if (TryGetCachedPage(cacheKey, out var cached))
        {
            return cached;
        }

        // YouTube Data API v3's myRating=like returns ALL liked videos (vlogs, gaming, tutorials, etc.)
        // because server-side videoCategoryId filtering is unavailable on myRating=like.
        // Page up to 3 requests of 50 items per batch and filter client-side for categoryId == "10" (Music).
        var musicTracks = new List<Song>();
        var seenVideoIds = new HashSet<string>(StringComparer.Ordinal);
        var currentToken = string.IsNullOrWhiteSpace(pageToken) ? null : pageToken;
        string? nextPageAfterBatch = null;
        const int maxPagesPerBatch = 3;

        for (var page = 0; page < maxPagesPerBatch && musicTracks.Count < clampedMax; page++)
        {
            var tokenParam = string.IsNullOrWhiteSpace(currentToken)
                ? string.Empty
                : $"&pageToken={Uri.EscapeDataString(currentToken)}";
            var path = $"videos?part=snippet,contentDetails&myRating=like&maxResults=50{tokenParam}";
            using var doc = await GetAsync(path, requireOAuth: true, cancellationToken).ConfigureAwait(false);

            var pageMusic = ParseVideoListResponse(doc.RootElement, isLoved: true, musicCategoryOnly: true);
            foreach (var song in pageMusic)
            {
                if (seenVideoIds.Add(song.YouTubeVideoId))
                {
                    musicTracks.Add(song);
                }
            }

            nextPageAfterBatch = doc.RootElement.TryGetProperty("nextPageToken", out var nextProp)
                ? nextProp.GetString()
                : null;
            if (string.IsNullOrWhiteSpace(nextPageAfterBatch))
            {
                nextPageAfterBatch = null;
                break;
            }

            currentToken = nextPageAfterBatch;
        }

        var result = new PagedSongsResult(musicTracks, nextPageAfterBatch);
        CachePage(cacheKey, result);
        return result;
    }

    public async Task<IReadOnlyList<Song>> GetPlaylistTracksAsync(
        string playlistId,
        int maxResults = 40,
        CancellationToken cancellationToken = default)
    {
        var page = await GetPlaylistTracksPageAsync(playlistId, pageToken: null, maxResults, cancellationToken)
            .ConfigureAwait(false);
        return page.Items;
    }

    public async Task<PagedSongsResult> GetPlaylistTracksPageAsync(
        string playlistId,
        string? pageToken = null,
        int maxResults = 50,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(playlistId) || !_authService.IsCatalogConfigured)
        {
            return new PagedSongsResult(Array.Empty<Song>(), null);
        }

        var clampedMax = Math.Clamp(maxResults, 1, 50);
        var rawId = playlistId.StartsWith("yt_pl_", StringComparison.Ordinal)
            ? playlistId["yt_pl_".Length..]
            : playlistId;

        var normalizedToken = pageToken ?? string.Empty;
        var cacheKey = $"pltracks:{rawId}:{normalizedToken}:{clampedMax}";
        if (TryGetCachedPage(cacheKey, out var cached))
        {
            return cached;
        }

        var tokenParam = string.IsNullOrWhiteSpace(pageToken)
            ? string.Empty
            : $"&pageToken={Uri.EscapeDataString(pageToken)}";
        var path = $"playlistItems?part=snippet,contentDetails&playlistId={Uri.EscapeDataString(rawId)}&maxResults={clampedMax}{tokenParam}";
        using var doc = await GetAsync(path, requireOAuth: _authService.IsAuthorized, cancellationToken).ConfigureAwait(false);

        var videoIds = new List<string>();
        if (doc.RootElement.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in items.EnumerateArray())
            {
                if (item.TryGetProperty("contentDetails", out var cd) &&
                    cd.TryGetProperty("videoId", out var vidProp))
                {
                    var vid = vidProp.GetString();
                    if (!string.IsNullOrWhiteSpace(vid))
                    {
                        videoIds.Add(vid);
                    }
                }
            }
        }

        var nextToken = doc.RootElement.TryGetProperty("nextPageToken", out var nextProp)
            ? nextProp.GetString()
            : null;
        if (string.IsNullOrWhiteSpace(nextToken))
        {
            nextToken = null;
        }

        var tracks = await FetchVideosByIdsAsync(videoIds, isLoved: false, cancellationToken).ConfigureAwait(false);
        var result = new PagedSongsResult(tracks, nextToken);
        CachePage(cacheKey, result);
        return result;
    }

    private async Task<IReadOnlyList<Song>> FetchVideosByIdsAsync(
        IReadOnlyList<string> videoIds,
        bool isLoved,
        CancellationToken cancellationToken)
    {
        if (videoIds.Count == 0)
        {
            return Array.Empty<Song>();
        }

        var combined = new List<Song>();
        var trackIndex = 1;
        foreach (var batch in videoIds.Where(id => !string.IsNullOrWhiteSpace(id)).Distinct(StringComparer.Ordinal).Chunk(50))
        {
            var joined = string.Join(",", batch.Select(Uri.EscapeDataString));
            var path = $"videos?part=snippet,contentDetails&id={joined}";
            using var doc = await GetAsync(path, requireOAuth: false, cancellationToken).ConfigureAwait(false);
            var parsedBatch = ParseVideoListResponse(doc.RootElement, isLoved, startingTrackNumber: trackIndex);
            combined.AddRange(parsedBatch);
            trackIndex += parsedBatch.Count;
        }

        return combined;
    }

    private static List<Song> ParseVideoListResponse(
        JsonElement root,
        bool isLoved,
        bool musicCategoryOnly = false,
        int startingTrackNumber = 1)
    {
        var list = new List<Song>();
        if (!root.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array)
        {
            return list;
        }

        var trackIdx = startingTrackNumber;
        foreach (var item in items.EnumerateArray())
        {
            var videoId = item.TryGetProperty("id", out var idProp) ? idProp.GetString() ?? string.Empty : string.Empty;
            if (string.IsNullOrWhiteSpace(videoId))
            {
                continue;
            }

            var snippet = item.TryGetProperty("snippet", out var snipProp) ? snipProp : default;
            if (musicCategoryOnly)
            {
                var categoryId = snippet.ValueKind == JsonValueKind.Object && snippet.TryGetProperty("categoryId", out var catProp)
                    ? catProp.GetString()
                    : null;
                if (!string.Equals(categoryId, "10", StringComparison.Ordinal))
                {
                    continue;
                }
            }
            var rawTitle = snippet.ValueKind == JsonValueKind.Object && snippet.TryGetProperty("title", out var tProp)
                ? WebUtility.HtmlDecode(tProp.GetString() ?? videoId)
                : videoId;
            var channelId = snippet.ValueKind == JsonValueKind.Object && snippet.TryGetProperty("channelId", out var cidProp)
                ? cidProp.GetString() ?? string.Empty
                : string.Empty;
            var channelTitle = snippet.ValueKind == JsonValueKind.Object && snippet.TryGetProperty("channelTitle", out var ctProp)
                ? CleanChannelName(ctProp.GetString())
                : "YouTube Music";
            var thumb = ExtractThumbnailUrl(snippet);

            var duration = TimeSpan.Zero;
            if (item.TryGetProperty("contentDetails", out var cdProp) &&
                cdProp.TryGetProperty("duration", out var durProp))
            {
                duration = ParseIso8601Duration(durProp.GetString());
            }

            list.Add(new Song
            {
                Id = $"yt_vid_{videoId}",
                CatalogId = videoId,
                YouTubeVideoId = videoId,
                Title = rawTitle,
                ArtistId = string.IsNullOrWhiteSpace(channelId) ? string.Empty : $"yt_ch_{channelId}",
                ArtistName = channelTitle,
                AlbumId = $"yt_alb_{videoId}",
                AlbumTitle = "YouTube Music",
                Duration = duration,
                TrackNumber = trackIdx++,
                ArtworkUrl = thumb,
                AccentHex = "#FA243C",
                HasLyrics = false,
                IsInLibrary = true,
                IsLoved = isLoved
            });
        }

        return list;
    }

    private Uri BuildRequestUri(string normalizedPath, bool useOAuth)
    {
        if (useOAuth)
        {
            return new Uri(ApiBaseUri, normalizedPath);
        }

        if (!_authService.HasApiKey)
        {
            throw new InvalidOperationException("请先在「设置」中填入 YouTube Data API Key 或登录 Google OAuth 账号。");
        }

        var separator = normalizedPath.Contains('?') ? "&" : "?";
        var withKey = $"{normalizedPath}{separator}key={Uri.EscapeDataString(_authService.ApiKey)}";
        return new Uri(ApiBaseUri, withKey);
    }

    private static string ExtractThumbnailUrl(JsonElement snippet)
    {
        if (snippet.ValueKind != JsonValueKind.Object ||
            !snippet.TryGetProperty("thumbnails", out var thumbs) ||
            thumbs.ValueKind != JsonValueKind.Object)
        {
            return string.Empty;
        }

        foreach (var sizeKey in new[] { "maxres", "standard", "high", "medium", "default" })
        {
            if (thumbs.TryGetProperty(sizeKey, out var sizeObj) &&
                sizeObj.TryGetProperty("url", out var urlProp))
            {
                var url = urlProp.GetString();
                if (!string.IsNullOrWhiteSpace(url))
                {
                    return url;
                }
            }
        }

        return string.Empty;
    }

    private static string CleanChannelName(string? channelTitle)
    {
        if (string.IsNullOrWhiteSpace(channelTitle))
        {
            return "YouTube Music";
        }

        var decoded = WebUtility.HtmlDecode(channelTitle.Trim());
        const string topicSuffix = " - Topic";
        return decoded.EndsWith(topicSuffix, StringComparison.OrdinalIgnoreCase)
            ? decoded[..^topicSuffix.Length].Trim()
            : decoded;
    }

    public static TimeSpan ParseIso8601Duration(string? isoDuration)
    {
        if (string.IsNullOrWhiteSpace(isoDuration))
        {
            return TimeSpan.Zero;
        }

        try
        {
            return XmlConvert.ToTimeSpan(isoDuration.Trim());
        }
        catch
        {
            return TimeSpan.Zero;
        }
    }

    private bool TryGetCachedSongs(string key, out IReadOnlyList<Song> items)
    {
        if (_songListCache.TryGetValue(key, out var entry) && entry.ExpiresUtc > DateTime.UtcNow)
        {
            items = entry.Items.Select(CloneSong).ToList();
            return true;
        }

        items = Array.Empty<Song>();
        return false;
    }

    private void CacheSongs(string key, IReadOnlyList<Song> items)
    {
        _songListCache[key] = (DateTime.UtcNow.AddMinutes(15), items.Select(CloneSong).ToList());
    }

    private bool TryGetCachedPage(string key, out PagedSongsResult page)
    {
        if (_pagedCache.TryGetValue(key, out var entry) && entry.ExpiresUtc > DateTime.UtcNow)
        {
            page = new PagedSongsResult(entry.Page.Items.Select(CloneSong).ToList(), entry.Page.NextPageToken);
            return true;
        }

        page = new PagedSongsResult(Array.Empty<Song>(), null);
        return false;
    }

    private void CachePage(string key, PagedSongsResult page)
    {
        var copy = new PagedSongsResult(page.Items.Select(CloneSong).ToList(), page.NextPageToken);
        _pagedCache[key] = (DateTime.UtcNow.AddMinutes(15), copy);
    }

    private static Song CloneSong(Song s) => new()
    {
        Id = s.Id,
        CatalogId = s.CatalogId,
        YouTubeVideoId = s.YouTubeVideoId,
        Title = s.Title,
        ArtistId = s.ArtistId,
        ArtistName = s.ArtistName,
        AlbumId = s.AlbumId,
        AlbumTitle = s.AlbumTitle,
        Duration = s.Duration,
        TrackNumber = s.TrackNumber,
        ArtworkUrl = s.ArtworkUrl,
        AccentHex = s.AccentHex,
        FilePath = s.FilePath,
        HasLyrics = s.HasLyrics,
        IsExplicit = s.IsExplicit,
        IsInLibrary = s.IsInLibrary,
        IsLoved = s.IsLoved
    };

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _authService.AuthStateChanged -= OnAuthStateChanged;
        _disposeCts.Cancel();
        _disposeCts.Dispose();
    }
}
