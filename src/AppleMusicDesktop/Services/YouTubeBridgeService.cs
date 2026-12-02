using System.Collections.Concurrent;
using System.IO;
using System.Text.Json;
using System.Windows.Threading;
using AppleMusicDesktop.Models;
using AppleMusicDesktop.Services.Interfaces;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace AppleMusicDesktop.Services;

/// <summary>
/// Manages the hidden WebView2 runtime hosting the official YouTube IFrame Player API
/// over an HTTPS virtual host (https://app.fufufm.example/index.html) with bidirectional JSON RPC.
/// </summary>
public sealed class YouTubeBridgeService : IYouTubeBridgeService, IDisposable
{
    public const string VirtualHostName = "app.fufufm.example";
    public static readonly string VirtualOrigin = $"https://{VirtualHostName}";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly ConcurrentDictionary<string, TaskCompletionSource<JsonElement?>> _pendingCommands = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _initLock = new(1, 1);
    private readonly SemaphoreSlim _playLock = new(1, 1);
    private readonly object _sdkTcsLock = new();

    private TaskCompletionSource<bool> _sdkReadyTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private WebView2? _webView;
    private Dispatcher? _uiDispatcher;
    private bool _disposed;

    public bool IsWebViewInitialized { get; private set; }
    public bool IsPlayerReady { get; private set; }
    public string ActiveVideoId { get; private set; } = string.Empty;

    public event EventHandler? SdkReady;
    public event EventHandler<string>? SdkLoadFailed;
    public event EventHandler<YouTubeBridgeStateEvent>? PlaybackStateChanged;
    public event EventHandler<YouTubeBridgePositionEvent>? PlaybackPositionUpdated;
    public event EventHandler<string>? PlaybackEnded;
    public event EventHandler<BridgeErrorInfo>? PlaybackErrorOccurred;

    public async Task InitializeHostAsync(WebView2 webView, CancellationToken cancellationToken = default)
    {
        await _initLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (IsWebViewInitialized)
            {
                return;
            }

            _webView = webView;
            _uiDispatcher = webView.Dispatcher;

            var webFolder = Path.Combine(AppContext.BaseDirectory, "Web");
            if (!Directory.Exists(webFolder))
            {
                throw new DirectoryNotFoundException($"缺少 WebView2 本地宿主目录：{webFolder}");
            }

            var userDataFolder = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "FufuFM",
                "WebView2Data");
            Directory.CreateDirectory(userDataFolder);

            await _uiDispatcher.InvokeAsync(async () =>
            {
                try
                {
                    var envOptions = new CoreWebView2EnvironmentOptions
                    {
                        AdditionalBrowserArguments =
                            "--disable-features=HardwareMediaKeyHandling " +
                            "--autoplay-policy=no-user-gesture-required " +
                            "--disable-background-timer-throttling " +
                            "--disable-backgrounding-occluded-windows " +
                            "--disable-renderer-backgrounding"
                    };

                    var env = await CoreWebView2Environment.CreateAsync(
                        browserExecutableFolder: null,
                        userDataFolder: userDataFolder,
                        options: envOptions);

                    await _webView.EnsureCoreWebView2Async(env);

                    var core = _webView.CoreWebView2;
                    core.Settings.IsWebMessageEnabled = true;
                    core.Settings.IsStatusBarEnabled = false;
                    core.Settings.AreDefaultContextMenusEnabled = false;
#if DEBUG
                    core.Settings.AreDevToolsEnabled = true;
#else
                    core.Settings.AreDevToolsEnabled = false;
#endif

                    core.SetVirtualHostNameToFolderMapping(
                        VirtualHostName,
                        webFolder,
                        CoreWebView2HostResourceAccessKind.Allow);

                    core.WebMessageReceived += OnWebMessageReceived;
                    core.NavigationStarting += OnCoreNavigationStarting;
                    core.ProcessFailed += OnCoreProcessFailed;

                    IsWebViewInitialized = true;
                    core.Navigate($"{VirtualOrigin}/index.html");
                }
                catch (WebView2RuntimeNotFoundException ex)
                {
                    throw new InvalidOperationException(
                        "未检测到 Microsoft Edge WebView2 Evergreen Runtime，请安装后重启应用。",
                        ex);
                }
            }).Task.Unwrap().ConfigureAwait(false);
        }
        finally
        {
            _initLock.Release();
        }
    }

    public async Task WaitForSdkReadyAsync(TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        if (IsPlayerReady)
        {
            return;
        }

        Task<bool> waitTask;
        lock (_sdkTcsLock)
        {
            if (_sdkReadyTcs.Task.IsFaulted || _sdkReadyTcs.Task.IsCanceled)
            {
                if (IsWebViewInitialized && _uiDispatcher is not null && !_uiDispatcher.HasShutdownStarted && !_uiDispatcher.HasShutdownFinished)
                {
                    _sdkReadyTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    _ = _uiDispatcher.InvokeAsync(() => _webView?.CoreWebView2?.Reload());
                }
            }

            waitTask = _sdkReadyTcs.Task;
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(timeout);

        try
        {
            await waitTask.WaitAsync(timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException("YouTube IFrame 播放器加载超时，请确认本机网络可访问 www.youtube.com。");
        }
    }

    public async Task PlayVideoAsync(string videoId, double volume = 0.75, bool isMuted = false, CancellationToken cancellationToken = default)
    {
        await _playLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await WaitForSdkReadyAsync(TimeSpan.FromSeconds(15), cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            ActiveVideoId = videoId;
            await SendCommandAsync(
                "youtube.playVideo",
                new { videoId, startSeconds = 0.0, volume, isMuted },
                TimeSpan.FromSeconds(12),
                cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _playLock.Release();
        }
    }

    public Task PlayAsync(CancellationToken cancellationToken = default) =>
        SendCommandAsync("youtube.play", payload: null, TimeSpan.FromSeconds(8), cancellationToken);

    public Task PauseAsync(CancellationToken cancellationToken = default) =>
        SendCommandAsync("youtube.pause", payload: null, TimeSpan.FromSeconds(8), cancellationToken);

    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        ActiveVideoId = string.Empty;
        if (!IsWebViewInitialized)
        {
            return;
        }

        try
        {
            await SendCommandAsync("youtube.stop", payload: null, TimeSpan.FromSeconds(5), cancellationToken)
                .ConfigureAwait(false);
        }
        catch
        {
            // Ignore stop failures during teardown or disconnected state.
        }
    }

    public Task SeekAsync(double seconds, CancellationToken cancellationToken = default) =>
        SendCommandAsync("youtube.seekTo", new { seconds }, TimeSpan.FromSeconds(8), cancellationToken);

    public Task SetVolumeAsync(double volume, bool isMuted, CancellationToken cancellationToken = default) =>
        IsWebViewInitialized && IsPlayerReady
            ? SendCommandAsync("youtube.setVolume", new { volume, isMuted }, TimeSpan.FromSeconds(5), cancellationToken)
            : Task.CompletedTask;

    public async Task<JsonElement?> SendCommandAsync(
        string action,
        object? payload = null,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default)
    {
        if (!IsWebViewInitialized || _webView is null || _uiDispatcher is null)
        {
            throw new InvalidOperationException("YouTube WebView2 播放宿主尚未初始化。");
        }

        var id = $"cmd_{Guid.NewGuid():N}";
        var tcs = new TaskCompletionSource<JsonElement?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pendingCommands[id] = tcs;

        var envelope = new BridgeCommandEnvelope
        {
            Id = id,
            Action = action,
            Payload = payload
        };

        try
        {
            await PostJsonToWebAsync(JsonSerializer.Serialize(envelope, JsonOptions)).ConfigureAwait(false);

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(timeout ?? TimeSpan.FromSeconds(12));
            return await tcs.Task.WaitAsync(timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException($"YouTube 桥接指令 '{action}' 响应超时。");
        }
        finally
        {
            _pendingCommands.TryRemove(id, out _);
        }
    }

    private async Task PostJsonToWebAsync(string json)
    {
        if (_disposed ||
            _uiDispatcher is null ||
            _webView is null ||
            _uiDispatcher.HasShutdownStarted ||
            _uiDispatcher.HasShutdownFinished)
        {
            throw new OperationCanceledException("YouTube WebView2 UI 调度器已停止或正在关闭。");
        }

        await _uiDispatcher.InvokeAsync(() =>
        {
            if (_disposed || _webView.CoreWebView2 is null)
            {
                throw new InvalidOperationException("CoreWebView2 实例不可用。");
            }

            _webView.CoreWebView2.PostWebMessageAsJson(json);
        }).Task.ConfigureAwait(false);
    }

    private void OnCoreNavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs e)
    {
        IsPlayerReady = false;
        lock (_sdkTcsLock)
        {
            if (_sdkReadyTcs.Task.IsCompleted)
            {
                _sdkReadyTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            }
        }
    }

    private void OnCoreProcessFailed(object? sender, CoreWebView2ProcessFailedEventArgs e)
    {
        IsPlayerReady = false;
        FailPendingCommands(new InvalidOperationException($"WebView2 渲染进程异常终止 ({e.ProcessFailedKind})。"));
        lock (_sdkTcsLock)
        {
            _sdkReadyTcs.TrySetException(new InvalidOperationException($"WebView2 进程崩溃：{e.ProcessFailedKind}"));
        }

        SdkLoadFailed?.Invoke(this, $"YouTube 播放器渲染进程异常 ({e.ProcessFailedKind})，下次播放时将自动尝试恢复。");
        PlaybackErrorOccurred?.Invoke(this, new BridgeErrorInfo
        {
            Code = "WEBVIEW_CRASH",
            Message = $"YouTube 播放宿主进程异常终止 ({e.ProcessFailedKind})。"
        });
    }

    private void FailPendingCommands(Exception error)
    {
        foreach (var entry in _pendingCommands)
        {
            if (_pendingCommands.TryRemove(entry.Key, out var tcs))
            {
                tcs.TrySetException(error);
            }
        }
    }

    private void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(e.Source) ||
            !e.Source.StartsWith(VirtualOrigin + "/", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        try
        {
            using var doc = JsonDocument.Parse(e.WebMessageAsJson);
            var root = doc.RootElement;
            if (!root.TryGetProperty("type", out var typeProp))
            {
                return;
            }

            switch (typeProp.GetString())
            {
                case "response":
                    HandleCommandResponse(root);
                    break;
                case "event":
                    HandleEventNotification(root);
                    break;
            }
        }
        catch
        {
            // Ignore malformed messages safely.
        }
    }

    private void HandleCommandResponse(JsonElement root)
    {
        var resp = root.Deserialize<BridgeResponseEnvelope>(JsonOptions);
        if (resp is null || string.IsNullOrEmpty(resp.Id))
        {
            return;
        }

        if (!_pendingCommands.TryRemove(resp.Id, out var tcs))
        {
            return;
        }

        if (resp.Ok)
        {
            JsonElement? cloned = resp.Data.HasValue ? resp.Data.Value.Clone() : null;
            tcs.TrySetResult(cloned);
        }
        else
        {
            var msg = resp.Error?.Message;
            tcs.TrySetException(new InvalidOperationException(string.IsNullOrWhiteSpace(msg) ? "YouTube 播放操作失败。" : msg));
        }
    }

    private void HandleEventNotification(JsonElement root)
    {
        var evt = root.Deserialize<BridgeEventEnvelope>(JsonOptions);
        if (evt is null || string.IsNullOrEmpty(evt.EventName))
        {
            return;
        }

        var payload = evt.Payload.HasValue ? evt.Payload.Value.Clone() : default;

        switch (evt.EventName)
        {
            case "bridge.sdkReady":
                IsPlayerReady = true;
                lock (_sdkTcsLock)
                {
                    _sdkReadyTcs.TrySetResult(true);
                }
                SdkReady?.Invoke(this, EventArgs.Empty);
                break;

            case "bridge.sdkLoadFailed":
                IsPlayerReady = false;
                var errMsg = payload.ValueKind == JsonValueKind.Object && payload.TryGetProperty("message", out var mp)
                    ? mp.GetString() ?? "YouTube 播放器脚本加载失败。"
                    : "YouTube 播放器脚本加载失败。";
                lock (_sdkTcsLock)
                {
                    _sdkReadyTcs.TrySetException(new InvalidOperationException(errMsg));
                }
                SdkLoadFailed?.Invoke(this, errMsg);
                break;

            case "player.stateChanged":
                if (payload.ValueKind == JsonValueKind.Object)
                {
                    var state = payload.TryGetProperty("state", out var st) ? st.GetString() ?? string.Empty : string.Empty;
                    var vid = payload.TryGetProperty("videoId", out var vp) ? vp.GetString() ?? ActiveVideoId : ActiveVideoId;
                    var pos = payload.TryGetProperty("positionSeconds", out var pp) && pp.TryGetDouble(out var pVal) ? pVal : 0.0;
                    var dur = payload.TryGetProperty("durationSeconds", out var dp) && dp.TryGetDouble(out var dVal) ? dVal : 0.0;
                    PlaybackStateChanged?.Invoke(this, new YouTubeBridgeStateEvent(state, vid, pos, dur));
                }
                break;

            case "player.timeUpdated":
                if (payload.ValueKind == JsonValueKind.Object)
                {
                    var vid = payload.TryGetProperty("videoId", out var vp) ? vp.GetString() ?? ActiveVideoId : ActiveVideoId;
                    var pos = payload.TryGetProperty("positionSeconds", out var pp) && pp.TryGetDouble(out var pVal) ? pVal : 0.0;
                    var dur = payload.TryGetProperty("durationSeconds", out var dp) && dp.TryGetDouble(out var dVal) ? dVal : 0.0;
                    PlaybackPositionUpdated?.Invoke(this, new YouTubeBridgePositionEvent(vid, pos, dur));
                }
                break;

            case "player.ended":
                var endedVid = payload.ValueKind == JsonValueKind.Object && payload.TryGetProperty("videoId", out var ev)
                    ? ev.GetString() ?? ActiveVideoId
                    : ActiveVideoId;
                PlaybackEnded?.Invoke(this, endedVid);
                break;

            case "player.error":
                var code = payload.ValueKind == JsonValueKind.Object && payload.TryGetProperty("code", out var cp)
                    ? cp.GetString() ?? "YT_ERROR"
                    : "YT_ERROR";
                var msg = payload.ValueKind == JsonValueKind.Object && payload.TryGetProperty("message", out var emp)
                    ? emp.GetString() ?? "YouTube 播放出错。"
                    : "YouTube 播放出错。";
                PlaybackErrorOccurred?.Invoke(this, new BridgeErrorInfo { Code = code, Message = msg });
                break;
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        lock (_sdkTcsLock)
        {
            _sdkReadyTcs.TrySetCanceled();
        }

        foreach (var entry in _pendingCommands)
        {
            if (_pendingCommands.TryRemove(entry.Key, out var tcs))
            {
                tcs.TrySetCanceled();
            }
        }

        if (_webView?.CoreWebView2 is { } core)
        {
            core.WebMessageReceived -= OnWebMessageReceived;
            core.NavigationStarting -= OnCoreNavigationStarting;
            core.ProcessFailed -= OnCoreProcessFailed;
        }

        _initLock.Dispose();
        _playLock.Dispose();
    }
}
