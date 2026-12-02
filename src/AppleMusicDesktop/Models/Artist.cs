namespace AppleMusicDesktop.Models;

/// <summary>
/// Represents an artist entity and their catalog collections.
/// </summary>
public sealed class Artist
{
    public string Id { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string Genre { get; init; } = string.Empty;
    public string ArtworkUrl { get; init; } = string.Empty;
    public string AccentHex { get; init; } = "#FA243C";
    public string Bio { get; init; } = string.Empty;
    public IReadOnlyList<Song> TopSongs { get; init; } = Array.Empty<Song>();
    public IReadOnlyList<Album> Albums { get; init; } = Array.Empty<Album>();
    public IReadOnlyList<Album> SinglesAndEps { get; init; } = Array.Empty<Album>();
    public IReadOnlyList<Artist> RelatedArtists { get; init; } = Array.Empty<Artist>();
}
