using System.Collections.ObjectModel;
using System.Windows;
using AppleMusicDesktop.Helpers;
using AppleMusicDesktop.Models;
using AppleMusicDesktop.Services.Interfaces;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AppleMusicDesktop.ViewModels;

public sealed partial class SettingsViewModel : ViewModelBase, IDisposable
{
    private readonly ISettingsService _settingsService;
    private readonly IYouTubeAuthService _authService;
    private readonly IYouTubeBridgeService _bridgeService;
    private readonly IYouTubeApiService _youTubeApiService;
    private readonly ILocalLibraryService _localLibraryService;
    private readonly ISmtcService? _smtcService;
    private string _lastSdkLoadError = string.Empty;
    private bool _suppressIntegrationAutoSave;
    private bool _disposed;

    [ObservableProperty]
    private bool _isDarkTheme;

    [ObservableProperty]
    private bool _minimizeToTrayOnClose = true;

    [ObservableProperty]
    private bool _enableSystemMediaControls = true;

    [ObservableProperty]
    private string _smtcStatusMessage = "Windows SMTC 媒体键支持已启用";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RedirectUri))]
    private string _redirectPortInput = "8888";

    [ObservableProperty]
    private string _apiKeyInput = string.Empty;

    [ObservableProperty]
    private string _clientIdInput = string.Empty;

    [ObservableProperty]
    private string _clientSecretInput = string.Empty;

    [ObservableProperty]
    private string _credentialsStatusMessage = "尚未配置 YouTube 服务凭据。";

    [ObservableProperty]
    private string _authStatusMessage = "等待配置";

    [ObservableProperty]
    private string _sdkStatusMessage = "WebView2 / YouTube IFrame 播放器加载中...";

    [ObservableProperty]
    private bool _isAuthorized;

    [ObservableProperty]
    private bool _isAuthorizing;

    [ObservableProperty]
    private bool _canSignIn;

    [ObservableProperty]
    private string _apiVerificationMessage = string.Empty;

    [ObservableProperty]
    private string _localLibraryStatusMessage = "尚未导入本地音乐。";

    [ObservableProperty]
    private bool _hasWatchedFolders;

    public ObservableCollection<string> WatchedLocalFolders { get; } = new();

    public string RedirectUri
    {
        get
        {
            var valid = int.TryParse(RedirectPortInput?.Trim(), out var parsed) && parsed is > 1024 and < 65535
                ? parsed
                : (_settingsService.Options.RedirectPort is > 1024 and < 65535 ? _settingsService.Options.RedirectPort : 8888);
            return $"http://127.0.0.1:{valid}/callback";
        }
    }

    public SettingsViewModel(
        ISettingsService settingsService,
        IYouTubeAuthService authService,
        IYouTubeBridgeService bridgeService,
        IYouTubeApiService youTubeApiService,
        ILocalLibraryService localLibraryService,
        ISmtcService? smtcService = null)
    {
        _settingsService = settingsService;
        _authService = authService;
        _bridgeService = bridgeService;
        _youTubeApiService = youTubeApiService;
        _localLibraryService = localLibraryService;
        _smtcService = smtcService;

        _settingsService.ThemeChanged += OnThemeChanged;
        _authService.AuthStateChanged += OnAuthStateChanged;
        _bridgeService.SdkReady += OnSdkReady;
        _bridgeService.SdkLoadFailed += OnSdkLoadFailed;
        _localLibraryService.LibraryUpdated += OnLibraryUpdated;
    }

    private void OnThemeChanged(object? sender, AppThemeMode theme) => IsDarkTheme = theme == AppThemeMode.Dark;

    private void OnAuthStateChanged(object? sender, AuthSessionState state) => DispatchSyncAuthState();

    private void OnSdkReady(object? sender, EventArgs e)
    {
        _lastSdkLoadError = string.Empty;
        DispatchSyncAuthState();
    }

    private void OnSdkLoadFailed(object? sender, string message)
    {
        _lastSdkLoadError = message;
        DispatchSyncAuthState();
    }

    private void OnLibraryUpdated(object? sender, EventArgs e) => DispatchSyncLocalLibrary();

    public override Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        var opts = _settingsService.Options;
        IsDarkTheme = opts.Theme == AppThemeMode.Dark;
        var savedPort = opts.RedirectPort is > 1024 and < 65535 ? opts.RedirectPort : 8888;
        RedirectPortInput = savedPort.ToString();

        _suppressIntegrationAutoSave = true;
        try
        {
            MinimizeToTrayOnClose = opts.MinimizeToTrayOnClose;
            EnableSystemMediaControls = opts.EnableSystemMediaControls;
            SmtcStatusMessage = _smtcService?.StatusMessage ??
                (opts.EnableSystemMediaControls ? "Windows 媒体控制（SMTC）与键盘多媒体键已启用。" : "Windows 系统媒体控制已在设置中关闭。");
        }
        finally
        {
            _suppressIntegrationAutoSave = false;
        }

        SyncAuthState();
        SyncLocalLibrary();
        return Task.CompletedTask;
    }

    partial void OnMinimizeToTrayOnCloseChanged(bool value)
    {
        if (_suppressIntegrationAutoSave || _disposed)
        {
            return;
        }

        _settingsService.Options.MinimizeToTrayOnClose = value;
        _ = SaveSystemIntegrationPreferenceAsync();
    }

    partial void OnEnableSystemMediaControlsChanged(bool value)
    {
        if (_suppressIntegrationAutoSave || _disposed)
        {
            return;
        }

        _settingsService.Options.EnableSystemMediaControls = value;
        _smtcService?.SetEnabled(value);
        SmtcStatusMessage = _smtcService?.StatusMessage ??
            (value ? "Windows 媒体控制（SMTC）与键盘多媒体键已启用。" : "Windows 系统媒体控制已在设置中关闭。");
        _ = SaveSystemIntegrationPreferenceAsync();
    }

    [RelayCommand]
    private Task EnableMinimizeToTrayAsync() => SetMinimizeToTrayPreferenceAsync(true);

    [RelayCommand]
    private Task DisableMinimizeToTrayAsync() => SetMinimizeToTrayPreferenceAsync(false);

    [RelayCommand]
    private Task EnableSmtcAsync() => SetSystemMediaControlsPreferenceAsync(true);

    [RelayCommand]
    private Task DisableSmtcAsync() => SetSystemMediaControlsPreferenceAsync(false);

    private async Task SetMinimizeToTrayPreferenceAsync(bool enabled)
    {
        _suppressIntegrationAutoSave = true;
        try
        {
            MinimizeToTrayOnClose = enabled;
            _settingsService.Options.MinimizeToTrayOnClose = enabled;
        }
        finally
        {
            _suppressIntegrationAutoSave = false;
        }

        await SaveSystemIntegrationPreferenceAsync();
    }

    private async Task SetSystemMediaControlsPreferenceAsync(bool enabled)
    {
        _suppressIntegrationAutoSave = true;
        try
        {
            EnableSystemMediaControls = enabled;
            _settingsService.Options.EnableSystemMediaControls = enabled;
            _smtcService?.SetEnabled(enabled);
            SmtcStatusMessage = _smtcService?.StatusMessage ??
                (enabled ? "Windows 媒体控制（SMTC）与键盘多媒体键已启用。" : "Windows 系统媒体控制已在设置中关闭。");
        }
        finally
        {
            _suppressIntegrationAutoSave = false;
        }

        await SaveSystemIntegrationPreferenceAsync();
    }

    private async Task SaveSystemIntegrationPreferenceAsync()
    {
        try
        {
            await _settingsService.SaveAsync();
        }
        catch
        {
            // Best-effort save for toggle actions.
        }
    }

    [RelayCommand]
    private async Task SelectDarkThemeAsync() => await _settingsService.SetThemeAsync(AppThemeMode.Dark);

    [RelayCommand]
    private async Task SelectLightThemeAsync() => await _settingsService.SetThemeAsync(AppThemeMode.Light);

    [RelayCommand]
    private async Task AddLocalFolderAsync() =>
        await LocalMediaPickerHelper.BrowseAndImportFolderAsync(_localLibraryService);

    [RelayCommand]
    private async Task AddLocalFilesAsync() =>
        await LocalMediaPickerHelper.BrowseAndImportFilesAsync(_localLibraryService);

    [RelayCommand]
    private async Task RemoveLocalFolderAsync(string? folderPath)
    {
        if (!string.IsNullOrWhiteSpace(folderPath))
        {
            await _localLibraryService.RemoveFolderAsync(folderPath);
        }
    }

    [RelayCommand(CanExecute = nameof(CanRunLibraryAction))]
    private Task RescanLocalLibraryAsync() => _localLibraryService.RescanAllAsync();

    [RelayCommand(CanExecute = nameof(CanRunLibraryAction))]
    private Task ClearLocalLibraryAsync() => _localLibraryService.ClearAllLocalMediaAsync();

    private bool CanRunLibraryAction() => !IsBusy;

    [RelayCommand]
    private async Task SavePreferencesAsync()
    {
        if (!int.TryParse(RedirectPortInput?.Trim(), out var parsedPort) || parsedPort is <= 1024 or >= 65535)
        {
            ApiVerificationMessage = "回调端口格式无效，请输入 1025 ~ 65534 之间的整数（默认 8888）。";
            return;
        }

        RedirectPortInput = parsedPort.ToString();
        _settingsService.Options.RedirectPort = parsedPort;
        await _settingsService.SaveAsync();
        ApiVerificationMessage = $"已保存端口偏好（本地 OAuth 回调端口：{parsedPort}）。";
    }

    [RelayCommand]
    private async Task SaveApiKeyAsync()
    {
        ApiVerificationMessage = string.Empty;
        try
        {
            await _authService.SaveApiKeyAsync(ApiKeyInput);
            ApiKeyInput = string.Empty;
            SyncAuthState();
            ApiVerificationMessage = "API Key 已通过 DPAPI 加密保存，现在可直接搜索并播放在线音乐。";
        }
        catch (Exception ex)
        {
            ApiVerificationMessage = ex.Message;
            SyncAuthState();
        }
    }

    [RelayCommand]
    private async Task SaveOAuthClientAsync()
    {
        ApiVerificationMessage = string.Empty;
        try
        {
            await _authService.SaveOAuthClientAsync(ClientIdInput, ClientSecretInput);
            ClientIdInput = string.Empty;
            ClientSecretInput = string.Empty;
            SyncAuthState();
            ApiVerificationMessage = "Google OAuth Client 凭据已加密保存，现在可以点击「登录 Google 账号」。";
        }
        catch (Exception ex)
        {
            ApiVerificationMessage = ex.Message;
            SyncAuthState();
        }
    }

    [RelayCommand(CanExecute = nameof(CanRunBusyAuthAction))]
    private async Task ClearCredentialsAsync()
    {
        ApiVerificationMessage = string.Empty;
        IsBusy = true;
        try
        {
            await _authService.ClearSessionAsync(clearApiKey: true, clearOAuthClient: true);
            ApiKeyInput = string.Empty;
            ClientIdInput = string.Empty;
            ClientSecretInput = string.Empty;
        }
        finally
        {
            IsBusy = false;
            SyncAuthState();
        }
    }

    private bool CanRunBusyAuthAction() => !IsBusy;

    [RelayCommand]
    private void CopyRedirectUri()
    {
        try
        {
            Clipboard.SetText(RedirectUri);
            ApiVerificationMessage = $"已复制回调地址：{RedirectUri}";
        }
        catch (Exception ex)
        {
            ApiVerificationMessage = $"请手动复制地址 {RedirectUri}（{ex.Message}）。";
        }
    }

    [RelayCommand(CanExecute = nameof(CanRunBusyAuthAction))]
    private async Task SignInAsync()
    {
        ApiVerificationMessage = string.Empty;
        IsBusy = true;
        NotifyBusyCommands();
        try
        {
            await _authService.SignInAsync();
        }
        catch (Exception ex)
        {
            ApiVerificationMessage = $"登录失败：{ex.Message}";
        }
        finally
        {
            IsBusy = false;
            SyncAuthState();
        }
    }

    [RelayCommand(CanExecute = nameof(CanRunBusyAuthAction))]
    private async Task SignOutAsync()
    {
        ApiVerificationMessage = string.Empty;
        IsBusy = true;
        NotifyBusyCommands();
        try
        {
            await _authService.SignOutAsync();
        }
        finally
        {
            IsBusy = false;
            SyncAuthState();
        }
    }

    [RelayCommand(CanExecute = nameof(CanRunBusyAuthAction))]
    private async Task VerifyApiConnectionAsync()
    {
        if (!_authService.IsCatalogConfigured)
        {
            ApiVerificationMessage = "请先保存 YouTube Data API Key 或登录 Google OAuth 账号后再验证连通性。";
            return;
        }

        IsBusy = true;
        NotifyBusyCommands();
        ApiVerificationMessage = "正在请求 YouTube Data API v3 验证连通性...";
        try
        {
            var report = await _youTubeApiService.VerifyConnectionAsync();
            ApiVerificationMessage =
                $"验证成功：{report.ModeLabel} · {report.ChannelOrRegionSummary} · 已拉取 {report.SampleItemCount} 条音乐数据。";
        }
        catch (Exception ex)
        {
            ApiVerificationMessage = $"API 验证失败：{ex.Message}";
        }
        finally
        {
            IsBusy = false;
            SyncAuthState();
        }
    }

    private void NotifyBusyCommands()
    {
        SignInCommand.NotifyCanExecuteChanged();
        SignOutCommand.NotifyCanExecuteChanged();
        VerifyApiConnectionCommand.NotifyCanExecuteChanged();
        ClearCredentialsCommand.NotifyCanExecuteChanged();
        RescanLocalLibraryCommand.NotifyCanExecuteChanged();
        ClearLocalLibraryCommand.NotifyCanExecuteChanged();
    }

    private void DispatchSyncAuthState() => UiDispatcherHelper.Run(() =>
    {
        if (!_disposed)
        {
            SyncAuthState();
        }
    });

    private void SyncAuthState()
    {
        IsAuthorized = _authService.IsAuthorized;
        IsAuthorizing = _authService.State == AuthSessionState.Authorizing;
        CanSignIn = _authService.HasOAuthClient && !IsAuthorized && !IsAuthorizing && !IsBusy;
        AuthStatusMessage = _authService.StatusMessage;
        NotifyBusyCommands();

        var parts = new List<string>();
        if (_authService.HasApiKey)
        {
            var tail = _authService.ApiKey.Length > 6 ? _authService.ApiKey[^6..] : _authService.ApiKey;
            parts.Add($"API Key 已保存 (尾号 {tail})");
        }
        if (_authService.HasOAuthClient)
        {
            var cTail = _authService.ClientId.Length > 8 ? _authService.ClientId[^8..] : _authService.ClientId;
            parts.Add($"OAuth Client 已保存 (尾号 {cTail})");
        }

        CredentialsStatusMessage = parts.Count > 0
            ? $"已通过 Windows DPAPI 加密保存：{string.Join(" · ", parts)}"
            : "尚未配置凭据 · 免费在 Google Cloud Console 创建 API Key 或 OAuth 桌面端凭据（无需付费会员）。";

        if (!string.IsNullOrWhiteSpace(_lastSdkLoadError))
        {
            SdkStatusMessage = $"YouTube 播放器加载失败：{_lastSdkLoadError}";
        }
        else if (_bridgeService.IsPlayerReady)
        {
            SdkStatusMessage = "WebView2 YouTube IFrame 官方播放器核心已就绪（无第三方抓流）。";
        }
        else if (_bridgeService.IsWebViewInitialized)
        {
            SdkStatusMessage = "WebView2 宿主已就绪，正在加载 www.youtube.com/iframe_api ...";
        }
        else
        {
            SdkStatusMessage = "WebView2 宿主待初始化";
        }
    }

    private void DispatchSyncLocalLibrary() => UiDispatcherHelper.Run(() =>
    {
        if (!_disposed)
        {
            SyncLocalLibrary();
        }
    });

    private void SyncLocalLibrary()
    {
        LocalLibraryStatusMessage = _localLibraryService.ScanStatusMessage;
        WatchedLocalFolders.Clear();
        foreach (var folder in _localLibraryService.WatchedFolders)
        {
            WatchedLocalFolders.Add(folder);
        }

        HasWatchedFolders = WatchedLocalFolders.Count > 0;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _settingsService.ThemeChanged -= OnThemeChanged;
        _authService.AuthStateChanged -= OnAuthStateChanged;
        _bridgeService.SdkReady -= OnSdkReady;
        _bridgeService.SdkLoadFailed -= OnSdkLoadFailed;
        _localLibraryService.LibraryUpdated -= OnLibraryUpdated;
    }
}
