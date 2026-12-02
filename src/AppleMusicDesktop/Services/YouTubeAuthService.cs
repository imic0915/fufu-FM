using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using AppleMusicDesktop.Configuration;
using AppleMusicDesktop.Helpers;
using AppleMusicDesktop.Models;
using AppleMusicDesktop.Services.Interfaces;

namespace AppleMusicDesktop.Services;

/// <summary>
/// Manages YouTube Data API v3 Key and Google Desktop OAuth 2.0 + PKCE authentication
/// over a local loopback listener (http://127.0.0.1:{port}/callback) with DPAPI persistence.
/// </summary>
public sealed class YouTubeAuthService : IYouTubeAuthService, IDisposable
{
    public const string AuthorizeEndpoint = "https://accounts.google.com/o/oauth2/v2/auth";
    public const string TokenEndpoint = "https://oauth2.googleapis.com/token";
    public const string ChannelsEndpoint = "https://www.googleapis.com/youtube/v3/channels?part=snippet&mine=true";
    public const string RequiredScopes = "https://www.googleapis.com/auth/youtube.readonly";

    private readonly TokenConfigStore _tokenStore;
    private readonly ISettingsService _settingsService;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly SemaphoreSlim _tokenLock = new(1, 1);
    private readonly SemaphoreSlim _signInLock = new(1, 1);

    private string _clientSecret = string.Empty;
    private string _accessToken = string.Empty;
    private string _refreshToken = string.Empty;
    private long _expiresAtUnixSeconds;
    private bool _disposed;

    public AuthSessionState State { get; private set; } = AuthSessionState.Unconfigured;
    public bool IsAuthorized => State == AuthSessionState.Authorized && !string.IsNullOrWhiteSpace(_refreshToken);
    public bool HasApiKey => !string.IsNullOrWhiteSpace(ApiKey);
    public bool HasOAuthClient => !string.IsNullOrWhiteSpace(ClientId) && !string.IsNullOrWhiteSpace(_clientSecret);
    public bool IsCatalogConfigured => HasApiKey || IsAuthorized;
    public string ApiKey { get; private set; } = string.Empty;
    public string ClientId { get; private set; } = string.Empty;
    public YouTubeUserProfile? CurrentUser { get; private set; }
    public string StatusMessage { get; private set; } = "尚未配置 YouTube 服务凭据";
    public string LastErrorMessage { get; private set; } = string.Empty;

    public event EventHandler<AuthSessionState>? AuthStateChanged;

    public YouTubeAuthService(
        TokenConfigStore tokenStore,
        ISettingsService settingsService,
        IHttpClientFactory httpClientFactory)
    {
        _tokenStore = tokenStore;
        _settingsService = settingsService;
        _httpClientFactory = httpClientFactory;
    }

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        var session = await _tokenStore.LoadSessionAsync(cancellationToken).ConfigureAwait(false);
        ApiKey = session.ApiKey;
        ClientId = session.ClientId;
        _clientSecret = session.ClientSecret;
        _accessToken = session.AccessToken;
        _refreshToken = session.RefreshToken;
        _expiresAtUnixSeconds = session.ExpiresAtUnixSeconds;

        if (!string.IsNullOrWhiteSpace(session.UserDisplayName) || !string.IsNullOrWhiteSpace(session.UserChannelId))
        {
            CurrentUser = new YouTubeUserProfile(session.UserChannelId, session.UserDisplayName, session.UserHandle);
        }

        if (HasOAuthClient && !string.IsNullOrWhiteSpace(_refreshToken))
        {
            using var initCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            initCts.CancelAfter(TimeSpan.FromSeconds(12));

            try
            {
                var token = await GetValidAccessTokenAsync(forceRefresh: false, initCts.Token).ConfigureAwait(false);
                YouTubeUserProfile profile;
                try
                {
                    profile = await FetchUserChannelAsync(token, initCts.Token).ConfigureAwait(false);
                }
                catch (UnauthorizedAccessException)
                {
                    token = await GetValidAccessTokenAsync(forceRefresh: true, initCts.Token).ConfigureAwait(false);
                    profile = await FetchUserChannelAsync(token, initCts.Token).ConfigureAwait(false);
                }

                CurrentUser = profile;

                await _tokenStore.SaveOAuthTokensAsync(
                    _accessToken,
                    _refreshToken,
                    _expiresAtUnixSeconds,
                    profile.DisplayName,
                    profile.ChannelId,
                    profile.CustomHandle,
                    cancellationToken).ConfigureAwait(false);

                UpdateState(AuthSessionState.Authorized, BuildAuthorizedStatus(profile));
                return;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException)
            {
                // Transient offline/network timeout during startup: preserve saved OAuth authorization instead of downgrading to NeedsUserAuth.
                LastErrorMessage = ex.Message;
                if (State != AuthSessionState.Expired)
                {
                    var cachedProfile = CurrentUser ?? new YouTubeUserProfile(string.Empty, "Google 用户", string.Empty);
                    CurrentUser ??= cachedProfile;
                    UpdateState(AuthSessionState.Authorized, $"离线模式 · {BuildAuthorizedStatus(cachedProfile)}");
                    return;
                }
            }
            catch (Exception ex)
            {
                LastErrorMessage = ex.Message;
                if (State == AuthSessionState.Expired)
                {
                    return;
                }
            }
        }

        RefreshIdleState();
    }

    public async Task SaveApiKeyAsync(string apiKey, CancellationToken cancellationToken = default)
    {
        var trimmed = apiKey.Trim();
        if (string.IsNullOrWhiteSpace(trimmed) || trimmed.Length < 20 || trimmed.Any(char.IsWhiteSpace))
        {
            throw new InvalidOperationException("YouTube Data API Key 格式无效，请粘贴来自 Google Cloud Console 的 API Key。");
        }

        await _tokenStore.SaveApiKeyAsync(trimmed, cancellationToken).ConfigureAwait(false);
        ApiKey = trimmed;
        LastErrorMessage = string.Empty;

        if (!IsAuthorized)
        {
            RefreshIdleState();
        }
    }

    public async Task SaveOAuthClientAsync(string clientId, string clientSecret, CancellationToken cancellationToken = default)
    {
        var idTrimmed = clientId.Trim();
        var secretTrimmed = clientSecret.Trim();
        if (string.IsNullOrWhiteSpace(idTrimmed) || idTrimmed.Length < 12 || idTrimmed.Any(char.IsWhiteSpace))
        {
            throw new InvalidOperationException("Google OAuth Client ID 格式无效。");
        }

        if (string.IsNullOrWhiteSpace(secretTrimmed) || secretTrimmed.Length < 8 || secretTrimmed.Any(char.IsWhiteSpace))
        {
            throw new InvalidOperationException("Google 桌面端 OAuth 需同时提供 Client Secret（在创建 Desktop App 凭据时由控制台一并生成）。");
        }

        var clientChanged = !string.IsNullOrWhiteSpace(ClientId) &&
                            !string.Equals(ClientId, idTrimmed, StringComparison.Ordinal);

        await _tokenStore.SaveOAuthClientAsync(idTrimmed, secretTrimmed, cancellationToken).ConfigureAwait(false);
        ClientId = idTrimmed;
        _clientSecret = secretTrimmed;
        LastErrorMessage = string.Empty;

        if (clientChanged)
        {
            _accessToken = string.Empty;
            _refreshToken = string.Empty;
            _expiresAtUnixSeconds = 0;
            CurrentUser = null;
        }

        if (!IsAuthorized || clientChanged)
        {
            RefreshIdleState();
        }
    }

    public async Task ClearSessionAsync(bool clearApiKey = false, bool clearOAuthClient = false, CancellationToken cancellationToken = default)
    {
        if (clearApiKey && clearOAuthClient)
        {
            await _tokenStore.ClearAllAsync(cancellationToken).ConfigureAwait(false);
            ApiKey = string.Empty;
            ClientId = string.Empty;
            _clientSecret = string.Empty;
        }
        else
        {
            if (clearApiKey)
            {
                await _tokenStore.SaveApiKeyAsync(string.Empty, cancellationToken).ConfigureAwait(false);
                ApiKey = string.Empty;
            }
            if (clearOAuthClient)
            {
                await _tokenStore.SaveOAuthClientAsync(string.Empty, string.Empty, cancellationToken).ConfigureAwait(false);
                ClientId = string.Empty;
                _clientSecret = string.Empty;
            }
            await _tokenStore.ClearTokensOnlyAsync(cancellationToken).ConfigureAwait(false);
        }

        _accessToken = string.Empty;
        _refreshToken = string.Empty;
        _expiresAtUnixSeconds = 0;
        CurrentUser = null;
        LastErrorMessage = string.Empty;

        RefreshIdleState();
    }

    public async Task SignInAsync(CancellationToken cancellationToken = default)
    {
        if (!HasOAuthClient)
        {
            const string msg = "请先在「设置」中保存 Google Desktop OAuth 的 Client ID 与 Client Secret。";
            LastErrorMessage = msg;
            RefreshIdleState();
            throw new InvalidOperationException(msg);
        }

        if (!await _signInLock.WaitAsync(0, cancellationToken).ConfigureAwait(false))
        {
            throw new InvalidOperationException("Google OAuth 登录流程正在进行中，请在浏览器中完成当前授权或稍后重试。");
        }

        using var flowCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        Task<OAuthCallbackResult>? callbackTask = null;

        try
        {
            var verifier = PkceHelper.GenerateCodeVerifier();
            var challenge = PkceHelper.ComputeCodeChallenge(verifier);
            var state = PkceHelper.GenerateState();
            var port = _settingsService.Options.RedirectPort is > 1024 and < 65535
                ? _settingsService.Options.RedirectPort
                : 8888;
            var redirectUri = $"http://127.0.0.1:{port}/callback";

            var authUrl = BuildAuthorizeUrl(ClientId, redirectUri, challenge, state);

            LastErrorMessage = string.Empty;
            UpdateState(AuthSessionState.Authorizing, $"正在打开浏览器进行 Google OAuth 授权（回调端口 {port}）...");

            callbackTask = LoopbackOAuthListener.WaitForCallbackAsync(port, "/callback", TimeSpan.FromMinutes(3), flowCts.Token);
            using (var browserProcess = Process.Start(new ProcessStartInfo(authUrl) { UseShellExecute = true }))
            {
            }

            var callback = await callbackTask.ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(callback.Error))
            {
                throw new InvalidOperationException($"Google 返回授权拒绝：{callback.Error}");
            }

            if (!string.Equals(callback.State, state, StringComparison.Ordinal))
            {
                throw new InvalidOperationException("OAuth state 校验失败，请重试登录。");
            }

            if (string.IsNullOrWhiteSpace(callback.Code))
            {
                throw new InvalidOperationException("未收到有效的授权 Code。");
            }

            await ExchangeCodeForTokensAsync(callback.Code, redirectUri, verifier, cancellationToken).ConfigureAwait(false);

            var profile = await FetchUserChannelAsync(_accessToken, cancellationToken).ConfigureAwait(false);
            CurrentUser = profile;

            await _tokenStore.SaveOAuthTokensAsync(
                _accessToken,
                _refreshToken,
                _expiresAtUnixSeconds,
                profile.DisplayName,
                profile.ChannelId,
                profile.CustomHandle,
                cancellationToken).ConfigureAwait(false);

            UpdateState(AuthSessionState.Authorized, BuildAuthorizedStatus(profile));
        }
        catch (Exception ex)
        {
            await flowCts.CancelAsync().ConfigureAwait(false);
            if (callbackTask is not null)
            {
                try { await callbackTask.ConfigureAwait(false); } catch { }
            }

            LastErrorMessage = $"登录失败：{ex.Message}";
            UpdateState(AuthSessionState.Error, LastErrorMessage);
            throw;
        }
        finally
        {
            _signInLock.Release();
        }
    }

    public Task SignOutAsync(CancellationToken cancellationToken = default)
        => ClearSessionAsync(clearApiKey: false, clearOAuthClient: false, cancellationToken);

    public async Task<string> GetValidAccessTokenAsync(bool forceRefresh = false, CancellationToken cancellationToken = default)
    {
        var nowUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        if (!forceRefresh && !string.IsNullOrWhiteSpace(_accessToken) && nowUnix < _expiresAtUnixSeconds - 90)
        {
            return _accessToken;
        }

        await _tokenLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            nowUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            if (!forceRefresh && !string.IsNullOrWhiteSpace(_accessToken) && nowUnix < _expiresAtUnixSeconds - 90)
            {
                return _accessToken;
            }

            if (string.IsNullOrWhiteSpace(_refreshToken) || !HasOAuthClient)
            {
                throw new InvalidOperationException("缺少 Google OAuth 刷新令牌，请先登录 Google 账号。");
            }

            await RefreshTokenCoreAsync(cancellationToken).ConfigureAwait(false);
            return _accessToken;
        }
        finally
        {
            _tokenLock.Release();
        }
    }

    public async Task HandleUnauthorizedAsync(string reason, CancellationToken cancellationToken = default)
    {
        await _tokenStore.ClearTokensOnlyAsync(cancellationToken).ConfigureAwait(false);
        _accessToken = string.Empty;
        _refreshToken = string.Empty;
        _expiresAtUnixSeconds = 0;
        CurrentUser = null;
        LastErrorMessage = reason;
        UpdateState(AuthSessionState.Expired, $"Google 授权已失效：{reason}");
    }

    public static string BuildAuthorizeUrl(string clientId, string redirectUri, string codeChallenge, string state)
    {
        var query = string.Join("&",
            "response_type=code",
            $"client_id={Uri.EscapeDataString(clientId)}",
            $"redirect_uri={Uri.EscapeDataString(redirectUri)}",
            $"scope={Uri.EscapeDataString(RequiredScopes)}",
            "code_challenge_method=S256",
            $"code_challenge={Uri.EscapeDataString(codeChallenge)}",
            "access_type=offline",
            "prompt=consent",
            $"state={Uri.EscapeDataString(state)}");

        return $"{AuthorizeEndpoint}?{query}";
    }

    private async Task ExchangeCodeForTokensAsync(
        string code,
        string redirectUri,
        string codeVerifier,
        CancellationToken cancellationToken)
    {
        var client = _httpClientFactory.CreateClient("YouTubeAuth");
        using var content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["code"] = code,
            ["redirect_uri"] = redirectUri,
            ["client_id"] = ClientId,
            ["client_secret"] = _clientSecret,
            ["code_verifier"] = codeVerifier
        });

        using var response = await client.PostAsync(TokenEndpoint, content, cancellationToken).ConfigureAwait(false);
        await ParseAndStoreTokenResponseAsync(response, cancellationToken).ConfigureAwait(false);
    }

    private async Task RefreshTokenCoreAsync(CancellationToken cancellationToken)
    {
        var client = _httpClientFactory.CreateClient("YouTubeAuth");
        using var content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token",
            ["refresh_token"] = _refreshToken,
            ["client_id"] = ClientId,
            ["client_secret"] = _clientSecret
        });

        using var response = await client.PostAsync(TokenEndpoint, content, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.BadRequest)
        {
            var errBody = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            if (errBody.Contains("invalid_grant", StringComparison.OrdinalIgnoreCase))
            {
                await HandleUnauthorizedAsync("Refresh Token 已过期或被撤销，请重新登录 Google。", cancellationToken).ConfigureAwait(false);
                throw new InvalidOperationException("Google Refresh Token 已失效，请重新登录。");
            }
        }

        await ParseAndStoreTokenResponseAsync(response, cancellationToken).ConfigureAwait(false);
    }

    private async Task ParseAndStoreTokenResponseAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException($"Google OAuth 接口返回 HTTP {(int)response.StatusCode}。");
        }

        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;

        var access = root.TryGetProperty("access_token", out var atProp) ? atProp.GetString() ?? string.Empty : string.Empty;
        var refresh = root.TryGetProperty("refresh_token", out var rtProp) ? rtProp.GetString() ?? string.Empty : string.Empty;
        var expiresIn = root.TryGetProperty("expires_in", out var expProp) && expProp.TryGetInt64(out var parsedExp)
            ? parsedExp
            : 3600L;

        if (string.IsNullOrWhiteSpace(access))
        {
            throw new InvalidOperationException("Google 令牌响应缺少 access_token。");
        }

        _accessToken = access;
        if (!string.IsNullOrWhiteSpace(refresh))
        {
            _refreshToken = refresh;
        }
        _expiresAtUnixSeconds = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + expiresIn;

        await _tokenStore.SaveOAuthTokensAsync(
            _accessToken,
            _refreshToken,
            _expiresAtUnixSeconds,
            cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    private async Task<YouTubeUserProfile> FetchUserChannelAsync(string accessToken, CancellationToken cancellationToken)
    {
        var client = _httpClientFactory.CreateClient("YouTubeApi");
        using var request = new HttpRequestMessage(HttpMethod.Get, ChannelsEndpoint);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);

        using var response = await client.SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.Unauthorized)
        {
            throw new UnauthorizedAccessException("Google 访问令牌无效，请重新登录。");
        }

        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);

        if (doc.RootElement.TryGetProperty("items", out var items) &&
            items.ValueKind == JsonValueKind.Array &&
            items.GetArrayLength() > 0)
        {
            var first = items[0];
            var channelId = first.TryGetProperty("id", out var idProp) ? idProp.GetString() ?? string.Empty : string.Empty;
            var snippet = first.TryGetProperty("snippet", out var snipProp) ? snipProp : default;
            var title = snippet.ValueKind == JsonValueKind.Object && snippet.TryGetProperty("title", out var tProp)
                ? tProp.GetString() ?? "Google 用户"
                : "Google 用户";
            var handle = snippet.ValueKind == JsonValueKind.Object && snippet.TryGetProperty("customUrl", out var hProp)
                ? hProp.GetString() ?? string.Empty
                : string.Empty;

            return new YouTubeUserProfile(channelId, title, handle);
        }

        return new YouTubeUserProfile(string.Empty, "Google 用户", string.Empty);
    }

    private void RefreshIdleState()
    {
        if (HasOAuthClient && !IsAuthorized)
        {
            var suffix = HasApiKey ? "（API Key 已就绪，可先搜歌播放）" : string.Empty;
            UpdateState(AuthSessionState.NeedsUserAuth, $"已配置 OAuth · 点击登录 Google 账号{suffix}");
        }
        else if (HasApiKey)
        {
            UpdateState(AuthSessionState.ApiKeyReady, "YouTube API Key 已就绪（支持全曲库搜索与在线播放）");
        }
        else
        {
            UpdateState(AuthSessionState.Unconfigured, "尚未配置 YouTube 凭据（离线本地播放可直接使用）");
        }
    }

    private static string BuildAuthorizedStatus(YouTubeUserProfile profile)
    {
        var handlePart = string.IsNullOrWhiteSpace(profile.CustomHandle) ? string.Empty : $" ({profile.CustomHandle})";
        return $"已登录 Google · {profile.DisplayName}{handlePart}";
    }

    private void UpdateState(AuthSessionState next, string message)
    {
        State = next;
        StatusMessage = message;
        AuthStateChanged?.Invoke(this, next);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _tokenLock.Dispose();
        _signInLock.Dispose();
    }
}
