using System.Collections.ObjectModel;
using AppleMusicDesktop.Models;
using AppleMusicDesktop.Services.Interfaces;

namespace AppleMusicDesktop.Services;

public sealed class QueueService : IQueueService
{
    private readonly List<QueueItem> _originalOrder = [];

    public ObservableCollection<QueueItem> Items { get; } = new();
    public int CurrentIndex { get; private set; } = -1;
    public QueueItem? CurrentItem => CurrentIndex >= 0 && CurrentIndex < Items.Count ? Items[CurrentIndex] : null;

    public event EventHandler? QueueChanged;

    public void SetQueue(IEnumerable<Song> songs, int startIndex = 0)
    {
        Items.Clear();
        _originalOrder.Clear();
        foreach (var song in songs)
        {
            var item = new QueueItem { Song = song };
            Items.Add(item);
            _originalOrder.Add(item);
        }

        if (Items.Count == 0)
        {
            CurrentIndex = -1;
        }
        else
        {
            CurrentIndex = Math.Clamp(startIndex, 0, Items.Count - 1);
            Items[CurrentIndex].IsCurrent = true;
        }

        QueueChanged?.Invoke(this, EventArgs.Empty);
    }

    public void PlayNext(Song song)
    {
        var newItem = new QueueItem { Song = song };
        var current = CurrentItem;
        var insertIndex = CurrentIndex >= 0 ? CurrentIndex + 1 : 0;
        Items.Insert(insertIndex, newItem);

        var origIdx = current is not null ? _originalOrder.IndexOf(current) : -1;
        if (origIdx >= 0)
        {
            _originalOrder.Insert(origIdx + 1, newItem);
        }
        else
        {
            _originalOrder.Insert(Math.Min(insertIndex, _originalOrder.Count), newItem);
        }

        if (CurrentIndex < 0)
        {
            CurrentIndex = 0;
            Items[0].IsCurrent = true;
        }

        QueueChanged?.Invoke(this, EventArgs.Empty);
    }

    public void PlayLater(Song song)
    {
        var newItem = new QueueItem { Song = song };
        Items.Add(newItem);
        _originalOrder.Add(newItem);
        if (CurrentIndex < 0)
        {
            CurrentIndex = 0;
            Items[0].IsCurrent = true;
        }

        QueueChanged?.Invoke(this, EventArgs.Empty);
    }

    public void RemoveAt(int index)
    {
        if (index < 0 || index >= Items.Count)
        {
            return;
        }

        var removingCurrent = index == CurrentIndex;
        var removedItem = Items[index];
        removedItem.IsCurrent = false;
        Items.RemoveAt(index);
        _originalOrder.Remove(removedItem);

        if (Items.Count == 0)
        {
            CurrentIndex = -1;
        }
        else if (index < CurrentIndex)
        {
            CurrentIndex--;
        }
        else if (removingCurrent)
        {
            CurrentIndex = Math.Clamp(index, 0, Items.Count - 1);
            Items[CurrentIndex].IsCurrent = true;
        }

        QueueChanged?.Invoke(this, EventArgs.Empty);
    }

    public void MoveItem(int oldIndex, int newIndex)
    {
        if (oldIndex < 0 || oldIndex >= Items.Count || newIndex < 0 || newIndex >= Items.Count || oldIndex == newIndex)
        {
            return;
        }

        Items.Move(oldIndex, newIndex);
        for (var i = 0; i < Items.Count; i++)
        {
            if (Items[i].IsCurrent)
            {
                CurrentIndex = i;
                break;
            }
        }

        QueueChanged?.Invoke(this, EventArgs.Empty);
    }

    public void ClearUpcoming()
    {
        if (CurrentIndex < 0)
        {
            Items.Clear();
            _originalOrder.Clear();
            QueueChanged?.Invoke(this, EventArgs.Empty);
            return;
        }

        for (var i = Items.Count - 1; i > CurrentIndex; i--)
        {
            var removed = Items[i];
            Items.RemoveAt(i);
            _originalOrder.Remove(removed);
        }

        QueueChanged?.Invoke(this, EventArgs.Empty);
    }

    public void ApplyShuffleMode(ShuffleMode mode)
    {
        if (Items.Count <= 1)
        {
            return;
        }

        var current = CurrentItem;
        if (mode == ShuffleMode.Songs)
        {
            var rest = Items.Where(item => !ReferenceEquals(item, current)).ToList();
            for (var i = rest.Count - 1; i > 0; i--)
            {
                var swapIndex = Random.Shared.Next(i + 1);
                (rest[i], rest[swapIndex]) = (rest[swapIndex], rest[i]);
            }

            Items.Clear();
            if (current is not null)
            {
                Items.Add(current);
                current.IsCurrent = true;
            }

            foreach (var item in rest)
            {
                item.IsCurrent = false;
                Items.Add(item);
            }

            CurrentIndex = current is not null ? 0 : -1;
        }
        else
        {
            if (_originalOrder.Count == 0)
            {
                return;
            }

            var activeItems = _originalOrder.Where(item => Items.Contains(item)).ToList();
            foreach (var extra in Items)
            {
                if (!activeItems.Contains(extra))
                {
                    activeItems.Add(extra);
                }
            }

            Items.Clear();
            CurrentIndex = -1;
            for (var i = 0; i < activeItems.Count; i++)
            {
                var item = activeItems[i];
                var isCurrent = ReferenceEquals(item, current);
                item.IsCurrent = isCurrent;
                if (isCurrent)
                {
                    CurrentIndex = i;
                }

                Items.Add(item);
            }
        }

        QueueChanged?.Invoke(this, EventArgs.Empty);
    }

    public void ClearCurrentSelection()
    {
        foreach (var item in Items)
        {
            item.IsCurrent = false;
        }

        CurrentIndex = -1;
        QueueChanged?.Invoke(this, EventArgs.Empty);
    }

    public QueueItem? MoveToNext(RepeatMode repeatMode)
    {
        if (Items.Count == 0)
        {
            return null;
        }

        if (repeatMode == RepeatMode.One && CurrentIndex >= 0)
        {
            return CurrentItem;
        }

        var nextIndex = CurrentIndex + 1;
        if (nextIndex >= Items.Count)
        {
            if (repeatMode == RepeatMode.All)
            {
                nextIndex = 0;
            }
            else
            {
                return null;
            }
        }

        return MoveToIndex(nextIndex);
    }

    public QueueItem? MoveToPrevious(RepeatMode repeatMode)
    {
        if (Items.Count == 0)
        {
            return null;
        }

        var prevIndex = CurrentIndex - 1;
        if (prevIndex < 0)
        {
            prevIndex = repeatMode == RepeatMode.All ? Items.Count - 1 : 0;
        }

        return MoveToIndex(prevIndex);
    }

    public QueueItem? MoveToIndex(int index)
    {
        if (index < 0 || index >= Items.Count)
        {
            return null;
        }

        if (CurrentIndex >= 0 && CurrentIndex < Items.Count)
        {
            Items[CurrentIndex].IsCurrent = false;
        }

        CurrentIndex = index;
        Items[CurrentIndex].IsCurrent = true;
        QueueChanged?.Invoke(this, EventArgs.Empty);
        return Items[CurrentIndex];
    }
}
