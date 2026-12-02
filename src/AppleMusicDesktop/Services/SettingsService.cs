using System.IO;
using System.Text.Json;
using System.Windows;
using AppleMusicDesktop.Configuration;
using AppleMusicDesktop.Helpers;
using AppleMusicDesktop.Models;
using AppleMusicDesktop.Services.Interfaces;
using AppleMusicDesktop.WindowsIntegration;

namespace AppleMusicDesktop.Services;

public sealed class SettingsService : ISettingsService, IDisposable
{
    private readonly string _settingsPath;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool _disposed;

    public AppOptions Options { get; private set; } = new();
    public event EventHandler<AppThemeMode>? ThemeChanged;

    public SettingsService(string? baseDirectory = null)
    {
        var root = baseDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "AppleMusicDesktop");
        Directory.CreateDirectory(root);
        _settingsPath = Path.Combine(root, "settings.json");
    }

    public async Task LoadAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (File.Exists(_settingsPath))
            {
                try
                {
                    var json = await File.ReadAllTextAsync(_settingsPath, cancellationToken).ConfigureAwait(false);
                    var loaded = JsonSerializer.Deserialize<AppOptions>(json);
                    if (loaded is not null)
                    {
                        Options = loaded;
                    }
                }
                catch
                {
                    Options = new AppOptions();
                }
            }
        }
        finally
        {
            _gate.Release();
        }

        if (Application.Current is not null)
        {
            UiDispatcherHelper.Run(() => ApplyTheme(Options.Theme));
        }
    }

    public async Task SaveAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        var tempPath = _settingsPath + ".tmp";
        try
        {
            var json = JsonSerializer.Serialize(Options, new JsonSerializerOptions { WriteIndented = true });
            await File.WriteAllTextAsync(tempPath, json, cancellationToken).ConfigureAwait(false);
            File.Move(tempPath, _settingsPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                try { File.Delete(tempPath); } catch { }
            }

            _gate.Release();
        }
    }

    public async Task SetThemeAsync(AppThemeMode theme, CancellationToken cancellationToken = default)
    {
        Options.Theme = theme;
        ApplyTheme(theme);
        await SaveAsync(cancellationToken).ConfigureAwait(false);
    }

    public void ApplyTheme(AppThemeMode theme)
    {
        var app = Application.Current;
        if (app is null || !app.Dispatcher.CheckAccess())
        {
            return;
        }

        var targetUri = theme == AppThemeMode.Dark
            ? new Uri("pack://application:,,,/AppleMusicDesktop;component/Resources/Themes/Dark.xaml", UriKind.Absolute)
            : new Uri("pack://application:,,,/AppleMusicDesktop;component/Resources/Themes/Light.xaml", UriKind.Absolute);

        var merged = app.Resources.MergedDictionaries;
        var existingTheme = merged.FirstOrDefault(d =>
            d.Source is not null &&
            (d.Source.OriginalString.Contains("Themes/Dark.xaml", StringComparison.OrdinalIgnoreCase) ||
             d.Source.OriginalString.Contains("Themes/Light.xaml", StringComparison.OrdinalIgnoreCase)));

        var newDict = new ResourceDictionary { Source = targetUri };
        if (existingTheme is not null)
        {
            var idx = merged.IndexOf(existingTheme);
            merged[idx] = newDict;
        }
        else
        {
            merged.Insert(0, newDict);
        }

        if (app.MainWindow is not null)
        {
            WindowChromeHelper.SetImmersiveDarkMode(app.MainWindow, theme == AppThemeMode.Dark);
        }

        ThemeChanged?.Invoke(this, theme);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _gate.Dispose();
    }
}
