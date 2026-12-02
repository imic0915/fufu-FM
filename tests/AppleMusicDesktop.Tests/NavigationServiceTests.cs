using AppleMusicDesktop.Models;
using AppleMusicDesktop.Services;

namespace AppleMusicDesktop.Tests;

public sealed class NavigationServiceTests
{
    [Fact]
    public void NavigateAndHistoryStack_ShouldWorkAsExpected()
    {
        var nav = new NavigationService();
        Assert.Equal(AppSection.ListenNow, nav.Current.Section);
        Assert.False(nav.CanGoBack);
        Assert.False(nav.CanGoForward);

        nav.NavigateTo(AppSection.Browse);
        nav.NavigateTo(AppSection.AlbumDetail, "alb_1");

        Assert.Equal(AppSection.AlbumDetail, nav.Current.Section);
        Assert.Equal("alb_1", nav.Current.TargetId);
        Assert.True(nav.CanGoBack);
        Assert.False(nav.CanGoForward);

        nav.GoBack();
        Assert.Equal(AppSection.Browse, nav.Current.Section);
        Assert.True(nav.CanGoForward);

        nav.GoForward();
        Assert.Equal(AppSection.AlbumDetail, nav.Current.Section);

        nav.GoBack();
        nav.NavigateTo(AppSection.Search, parameter: "Clara");
        Assert.False(nav.CanGoForward);
        Assert.Equal(AppSection.Search, nav.Current.Section);
    }
}
