namespace AppleMusicDesktop.Services.Interfaces;

/// <summary>
/// Integrates the active playback service with Windows System Media Transport Controls (SMTC).
/// </summary>
public interface ISmtcService : IDisposable
{
    bool IsInitialized { get; }
    bool IsEnabled { get; }
    string StatusMessage { get; }

    void Initialize(IntPtr windowHandle);
    void SetEnabled(bool enabled);
}
