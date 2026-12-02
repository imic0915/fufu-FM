using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using AppleMusicDesktop.Models;

namespace AppleMusicDesktop.Controls;

public partial class SongRow : UserControl
{
    public static readonly DependencyProperty SongProperty =
        DependencyProperty.Register(nameof(Song), typeof(Song), typeof(SongRow), new PropertyMetadata(null));

    public static readonly DependencyProperty ShowArtworkProperty =
        DependencyProperty.Register(nameof(ShowArtwork), typeof(bool), typeof(SongRow), new PropertyMetadata(true));

    public static readonly DependencyProperty PlayCommandProperty =
        DependencyProperty.Register(nameof(PlayCommand), typeof(ICommand), typeof(SongRow), new PropertyMetadata(null));

    public static readonly DependencyProperty PlayNextCommandProperty =
        DependencyProperty.Register(nameof(PlayNextCommand), typeof(ICommand), typeof(SongRow), new PropertyMetadata(null));

    public static readonly DependencyProperty PlayLaterCommandProperty =
        DependencyProperty.Register(nameof(PlayLaterCommand), typeof(ICommand), typeof(SongRow), new PropertyMetadata(null));

    public static readonly DependencyProperty OpenAlbumCommandProperty =
        DependencyProperty.Register(nameof(OpenAlbumCommand), typeof(ICommand), typeof(SongRow), new PropertyMetadata(null));

    public static readonly DependencyProperty OpenArtistCommandProperty =
        DependencyProperty.Register(nameof(OpenArtistCommand), typeof(ICommand), typeof(SongRow), new PropertyMetadata(null));

    public static readonly DependencyProperty ToggleLoveCommandProperty =
        DependencyProperty.Register(nameof(ToggleLoveCommand), typeof(ICommand), typeof(SongRow), new PropertyMetadata(null));

    public static readonly DependencyProperty AddToPlaylistCommandProperty =
        DependencyProperty.Register(nameof(AddToPlaylistCommand), typeof(ICommand), typeof(SongRow), new PropertyMetadata(null));

    public static readonly DependencyProperty RemoveFromPlaylistCommandProperty =
        DependencyProperty.Register(nameof(RemoveFromPlaylistCommand), typeof(ICommand), typeof(SongRow), new PropertyMetadata(null));

    public static readonly DependencyProperty ShowRemoveFromPlaylistProperty =
        DependencyProperty.Register(nameof(ShowRemoveFromPlaylist), typeof(bool), typeof(SongRow), new PropertyMetadata(false));

    public static readonly DependencyProperty RemoveFromLibraryCommandProperty =
        DependencyProperty.Register(nameof(RemoveFromLibraryCommand), typeof(ICommand), typeof(SongRow), new PropertyMetadata(null));

    public static readonly DependencyProperty DeleteLocalFileCommandProperty =
        DependencyProperty.Register(nameof(DeleteLocalFileCommand), typeof(ICommand), typeof(SongRow), new PropertyMetadata(null));

    public static readonly DependencyProperty CanReorderInPlaylistProperty =
        DependencyProperty.Register(nameof(CanReorderInPlaylist), typeof(bool), typeof(SongRow), new PropertyMetadata(false));

    public static readonly DependencyProperty MoveUpInPlaylistCommandProperty =
        DependencyProperty.Register(nameof(MoveUpInPlaylistCommand), typeof(ICommand), typeof(SongRow), new PropertyMetadata(null));

    public static readonly DependencyProperty MoveDownInPlaylistCommandProperty =
        DependencyProperty.Register(nameof(MoveDownInPlaylistCommand), typeof(ICommand), typeof(SongRow), new PropertyMetadata(null));

    public Song? Song
    {
        get => (Song?)GetValue(SongProperty);
        set => SetValue(SongProperty, value);
    }

    public bool ShowArtwork
    {
        get => (bool)GetValue(ShowArtworkProperty);
        set => SetValue(ShowArtworkProperty, value);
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

    public ICommand? RemoveFromPlaylistCommand
    {
        get => (ICommand?)GetValue(RemoveFromPlaylistCommandProperty);
        set => SetValue(RemoveFromPlaylistCommandProperty, value);
    }

    public bool ShowRemoveFromPlaylist
    {
        get => (bool)GetValue(ShowRemoveFromPlaylistProperty);
        set => SetValue(ShowRemoveFromPlaylistProperty, value);
    }

    public ICommand? RemoveFromLibraryCommand
    {
        get => (ICommand?)GetValue(RemoveFromLibraryCommandProperty);
        set => SetValue(RemoveFromLibraryCommandProperty, value);
    }

    public ICommand? DeleteLocalFileCommand
    {
        get => (ICommand?)GetValue(DeleteLocalFileCommandProperty);
        set => SetValue(DeleteLocalFileCommandProperty, value);
    }

    public bool CanReorderInPlaylist
    {
        get => (bool)GetValue(CanReorderInPlaylistProperty);
        set => SetValue(CanReorderInPlaylistProperty, value);
    }

    public ICommand? MoveUpInPlaylistCommand
    {
        get => (ICommand?)GetValue(MoveUpInPlaylistCommandProperty);
        set => SetValue(MoveUpInPlaylistCommandProperty, value);
    }

    public ICommand? MoveDownInPlaylistCommand
    {
        get => (ICommand?)GetValue(MoveDownInPlaylistCommandProperty);
        set => SetValue(MoveDownInPlaylistCommandProperty, value);
    }

    public SongRow()
    {
        InitializeComponent();
    }

    private void OnRowDoubleClick(object sender, MouseButtonEventArgs e)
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
