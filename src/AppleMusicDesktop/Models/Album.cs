namespace AppleMusicDesktop.Models;

/// <summary>
/// Represents an album or EP in catalog or user library.
/// </summary>
public sealed class Album
{
    public string Id { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public string ArtistId { get; init; } = string.Empty;
    public string ArtistName { get; init; } = string.Empty;
    public string ReleaseYear { get; init; } = string.Empty;
    public string Genre { get; init; } = string.Empty;
    public int TrackCount { get; init; }
    public string ArtworkUrl { get; init; } = string.Empty;
    public string AccentHex { get; init; } = "#FA243C";
    public string EditorialNotes { get; init; } = string.Empty;
    public bool IsExplicit { get; init; }
    public bool IsInLibrary { get; set; }
    public IReadOnlyList<Song> Tracks { get; init; } = Array.Empty<Song>();
}
