using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace AppleMusicDesktop.Configuration;

public sealed class YouTubeSessionRecord
{
    public string ApiKey { get; set; } = string.Empty;
    public string ClientId { get; set; } = string.Empty;
    public string ClientSecret { get; set; } = string.Empty;
    public string AccessToken { get; set; } = string.Empty;
    public string RefreshToken { get; set; } = string.Empty;
    public long ExpiresAtUnixSeconds { get; set; }
    public string UserDisplayName { get; set; } = string.Empty;
    public string UserChannelId { get; set; } = string.Empty;
    public string UserHandle { get; set; } = string.Empty;
}

/// <summary>
/// Stores and retrieves YouTube Data API v3 Key and Google Desktop OAuth PKCE credentials
/// encrypted via Windows DPAPI (CurrentUser scope).
/// </summary>
public sealed class TokenConfigStore : IDisposable
{
    private readonly string _filePath;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool _disposed;

    public TokenConfigStore(string? baseDirectory = null)
    {
        var root = baseDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "FufuFM");
        Directory.CreateDirectory(root);
        _filePath = Path.Combine(root, "yt_session.dat");
    }

    public async Task<YouTubeSessionRecord> LoadSessionAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await ReadPayloadUnsafeAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SaveApiKeyAsync(string apiKey, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var payload = await ReadPayloadUnsafeAsync(cancellationToken).ConfigureAwait(false);
            payload.ApiKey = apiKey.Trim();
            await WritePayloadUnsafeAsync(payload, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SaveOAuthClientAsync(string clientId, string clientSecret, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var payload = await ReadPayloadUnsafeAsync(cancellationToken).ConfigureAwait(false);
            var trimmedClientId = clientId.Trim();
            if (!string.IsNullOrWhiteSpace(payload.ClientId) &&
                !string.Equals(payload.ClientId, trimmedClientId, StringComparison.Ordinal))
            {
                payload.AccessToken = string.Empty;
                payload.RefreshToken = string.Empty;
                payload.ExpiresAtUnixSeconds = 0;
                payload.UserDisplayName = string.Empty;
                payload.UserChannelId = string.Empty;
                payload.UserHandle = string.Empty;
            }

            payload.ClientId = trimmedClientId;
            payload.ClientSecret = clientSecret.Trim();
            await WritePayloadUnsafeAsync(payload, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SaveOAuthTokensAsync(
        string accessToken,
        string refreshToken,
        long expiresAtUnixSeconds,
        string? displayName = null,
        string? channelId = null,
        string? handle = null,
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var payload = await ReadPayloadUnsafeAsync(cancellationToken).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(channelId) &&
                !string.IsNullOrWhiteSpace(payload.UserChannelId) &&
                !string.Equals(payload.UserChannelId, channelId, StringComparison.Ordinal) &&
                string.IsNullOrWhiteSpace(refreshToken))
            {
                payload.RefreshToken = string.Empty;
            }

            payload.AccessToken = accessToken;
            if (!string.IsNullOrWhiteSpace(refreshToken))
            {
                payload.RefreshToken = refreshToken;
            }
            payload.ExpiresAtUnixSeconds = expiresAtUnixSeconds;
            if (displayName is not null) payload.UserDisplayName = displayName;
            if (channelId is not null) payload.UserChannelId = channelId;
            if (handle is not null) payload.UserHandle = handle;

            await WritePayloadUnsafeAsync(payload, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task ClearTokensOnlyAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var payload = await ReadPayloadUnsafeAsync(cancellationToken).ConfigureAwait(false);
            payload.AccessToken = string.Empty;
            payload.RefreshToken = string.Empty;
            payload.ExpiresAtUnixSeconds = 0;
            payload.UserDisplayName = string.Empty;
            payload.UserChannelId = string.Empty;
            payload.UserHandle = string.Empty;
            await WritePayloadUnsafeAsync(payload, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task ClearAllAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await WritePayloadUnsafeAsync(new YouTubeSessionRecord(), cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<YouTubeSessionRecord> ReadPayloadUnsafeAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(_filePath))
        {
            return new YouTubeSessionRecord();
        }

        try
        {
            var encrypted = await File.ReadAllBytesAsync(_filePath, cancellationToken).ConfigureAwait(false);
            if (encrypted.Length == 0)
            {
                return new YouTubeSessionRecord();
            }

            var plainBytes = ProtectedData.Unprotect(encrypted, null, DataProtectionScope.CurrentUser);
            try
            {
                var json = Encoding.UTF8.GetString(plainBytes);
                return JsonSerializer.Deserialize<YouTubeSessionRecord>(json) ?? new YouTubeSessionRecord();
            }
            finally
            {
                CryptographicOperations.ZeroMemory(plainBytes);
            }
        }
        catch (CryptographicException)
        {
            return new YouTubeSessionRecord();
        }
        catch (JsonException)
        {
            return new YouTubeSessionRecord();
        }
    }

    private async Task WritePayloadUnsafeAsync(YouTubeSessionRecord payload, CancellationToken cancellationToken)
    {
        var json = JsonSerializer.Serialize(payload);
        var plainBytes = Encoding.UTF8.GetBytes(json);
        byte[] encrypted;
        try
        {
            encrypted = ProtectedData.Protect(plainBytes, null, DataProtectionScope.CurrentUser);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plainBytes);
        }

        var tempPath = _filePath + ".tmp";
        try
        {
            await File.WriteAllBytesAsync(tempPath, encrypted, cancellationToken).ConfigureAwait(false);
            File.Move(tempPath, _filePath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                try { File.Delete(tempPath); } catch { }
            }
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _gate.Dispose();
    }
}
