using System.Windows.Controls;
using AppleMusicDesktop.ViewModels;

namespace AppleMusicDesktop.Views;

public partial class LibraryView : UserControl
{
    public LibraryView()
    {
        InitializeComponent();
    }

    private void OnScrollViewerScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (e.VerticalChange <= 0 || e.ViewportHeight <= 0 || e.ExtentHeight <= 0)
        {
            return;
        }

        if (e.VerticalOffset + e.ViewportHeight >= e.ExtentHeight - 180 &&
            DataContext is LibraryViewModel { HasMoreDisplayedSongs: true } vm &&
            vm.LoadMoreDisplayedSongsCommand.CanExecute(null))
        {
            vm.LoadMoreDisplayedSongsCommand.Execute(null);
        }
    }
}
