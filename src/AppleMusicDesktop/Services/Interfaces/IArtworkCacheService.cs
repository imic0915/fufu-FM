namespace AppleMusicDesktop.Services.Interfaces;

/// <summary>
/// Provides memory and disk caching for album/track artwork thumbnails,
/// deduplicating concurrent downloads and serving local files for SMTC and virtualized lists.
/// </summary>
public interface IArtworkCacheService
{
    Task<string?> GetOrFetchArtworkFileAsync(string? imageUrlOrPath, CancellationToken cancellationToken = default);
}
