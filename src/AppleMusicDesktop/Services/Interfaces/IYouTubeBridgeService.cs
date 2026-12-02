using System.Text.Json;
using AppleMusicDesktop.Models;
using Microsoft.Web.WebView2.Wpf;

namespace AppleMusicDesktop.Services.Interfaces;

public interface IYouTubeBridgeService
{
    bool IsWebViewInitialized { get; }
    bool IsPlayerReady { get; }
    string ActiveVideoId { get; }

    event EventHandler? SdkReady;
    event EventHandler<string>? SdkLoadFailed;
    event EventHandler<YouTubeBridgeStateEvent>? PlaybackStateChanged;
    event EventHandler<YouTubeBridgePositionEvent>? PlaybackPositionUpdated;
    event EventHandler<string>? PlaybackEnded;
    event EventHandler<BridgeErrorInfo>? PlaybackErrorOccurred;

    Task InitializeHostAsync(WebView2 webView, CancellationToken cancellationToken = default);
    Task WaitForSdkReadyAsync(TimeSpan timeout, CancellationToken cancellationToken = default);
    Task PlayVideoAsync(string videoId, double volume = 0.75, bool isMuted = false, CancellationToken cancellationToken = default);
    Task PlayAsync(CancellationToken cancellationToken = default);
    Task PauseAsync(CancellationToken cancellationToken = default);
    Task StopAsync(CancellationToken cancellationToken = default);
    Task SeekAsync(double seconds, CancellationToken cancellationToken = default);
    Task SetVolumeAsync(double volume, bool isMuted, CancellationToken cancellationToken = default);
    Task<JsonElement?> SendCommandAsync(string action, object? payload = null, TimeSpan? timeout = null, CancellationToken cancellationToken = default);
}
