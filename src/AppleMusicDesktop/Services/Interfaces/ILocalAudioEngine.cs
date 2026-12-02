namespace AppleMusicDesktop.Services.Interfaces;

/// <summary>
/// Abstraction over the desktop audio playback engine for local audio files.
/// Keeps hardware/COM playback decoupled from UI ViewModels and unit-testable.
/// </summary>
public interface ILocalAudioEngine : IDisposable
{
    bool IsMediaLoaded { get; }
    TimeSpan Position { get; }
    TimeSpan Duration { get; }

    event EventHandler<TimeSpan>? MediaOpened;
    event EventHandler? MediaEnded;
    event EventHandler<string>? MediaFailed;

    Task LoadAndPlayAsync(string filePath, double volume, bool isMuted, CancellationToken cancellationToken = default);
    void Play();
    void Pause();
    void Stop();
    void Seek(TimeSpan position);
    void SetVolume(double volume, bool isMuted);
}
