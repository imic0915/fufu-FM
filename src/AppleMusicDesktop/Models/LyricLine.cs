namespace AppleMusicDesktop.Models;

/// <summary>
/// Represents a single line of lyrics (synced with timestamp or plain text).
/// </summary>
public sealed class LyricLine
{
    public TimeSpan? Timestamp { get; init; }
    public string Text { get; init; } = string.Empty;
    public bool IsSynced => Timestamp.HasValue;
}

/// <summary>
/// Encapsulates lyrics availability and lines for the currently playing song.
/// </summary>
public sealed class LyricsDocument
{
    public bool HasOfficialLyricsFlag { get; init; }
    public bool HasContent => Lines.Count > 0;
    public bool IsSynced { get; init; }
    public string SourceLabel { get; init; } = string.Empty;
    public string StatusMessage { get; init; } = string.Empty;
    public IReadOnlyList<LyricLine> Lines { get; init; } = Array.Empty<LyricLine>();
}
