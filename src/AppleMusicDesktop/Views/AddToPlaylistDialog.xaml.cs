using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using AppleMusicDesktop.Models;

namespace AppleMusicDesktop.Views;

public partial class AddToPlaylistDialog : Window
{
    public string? SelectedPlaylistId { get; private set; }
    public string? NewPlaylistName { get; private set; }

    public AddToPlaylistDialog(Song song, IReadOnlyList<Playlist> editablePlaylists)
    {
        InitializeComponent();

        SongSummaryText.Text = string.IsNullOrWhiteSpace(song.ArtistName)
            ? song.Title
            : $"{song.Title} · {song.ArtistName}";

        PlaylistsItemsControl.ItemsSource = editablePlaylists;
        EmptyPlaylistsHint.Visibility = editablePlaylists.Count == 0
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void OnPlaylistItemClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string playlistId } && !string.IsNullOrWhiteSpace(playlistId))
        {
            SelectedPlaylistId = playlistId;
            DialogResult = true;
            Close();
        }
    }

    private void OnCreateAndAddClick(object sender, RoutedEventArgs e) => TryCommitNewPlaylist();

    private void OnNewNameKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            TryCommitNewPlaylist();
        }
    }

    private void TryCommitNewPlaylist()
    {
        var name = NewPlaylistNameBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            NewPlaylistNameBox.Focus();
            return;
        }

        NewPlaylistName = name;
        DialogResult = true;
        Close();
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }

    private void OnWindowKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            DialogResult = false;
            Close();
        }
    }
}
