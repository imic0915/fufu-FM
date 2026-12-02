using AppleMusicDesktop.Models;

namespace AppleMusicDesktop.Services.Interfaces;

/// <summary>
/// Integrates a native Windows notification-area tray icon and context menu
/// so playback can continue cleanly in the background when the main window is hidden.
/// </summary>
public interface ISystemTrayService : IDisposable
{
    bool IsInitialized { get; }

    event EventHandler? RestoreRequested;
    event EventHandler? PlayPauseRequested;
    event EventHandler? NextRequested;
    event EventHandler? PreviousRequested;
    event EventHandler? ExitRequested;

    void Initialize();
    void UpdatePlaybackState(PlaybackSnapshot snapshot);
}
