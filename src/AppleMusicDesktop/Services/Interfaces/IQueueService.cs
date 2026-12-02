using System.Collections.ObjectModel;
using AppleMusicDesktop.Models;

namespace AppleMusicDesktop.Services.Interfaces;

public interface IQueueService
{
    ObservableCollection<QueueItem> Items { get; }
    int CurrentIndex { get; }
    QueueItem? CurrentItem { get; }

    event EventHandler? QueueChanged;

    void SetQueue(IEnumerable<Song> songs, int startIndex = 0);
    void PlayNext(Song song);
    void PlayLater(Song song);
    void RemoveAt(int index);
    void MoveItem(int oldIndex, int newIndex);
    void ClearUpcoming();
    void ApplyShuffleMode(ShuffleMode mode);
    void ClearCurrentSelection();
    QueueItem? MoveToNext(RepeatMode repeatMode);
    QueueItem? MoveToPrevious(RepeatMode repeatMode);
    QueueItem? MoveToIndex(int index);
}
