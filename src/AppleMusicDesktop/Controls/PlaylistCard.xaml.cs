using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using AppleMusicDesktop.Models;

namespace AppleMusicDesktop.Controls;

public partial class PlaylistCard : UserControl
{
    public static readonly DependencyProperty PlaylistProperty =
        DependencyProperty.Register(nameof(Playlist), typeof(Playlist), typeof(PlaylistCard), new PropertyMetadata(null));

    public static readonly DependencyProperty OpenCommandProperty =
        DependencyProperty.Register(nameof(OpenCommand), typeof(ICommand), typeof(PlaylistCard), new PropertyMetadata(null));

    public static readonly DependencyProperty PlayCommandProperty =
        DependencyProperty.Register(nameof(PlayCommand), typeof(ICommand), typeof(PlaylistCard), new PropertyMetadata(null));

    public static readonly DependencyProperty DeleteCommandProperty =
        DependencyProperty.Register(nameof(DeleteCommand), typeof(ICommand), typeof(PlaylistCard), new PropertyMetadata(null));

    public static readonly DependencyProperty PinCommandProperty =
        DependencyProperty.Register(nameof(PinCommand), typeof(ICommand), typeof(PlaylistCard), new PropertyMetadata(null));

    public Playlist? Playlist
    {
        get => (Playlist?)GetValue(PlaylistProperty);
        set => SetValue(PlaylistProperty, value);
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

    public ICommand? DeleteCommand
    {
        get => (ICommand?)GetValue(DeleteCommandProperty);
        set => SetValue(DeleteCommandProperty, value);
    }

    public ICommand? PinCommand
    {
        get => (ICommand?)GetValue(PinCommandProperty);
        set => SetValue(PinCommandProperty, value);
    }

    public PlaylistCard()
    {
        InitializeComponent();
    }

    private void OnCardClick(object sender, MouseButtonEventArgs e)
    {
        if (Playlist is not null && OpenCommand?.CanExecute(Playlist) == true)
        {
            OpenCommand.Execute(Playlist);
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
