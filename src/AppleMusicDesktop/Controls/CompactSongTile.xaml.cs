using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using AppleMusicDesktop.Models;

namespace AppleMusicDesktop.Controls;

public partial class CompactSongTile : UserControl
{
    public static readonly DependencyProperty SongProperty =
        DependencyProperty.Register(nameof(Song), typeof(Song), typeof(CompactSongTile), new PropertyMetadata(null));

    public static readonly DependencyProperty PlayCommandProperty =
        DependencyProperty.Register(nameof(PlayCommand), typeof(ICommand), typeof(CompactSongTile), new PropertyMetadata(null));

    public static readonly DependencyProperty PlayNextCommandProperty =
        DependencyProperty.Register(nameof(PlayNextCommand), typeof(ICommand), typeof(CompactSongTile), new PropertyMetadata(null));

    public static readonly DependencyProperty PlayLaterCommandProperty =
        DependencyProperty.Register(nameof(PlayLaterCommand), typeof(ICommand), typeof(CompactSongTile), new PropertyMetadata(null));

    public static readonly DependencyProperty OpenAlbumCommandProperty =
        DependencyProperty.Register(nameof(OpenAlbumCommand), typeof(ICommand), typeof(CompactSongTile), new PropertyMetadata(null));

    public static readonly DependencyProperty OpenArtistCommandProperty =
        DependencyProperty.Register(nameof(OpenArtistCommand), typeof(ICommand), typeof(CompactSongTile), new PropertyMetadata(null));

    public static readonly DependencyProperty ToggleLoveCommandProperty =
        DependencyProperty.Register(nameof(ToggleLoveCommand), typeof(ICommand), typeof(CompactSongTile), new PropertyMetadata(null));

    public static readonly DependencyProperty AddToPlaylistCommandProperty =
        DependencyProperty.Register(nameof(AddToPlaylistCommand), typeof(ICommand), typeof(CompactSongTile), new PropertyMetadata(null));

    public Song? Song
    {
        get => (Song?)GetValue(SongProperty);
        set => SetValue(SongProperty, value);
    }

    public ICommand? PlayCommand
    {
        get => (ICommand?)GetValue(PlayCommandProperty);
        set => SetValue(PlayCommandProperty, value);
    }

    public ICommand? PlayNextCommand
    {
        get => (ICommand?)GetValue(PlayNextCommandProperty);
        set => SetValue(PlayNextCommandProperty, value);
    }

    public ICommand? PlayLaterCommand
    {
        get => (ICommand?)GetValue(PlayLaterCommandProperty);
        set => SetValue(PlayLaterCommandProperty, value);
    }

    public ICommand? OpenAlbumCommand
    {
        get => (ICommand?)GetValue(OpenAlbumCommandProperty);
        set => SetValue(OpenAlbumCommandProperty, value);
    }

    public ICommand? OpenArtistCommand
    {
        get => (ICommand?)GetValue(OpenArtistCommandProperty);
        set => SetValue(OpenArtistCommandProperty, value);
    }

    public ICommand? ToggleLoveCommand
    {
        get => (ICommand?)GetValue(ToggleLoveCommandProperty);
        set => SetValue(ToggleLoveCommandProperty, value);
    }

    public ICommand? AddToPlaylistCommand
    {
        get => (ICommand?)GetValue(AddToPlaylistCommandProperty);
        set => SetValue(AddToPlaylistCommandProperty, value);
    }

    public CompactSongTile()
    {
        InitializeComponent();
    }

    private void OnTileDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (Song is not null && PlayCommand?.CanExecute(Song) == true)
        {
            PlayCommand.Execute(Song);
        }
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
