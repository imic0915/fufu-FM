using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace AppleMusicDesktop.Helpers;

/// <summary>
/// Reusable attached properties for smooth macOS-style layout, capsule-morph sidebar collapse,
/// drawer, and overlay transitions.
/// </summary>
public static class AnimationHelper
{
    public static readonly DependencyProperty AnimatedColumnWidthProperty =
        DependencyProperty.RegisterAttached(
            "AnimatedColumnWidth",
            typeof(double),
            typeof(AnimationHelper),
            new PropertyMetadata(216.0, OnAnimatedColumnWidthChanged));

    public static double GetAnimatedColumnWidth(DependencyObject obj) => (double)obj.GetValue(AnimatedColumnWidthProperty);
    public static void SetAnimatedColumnWidth(DependencyObject obj, double value) => obj.SetValue(AnimatedColumnWidthProperty, value);

    public static readonly DependencyProperty CollapseFadeProperty =
        DependencyProperty.RegisterAttached(
            "CollapseFade",
            typeof(bool),
            typeof(AnimationHelper),
            new PropertyMetadata(false, OnCollapseFadeChanged));

    public static bool GetCollapseFade(DependencyObject obj) => (bool)obj.GetValue(CollapseFadeProperty);
    public static void SetCollapseFade(DependencyObject obj, bool value) => obj.SetValue(CollapseFadeProperty, value);

    public static readonly DependencyProperty CollapseMaxHeightProperty =
        DependencyProperty.RegisterAttached(
            "CollapseMaxHeight",
            typeof(double),
            typeof(AnimationHelper),
            new PropertyMetadata(double.PositiveInfinity));

    public static double GetCollapseMaxHeight(DependencyObject obj) => (double)obj.GetValue(CollapseMaxHeightProperty);
    public static void SetCollapseMaxHeight(DependencyObject obj, double value) => obj.SetValue(CollapseMaxHeightProperty, value);

    public static readonly DependencyProperty IsCollapsedHeightProperty =
        DependencyProperty.RegisterAttached(
            "IsCollapsedHeight",
            typeof(bool),
            typeof(AnimationHelper),
            new PropertyMetadata(false, OnIsCollapsedHeightChanged));

    public static bool GetIsCollapsedHeight(DependencyObject obj) => (bool)obj.GetValue(IsCollapsedHeightProperty);
    public static void SetIsCollapsedHeight(DependencyObject obj, bool value) => obj.SetValue(IsCollapsedHeightProperty, value);

    public static readonly DependencyProperty SidebarCardMorphProperty =
        DependencyProperty.RegisterAttached(
            "SidebarCardMorph",
            typeof(bool),
            typeof(AnimationHelper),
            new PropertyMetadata(false, OnSidebarCardMorphChanged));

    public static bool GetSidebarCardMorph(DependencyObject obj) => (bool)obj.GetValue(SidebarCardMorphProperty);
    public static void SetSidebarCardMorph(DependencyObject obj, bool value) => obj.SetValue(SidebarCardMorphProperty, value);

    public static readonly DependencyProperty IsVisibleAnimatedProperty =
        DependencyProperty.RegisterAttached(
            "IsVisibleAnimated",
            typeof(bool),
            typeof(AnimationHelper),
            new PropertyMetadata(false, OnIsVisibleAnimatedChanged));

    public static bool GetIsVisibleAnimated(DependencyObject obj) => (bool)obj.GetValue(IsVisibleAnimatedProperty);
    public static void SetIsVisibleAnimated(DependencyObject obj, bool value) => obj.SetValue(IsVisibleAnimatedProperty, value);

    public static readonly DependencyProperty SlideOffsetXProperty =
        DependencyProperty.RegisterAttached(
            "SlideOffsetX",
            typeof(double),
            typeof(AnimationHelper),
            new PropertyMetadata(0.0));

    public static double GetSlideOffsetX(DependencyObject obj) => (double)obj.GetValue(SlideOffsetXProperty);
    public static void SetSlideOffsetX(DependencyObject obj, double value) => obj.SetValue(SlideOffsetXProperty, value);

    public static readonly DependencyProperty SlideOffsetYProperty =
        DependencyProperty.RegisterAttached(
            "SlideOffsetY",
            typeof(double),
            typeof(AnimationHelper),
            new PropertyMetadata(0.0));

    public static double GetSlideOffsetY(DependencyObject obj) => (double)obj.GetValue(SlideOffsetYProperty);
    public static void SetSlideOffsetY(DependencyObject obj, double value) => obj.SetValue(SlideOffsetYProperty, value);

    public static readonly DependencyProperty PopScaleProperty =
        DependencyProperty.RegisterAttached(
            "PopScale",
            typeof(double),
            typeof(AnimationHelper),
            new PropertyMetadata(1.0));

    public static double GetPopScale(DependencyObject obj) => (double)obj.GetValue(PopScaleProperty);
    public static void SetPopScale(DependencyObject obj, double value) => obj.SetValue(PopScaleProperty, value);

    private static void OnAnimatedColumnWidthChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not ColumnDefinition col)
        {
            return;
        }

        var from = col.Width.IsAbsolute ? col.Width.Value : (double)e.OldValue;
        var to = (double)e.NewValue;

        if (Math.Abs(from - to) < 0.5)
        {
            col.BeginAnimation(ColumnDefinition.WidthProperty, null);
            col.Width = new GridLength(to, GridUnitType.Pixel);
            return;
        }

        // Mirror CapsuleMorphAnimator easing (CubicEase EaseInOut on collapse, CubicEase EaseOut on expand)
        // while keeping the exact 150ms speed unchanged.
        var collapsing = to < from;
        var anim = new GridLengthAnimation
        {
            From = new GridLength(from, GridUnitType.Pixel),
            To = new GridLength(to, GridUnitType.Pixel),
            Duration = TimeSpan.FromMilliseconds(150),
            EasingFunction = new CubicEase { EasingMode = collapsing ? EasingMode.EaseInOut : EasingMode.EaseOut }
        };

        col.BeginAnimation(ColumnDefinition.WidthProperty, anim);
    }

    private static void OnSidebarCardMorphChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement element)
        {
            return;
        }

        var collapsed = (bool)e.NewValue;
        var (scale, translate) = EnsureTransformGroup(element);

        if (!element.IsLoaded || element.ActualWidth <= 0)
        {
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            translate.BeginAnimation(TranslateTransform.XProperty, null);
            scale.ScaleX = 1.0;
            scale.ScaleY = 1.0;
            translate.X = 0.0;
            return;
        }

        // Apply CapsuleMorphAnimator-style subtle scale & horizontal settle over the same 150ms duration
        var duration = TimeSpan.FromMilliseconds(150);
        if (collapsed)
        {
            var ease = new CubicEase { EasingMode = EasingMode.EaseInOut };
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1.015, 1.0, duration) { EasingFunction = ease });
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.992, 1.0, duration) { EasingFunction = ease });
            translate.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(4.0, 0.0, duration) { EasingFunction = ease });
        }
        else
        {
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.975, 1.0, duration) { EasingFunction = ease });
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.985, 1.0, duration) { EasingFunction = ease });
            translate.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(-6.0, 0.0, duration) { EasingFunction = ease });
        }
    }

    private static void OnCollapseFadeChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement element)
        {
            return;
        }

        var collapsed = (bool)e.NewValue;
        var targetOpacity = collapsed ? 0.0 : 1.0;
        var (_, translate) = EnsureTransformGroup(element);

        if (!element.IsLoaded)
        {
            element.BeginAnimation(UIElement.OpacityProperty, null);
            translate.BeginAnimation(TranslateTransform.XProperty, null);
            element.Opacity = targetOpacity;
            translate.X = collapsed ? -10.0 : 0.0;
            element.IsHitTestVisible = !collapsed;
            return;
        }

        element.IsHitTestVisible = !collapsed;
        if (collapsed)
        {
            var duration = TimeSpan.FromMilliseconds(70);
            element.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(element.Opacity, 0.0, duration)
            {
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseIn }
            });
            translate.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(translate.X, -10.0, duration)
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut }
            });
        }
        else
        {
            var duration = TimeSpan.FromMilliseconds(110);
            var begin = TimeSpan.FromMilliseconds(25);
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            element.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(element.Opacity, 1.0, duration)
            {
                BeginTime = begin,
                EasingFunction = ease
            });
            translate.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(-10.0, 0.0, duration)
            {
                BeginTime = begin,
                EasingFunction = ease
            });
        }
    }

    private static void OnIsCollapsedHeightChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement element)
        {
            return;
        }

        var collapsed = (bool)e.NewValue;
        var expandedMax = GetCollapseMaxHeight(element);
        if (double.IsInfinity(expandedMax) || double.IsNaN(expandedMax) || expandedMax <= 0)
        {
            expandedMax = element.ActualHeight > 0 ? element.ActualHeight : 200.0;
        }

        var (scale, translate) = EnsureTransformGroup(element);

        if (!element.IsLoaded)
        {
            element.BeginAnimation(FrameworkElement.MaxHeightProperty, null);
            element.BeginAnimation(UIElement.OpacityProperty, null);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            translate.BeginAnimation(TranslateTransform.XProperty, null);
            element.MaxHeight = collapsed ? 0.0 : double.PositiveInfinity;
            element.Opacity = collapsed ? 0.0 : 1.0;
            scale.ScaleY = collapsed ? 0.96 : 1.0;
            translate.X = collapsed ? -8.0 : 0.0;
            return;
        }

        var currentMax = double.IsInfinity(element.MaxHeight) ? expandedMax : element.MaxHeight;
        var duration = TimeSpan.FromMilliseconds(135);
        var ease = new CubicEase { EasingMode = collapsed ? EasingMode.EaseInOut : EasingMode.EaseOut };

        var maxHeightAnim = new DoubleAnimation(currentMax, collapsed ? 0.0 : expandedMax, duration)
        {
            EasingFunction = ease
        };
        if (!collapsed)
        {
            maxHeightAnim.Completed += (_, _) =>
            {
                if (!GetIsCollapsedHeight(element))
                {
                    element.BeginAnimation(FrameworkElement.MaxHeightProperty, null);
                    element.MaxHeight = double.PositiveInfinity;
                }
            };
        }

        element.BeginAnimation(FrameworkElement.MaxHeightProperty, maxHeightAnim);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(scale.ScaleY, collapsed ? 0.96 : 1.0, duration)
        {
            EasingFunction = ease
        });
        translate.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(translate.X, collapsed ? -8.0 : 0.0, duration)
        {
            EasingFunction = ease
        });

        var opacityAnim = collapsed
            ? new DoubleAnimation(element.Opacity, 0.0, TimeSpan.FromMilliseconds(70))
            {
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseIn }
            }
            : new DoubleAnimation(element.Opacity, 1.0, TimeSpan.FromMilliseconds(110))
            {
                BeginTime = TimeSpan.FromMilliseconds(25),
                EasingFunction = ease
            };

        element.BeginAnimation(UIElement.OpacityProperty, opacityAnim);
    }

    private static void OnIsVisibleAnimatedChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement element)
        {
            return;
        }

        var show = (bool)e.NewValue;
        var offsetX = GetSlideOffsetX(element);
        var offsetY = GetSlideOffsetY(element);
        var startScale = GetPopScale(element);

        var (scale, translate) = EnsureTransformGroup(element);
        var duration = TimeSpan.FromMilliseconds(show ? 240 : 180);
        var ease = new CubicEase { EasingMode = show ? EasingMode.EaseOut : EasingMode.EaseIn };

        if (show)
        {
            element.Visibility = Visibility.Visible;

            var fadeIn = new DoubleAnimation(element.Opacity < 0.05 ? 0 : element.Opacity, 1.0, duration) { EasingFunction = ease };
            var slideX = new DoubleAnimation(offsetX, 0, duration) { EasingFunction = ease };
            var slideY = new DoubleAnimation(offsetY, 0, duration) { EasingFunction = ease };
            var scaleX = new DoubleAnimation(startScale, 1.0, duration) { EasingFunction = ease };
            var scaleY = new DoubleAnimation(startScale, 1.0, duration) { EasingFunction = ease };

            element.BeginAnimation(UIElement.OpacityProperty, fadeIn);
            translate.BeginAnimation(TranslateTransform.XProperty, slideX);
            translate.BeginAnimation(TranslateTransform.YProperty, slideY);
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, scaleX);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, scaleY);
        }
        else
        {
            if (element.Visibility != Visibility.Visible)
            {
                element.Opacity = 0;
                return;
            }

            var fadeOut = new DoubleAnimation(element.Opacity, 0.0, duration) { EasingFunction = ease };
            fadeOut.Completed += (_, _) =>
            {
                if (!GetIsVisibleAnimated(element))
                {
                    element.Visibility = Visibility.Collapsed;
                }
            };

            var slideX = new DoubleAnimation(0, offsetX, duration) { EasingFunction = ease };
            var slideY = new DoubleAnimation(0, offsetY, duration) { EasingFunction = ease };
            var scaleX = new DoubleAnimation(1.0, startScale, duration) { EasingFunction = ease };
            var scaleY = new DoubleAnimation(1.0, startScale, duration) { EasingFunction = ease };

            element.BeginAnimation(UIElement.OpacityProperty, fadeOut);
            translate.BeginAnimation(TranslateTransform.XProperty, slideX);
            translate.BeginAnimation(TranslateTransform.YProperty, slideY);
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, scaleX);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, scaleY);
        }
    }

    private static (ScaleTransform scale, TranslateTransform translate) EnsureTransformGroup(FrameworkElement element)
    {
        element.RenderTransformOrigin = new Point(0.5, 0.5);
        if (element.RenderTransform is TransformGroup group &&
            group.Children.Count == 2 &&
            group.Children[0] is ScaleTransform existingScale &&
            group.Children[1] is TranslateTransform existingTranslate)
        {
            return (existingScale, existingTranslate);
        }

        var scale = new ScaleTransform(1.0, 1.0);
        var translate = new TranslateTransform(0, 0);
        var newGroup = new TransformGroup();
        newGroup.Children.Add(scale);
        newGroup.Children.Add(translate);
        element.RenderTransform = newGroup;
        return (scale, translate);
    }

    private sealed class GridLengthAnimation : AnimationTimeline
    {
        public static readonly DependencyProperty FromProperty =
            DependencyProperty.Register(nameof(From), typeof(GridLength), typeof(GridLengthAnimation));

        public static readonly DependencyProperty ToProperty =
            DependencyProperty.Register(nameof(To), typeof(GridLength), typeof(GridLengthAnimation));

        public static readonly DependencyProperty EasingFunctionProperty =
            DependencyProperty.Register(nameof(EasingFunction), typeof(IEasingFunction), typeof(GridLengthAnimation));

        public GridLength From { get => (GridLength)GetValue(FromProperty); set => SetValue(FromProperty, value); }
        public GridLength To { get => (GridLength)GetValue(ToProperty); set => SetValue(ToProperty, value); }
        public IEasingFunction? EasingFunction { get => (IEasingFunction?)GetValue(EasingFunctionProperty); set => SetValue(EasingFunctionProperty, value); }

        public override Type TargetPropertyType => typeof(GridLength);

        protected override Freezable CreateInstanceCore() => new GridLengthAnimation();

        public override object GetCurrentValue(object defaultOriginValue, object defaultDestinationValue, AnimationClock animationClock)
        {
            var progress = animationClock.CurrentProgress ?? 0.0;
            if (EasingFunction is not null)
            {
                progress = EasingFunction.Ease(progress);
            }

            var fromVal = From.Value;
            var toVal = To.Value;
            var value = fromVal + (toVal - fromVal) * progress;
            return new GridLength(Math.Max(0, value), GridUnitType.Pixel);
        }
    }
}
