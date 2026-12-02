using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace AppleMusicDesktop.Controls;

public partial class InteractiveProgressBar : UserControl
{
    public static readonly DependencyProperty ValueProperty =
        DependencyProperty.Register(nameof(Value), typeof(double), typeof(InteractiveProgressBar),
            new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnProgressChanged));

    public static readonly DependencyProperty MaximumProperty =
        DependencyProperty.Register(nameof(Maximum), typeof(double), typeof(InteractiveProgressBar),
            new PropertyMetadata(100.0, OnProgressChanged));

    public static readonly DependencyProperty TrackHeightProperty =
        DependencyProperty.Register(nameof(TrackHeight), typeof(double), typeof(InteractiveProgressBar),
            new PropertyMetadata(3.5));

    public static readonly DependencyProperty ActiveBrushProperty =
        DependencyProperty.Register(nameof(ActiveBrush), typeof(Brush), typeof(InteractiveProgressBar),
            new PropertyMetadata(null));

    public static readonly DependencyProperty CommitCommandProperty =
        DependencyProperty.Register(nameof(CommitCommand), typeof(ICommand), typeof(InteractiveProgressBar),
            new PropertyMetadata(null));

    private bool _isDragging;

    public event EventHandler<double>? ValueCommitted;

    public double Value
    {
        get => (double)GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    public double Maximum
    {
        get => (double)GetValue(MaximumProperty);
        set => SetValue(MaximumProperty, value);
    }

    public double TrackHeight
    {
        get => (double)GetValue(TrackHeightProperty);
        set => SetValue(TrackHeightProperty, value);
    }

    public Brush? ActiveBrush
    {
        get => (Brush?)GetValue(ActiveBrushProperty);
        set => SetValue(ActiveBrushProperty, value);
    }

    public ICommand? CommitCommand
    {
        get => (ICommand?)GetValue(CommitCommandProperty);
        set => SetValue(CommitCommandProperty, value);
    }

    public InteractiveProgressBar()
    {
        InitializeComponent();
        SizeChanged += (_, _) => UpdateVisuals();
        TrackHost.SizeChanged += (_, _) => UpdateVisuals();
        IsEnabledChanged += (_, _) =>
        {
            if (!IsEnabled && _isDragging)
            {
                _isDragging = false;
                ReleaseMouseCapture();
                ThumbDot.Opacity = 0;
            }
        };
        LostMouseCapture += (_, _) =>
        {
            if (_isDragging)
            {
                _isDragging = false;
                ThumbDot.Opacity = 0;
            }
        };
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible)
            {
                UpdateVisuals();
            }
        };
        Loaded += (_, _) =>
        {
            if (ActiveBrush is null)
            {
                SetResourceReference(ActiveBrushProperty, "AccentRedBrush");
            }
            UpdateVisuals();
        };
    }

    private static void OnProgressChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is InteractiveProgressBar bar && !bar._isDragging)
        {
            bar.UpdateVisuals();
        }
    }

    private void OnMouseEnterBar(object sender, MouseEventArgs e)
    {
        ThumbDot.Opacity = 1;
    }

    private void OnMouseLeaveBar(object sender, MouseEventArgs e)
    {
        if (!_isDragging)
        {
            ThumbDot.Opacity = 0;
        }
    }

    private void OnPointerDown(object sender, MouseButtonEventArgs e)
    {
        if (!IsEnabled || Maximum <= 0)
        {
            return;
        }

        _isDragging = true;
        ThumbDot.Opacity = 1;
        CaptureMouse();
        UpdateValueFromPoint(e.GetPosition(TrackHost).X, commit: false);
    }

    private void OnPointerMove(object sender, MouseEventArgs e)
    {
        if (!_isDragging)
        {
            return;
        }

        UpdateValueFromPoint(e.GetPosition(TrackHost).X, commit: false);
    }

    private void OnPointerUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isDragging)
        {
            return;
        }

        _isDragging = false;
        ReleaseMouseCapture();
        if (!IsMouseOver)
        {
            ThumbDot.Opacity = 0;
        }

        UpdateValueFromPoint(e.GetPosition(TrackHost).X, commit: true);
    }

    private void UpdateValueFromPoint(double x, bool commit)
    {
        var width = TrackHost.ActualWidth;
        if (width <= 0 || Maximum <= 0)
        {
            return;
        }

        var ratio = Math.Clamp(x / width, 0.0, 1.0);
        var nextValue = ratio * Maximum;
        // Use SetCurrentValue so Mode=OneWay ViewModel bindings stay intact after seeking.
        SetCurrentValue(ValueProperty, nextValue);
        UpdateVisuals();

        if (commit)
        {
            ValueCommitted?.Invoke(this, nextValue);
            if (CommitCommand?.CanExecute(nextValue) == true)
            {
                CommitCommand.Execute(nextValue);
            }
        }
    }

    private void UpdateVisuals()
    {
        var width = TrackHost.ActualWidth;
        if (width <= 0 || Maximum <= 0)
        {
            FillBar.Width = 0;
            ThumbTransform.X = 0;
            return;
        }

        var ratio = Math.Clamp(Value / Maximum, 0.0, 1.0);
        var fillWidth = width * ratio;
        FillBar.Width = fillWidth;
        ThumbTransform.X = Math.Clamp(fillWidth - 5, 0, Math.Max(0, width - 10));
    }
}
