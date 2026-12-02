using CommunityToolkit.Mvvm.ComponentModel;

namespace AppleMusicDesktop.Models;

/// <summary>
/// Represents an item inside the active or upcoming playback queue.
/// </summary>
public sealed partial class QueueItem : ObservableObject
{
    public string Uid { get; init; } = Guid.NewGuid().ToString("N");
    public required Song Song { get; init; }

    [ObservableProperty]
    private bool _isCurrent;
}
