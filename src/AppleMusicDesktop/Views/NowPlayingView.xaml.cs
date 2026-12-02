using System.Windows;
using System.Windows.Controls;
using AppleMusicDesktop.ViewModels;

namespace AppleMusicDesktop.Views;

public partial class NowPlayingView : UserControl
{
    public NowPlayingView()
    {
        InitializeComponent();
    }

    private void OnSelectQueueTab(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm)
        {
            vm.Player.IsNowPlayingLyricsVisible = false;
        }
    }
}
