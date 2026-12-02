using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AppleMusicDesktop.Helpers;
using AppleMusicDesktop.Models;
using AppleMusicDesktop.Services.Interfaces;

namespace AppleMusicDesktop.WindowsIntegration;

/// <summary>
/// Pure Win32 Shell_NotifyIconW + HwndSource system tray service paired with a theme-aware WPF ContextMenu,
/// avoiding System.Windows.Forms dependencies while supporting background tray playback on Windows 10/11.
/// </summary>
public sealed class SystemTrayService : ISystemTrayService
{
    private const uint TrayIconUid = 0x4655;
    private const uint WmTrayCallback = 0x8101;
    private const int WmLButtonUp = 0x0202;
    private const int WmLButtonDblClk = 0x0203;
    private const int WmRButtonUp = 0x0205;

    private const uint NimAdd = 0x00000000;
    private const uint NimModify = 0x00000001;
    private const uint NimDelete = 0x00000002;
    private const uint NifMessage = 0x00000001;
    private const uint NifIcon = 0x00000002;
    private const uint NifTip = 0x00000004;

    private readonly object _sync = new();
    private HwndSource? _messageWindow;
    private IntPtr _trayIconHandle;
    private uint _taskbarCreatedMsg;
    private string _currentTooltip = "fufu FM";
    private string _trackSummaryMenuText = "fufu FM · 待机中";
    private string _playPauseMenuText = "播放 / 暂停";
    private ContextMenu? _contextMenu;
    private bool _iconAdded;
    private bool _disposed;

    public bool IsInitialized { get; private set; }

    public event EventHandler? RestoreRequested;
    public event EventHandler? PlayPauseRequested;
    public event EventHandler? NextRequested;
    public event EventHandler? PreviousRequested;
    public event EventHandler? ExitRequested;

    public void Initialize()
    {
        if (_disposed || IsInitialized || Application.Current is null)
        {
            return;
        }

        UiDispatcherHelper.Run(() =>
        {
            if (_disposed || IsInitialized)
            {
                return;
            }

            var hwndParams = new HwndSourceParameters("FufuFMTraySink")
            {
                Width = 0,
                Height = 0,
                WindowStyle = 0
            };

            _messageWindow = new HwndSource(hwndParams);
            _messageWindow.AddHook(WndProc);
            _taskbarCreatedMsg = RegisterWindowMessageW("TaskbarCreated");
            _trayIconHandle = CreateAppTrayIconHandle();

            AddOrUpdateNotifyIcon(isModify: false);
            IsInitialized = _iconAdded;
        });
    }

    public void UpdatePlaybackState(PlaybackSnapshot snapshot)
    {
        var (tooltip, summary, playPauseLabel) = BuildTrayLabels(snapshot);
        lock (_sync)
        {
            _currentTooltip = tooltip;
            _trackSummaryMenuText = summary;
            _playPauseMenuText = playPauseLabel;
        }

        if (!_iconAdded || _disposed || _messageWindow is null)
        {
            return;
        }

        UiDispatcherHelper.Run(() =>
        {
            if (!_disposed && _iconAdded)
            {
                AddOrUpdateNotifyIcon(isModify: true);
            }
        });
    }

    internal static (string Tooltip, string MenuSummary, string PlayPauseLabel) BuildTrayLabels(PlaybackSnapshot snapshot)
    {
        if (snapshot.CurrentSong is not { } song)
        {
            return ("fufu FM · 准备就绪", "当前无播放曲目", "播放 / 暂停");
        }

        var stateLabel = snapshot.Status switch
        {
            PlaybackStatus.Playing => "正在播放",
            PlaybackStatus.Buffering => "正在缓冲",
            PlaybackStatus.Paused => "已暂停",
            PlaybackStatus.Error => "播放出错",
            _ => "已停止"
        };

        var playPauseLabel = snapshot.Status == PlaybackStatus.Playing ? "暂停播放" : "继续播放";
        var fullSummary = string.IsNullOrWhiteSpace(song.ArtistName)
            ? song.Title
            : $"{song.Title} - {song.ArtistName}";

        var rawTooltip = $"{stateLabel}：{fullSummary}";
        var boundedTooltip = rawTooltip.Length > 124 ? rawTooltip[..121] + "..." : rawTooltip;
        var boundedMenuSummary = fullSummary.Length > 42 ? fullSummary[..39] + "..." : fullSummary;
        return (boundedTooltip, boundedMenuSummary, playPauseLabel);
    }

    private void AddOrUpdateNotifyIcon(bool isModify)
    {
        if (_messageWindow is null || _messageWindow.Handle == IntPtr.Zero)
        {
            return;
        }

        var data = new NOTIFYICONDATAW
        {
            cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATAW>(),
            hWnd = _messageWindow.Handle,
            uID = TrayIconUid,
            uFlags = NifMessage | NifIcon | NifTip,
            uCallbackMessage = WmTrayCallback,
            hIcon = _trayIconHandle,
            szTip = _currentTooltip
        };

        if (isModify)
        {
            Shell_NotifyIconW(NimModify, ref data);
        }
        else
        {
            _iconAdded = Shell_NotifyIconW(NimAdd, ref data);
        }
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (_taskbarCreatedMsg != 0 && (uint)msg == _taskbarCreatedMsg)
        {
            AddOrUpdateNotifyIcon(isModify: false);
            handled = true;
            return IntPtr.Zero;
        }

        if (msg == WmTrayCallback)
        {
            var mouseMsg = (int)(lParam.ToInt64() & 0xFFFF);
            if (mouseMsg is WmLButtonUp or WmLButtonDblClk)
            {
                RestoreRequested?.Invoke(this, EventArgs.Empty);
                handled = true;
            }
            else if (mouseMsg == WmRButtonUp)
            {
                ShowContextMenu();
                handled = true;
            }
        }

        return IntPtr.Zero;
    }

    private void ShowContextMenu()
    {
        if (_disposed || _messageWindow is null)
        {
            return;
        }

        string summary;
        string playPause;
        lock (_sync)
        {
            summary = _trackSummaryMenuText;
            playPause = _playPauseMenuText;
        }

        _contextMenu ??= new ContextMenu();
        _contextMenu.Items.Clear();

        var headerItem = new MenuItem
        {
            Header = summary,
            IsEnabled = false
        };
        _contextMenu.Items.Add(headerItem);
        _contextMenu.Items.Add(new Separator());

        var showItem = new MenuItem { Header = "显示 fufu FM 主窗口" };
        showItem.Click += (_, _) => RestoreRequested?.Invoke(this, EventArgs.Empty);
        _contextMenu.Items.Add(showItem);
        _contextMenu.Items.Add(new Separator());

        var playPauseItem = new MenuItem { Header = playPause };
        playPauseItem.Click += (_, _) => PlayPauseRequested?.Invoke(this, EventArgs.Empty);
        _contextMenu.Items.Add(playPauseItem);

        var prevItem = new MenuItem { Header = "上一首" };
        prevItem.Click += (_, _) => PreviousRequested?.Invoke(this, EventArgs.Empty);
        _contextMenu.Items.Add(prevItem);

        var nextItem = new MenuItem { Header = "下一首" };
        nextItem.Click += (_, _) => NextRequested?.Invoke(this, EventArgs.Empty);
        _contextMenu.Items.Add(nextItem);

        _contextMenu.Items.Add(new Separator());

        var exitItem = new MenuItem { Header = "退出 fufu FM" };
        exitItem.Click += (_, _) => ExitRequested?.Invoke(this, EventArgs.Empty);
        _contextMenu.Items.Add(exitItem);

        SetForegroundWindow(_messageWindow.Handle);
        _contextMenu.Placement = PlacementMode.MousePoint;
        _contextMenu.IsOpen = true;
    }

    private static IntPtr CreateAppTrayIconHandle()
    {
        const int size = 32;
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            var bgBrush = new SolidColorBrush(Color.FromRgb(250, 36, 60));
            bgBrush.Freeze();
            dc.DrawRoundedRectangle(bgBrush, null, new Rect(1, 1, size - 2, size - 2), 8, 8);

            var notePen = new Pen(Brushes.White, 2.4) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            notePen.Freeze();
            dc.DrawEllipse(Brushes.White, null, new Point(12, 22), 3.4, 2.7);
            dc.DrawEllipse(Brushes.White, null, new Point(21.5, 20), 3.4, 2.7);
            dc.DrawLine(notePen, new Point(14.8, 21.5), new Point(14.8, 10));
            dc.DrawLine(notePen, new Point(24.2, 19.5), new Point(24.2, 8.2));
            dc.DrawLine(notePen, new Point(14.8, 10), new Point(24.2, 8.2));
        }

        var rtb = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(visual);
        var pixels = new byte[size * size * 4];
        rtb.CopyPixels(pixels, size * 4, 0);

        var colorBitmap = CreateBitmap(size, size, 1, 32, pixels);
        var maskBitmap = CreateBitmap(size, size, 1, 1, new byte[size * size / 8]);
        if (colorBitmap == IntPtr.Zero || maskBitmap == IntPtr.Zero)
        {
            if (colorBitmap != IntPtr.Zero) DeleteObject(colorBitmap);
            if (maskBitmap != IntPtr.Zero) DeleteObject(maskBitmap);
            return IntPtr.Zero;
        }

        try
        {
            var iconInfo = new ICONINFO
            {
                fIcon = true,
                hbmMask = maskBitmap,
                hbmColor = colorBitmap
            };
            return CreateIconIndirect(ref iconInfo);
        }
        finally
        {
            DeleteObject(colorBitmap);
            DeleteObject(maskBitmap);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        UiDispatcherHelper.Run(() =>
        {
            if (_contextMenu is not null)
            {
                _contextMenu.IsOpen = false;
                _contextMenu = null;
            }

            if (_iconAdded && _messageWindow is { Handle: var hwnd } && hwnd != IntPtr.Zero)
            {
                var data = new NOTIFYICONDATAW
                {
                    cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATAW>(),
                    hWnd = hwnd,
                    uID = TrayIconUid
                };
                Shell_NotifyIconW(NimDelete, ref data);
                _iconAdded = false;
            }

            if (_trayIconHandle != IntPtr.Zero)
            {
                DestroyIcon(_trayIconHandle);
                _trayIconHandle = IntPtr.Zero;
            }

            if (_messageWindow is not null)
            {
                _messageWindow.RemoveHook(WndProc);
                _messageWindow.Dispose();
                _messageWindow = null;
            }
        });
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATAW
    {
        public uint cbSize;
        public IntPtr hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szTip;
        public uint dwState;
        public uint dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string szInfo;
        public uint uTimeoutOrVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string szInfoTitle;
        public uint dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ICONINFO
    {
        [MarshalAs(UnmanagedType.Bool)]
        public bool fIcon;
        public int xHotspot;
        public int yHotspot;
        public IntPtr hbmMask;
        public IntPtr hbmColor;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Shell_NotifyIconW(uint dwMessage, ref NOTIFYICONDATAW lpData);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint RegisterWindowMessageW(string lpString);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr CreateIconIndirect(ref ICONINFO piconinfo);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern IntPtr CreateBitmap(int nWidth, int nHeight, uint nPlanes, uint nBitCount, byte[] lpBits);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(IntPtr hObject);
}
