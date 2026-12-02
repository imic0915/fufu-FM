using System.Collections.Concurrent;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using AppleMusicDesktop.Services.Interfaces;

namespace AppleMusicDesktop.Services;

public sealed class ArtworkCacheService : IArtworkCacheService, IDisposable
{
    private const long MaxArtworkBytes = 8 * 1024 * 1024;
    private const int MaxDiskCacheFiles = 250;
    private static readonly TimeSpan CacheMaxAge = TimeSpan.FromDays(14);

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly string _cacheDirectory;
    private readonly ConcurrentDictionary<string, Task<string?>> _inFlightDownloads = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _trimGate = new(1, 1);
    private bool _disposed;

    public string CacheDirectory => _cacheDirectory;

    public ArtworkCacheService(IHttpClientFactory httpClientFactory, string? cacheDirectory = null)
    {
        _httpClientFactory = httpClientFactory;
        _cacheDirectory = cacheDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "FufuFM",
            "ArtworkCache");
        Directory.CreateDirectory(_cacheDirectory);
    }

    public async Task<string?> GetOrFetchArtworkFileAsync(string? imageUrlOrPath, CancellationToken cancellationToken = default)
    {
        if (_disposed || string.IsNullOrWhiteSpace(imageUrlOrPath))
        {
            return null;
        }

        var trimmed = imageUrlOrPath.Trim();
        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri))
        {
            return File.Exists(trimmed) ? Path.GetFullPath(trimmed) : null;
        }

        if (uri.IsFile)
        {
            return File.Exists(uri.LocalPath) ? uri.LocalPath : null;
        }

        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
        {
            return null;
        }

        var targetPath = BuildCachePath(trimmed);
        if (IsFreshCacheFile(targetPath))
        {
            return targetPath;
        }

        var downloadTask = _inFlightDownloads.GetOrAdd(trimmed, key => DownloadAndStoreAsync(key, uri, targetPath));
        try
        {
            return await downloadTask.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            if (downloadTask.IsCompleted)
            {
                _inFlightDownloads.TryRemove(new KeyValuePair<string, Task<string?>>(trimmed, downloadTask));
            }
        }
    }

    private async Task<string?> DownloadAndStoreAsync(string cacheKey, Uri uri, string targetPath)
    {
        var tempPath = $"{targetPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            var client = _httpClientFactory.CreateClient("ArtworkCache");
            using var timeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            using var response = await client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token)
                .ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return File.Exists(targetPath) ? targetPath : null;
            }

            if (response.Content.Headers.ContentLength is > MaxArtworkBytes)
            {
                return null;
            }

            await using var remoteStream = await response.Content.ReadAsStreamAsync(timeoutCts.Token).ConfigureAwait(false);
            await using (var fileStream = new FileStream(
                tempPath,
                FileMode.Create,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 16384,
                useAsync: true))
            {
                var buffer = new byte[16384];
                long totalBytes = 0;
                int read;
                while ((read = await remoteStream.ReadAsync(buffer, timeoutCts.Token).ConfigureAwait(false)) > 0)
                {
                    totalBytes += read;
                    if (totalBytes > MaxArtworkBytes)
                    {
                        return null;
                    }

                    await fileStream.WriteAsync(buffer.AsMemory(0, read), timeoutCts.Token).ConfigureAwait(false);
                }
            }

            File.Move(tempPath, targetPath, overwrite: true);
            _ = TrimCacheIfNeededAsync();
            return targetPath;
        }
        catch
        {
            return File.Exists(targetPath) ? targetPath : null;
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                try { File.Delete(tempPath); } catch { }
            }

            _inFlightDownloads.TryRemove(cacheKey, out _);
        }
    }

    private async Task TrimCacheIfNeededAsync()
    {
        if (_disposed || !await _trimGate.WaitAsync(0).ConfigureAwait(false))
        {
            return;
        }

        try
        {
            var files = new DirectoryInfo(_cacheDirectory)
                .EnumerateFiles("*.img", SearchOption.TopDirectoryOnly)
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .Skip(MaxDiskCacheFiles);

            foreach (var stale in files)
            {
                try { stale.Delete(); } catch { }
            }
        }
        catch
        {
            // Ignore cache eviction cleanup issues.
        }
        finally
        {
            _trimGate.Release();
        }
    }

    private string BuildCachePath(string normalizedUrl)
    {
        var hashBytes = SHA256.HashData(Encoding.UTF8.GetBytes(normalizedUrl));
        var hex = Convert.ToHexString(hashBytes);
        return Path.Combine(_cacheDirectory, $"{hex}.img");
    }

    private static bool IsFreshCacheFile(string path)
    {
        if (!File.Exists(path))
        {
            return false;
        }

        var info = new FileInfo(path);
        return info.Length > 0 && DateTime.UtcNow - info.LastWriteTimeUtc < CacheMaxAge;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _trimGate.Dispose();
    }
}
