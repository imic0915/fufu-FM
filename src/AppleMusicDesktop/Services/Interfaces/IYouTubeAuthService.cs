using AppleMusicDesktop.Models;

namespace AppleMusicDesktop.Services.Interfaces;

public interface IYouTubeAuthService
{
    AuthSessionState State { get; }
    bool IsAuthorized { get; }
    bool HasApiKey { get; }
    bool HasOAuthClient { get; }
    bool IsCatalogConfigured { get; }
    string ApiKey { get; }
    string ClientId { get; }
    YouTubeUserProfile? CurrentUser { get; }
    string StatusMessage { get; }
    string LastErrorMessage { get; }

    event EventHandler<AuthSessionState>? AuthStateChanged;

    Task InitializeAsync(CancellationToken cancellationToken = default);
    Task SaveApiKeyAsync(string apiKey, CancellationToken cancellationToken = default);
    Task SaveOAuthClientAsync(string clientId, string clientSecret, CancellationToken cancellationToken = default);
    Task ClearSessionAsync(bool clearApiKey = false, bool clearOAuthClient = false, CancellationToken cancellationToken = default);
    Task SignInAsync(CancellationToken cancellationToken = default);
    Task SignOutAsync(CancellationToken cancellationToken = default);
    Task<string> GetValidAccessTokenAsync(bool forceRefresh = false, CancellationToken cancellationToken = default);
    Task HandleUnauthorizedAsync(string reason, CancellationToken cancellationToken = default);
}
