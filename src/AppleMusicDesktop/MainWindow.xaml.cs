using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using AppleMusicDesktop.Helpers;
using AppleMusicDesktop.Models;
using AppleMusicDesktop.Services.Interfaces;
using AppleMusicDesktop.ViewModels;
using AppleMusicDesktop.WindowsIntegration;

namespace AppleMusicDesktop;

/// <summary>
/// Thin WPF shell responsible exclusively for window chrome integration,
/// WebView2 host binding, responsive width notifications, keyboard shortcuts, and transition animations.
/// </summary>
public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel;
    private readonly ISettingsService _settingsService;
    private readonly INavigationService _navigationService;
    private readonly IYouTubeBridgeService _youTubeBridge;
    private readonly IYouTubeAuthService _youTubeAuth;
    private readonly ISmtcService? _smtcService;
    private readonly ISystemTrayService? _systemTrayService;
    private readonly IPlaybackService? _playbackService;
    private readonly CapsuleMorphAnimator _capsuleMorphAnimator;
    private Views.YouTubeHostWindow? _youTubeHostWindow;
    private WindowState _lastWindowState = WindowState.Normal;
    private Rect _lastNormalBounds = Rect.Empty;
    private int _windowMorphToken;
    private int _pendingMaximizeMorphToken;
    private bool _isMorphingToNormal;
    private bool _isCompletingRestoreMorph;
    private bool _windowsIntegrationInitialized;
    private bool _isExplicitExit;
    private bool _isClosed;

    public MainWindow(
        MainViewModel viewModel,
        ISettingsService settingsService,
        INavigationService navigationService,
        IYouTubeBridgeService youTubeBridge,
        IYouTubeAuthService youTubeAuth,
        ISmtcService? smtcService = null,
        ISystemTrayService? systemTrayService = null,
        IPlaybackService? playbackService = null)
    {
        InitializeComponent();

        _viewModel = viewModel;
        _settingsService = settingsService;
        _navigationService = navigationService;
        _youTubeBridge = youTubeBridge;
        _youTubeAuth = youTubeAuth;
        _smtcService = smtcService;
        _systemTrayService = systemTrayService;
        _playbackService = playbackService;
        DataContext = _viewModel;
        _capsuleMorphAnimator = new CapsuleMorphAnimator(RootLayoutGrid, PlayerBar, NowPlayingOverlay);

        WindowChromeHelper.Attach(
            this,
            () => TitleBar.MaximizeButtonElement,
            settingsService.Options.Theme == AppThemeMode.Dark);

        TitleBar.MinimizeRequested += (_, _) => WindowState = WindowState.Minimized;
        TitleBar.MaximizeRestoreRequested += (_, _) => ToggleMaximizeRestore();
        TitleBar.CloseRequested += (_, _) => Close();
        TitleBar.SearchSubmitted += (_, query) => _viewModel.SubmitQuickSearch(query);

        Loaded += (_, _) => CaptureNormalBounds();
        LocationChanged += (_, _) => CaptureNormalBounds();
        LayoutUpdated += (_, _) =>
        {
            if (_pendingMaximizeMorphToken != 0)
            {
                TryConsumePendingMaximizeMorph();
            }
        };
        StateChanged += (_, _) => OnWindowStateChanged();
        SizeChanged += (_, e) =>
        {
            _viewModel.UpdateResponsiveLayout(e.NewSize.Width);
            CaptureNormalBounds();
        };
        RootLayoutGrid.SizeChanged += (_, _) =>
        {
            UpdateWindowCornerClipping();
            TryConsumePendingMaximizeMorph();
        };
        PreviewKeyDown += OnMainWindowPreviewKeyDown;
        DragOver += OnMainWindowDragOver;
        Drop += OnMainWindowDrop;

        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        _viewModel.Player.PropertyChanged += OnPlayerPropertyChanged;
        if (_playbackService is not null)
        {
            _playbackService.SnapshotChanged += OnPlaybackSnapshotChangedForTray;
        }
        if (_systemTrayService is not null)
        {
            _systemTrayService.RestoreRequested += OnTrayRestoreRequested;
            _systemTrayService.PlayPauseRequested += OnTrayPlayPauseRequested;
            _systemTrayService.NextRequested += OnTrayNextRequested;
            _systemTrayService.PreviousRequested += OnTrayPreviousRequested;
            _systemTrayService.ExitRequested += OnTrayExitRequested;
        }

        Loaded += async (_, _) =>
        {
            UpdateWindowCornerClipping();
            _viewModel.UpdateResponsiveLayout(ActualWidth);

            InitializeWindowsIntegrationOnce();

            var hostTask = InitializeYouTubeHostSafeAsync();
            await InitializeAuthSafeAsync();
            if (!_isClosed)
            {
                await _viewModel.InitializeAsync();
            }
            await hostTask;
        };
        Closing += (_, e) =>
        {
            if (!_isExplicitExit &&
                _settingsService.Options.MinimizeToTrayOnClose &&
                _systemTrayService?.IsInitialized == true &&
                !Dispatcher.HasShutdownStarted &&
                !Environment.HasShutdownStarted)
            {
                e.Cancel = true;
                Hide();
                return;
            }

            _isClosed = true;
            ++_windowMorphToken;
            _pendingMaximizeMorphToken = 0;
        };
        Closed += (_, _) =>
        {
            _isClosed = true;
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
            _viewModel.Player.PropertyChanged -= OnPlayerPropertyChanged;
            if (_playbackService is not null)
            {
                _playbackService.SnapshotChanged -= OnPlaybackSnapshotChangedForTray;
            }
            if (_systemTrayService is not null)
            {
                _systemTrayService.RestoreRequested -= OnTrayRestoreRequested;
                _systemTrayService.PlayPauseRequested -= OnTrayPlayPauseRequested;
                _systemTrayService.NextRequested -= OnTrayNextRequested;
                _systemTrayService.PreviousRequested -= OnTrayPreviousRequested;
                _systemTrayService.ExitRequested -= OnTrayExitRequested;
                _systemTrayService.Dispose();
            }
            _smtcService?.Dispose();
            _youTubeHostWindow?.AllowClose();
            _youTubeHostWindow?.Close();
            _youTubeHostWindow = null;
        };
    }

    internal void PrepareForSystemShutdown() => _isExplicitExit = true;

    internal void RequestExplicitExit()
    {
        _isExplicitExit = true;
        Close();
    }

    internal void RestoreFromTray()
    {
        if (_isClosed)
        {
            return;
        }

        Show();
        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }

        Activate();
        Topmost = true;
        Topmost = false;
        Focus();
    }

    private void InitializeWindowsIntegrationOnce()
    {
        if (_windowsIntegrationInitialized || _isClosed)
        {
            return;
        }

        _windowsIntegrationInitialized = true;
        var hwnd = new WindowInteropHelper(this).Handle;
        _smtcService?.SetEnabled(_settingsService.Options.EnableSystemMediaControls);
        _smtcService?.Initialize(hwnd);
        _systemTrayService?.Initialize();
        if (_playbackService is not null && _systemTrayService?.IsInitialized == true)
        {
            _systemTrayService.UpdatePlaybackState(_playbackService.Snapshot);
        }
    }

    private void OnPlaybackSnapshotChangedForTray(object? sender, PlaybackSnapshot snapshot)
    {
        if (_isClosed || _systemTrayService is null || !_systemTrayService.IsInitialized)
        {
            return;
        }

        Dispatcher.BeginInvoke(() =>
        {
            if (!_isClosed)
            {
                _systemTrayService.UpdatePlaybackState(snapshot);
            }
        });
    }

    private void OnTrayRestoreRequested(object? sender, EventArgs e) =>
        Dispatcher.BeginInvoke(RestoreFromTray);

    private void OnTrayPlayPauseRequested(object? sender, EventArgs e) =>
        Dispatcher.BeginInvoke(async () =>
        {
            if (!_isClosed && _viewModel.Player.TogglePlayPauseCommand.CanExecute(null))
            {
                await _viewModel.Player.TogglePlayPauseCommand.ExecuteAsync(null);
            }
        });

    private void OnTrayNextRequested(object? sender, EventArgs e) =>
        Dispatcher.BeginInvoke(async () =>
        {
            if (!_isClosed && _viewModel.Player.NextCommand.CanExecute(null))
            {
                await _viewModel.Player.NextCommand.ExecuteAsync(null);
            }
        });

    private void OnTrayPreviousRequested(object? sender, EventArgs e) =>
        Dispatcher.BeginInvoke(async () =>
        {
            if (!_isClosed && _viewModel.Player.PreviousCommand.CanExecute(null))
            {
                await _viewModel.Player.PreviousCommand.ExecuteAsync(null);
            }
        });

    private void OnTrayExitRequested(object? sender, EventArgs e) =>
        Dispatcher.BeginInvoke(RequestExplicitExit);

    private void UpdateWindowCornerClipping()
    {
        var isMaximized = WindowState == WindowState.Maximized;
        var radius = isMaximized ? 0.0 : 20.0;

        OuterWindowFrame.Margin = isMaximized ? new Thickness(0) : new Thickness(8);
        WindowShadowBorder.Visibility = isMaximized ? Visibility.Collapsed : Visibility.Visible;
        WindowSurfaceBorder.CornerRadius = new CornerRadius(radius);
        WindowRimBorder.CornerRadius = new CornerRadius(radius);
        WindowRimBorder.BorderThickness = isMaximized ? new Thickness(0) : new Thickness(1);
        AppWindowChrome.ResizeBorderThickness = isMaximized ? new Thickness(0) : new Thickness(8);

        if (RootLayoutGrid.ActualWidth > 0 && RootLayoutGrid.ActualHeight > 0)
        {
            RootLayoutGrid.Clip = new RectangleGeometry(
                new Rect(0, 0, RootLayoutGrid.ActualWidth, RootLayoutGrid.ActualHeight),
                radius,
                radius);
        }
    }

    private async Task InitializeAuthSafeAsync()
    {
        try
        {
            await _youTubeAuth.InitializeAsync();
        }
        catch (Exception ex)
        {
            _viewModel.ReportRuntimeError($"YouTube 鉴权初始化提示：{ex.Message}");
        }
    }

    private async Task InitializeYouTubeHostSafeAsync()
    {
        try
        {
            if (_isClosed)
            {
                return;
            }

            _youTubeHostWindow ??= new Views.YouTubeHostWindow
            {
                Owner = this
            };
            if (!_youTubeHostWindow.IsVisible && !_isClosed)
            {
                _youTubeHostWindow.Show();
            }

            if (_isClosed)
            {
                return;
            }

            await _youTubeBridge.InitializeHostAsync(_youTubeHostWindow.WebViewHost);
        }
        catch (Exception ex)
        {
            if (!_isClosed)
            {
                _viewModel.ReportRuntimeError($"YouTube 播放器宿主初始化提示：{ex.Message}");
            }
        }
    }

    private void OnPlayerPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PlayerViewModel.IsNowPlayingOpen))
        {
            _capsuleMorphAnimator.TransitionTo(_viewModel.Player.IsNowPlayingOpen);
        }
    }

    private void CaptureNormalBounds()
    {
        if (WindowState == WindowState.Normal && IsLoaded && ActualWidth > 100 && ActualHeight > 100)
        {
            _lastNormalBounds = new Rect(Left, Top, ActualWidth, ActualHeight);
        }
    }

    private void ToggleMaximizeRestore()
    {
        if (!IsLoaded || ActualWidth <= 0 || ActualHeight <= 0)
        {
            WindowState = WindowState == WindowState.Maximized
                ? WindowState.Normal
                : WindowState.Maximized;
            return;
        }

        if (WindowState == WindowState.Maximized)
        {
            if (_isMorphingToNormal)
            {
                _isMorphingToNormal = false;
                var expandToken = ++_windowMorphToken;
                TitleBar.IsWindowMaximized = true;
                StartMaximizeMorph(expandToken);
                return;
            }

            BeginRestoreMorph(++_windowMorphToken);
            return;
        }

        CaptureNormalBounds();
        _isMorphingToNormal = false;
        _pendingMaximizeMorphToken = ++_windowMorphToken;
        WindowState = WindowState.Maximized;
    }

    private void OnWindowStateChanged()
    {
        var previous = _lastWindowState;
        _lastWindowState = WindowState;

        TitleBar.IsWindowMaximized = WindowState == WindowState.Maximized;
        UpdateWindowCornerClipping();

        if (!IsLoaded || ActualWidth <= 0 || WindowState == WindowState.Minimized)
        {
            ++_windowMorphToken;
            _pendingMaximizeMorphToken = 0;
            _isMorphingToNormal = false;
            OuterWindowFrame.Clip = null;
            ResetWindowMorphTransforms();
            return;
        }

        if (WindowState == WindowState.Maximized && previous != WindowState.Maximized)
        {
            _isMorphingToNormal = false;
            if (_pendingMaximizeMorphToken == 0)
            {
                _pendingMaximizeMorphToken = ++_windowMorphToken;
            }
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(TryConsumePendingMaximizeMorph));
            return;
        }

        if (previous == WindowState.Maximized && WindowState == WindowState.Normal)
        {
            _isMorphingToNormal = false;
            if (_isCompletingRestoreMorph)
            {
                return;
            }

            // External restore (e.g. titlebar drag / Win+Down): apply capsule-style settle without flicker
            var token = ++_windowMorphToken;
            OuterWindowFrame.Clip = null;
            var settleDuration = TimeSpan.FromMilliseconds(180);
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            var scaleAnim = new DoubleAnimation(1.015, 1.0, settleDuration) { EasingFunction = ease };
            scaleAnim.Completed += (_, _) =>
            {
                if (_windowMorphToken == token)
                {
                    ResetWindowMorphTransforms();
                }
            };
            WindowMorphScale.BeginAnimation(ScaleTransform.ScaleXProperty, scaleAnim);
            WindowMorphScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1.015, 1.0, settleDuration) { EasingFunction = ease });
        }
    }

    private void TryConsumePendingMaximizeMorph()
    {
        if (_isClosed ||
            _pendingMaximizeMorphToken == 0 ||
            WindowState != WindowState.Maximized ||
            !OuterWindowFrame.IsMeasureValid ||
            !OuterWindowFrame.IsArrangeValid ||
            OuterWindowFrame.ActualWidth <= 0 ||
            OuterWindowFrame.ActualHeight <= 0 ||
            OuterWindowFrame.Margin.Left > 0.5)
        {
            return;
        }

        var token = _pendingMaximizeMorphToken;
        _pendingMaximizeMorphToken = 0;
        StartMaximizeMorph(token);
    }

    private void StartMaximizeMorph(int token)
    {
        var fullWidth = OuterWindowFrame.ActualWidth;
        var fullHeight = OuterWindowFrame.ActualHeight;
        if (fullWidth <= 0 || fullHeight <= 0)
        {
            return;
        }

        var fullBounds = new Rect(0, 0, fullWidth, fullHeight);
        var fallbackRect = ComputeNormalSurfaceRect(fullWidth, fullHeight);
        var (fallbackX, fallbackY) = ComputeParallaxOffset(fallbackRect, fullWidth, fullHeight, 12.0);
        var current = CaptureActiveMorphState(fallbackRect, 20.0, 0.97, fallbackX, fallbackY);

        RunWindowMorphAnimations(
            current.Rect, fullBounds,
            current.Radius, 0.0,
            current.Scale, 1.0,
            current.OffsetX, 0.0,
            current.OffsetY, 0.0,
            TimeSpan.FromMilliseconds(200),
            new CubicEase { EasingMode = EasingMode.EaseOut },
            () =>
            {
                if (_windowMorphToken != token || _isMorphingToNormal)
                {
                    return;
                }

                OuterWindowFrame.Clip = null;
                ResetWindowMorphTransforms();
            });
    }

    private void BeginRestoreMorph(int token)
    {
        var fullWidth = OuterWindowFrame.ActualWidth;
        var fullHeight = OuterWindowFrame.ActualHeight;
        if (fullWidth <= 0 || fullHeight <= 0)
        {
            WindowState = WindowState.Normal;
            return;
        }

        _isMorphingToNormal = true;
        TitleBar.IsWindowMaximized = false;

        var fullBounds = new Rect(0, 0, fullWidth, fullHeight);
        var targetRect = ComputeNormalSurfaceRect(fullWidth, fullHeight);
        var (targetX, targetY) = ComputeParallaxOffset(targetRect, fullWidth, fullHeight, 10.0);
        var current = CaptureActiveMorphState(fullBounds, 0.0, 1.0, 0.0, 0.0);

        RunWindowMorphAnimations(
            current.Rect, targetRect,
            current.Radius, 20.0,
            current.Scale, 0.97,
            current.OffsetX, targetX,
            current.OffsetY, targetY,
            TimeSpan.FromMilliseconds(190),
            new CubicEase { EasingMode = EasingMode.EaseInOut },
            () => CompleteRestoreMorph(token));
    }

    private void CompleteRestoreMorph(int token)
    {
        if (_windowMorphToken != token)
        {
            return;
        }

        _isMorphingToNormal = false;
        _isCompletingRestoreMorph = true;
        try
        {
            OuterWindowFrame.Clip = null;
            WindowMorphTranslate.BeginAnimation(TranslateTransform.XProperty, null);
            WindowMorphTranslate.BeginAnimation(TranslateTransform.YProperty, null);
            WindowMorphTranslate.X = 0.0;
            WindowMorphTranslate.Y = 0.0;

            WindowState = WindowState.Normal;
        }
        finally
        {
            _isCompletingRestoreMorph = false;
        }

        // Settle inner layout smoothly once Normal bounds are active while keeping Opacity at 1.0
        var settleDuration = TimeSpan.FromMilliseconds(120);
        var settleEase = new CubicEase { EasingMode = EasingMode.EaseOut };
        var settleAnim = new DoubleAnimation(0.97, 1.0, settleDuration) { EasingFunction = settleEase };
        settleAnim.Completed += (_, _) =>
        {
            if (_windowMorphToken == token)
            {
                ResetWindowMorphTransforms();
            }
        };
        WindowMorphScale.BeginAnimation(ScaleTransform.ScaleXProperty, settleAnim);
        WindowMorphScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.97, 1.0, settleDuration) { EasingFunction = settleEase });
    }

    private (Rect Rect, double Radius, double Scale, double OffsetX, double OffsetY) CaptureActiveMorphState(
        Rect fallbackRect,
        double fallbackRadius,
        double fallbackScale,
        double fallbackOffsetX,
        double fallbackOffsetY)
    {
        if (OuterWindowFrame.Clip is RectangleGeometry activeClip && !activeClip.Rect.IsEmpty)
        {
            return (
                activeClip.Rect,
                activeClip.RadiusX,
                WindowMorphScale.ScaleX,
                WindowMorphTranslate.X,
                WindowMorphTranslate.Y);
        }

        return (fallbackRect, fallbackRadius, fallbackScale, fallbackOffsetX, fallbackOffsetY);
    }

    private void RunWindowMorphAnimations(
        Rect startRect,
        Rect targetRect,
        double startRadius,
        double targetRadius,
        double startScale,
        double targetScale,
        double startOffsetX,
        double targetOffsetX,
        double startOffsetY,
        double targetOffsetY,
        TimeSpan duration,
        IEasingFunction ease,
        Action onCompleted)
    {
        var clip = new RectangleGeometry(startRect, startRadius, startRadius);
        OuterWindowFrame.Clip = clip;

        var rectAnim = new RectAnimation(startRect, targetRect, duration) { EasingFunction = ease };
        rectAnim.Completed += (_, _) => onCompleted();

        clip.BeginAnimation(RectangleGeometry.RectProperty, rectAnim);
        clip.BeginAnimation(RectangleGeometry.RadiusXProperty, new DoubleAnimation(startRadius, targetRadius, duration) { EasingFunction = ease });
        clip.BeginAnimation(RectangleGeometry.RadiusYProperty, new DoubleAnimation(startRadius, targetRadius, duration) { EasingFunction = ease });

        WindowMorphScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(startScale, targetScale, duration) { EasingFunction = ease });
        WindowMorphScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(startScale, targetScale, duration) { EasingFunction = ease });
        WindowMorphTranslate.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(startOffsetX, targetOffsetX, duration) { EasingFunction = ease });
        WindowMorphTranslate.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(startOffsetY, targetOffsetY, duration) { EasingFunction = ease });
    }

    private static (double OffsetX, double OffsetY) ComputeParallaxOffset(
        Rect subRect,
        double fullWidth,
        double fullHeight,
        double verticalBias)
    {
        var dx = ((subRect.Left + subRect.Width * 0.5) - fullWidth * 0.5) * 0.35;
        var dy = ((subRect.Top + subRect.Height * 0.5) - fullHeight * 0.5) * 0.35 + verticalBias;
        return (Math.Clamp(dx, -72.0, 72.0), Math.Clamp(dy, -72.0, 72.0));
    }

    private Rect ComputeNormalSurfaceRect(double fullWidth, double fullHeight)
    {
        var sourceBounds = !RestoreBounds.IsEmpty && RestoreBounds.Width > 120 && RestoreBounds.Height > 120
            ? RestoreBounds
            : _lastNormalBounds;

        if (sourceBounds.IsEmpty || sourceBounds.Width <= 120 || sourceBounds.Height <= 120)
        {
            var insetX = Math.Max(48.0, fullWidth * 0.08);
            var insetY = Math.Max(36.0, fullHeight * 0.08);
            return new Rect(
                insetX,
                insetY,
                Math.Max(320.0, fullWidth - insetX * 2.0),
                Math.Max(240.0, fullHeight - insetY * 2.0));
        }

        // Normal WindowSurfaceBorder sits inside OuterWindowFrame's 8px shadow margin
        var width = Math.Clamp(sourceBounds.Width - 16.0, 320.0, fullWidth);
        var height = Math.Clamp(sourceBounds.Height - 16.0, 240.0, fullHeight);
        var x = Math.Clamp(sourceBounds.Left + 8.0 - Left, 0.0, Math.Max(0.0, fullWidth - width));
        var y = Math.Clamp(sourceBounds.Top + 8.0 - Top, 0.0, Math.Max(0.0, fullHeight - height));
        return new Rect(x, y, width, height);
    }

    private void ResetWindowMorphTransforms()
    {
        WindowMorphScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        WindowMorphScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        WindowMorphScale.ScaleX = 1.0;
        WindowMorphScale.ScaleY = 1.0;

        WindowMorphTranslate.BeginAnimation(TranslateTransform.XProperty, null);
        WindowMorphTranslate.BeginAnimation(TranslateTransform.YProperty, null);
        WindowMorphTranslate.X = 0.0;
        WindowMorphTranslate.Y = 0.0;
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.CurrentViewModel))
        {
            PlayPageTransitionAnimation();
        }
    }

    private void PlayPageTransitionAnimation()
    {
        var duration = TimeSpan.FromMilliseconds(240);
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };

        var fade = new DoubleAnimation(0.0, 1.0, duration) { EasingFunction = ease };
        var slide = new DoubleAnimation(14.0, 0.0, duration) { EasingFunction = ease };

        PageContentHost.BeginAnimation(OpacityProperty, fade);
        PageSlideTransform.BeginAnimation(System.Windows.Media.TranslateTransform.YProperty, slide);
    }

    private void OnMainWindowPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && _viewModel.Player.IsNowPlayingOpen)
        {
            _viewModel.Player.CloseNowPlayingCommand.Execute(null);
            e.Handled = true;
            return;
        }

        if (e.Key == Key.F && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
        {
            _navigationService.NavigateTo(AppSection.Search);
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Space && !IsInteractiveSpaceTarget(Keyboard.FocusedElement))
        {
            if (_viewModel.Player.TogglePlayPauseCommand.CanExecute(null))
            {
                _viewModel.Player.TogglePlayPauseCommand.Execute(null);
                e.Handled = true;
            }
            return;
        }

        if ((Keyboard.Modifiers & ModifierKeys.Alt) == ModifierKeys.Alt)
        {
            if (e.Key == Key.Left && _viewModel.GoBackCommand.CanExecute(null))
            {
                _viewModel.GoBackCommand.Execute(null);
                e.Handled = true;
            }
            else if (e.Key == Key.Right && _viewModel.GoForwardCommand.CanExecute(null))
            {
                _viewModel.GoForwardCommand.Execute(null);
                e.Handled = true;
            }
        }
    }

    private static bool IsInteractiveSpaceTarget(IInputElement? focused)
    {
        if (focused is TextBoxBase or PasswordBox or ButtonBase or Slider or Selector)
        {
            return true;
        }

        for (var current = focused as DependencyObject; current is not null;)
        {
            if (current is TextBoxBase or PasswordBox or ButtonBase or Slider or Selector)
            {
                return true;
            }

            current = current is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(current)
                : LogicalTreeHelper.GetParent(current);
        }

        return false;
    }

    private static void OnMainWindowDragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop) &&
            e.Data.GetData(DataFormats.FileDrop) is string[] paths &&
            paths.Any(p => System.IO.Directory.Exists(p) || Services.LocalMediaMetadataReader.IsSupportedAudioFile(p)))
        {
            e.Effects = DragDropEffects.Copy;
        }
        else
        {
            e.Effects = DragDropEffects.None;
        }

        e.Handled = true;
    }

    private async void OnMainWindowDrop(object sender, DragEventArgs e)
    {
        try
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop) &&
                e.Data.GetData(DataFormats.FileDrop) is string[] paths &&
                paths.Length > 0)
            {
                await _viewModel.HandleDroppedPathsAsync(paths);
            }
        }
        catch (Exception ex)
        {
            _viewModel.ReportRuntimeError($"拖拽导入本地音频失败：{ex.Message}");
        }
    }
}
