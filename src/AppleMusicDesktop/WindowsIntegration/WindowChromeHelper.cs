using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;

namespace AppleMusicDesktop.WindowsIntegration;

/// <summary>
/// Integrates custom WPF WindowChrome with Windows 11 DWM rounded corners,
/// immersive dark mode attribute, monitor-aware maximize bounds, and Snap Layouts (HTMAXBUTTON).
/// </summary>
public static class WindowChromeHelper
{
    public static readonly DependencyProperty IsSnapHoverProperty =
        DependencyProperty.RegisterAttached(
            "IsSnapHover",
            typeof(bool),
            typeof(WindowChromeHelper),
            new PropertyMetadata(false));

    public static bool GetIsSnapHover(DependencyObject obj) => (bool)obj.GetValue(IsSnapHoverProperty);
    public static void SetIsSnapHover(DependencyObject obj, bool value) => obj.SetValue(IsSnapHoverProperty, value);

    public static readonly DependencyProperty IsSnapPressedProperty =
        DependencyProperty.RegisterAttached(
            "IsSnapPressed",
            typeof(bool),
            typeof(WindowChromeHelper),
            new PropertyMetadata(false));

    public static bool GetIsSnapPressed(DependencyObject obj) => (bool)obj.GetValue(IsSnapPressedProperty);
    public static void SetIsSnapPressed(DependencyObject obj, bool value) => obj.SetValue(IsSnapPressedProperty, value);

    private const int WmCancelMode = 0x001F;
    private const int WmGetMinMaxInfo = 0x0024;
    private const int WmNcDestroy = 0x0082;
    private const int WmNcHitTest = 0x0084;
    private const int WmNcMouseMove = 0x00A0;
    private const int WmNcLButtonDown = 0x00A1;
    private const int WmNcLButtonUp = 0x00A2;
    private const int WmNcLButtonDblClk = 0x00A3;
    private const int WmMouseMove = 0x0200;
    private const int WmLButtonUp = 0x0202;
    private const int WmCaptureChanged = 0x0215;
    private const int WmNcMouseLeave = 0x02A2;

    private const int HitTestMaxButton = 9;
    private const uint MonitorDefaultToNearest = 2;
    private const uint TmeLeave = 0x00000002;
    private const uint TmeNonClient = 0x00000010;
    private static readonly UIntPtr SnapSubclassId = new(0xF0F0);

    private const uint DwmwaUseImmersiveDarkMode = 20;
    private const uint DwmwaWindowCornerPreference = 33;
    private const uint DwmwcpDoNotRound = 1;
    private const uint DwmwcpRound = 2;

    private delegate IntPtr SubclassProc(
        IntPtr hWnd,
        uint uMsg,
        IntPtr wParam,
        IntPtr lParam,
        UIntPtr uIdSubclass,
        IntPtr dwRefData);

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MINMAXINFO
    {
        public POINT ptReserved;
        public POINT ptMaxSize;
        public POINT ptMaxPosition;
        public POINT ptMinTrackSize;
        public POINT ptMaxTrackSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TRACKMOUSEEVENT
    {
        public uint cbSize;
        public uint dwFlags;
        public IntPtr hwndTrack;
        public uint dwHoverTime;
    }

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, uint attr, ref uint attrValue, uint attrSize);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

    [DllImport("user32.dll")]
    private static extern bool TrackMouseEvent(ref TRACKMOUSEEVENT lpEventTrack);

    [DllImport("user32.dll")]
    private static extern IntPtr SetCapture(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool ReleaseCapture();

    [DllImport("user32.dll")]
    private static extern bool ClientToScreen(IntPtr hWnd, ref POINT lpPoint);

    [DllImport("comctl32.dll")]
    private static extern bool SetWindowSubclass(IntPtr hWnd, SubclassProc pfnSubclass, UIntPtr uIdSubclass, IntPtr dwRefData);

    [DllImport("comctl32.dll")]
    private static extern bool RemoveWindowSubclass(IntPtr hWnd, SubclassProc pfnSubclass, UIntPtr uIdSubclass);

    [DllImport("comctl32.dll")]
    private static extern IntPtr DefSubclassProc(IntPtr hWnd, uint uMsg, IntPtr wParam, IntPtr lParam);

    private sealed class WindowChromeAttachment
    {
        private readonly Window _window;
        private readonly Func<FrameworkElement?> _maximizeButtonProvider;
        private readonly SubclassProc _subclassProc;
        private IntPtr _hwnd;
        private HwndSource? _hwndSource;
        private HwndSourceHook? _sourceHook;
        private bool _isTrackingNcLeave;
        private bool _isCapturePressed;
        private bool _detached;

        public WindowChromeAttachment(Window window, Func<FrameworkElement?> maximizeButtonProvider)
        {
            _window = window;
            _maximizeButtonProvider = maximizeButtonProvider;
            _subclassProc = SubclassWndProc;
        }

        public void OnSourceInitialized()
        {
            if (_detached)
            {
                return;
            }

            _hwnd = new WindowInteropHelper(_window).Handle;
            if (_hwnd == IntPtr.Zero)
            {
                return;
            }

            _hwndSource = HwndSource.FromHwnd(_hwnd);
            if (_hwndSource is not null)
            {
                _sourceHook = HookWndProc;
                _hwndSource.AddHook(_sourceHook);
            }

            _ = SetWindowSubclass(_hwnd, _subclassProc, SnapSubclassId, IntPtr.Zero);
        }

        public void Detach()
        {
            if (_detached)
            {
                return;
            }

            _detached = true;
            if (_hwndSource is not null && _sourceHook is not null)
            {
                _hwndSource.RemoveHook(_sourceHook);
                _sourceHook = null;
                _hwndSource = null;
            }

            if (_hwnd != IntPtr.Zero)
            {
                _ = RemoveWindowSubclass(_hwnd, _subclassProc, SnapSubclassId);
                _hwnd = IntPtr.Zero;
            }
        }

        private IntPtr HookWndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WmGetMinMaxInfo)
            {
                ApplyMonitorWorkAreaBounds(hwnd, lParam);
                handled = false;
            }

            return IntPtr.Zero;
        }

        private IntPtr SubclassWndProc(
            IntPtr hwnd,
            uint uMsg,
            IntPtr wParam,
            IntPtr lParam,
            UIntPtr uIdSubclass,
            IntPtr dwRefData)
        {
            switch ((int)uMsg)
            {
                case WmNcDestroy:
                    var res = DefSubclassProc(hwnd, uMsg, wParam, lParam);
                    Detach();
                    return res;

                case WmNcHitTest:
                {
                    var screenPt = ScreenPointFromLParam(lParam);
                    if (TryHitTestMaximizeButton(_window, _maximizeButtonProvider(), screenPt))
                    {
                        return (IntPtr)HitTestMaxButton;
                    }

                    break;
                }

                case WmNcMouseMove:
                {
                    var maxBtn = _maximizeButtonProvider();
                    if (wParam.ToInt32() == HitTestMaxButton)
                    {
                        if (!_isTrackingNcLeave)
                        {
                            var tme = new TRACKMOUSEEVENT
                            {
                                cbSize = (uint)Marshal.SizeOf<TRACKMOUSEEVENT>(),
                                dwFlags = TmeLeave | TmeNonClient,
                                hwndTrack = hwnd,
                                dwHoverTime = 0
                            };
                            _isTrackingNcLeave = TrackMouseEvent(ref tme);
                        }

                        UpdateSnapState(maxBtn, hover: true, pressed: null);
                    }
                    else
                    {
                        _isTrackingNcLeave = false;
                        UpdateSnapState(maxBtn, hover: false, pressed: _isCapturePressed ? null : false);
                    }

                    break;
                }

                case WmNcMouseLeave:
                    _isTrackingNcLeave = false;
                    if (!_isCapturePressed)
                    {
                        UpdateSnapState(_maximizeButtonProvider(), hover: false, pressed: false);
                    }

                    break;

                case WmNcLButtonDown:
                case WmNcLButtonDblClk:
                    if (wParam.ToInt32() == HitTestMaxButton)
                    {
                        var maxBtn = _maximizeButtonProvider();
                        _isCapturePressed = true;
                        UpdateSnapState(maxBtn, hover: true, pressed: true);
                        _ = SetCapture(hwnd);
                        return IntPtr.Zero;
                    }

                    break;

                case WmMouseMove:
                {
                    var maxBtn = _maximizeButtonProvider();
                    if (_isCapturePressed)
                    {
                        var screenPt = ClientLParamToScreenPoint(hwnd, lParam);
                        var over = TryHitTestMaximizeButton(_window, maxBtn, screenPt);
                        UpdateSnapState(maxBtn, hover: over, pressed: over);
                        return IntPtr.Zero;
                    }

                    if (maxBtn is not null && GetIsSnapHover(maxBtn))
                    {
                        UpdateSnapState(maxBtn, hover: false, pressed: false);
                    }

                    break;
                }

                case WmLButtonUp:
                    if (_isCapturePressed)
                    {
                        var maxBtn = _maximizeButtonProvider();
                        var screenPt = ClientLParamToScreenPoint(hwnd, lParam);
                        var over = TryHitTestMaximizeButton(_window, maxBtn, screenPt);
                        _isCapturePressed = false;
                        _ = ReleaseCapture();
                        UpdateSnapState(maxBtn, hover: over, pressed: false);

                        if (over && maxBtn is not null)
                        {
                            maxBtn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, maxBtn));
                        }

                        return IntPtr.Zero;
                    }

                    break;

                case WmNcLButtonUp:
                    if (wParam.ToInt32() == HitTestMaxButton && _isCapturePressed)
                    {
                        var maxBtn = _maximizeButtonProvider();
                        _isCapturePressed = false;
                        UpdateSnapState(maxBtn, hover: true, pressed: false);
                        maxBtn?.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, maxBtn));
                        return IntPtr.Zero;
                    }

                    if (_isCapturePressed)
                    {
                        _isCapturePressed = false;
                        UpdateSnapState(_maximizeButtonProvider(), hover: false, pressed: false);
                    }

                    break;

                case WmCaptureChanged:
                case WmCancelMode:
                    if (_isCapturePressed)
                    {
                        _isCapturePressed = false;
                        UpdateSnapState(_maximizeButtonProvider(), hover: false, pressed: false);
                    }

                    break;
            }

            return DefSubclassProc(hwnd, uMsg, wParam, lParam);
        }
    }

    public static void Attach(Window window, Func<FrameworkElement?> maximizeButtonProvider, bool isDarkTheme)
    {
        var attachment = new WindowChromeAttachment(window, maximizeButtonProvider);

        window.SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero)
            {
                return;
            }

            SetCornerPreference(hwnd, window.AllowsTransparency ? DwmwcpDoNotRound : DwmwcpRound);
            SetImmersiveDarkMode(window, isDarkTheme);
            attachment.OnSourceInitialized();
        };

        window.Closed += (_, _) => attachment.Detach();
    }

    public static void SetImmersiveDarkMode(Window window, bool isDark)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero)
        {
            return;
        }

        uint darkFlag = isDark ? 1u : 0u;
        _ = DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkMode, ref darkFlag, sizeof(uint));
    }

    private static void SetCornerPreference(IntPtr hwnd, uint preference)
    {
        _ = DwmSetWindowAttribute(hwnd, DwmwaWindowCornerPreference, ref preference, sizeof(uint));
    }

    private static void UpdateSnapState(FrameworkElement? button, bool? hover, bool? pressed)
    {
        if (button is null)
        {
            return;
        }

        if (hover.HasValue && GetIsSnapHover(button) != hover.Value)
        {
            SetIsSnapHover(button, hover.Value);
        }

        if (pressed.HasValue && GetIsSnapPressed(button) != pressed.Value)
        {
            SetIsSnapPressed(button, pressed.Value);
        }
    }

    private static Point ScreenPointFromLParam(IntPtr lParam)
    {
        var raw = lParam.ToInt64();
        var x = unchecked((short)(raw & 0xFFFF));
        var y = unchecked((short)((raw >> 16) & 0xFFFF));
        return new Point(x, y);
    }

    private static Point ClientLParamToScreenPoint(IntPtr hwnd, IntPtr lParam)
    {
        var raw = lParam.ToInt64();
        var pt = new POINT
        {
            X = unchecked((short)(raw & 0xFFFF)),
            Y = unchecked((short)((raw >> 16) & 0xFFFF))
        };
        _ = ClientToScreen(hwnd, ref pt);
        return new Point(pt.X, pt.Y);
    }

    private static bool TryHitTestMaximizeButton(Window window, FrameworkElement? maxButton, Point screenPt)
    {
        if (maxButton is null || !maxButton.IsVisible || !maxButton.IsEnabled ||
            PresentationSource.FromVisual(maxButton) is null ||
            PresentationSource.FromVisual(window) is null)
        {
            return false;
        }

        try
        {
            var localPt = maxButton.PointFromScreen(screenPt);
            if (localPt.X < 0 || localPt.Y < 0 ||
                localPt.X > maxButton.ActualWidth || localPt.Y > maxButton.ActualHeight)
            {
                return false;
            }

            var winPt = window.PointFromScreen(screenPt);
            var hit = window.InputHitTest(winPt) as DependencyObject;
            return hit is not null && IsVisualDescendantOrSelf(hit, maxButton);
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    private static bool IsVisualDescendantOrSelf(DependencyObject node, DependencyObject ancestor)
    {
        var current = node;
        while (current is not null)
        {
            if (ReferenceEquals(current, ancestor))
            {
                return true;
            }

            current = current is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(current)
                : LogicalTreeHelper.GetParent(current);
        }

        return false;
    }

    private static void ApplyMonitorWorkAreaBounds(IntPtr hwnd, IntPtr lParam)
    {
        var monitor = MonitorFromWindow(hwnd, MonitorDefaultToNearest);
        if (monitor == IntPtr.Zero)
        {
            return;
        }

        var monitorInfo = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (!GetMonitorInfo(monitor, ref monitorInfo))
        {
            return;
        }

        var mmi = Marshal.PtrToStructure<MINMAXINFO>(lParam);
        var work = monitorInfo.rcWork;
        var mon = monitorInfo.rcMonitor;

        mmi.ptMaxPosition.X = Math.Abs(work.Left - mon.Left);
        mmi.ptMaxPosition.Y = Math.Abs(work.Top - mon.Top);
        mmi.ptMaxSize.X = Math.Abs(work.Right - work.Left);
        mmi.ptMaxSize.Y = Math.Abs(work.Bottom - work.Top);

        Marshal.StructureToPtr(mmi, lParam, true);
    }
}
