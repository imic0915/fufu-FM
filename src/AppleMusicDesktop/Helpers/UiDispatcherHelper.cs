using System.Windows;
using System.Windows.Threading;

namespace AppleMusicDesktop.Helpers;

/// <summary>
/// Safely marshals UI updates onto the active WPF Dispatcher when available and alive,
/// falling back to direct execution in headless/test contexts where no active Dispatcher pump exists.
/// </summary>
public static class UiDispatcherHelper
{
    public static bool CanUseDispatcher(Dispatcher? dispatcher) =>
        App.IsUiLoopActive &&
        dispatcher is not null &&
        dispatcher.Thread.IsAlive &&
        !dispatcher.HasShutdownStarted &&
        !dispatcher.HasShutdownFinished;

    public static void Run(Action action)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is not null && (dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished))
        {
            return;
        }

        if (CanUseDispatcher(dispatcher) && !dispatcher!.CheckAccess())
        {
            dispatcher.Invoke(action);
        }
        else
        {
            action();
        }
    }

    public static void RunAsync(Func<Task> asyncAction, Action<Exception>? onError = null)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is not null && (dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished))
        {
            return;
        }

        async Task ExecuteGuardedAsync()
        {
            try
            {
                await asyncAction().ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                onError?.Invoke(ex);
                System.Diagnostics.Debug.WriteLine($"[UiDispatcherHelper] Async dispatch error: {ex}");
            }
        }

        if (CanUseDispatcher(dispatcher) && !dispatcher!.CheckAccess())
        {
            _ = dispatcher.InvokeAsync(ExecuteGuardedAsync);
        }
        else
        {
            _ = ExecuteGuardedAsync();
        }
    }
}
