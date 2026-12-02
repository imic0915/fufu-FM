using AppleMusicDesktop.Models;

namespace AppleMusicDesktop.Services.Interfaces;

public sealed record NavigationRequest(AppSection Section, string? TargetId = null, object? Parameter = null);

public interface INavigationService
{
    NavigationRequest Current { get; }
    bool CanGoBack { get; }
    bool CanGoForward { get; }

    event EventHandler<NavigationRequest>? Navigated;

    void NavigateTo(AppSection section, string? targetId = null, object? parameter = null);
    void GoBack();
    void GoForward();
}
