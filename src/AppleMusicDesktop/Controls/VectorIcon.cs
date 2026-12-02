using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace AppleMusicDesktop.Controls;

/// <summary>
/// Renders a 24x24 StreamGeometry path cleanly inside a Viewbox so thin strokes
/// and asymmetrical glyphs retain exact proportions at any size.
/// </summary>
public sealed class VectorIcon : UserControl
{
    public static readonly DependencyProperty IconDataProperty =
        DependencyProperty.Register(nameof(IconData), typeof(Geometry), typeof(VectorIcon),
            new PropertyMetadata(null, OnVisualPropertyChanged));

    public static readonly DependencyProperty IconSizeProperty =
        DependencyProperty.Register(nameof(IconSize), typeof(double), typeof(VectorIcon),
            new PropertyMetadata(16.0, OnVisualPropertyChanged));

    public static readonly DependencyProperty IsFilledProperty =
        DependencyProperty.Register(nameof(IsFilled), typeof(bool), typeof(VectorIcon),
            new PropertyMetadata(false, OnVisualPropertyChanged));

    public static readonly DependencyProperty StrokeThicknessProperty =
        DependencyProperty.Register(nameof(StrokeThickness), typeof(double), typeof(VectorIcon),
            new PropertyMetadata(1.65, OnVisualPropertyChanged));

    private readonly Viewbox _viewbox;
    private readonly Path _path;

    public Geometry? IconData
    {
        get => (Geometry?)GetValue(IconDataProperty);
        set => SetValue(IconDataProperty, value);
    }

    public double IconSize
    {
        get => (double)GetValue(IconSizeProperty);
        set => SetValue(IconSizeProperty, value);
    }

    public bool IsFilled
    {
        get => (bool)GetValue(IsFilledProperty);
        set => SetValue(IsFilledProperty, value);
    }

    public double StrokeThickness
    {
        get => (double)GetValue(StrokeThicknessProperty);
        set => SetValue(StrokeThicknessProperty, value);
    }

    public VectorIcon()
    {
        IsHitTestVisible = false;
        Focusable = false;

        _path = new Path
        {
            Width = 24,
            Height = 24,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round,
            SnapsToDevicePixels = false
        };

        var canvas = new Canvas { Width = 24, Height = 24 };
        canvas.Children.Add(_path);

        _viewbox = new Viewbox
        {
            Stretch = Stretch.Uniform,
            Child = canvas
        };

        Content = _viewbox;
        SyncVisuals();
    }

    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.Property == ForegroundProperty)
        {
            SyncBrushes();
        }
    }

    private static void OnVisualPropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is VectorIcon icon)
        {
            icon.SyncVisuals();
        }
    }

    private void SyncVisuals()
    {
        _viewbox.Width = IconSize;
        _viewbox.Height = IconSize;
        _path.Data = IconData;
        _path.StrokeThickness = IsFilled ? 0 : StrokeThickness;
        SyncBrushes();
    }

    private void SyncBrushes()
    {
        if (IsFilled)
        {
            _path.Fill = Foreground;
            _path.Stroke = null;
        }
        else
        {
            _path.Fill = null;
            _path.Stroke = Foreground;
        }
    }
}
