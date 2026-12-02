using AppleMusicDesktop.Models;
using AppleMusicDesktop.Services;

namespace AppleMusicDesktop.Tests;

public sealed class QueueServiceTests
{
    private static Song MakeSong(string id) => new()
    {
        Id = id,
        Title = $"Track {id}",
        ArtistName = "Artist",
        AlbumTitle = "Album",
        Duration = TimeSpan.FromMinutes(3)
    };

    [Fact]
    public void SetQueue_PlayNext_PlayLater_Move_And_ClearUpcoming_ShouldMaintainCurrentIndex()
    {
        var queue = new QueueService();
        queue.SetQueue([MakeSong("1"), MakeSong("2"), MakeSong("3")], startIndex: 0);

        Assert.Equal(3, queue.Items.Count);
        Assert.Equal("1", queue.CurrentItem?.Song.Id);

        queue.PlayNext(MakeSong("next"));
        Assert.Equal("next", queue.Items[1].Song.Id);

        queue.PlayLater(MakeSong("later"));
        Assert.Equal("later", queue.Items[^1].Song.Id);

        queue.MoveItem(4, 1);
        Assert.Equal("later", queue.Items[1].Song.Id);
        Assert.Equal(0, queue.CurrentIndex);

        queue.ClearUpcoming();
        Assert.Single(queue.Items);
        Assert.Equal("1", queue.CurrentItem?.Song.Id);
    }

    [Fact]
    public void MoveToNext_ShouldRespectRepeatModes()
    {
        var queue = new QueueService();
        queue.SetQueue([MakeSong("1"), MakeSong("2")], startIndex: 1);

        Assert.Null(queue.MoveToNext(RepeatMode.Off));
        Assert.Equal("2", queue.MoveToNext(RepeatMode.One)?.Song.Id);
        Assert.Equal("1", queue.MoveToNext(RepeatMode.All)?.Song.Id);
    }
}
