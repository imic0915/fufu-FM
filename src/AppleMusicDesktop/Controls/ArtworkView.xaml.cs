using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AppleMusicDesktop.Services.Interfaces;

namespace AppleMusicDesktop.Controls;

public partial class ArtworkView : UserControl
{
    private const int MaxMemoryBitmapEntries = 180;
    private static readonly object CacheLock = new();
    private static readonly Dictionary<string, LinkedListNode<(string Key, ImageSource Image)>> MemoryBitmapMap = new(StringComparer.Ordinal);
    private static readonly LinkedList<(string Key, ImageSource Image)> MemoryBitmapLru = new();

    internal static IArtworkCacheService? SharedCacheService { get; set; }

    public static readonly DependencyProperty ImageUrlProperty =
        DependencyProperty.Register(nameof(ImageUrl), typeof(string), typeof(ArtworkView),
            new PropertyMetadata(string.Empty, OnImageSourceChanged));

    public static readonly DependencyProperty AccentHexProperty =
        DependencyProperty.Register(nameof(AccentHex), typeof(string), typeof(ArtworkView), new PropertyMetadata("#FA243C"));

    public static readonly DependencyProperty CornerRadiusProperty =
        DependencyProperty.Register(nameof(CornerRadius), typeof(CornerRadius), typeof(ArtworkView), new PropertyMetadata(new CornerRadius(8)));

    public static readonly DependencyProperty GlyphSizeProperty =
        DependencyProperty.Register(nameof(GlyphSize), typeof(double), typeof(ArtworkView), new PropertyMetadata(28.0));

    public static readonly DependencyProperty DecodeWidthProperty =
        DependencyProperty.Register(nameof(DecodeWidth), typeof(int), typeof(ArtworkView), new PropertyMetadata(0));

    private CancellationTokenSource? _loadCts;
    private string _activeUrl = string.Empty;

    public string ImageUrl
    {
        get => (string)GetValue(ImageUrlProperty);
        set => SetValue(ImageUrlProperty, value);
    }

    public string AccentHex
    {
        get => (string)GetValue(AccentHexProperty);
        set => SetValue(AccentHexProperty, value);
    }

    public CornerRadius CornerRadius
    {
        get => (CornerRadius)GetValue(CornerRadiusProperty);
        set => SetValue(CornerRadiusProperty, value);
    }

    public double GlyphSize
    {
        get => (double)GetValue(GlyphSizeProperty);
        set => SetValue(GlyphSizeProperty, value);
    }

    public int DecodeWidth
    {
        get => (int)GetValue(DecodeWidthProperty);
        set => SetValue(DecodeWidthProperty, value);
    }

    public ArtworkView()
    {
        InitializeComponent();
        Unloaded += (_, _) => CancelPendingLoad();
    }

    private static void OnImageSourceChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is ArtworkView view)
        {
            view.LoadArtwork(e.NewValue as string);
        }
    }

    private void CancelPendingLoad()
    {
        _loadCts?.Cancel();
        _loadCts?.Dispose();
        _loadCts = null;
    }

    private void SetDisplayedImage(ImageSource? source)
    {
        ArtworkImage.Source = source;
        ArtworkImage.Visibility = source is not null ? Visibility.Visible : Visibility.Collapsed;
        PlaceholderLayer.Visibility = source is null ? Visibility.Visible : Visibility.Collapsed;
    }

    private int ResolveDecodeWidth()
    {
        if (DecodeWidth > 0)
        {
            return Math.Clamp(DecodeWidth, 64, 512);
        }

        var nominal = Math.Max(ActualWidth, Width);
        if (double.IsNaN(nominal) || nominal <= 0)
        {
            return 220;
        }

        return Math.Clamp((int)Math.Ceiling(nominal * 1.5), 80, 380);
    }

    private void LoadArtwork(string? rawUrl)
    {
        CancelPendingLoad();
        var url = rawUrl?.Trim() ?? string.Empty;
        _activeUrl = url;

        if (string.IsNullOrWhiteSpace(url))
        {
            SetDisplayedImage(null);
            return;
        }

        var targetWidth = ResolveDecodeWidth();
        var memKey = $"{url}|{targetWidth}";
        if (TryGetCachedBitmap(memKey, out var cached))
        {
            SetDisplayedImage(cached);
            return;
        }

        SetDisplayedImage(null);

        var cts = new CancellationTokenSource();
        _loadCts = cts;
        var token = cts.Token;
        _ = LoadArtworkAsync(url, targetWidth, memKey, token);
    }

    private async Task LoadArtworkAsync(string url, int targetWidth, string memKey, CancellationToken token)
    {
        try
        {
            string? localPath = null;
            if (File.Exists(url))
            {
                localPath = url;
            }
            else if (Uri.TryCreate(url, UriKind.Absolute, out var parsed) && parsed.IsFile && File.Exists(parsed.LocalPath))
            {
                localPath = parsed.LocalPath;
            }
            else if (SharedCacheService is not null)
            {
                localPath = await SharedCacheService.GetOrFetchArtworkFileAsync(url, token);
            }

            if (token.IsCancellationRequested || !string.Equals(_activeUrl, url, StringComparison.Ordinal))
            {
                return;
            }

            ImageSource? decoded = null;
            if (!string.IsNullOrWhiteSpace(localPath) && File.Exists(localPath))
            {
                decoded = await Task.Run(() => DecodeFrozenFileBitmap(localPath, targetWidth), token);
            }
            else if (SharedCacheService is null && Uri.TryCreate(url, UriKind.Absolute, out var remoteUri))
            {
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.UriSource = remoteUri;
                bmp.DecodePixelWidth = targetWidth;
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
                bmp.EndInit();
                decoded = bmp;
            }

            if (decoded is null || token.IsCancellationRequested || !string.Equals(_activeUrl, url, StringComparison.Ordinal))
            {
                return;
            }

            if (decoded.CanFreeze && !decoded.IsFrozen)
            {
                decoded.Freeze();
            }

            if (decoded.IsFrozen)
            {
                PutCachedBitmap(memKey, decoded);
            }

            SetDisplayedImage(decoded);
        }
        catch (OperationCanceledException)
        {
        }
        catch
        {
            if (!token.IsCancellationRequested && string.Equals(_activeUrl, url, StringComparison.Ordinal))
            {
                SetDisplayedImage(null);
            }
        }
    }

    private static BitmapImage? DecodeFrozenFileBitmap(string filePath, int decodePixelWidth)
    {
        try
        {
            using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            bitmap.DecodePixelWidth = decodePixelWidth;
            bitmap.StreamSource = fs;
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        }
        catch
        {
            return null;
        }
    }

    private static bool TryGetCachedBitmap(string key, out ImageSource? image)
    {
        lock (CacheLock)
        {
            if (MemoryBitmapMap.TryGetValue(key, out var node))
            {
                MemoryBitmapLru.Remove(node);
                MemoryBitmapLru.AddFirst(node);
                image = node.Value.Image;
                return true;
            }
        }

        image = null;
        return false;
    }

    private static void PutCachedBitmap(string key, ImageSource image)
    {
        lock (CacheLock)
        {
            if (MemoryBitmapMap.TryGetValue(key, out var existing))
            {
                MemoryBitmapLru.Remove(existing);
                MemoryBitmapMap.Remove(key);
            }

            var node = new LinkedListNode<(string Key, ImageSource Image)>((key, image));
            MemoryBitmapLru.AddFirst(node);
            MemoryBitmapMap[key] = node;

            while (MemoryBitmapLru.Count > MaxMemoryBitmapEntries && MemoryBitmapLru.Last is { } tail)
            {
                MemoryBitmapLru.RemoveLast();
                MemoryBitmapMap.Remove(tail.Value.Key);
            }
        }
    }
}
