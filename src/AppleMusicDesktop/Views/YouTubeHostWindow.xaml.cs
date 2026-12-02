using System.ComponentModel;
using System.Windows;

namespace AppleMusicDesktop.Views;

/// <summary>
/// Non-layered off-screen tool window hosting WebView2 at >= 200x200 viewport dimensions
/// so YouTube IFrame API runs without WPF AllowsTransparency HWND throttling or viewport blocks.
/// </summary>
public partial class YouTubeHostWindow : Window
{
    private bool _allowClose;

    public YouTubeHostWindow()
    {
        InitializeComponent();
    }

    public void AllowClose() => _allowClose = true;

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_allowClose && !Dispatcher.HasShutdownStarted)
        {
            e.Cancel = true;
            Hide();
            return;
        }

        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        WebViewHost?.Dispose();
        base.OnClosed(e);
    }
}
