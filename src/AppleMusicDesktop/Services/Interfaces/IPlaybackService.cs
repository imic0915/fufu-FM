using AppleMusicDesktop.Models;

namespace AppleMusicDesktop.Services.Interfaces;

public interface IPlaybackService
{
    PlaybackSnapshot Snapshot { get; }
    event EventHandler<PlaybackSnapshot>? SnapshotChanged;

    Task PlaySongAsync(Song song, IEnumerable<Song>? contextTracks = null, CancellationToken cancellationToken = default);
    Task PlayAlbumAsync(Album album, bool shuffle = false, CancellationToken cancellationToken = default);
    Task PlayPlaylistAsync(Playlist playlist, bool shuffle = false, CancellationToken cancellationToken = default);
    Task TogglePlayPauseAsync(CancellationToken cancellationToken = default);
    Task NextAsync(CancellationToken cancellationToken = default);
    Task PreviousAsync(CancellationToken cancellationToken = default);
    Task SeekAsync(TimeSpan position, CancellationToken cancellationToken = default);
    Task SetVolumeAsync(double volume, CancellationToken cancellationToken = default);
    Task ToggleMuteAsync(CancellationToken cancellationToken = default);
    Task ToggleShuffleAsync(CancellationToken cancellationToken = default);
    Task CycleRepeatModeAsync(CancellationToken cancellationToken = default);
    Task PlayQueueIndexAsync(int index, CancellationToken cancellationToken = default);
    Task RemoveQueueItemAsync(QueueItem item, CancellationToken cancellationToken = default);
    Task StopIfSongActiveAsync(string songId, CancellationToken cancellationToken = default);
}
