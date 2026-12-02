using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Animation;

namespace AppleMusicDesktop.Controls;

public partial class MiniEqualizerControl : UserControl
{
    public static readonly DependencyProperty IsActiveProperty =
        DependencyProperty.Register(nameof(IsActive), typeof(bool), typeof(MiniEqualizerControl),
            new PropertyMetadata(false, OnIsActiveChanged));

    private Storyboard? _storyboard;

    public bool IsActive
    {
        get => (bool)GetValue(IsActiveProperty);
        set => SetValue(IsActiveProperty, value);
    }

    public MiniEqualizerControl()
    {
        InitializeComponent();
        Loaded += (_, _) => UpdateAnimationState();
        Unloaded += (_, _) => _storyboard?.Stop();
    }

    private static void OnIsActiveChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is MiniEqualizerControl eq)
        {
            eq.UpdateAnimationState();
        }
    }

    private void UpdateAnimationState()
    {
        if (!IsLoaded)
        {
            return;
        }

        if (IsActive)
        {
            EnsureStoryboard();
            _storyboard?.Begin(this, true);
        }
        else
        {
            _storyboard?.Stop(this);
            Bar1.Height = 4;
            Bar2.Height = 7;
            Bar3.Height = 5;
        }
    }

    private void EnsureStoryboard()
    {
        if (_storyboard is not null)
        {
            return;
        }

        _storyboard = new Storyboard { RepeatBehavior = RepeatBehavior.Forever };

        var anim1 = new DoubleAnimation(3, 12, TimeSpan.FromMilliseconds(420)) { AutoReverse = true };
        Storyboard.SetTarget(anim1, Bar1);
        Storyboard.SetTargetProperty(anim1, new PropertyPath(HeightProperty));

        var anim2 = new DoubleAnimation(11, 4, TimeSpan.FromMilliseconds(360)) { AutoReverse = true };
        Storyboard.SetTarget(anim2, Bar2);
        Storyboard.SetTargetProperty(anim2, new PropertyPath(HeightProperty));

        var anim3 = new DoubleAnimation(4, 11, TimeSpan.FromMilliseconds(480)) { AutoReverse = true };
        Storyboard.SetTarget(anim3, Bar3);
        Storyboard.SetTargetProperty(anim3, new PropertyPath(HeightProperty));

        _storyboard.Children.Add(anim1);
        _storyboard.Children.Add(anim2);
        _storyboard.Children.Add(anim3);
    }
}
