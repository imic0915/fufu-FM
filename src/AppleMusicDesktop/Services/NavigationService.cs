using AppleMusicDesktop.Models;
using AppleMusicDesktop.Services.Interfaces;

namespace AppleMusicDesktop.Services;

public sealed class NavigationService : INavigationService
{
    private readonly Stack<NavigationRequest> _backStack = new();
    private readonly Stack<NavigationRequest> _forwardStack = new();

    public NavigationRequest Current { get; private set; } = new(AppSection.ListenNow);
    public bool CanGoBack => _backStack.Count > 0;
    public bool CanGoForward => _forwardStack.Count > 0;

    public event EventHandler<NavigationRequest>? Navigated;

    public void NavigateTo(AppSection section, string? targetId = null, object? parameter = null)
    {
        var next = new NavigationRequest(section, targetId, parameter);
        if (section == AppSection.Search && Current.Section == AppSection.Search)
        {
            if (parameter is null)
            {
                return;
            }

            Current = next;
            Navigated?.Invoke(this, Current);
            return;
        }

        if (Equals(Current, next))
        {
            return;
        }

        _backStack.Push(Current);
        _forwardStack.Clear();
        Current = next;
        Navigated?.Invoke(this, Current);
    }

    public void GoBack()
    {
        if (!CanGoBack)
        {
            return;
        }

        _forwardStack.Push(Current);
        Current = _backStack.Pop();
        Navigated?.Invoke(this, Current);
    }

    public void GoForward()
    {
        if (!CanGoForward)
        {
            return;
        }

        _backStack.Push(Current);
        Current = _forwardStack.Pop();
        Navigated?.Invoke(this, Current);
    }
}
