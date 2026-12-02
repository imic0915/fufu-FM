using AppleMusicDesktop.Configuration;
using AppleMusicDesktop.Models;

namespace AppleMusicDesktop.Services.Interfaces;

public interface ISettingsService
{
    AppOptions Options { get; }
    event EventHandler<AppThemeMode>? ThemeChanged;

    Task LoadAsync(CancellationToken cancellationToken = default);
    Task SaveAsync(CancellationToken cancellationToken = default);
    Task SetThemeAsync(AppThemeMode theme, CancellationToken cancellationToken = default);
    void ApplyTheme(AppThemeMode theme);
}
