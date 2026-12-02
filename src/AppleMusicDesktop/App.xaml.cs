using System.Windows;
using AppleMusicDesktop.Configuration;
using AppleMusicDesktop.Services;
using AppleMusicDesktop.Services.Interfaces;
using AppleMusicDesktop.ViewModels;
using AppleMusicDesktop.WindowsIntegration;
using Microsoft.Extensions.DependencyInjection;

namespace AppleMusicDesktop;

public partial class App : Application
{
    public static bool IsUiLoopActive { get; private set; }

    private ServiceProvider? _serviceProvider;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        IsUiLoopActive = true;

        DispatcherUnhandledException += (_, args) =>
        {
            MessageBox.Show(
                $"应用程序发生未处理异常：{args.Exception.Message}",
                "fufu FM",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            args.Handled = true;

            if (MainWindow is null)
            {
                Shutdown(-1);
            }
        };

        try
        {
            var services = new ServiceCollection();
            ConfigureServices(services);
            _serviceProvider = services.BuildServiceProvider();

            var settingsService = _serviceProvider.GetRequiredService<ISettingsService>();
            await settingsService.LoadAsync();

            Controls.ArtworkView.SharedCacheService = _serviceProvider.GetRequiredService<IArtworkCacheService>();
            var smtcService = _serviceProvider.GetRequiredService<ISmtcService>();
            smtcService.SetEnabled(settingsService.Options.EnableSystemMediaControls);

            SessionEnding += (_, _) =>
            {
                if (MainWindow is MainWindow mw)
                {
                    mw.PrepareForSystemShutdown();
                }
            };

            var mainWindow = _serviceProvider.GetRequiredService<MainWindow>();
            MainWindow = mainWindow;
            mainWindow.Show();
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                $"应用启动失败：{ex.Message}",
                "fufu FM",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            Shutdown(-1);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        IsUiLoopActive = false;

        try
        {
            var settingsService = _serviceProvider?.GetService<ISettingsService>();
            if (settingsService is not null)
            {
                Task.Run(() => settingsService.SaveAsync()).Wait(TimeSpan.FromSeconds(2));
            }
        }
        catch
        {
            // Best-effort settings flush during shutdown.
        }

        _serviceProvider?.Dispose();
        base.OnExit(e);
    }

    private static void ConfigureServices(IServiceCollection services)
    {
        // Configuration & Secure Stores
        services.AddHttpClient();
        services.AddSingleton<TokenConfigStore>();

        // Core Services
        services.AddSingleton<ISettingsService, SettingsService>();
        services.AddSingleton<IArtworkCacheService, ArtworkCacheService>();
        services.AddSingleton<INavigationService, NavigationService>();
        services.AddSingleton<IQueueService, QueueService>();
        services.AddSingleton<ILocalAudioEngine, WinRtLocalAudioEngine>();
        services.AddSingleton<IPlaybackService, PlaybackService>();
        services.AddSingleton<ILyricsService, LyricsService>();
        services.AddSingleton<ILocalLibraryService, LocalLibraryService>();
        services.AddSingleton<PreviewCatalogDataService>();
        services.AddSingleton<ICatalogDataService, HybridCatalogDataService>();

        // Windows Desktop Integration (SMTC & Notification-Area System Tray)
        services.AddSingleton<ISmtcService, SmtcService>();
        services.AddSingleton<ISystemTrayService, SystemTrayService>();

        // YouTube Music WebView2 IFrame Bridge, Google OAuth + API Key & Web API Services
        services.AddSingleton<IYouTubeBridgeService, YouTubeBridgeService>();
        services.AddSingleton<IYouTubeAuthService, YouTubeAuthService>();
        services.AddSingleton<IYouTubeApiService, YouTubeApiService>();

        // ViewModels
        services.AddSingleton<PlayerViewModel>();
        services.AddSingleton<LyricsViewModel>();
        services.AddSingleton<MainViewModel>();

        services.AddTransient<HomeViewModel>();
        services.AddTransient<BrowseViewModel>();
        services.AddTransient<SearchViewModel>();
        services.AddTransient<LibraryViewModel>();
        services.AddTransient<AlbumViewModel>();
        services.AddTransient<ArtistViewModel>();
        services.AddTransient<PlaylistViewModel>();
        services.AddTransient<SettingsViewModel>();

        // Main Window
        services.AddSingleton<MainWindow>();
    }
}
