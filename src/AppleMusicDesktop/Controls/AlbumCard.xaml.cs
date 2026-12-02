using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using AppleMusicDesktop.Models;

namespace AppleMusicDesktop.Controls;

public partial class AlbumCard : UserControl
{
    public static readonly DependencyProperty AlbumProperty =
        DependencyProperty.Register(nameof(Album), typeof(Album), typeof(AlbumCard), new PropertyMetadata(null));

    public static readonly DependencyProperty OpenCommandProperty =
        DependencyProperty.Register(nameof(OpenCommand), typeof(ICommand), typeof(AlbumCard), new PropertyMetadata(null));

    public static readonly DependencyProperty PlayCommandProperty =
        DependencyProperty.Register(nameof(PlayCommand), typeof(ICommand), typeof(AlbumCard), new PropertyMetadata(null));

    public static readonly DependencyProperty PinCommandProperty =
        DependencyProperty.Register(nameof(PinCommand), typeof(ICommand), typeof(AlbumCard), new PropertyMetadata(null));

    public Album? Album
    {
        get => (Album?)GetValue(AlbumProperty);
        set => SetValue(AlbumProperty, value);
    }

    public ICommand? OpenCommand
    {
        get => (ICommand?)GetValue(OpenCommandProperty);
        set => SetValue(OpenCommandProperty, value);
    }

    public ICommand? PlayCommand
    {
        get => (ICommand?)GetValue(PlayCommandProperty);
        set => SetValue(PlayCommandProperty, value);
    }

    public ICommand? PinCommand
    {
        get => (ICommand?)GetValue(PinCommandProperty);
        set => SetValue(PinCommandProperty, value);
    }

    public AlbumCard()
    {
        InitializeComponent();
    }

    private void OnCardClick(object sender, MouseButtonEventArgs e)
    {
        if (Album is not null && OpenCommand?.CanExecute(Album) == true)
        {
            OpenCommand.Execute(Album);
        }
    }

    private void OnOverlayButtonClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
    }

    private void OnMoreClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (ContextMenu is not null)
        {
            ContextMenu.PlacementTarget = this;
            ContextMenu.IsOpen = true;
        }
    }
}
