namespace AppleMusicDesktop.Models;

public enum PlaybackStatus
{
    Stopped,
    Playing,
    Paused,
    Buffering,
    Error
}

public enum RepeatMode
{
    Off,
    All,
    One
}

public enum ShuffleMode
{
    Off,
    Songs
}

public enum AppThemeMode
{
    Dark,
    Light
}

public sealed record PlaybackSnapshot(
    Song? CurrentSong,
    PlaybackStatus Status,
    TimeSpan Position,
    TimeSpan Duration,
    double Volume,
    bool IsMuted,
    RepeatMode RepeatMode,
    ShuffleMode ShuffleMode,
    string StatusMessage = "");
