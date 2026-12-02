using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace AppleMusicDesktop.Helpers;

/// <summary>
/// Coordinates the macOS-style hero morph animation expanding from the bottom floating capsule
/// to cover the full application window, and collapsing back into the capsule on close.
/// </summary>
public sealed class CapsuleMorphAnimator
{
    private readonly FrameworkElement _hostRoot;
    private readonly FrameworkElement _capsuleSource;
    private readonly FrameworkElement _fullscreenOverlay;
    private int _animationToken;

    public CapsuleMorphAnimator(
        FrameworkElement hostRoot,
        FrameworkElement capsuleSource,
        FrameworkElement fullscreenOverlay)
    {
        _hostRoot = hostRoot;
        _capsuleSource = capsuleSource;
        _fullscreenOverlay = fullscreenOverlay;
    }

    public void TransitionTo(bool open)
    {
        var token = ++_animationToken;

        // Headless / layout-not-ready fallback (e.g. unit tests before window show)
        if (!_hostRoot.IsLoaded || _hostRoot.ActualWidth <= 0 || _hostRoot.ActualHeight <= 0 ||
            !_capsuleSource.IsLoaded || _capsuleSource.ActualWidth <= 0 || _capsuleSource.ActualHeight <= 0 ||
            !_hostRoot.IsAncestorOf(_capsuleSource))
        {
            _fullscreenOverlay.Clip = null;
            _fullscreenOverlay.Opacity = open ? 1.0 : 0.0;
            _fullscreenOverlay.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            _capsuleSource.Opacity = open ? 0.0 : 1.0;
            _capsuleSource.IsHitTestVisible = !open;
            return;
        }

        var fullBounds = new Rect(0, 0, _hostRoot.ActualWidth, _hostRoot.ActualHeight);
        var capsuleBounds = _capsuleSource.TransformToAncestor(_hostRoot)
            .TransformBounds(new Rect(0, 0, _capsuleSource.ActualWidth, _capsuleSource.ActualHeight));

        const double capsuleRadius = 28.0;
        var windowRadius = (_hostRoot.Clip as RectangleGeometry)?.RadiusX ?? 20.0;
        var (overlayScale, overlayTranslate) = EnsureTransformGroup(_fullscreenOverlay);
        var (capsuleScale, capsuleTranslate) = EnsureTransformGroup(_capsuleSource);

        if (open)
        {
            _fullscreenOverlay.Visibility = Visibility.Visible;
            _capsuleSource.IsHitTestVisible = false;

            var clip = new RectangleGeometry(capsuleBounds, capsuleRadius, capsuleRadius);
            _fullscreenOverlay.Clip = clip;

            var expandDuration = TimeSpan.FromMilliseconds(220);
            var expandEase = new CubicEase { EasingMode = EasingMode.EaseOut };

            var rectAnim = new RectAnimation(capsuleBounds, fullBounds, expandDuration) { EasingFunction = expandEase };
            var rxAnim = new DoubleAnimation(capsuleRadius, windowRadius, expandDuration) { EasingFunction = expandEase };
            var ryAnim = new DoubleAnimation(capsuleRadius, windowRadius, expandDuration) { EasingFunction = expandEase };

            var overlayFade = new DoubleAnimation(0.35, 1.0, TimeSpan.FromMilliseconds(160)) { EasingFunction = expandEase };
            var overlayScaleX = new DoubleAnimation(0.97, 1.0, expandDuration) { EasingFunction = expandEase };
            var overlayScaleY = new DoubleAnimation(0.97, 1.0, expandDuration) { EasingFunction = expandEase };
            var overlayOffsetY = new DoubleAnimation(14.0, 0.0, expandDuration) { EasingFunction = expandEase };

            // Capsule slightly lifts and dissolves into the expanding sheet
            var capsuleFade = new DoubleAnimation(_capsuleSource.Opacity, 0.0, TimeSpan.FromMilliseconds(95)) { EasingFunction = expandEase };
            var capsuleScaleX = new DoubleAnimation(1.0, 1.04, TimeSpan.FromMilliseconds(105)) { EasingFunction = expandEase };
            var capsuleScaleY = new DoubleAnimation(1.0, 1.04, TimeSpan.FromMilliseconds(105)) { EasingFunction = expandEase };

            rectAnim.Completed += (_, _) =>
            {
                if (token == _animationToken)
                {
                    _fullscreenOverlay.Clip = null;
                    _fullscreenOverlay.BeginAnimation(UIElement.OpacityProperty, null);
                    _fullscreenOverlay.Opacity = 1.0;

                    overlayScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
                    overlayScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
                    overlayScale.ScaleX = 1.0;
                    overlayScale.ScaleY = 1.0;

                    overlayTranslate.BeginAnimation(TranslateTransform.YProperty, null);
                    overlayTranslate.Y = 0.0;

                    capsuleScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
                    capsuleScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
                    capsuleScale.ScaleX = 1.0;
                    capsuleScale.ScaleY = 1.0;
                }
            };

            clip.BeginAnimation(RectangleGeometry.RectProperty, rectAnim);
            clip.BeginAnimation(RectangleGeometry.RadiusXProperty, rxAnim);
            clip.BeginAnimation(RectangleGeometry.RadiusYProperty, ryAnim);

            _fullscreenOverlay.BeginAnimation(UIElement.OpacityProperty, overlayFade);
            overlayScale.BeginAnimation(ScaleTransform.ScaleXProperty, overlayScaleX);
            overlayScale.BeginAnimation(ScaleTransform.ScaleYProperty, overlayScaleY);
            overlayTranslate.BeginAnimation(TranslateTransform.YProperty, overlayOffsetY);

            _capsuleSource.BeginAnimation(UIElement.OpacityProperty, capsuleFade);
            capsuleScale.BeginAnimation(ScaleTransform.ScaleXProperty, capsuleScaleX);
            capsuleScale.BeginAnimation(ScaleTransform.ScaleYProperty, capsuleScaleY);
            capsuleTranslate.BeginAnimation(TranslateTransform.YProperty, null);
        }
        else
        {
            _capsuleSource.IsHitTestVisible = true;
            if (_fullscreenOverlay.Visibility != Visibility.Visible)
            {
                return;
            }

            var collapseDuration = TimeSpan.FromMilliseconds(190);
            var collapseEase = new CubicEase { EasingMode = EasingMode.EaseInOut };

            var clip = new RectangleGeometry(fullBounds, windowRadius, windowRadius);
            _fullscreenOverlay.Clip = clip;

            var rectAnim = new RectAnimation(fullBounds, capsuleBounds, collapseDuration) { EasingFunction = collapseEase };
            var rxAnim = new DoubleAnimation(windowRadius, capsuleRadius, collapseDuration) { EasingFunction = collapseEase };
            var ryAnim = new DoubleAnimation(windowRadius, capsuleRadius, collapseDuration) { EasingFunction = collapseEase };

            var overlayFade = new DoubleAnimation(_fullscreenOverlay.Opacity, 0.0, collapseDuration)
            {
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseIn }
            };
            var overlayScaleX = new DoubleAnimation(1.0, 0.97, collapseDuration) { EasingFunction = collapseEase };
            var overlayScaleY = new DoubleAnimation(1.0, 0.97, collapseDuration) { EasingFunction = collapseEase };
            var overlayOffsetY = new DoubleAnimation(0.0, 12.0, collapseDuration) { EasingFunction = collapseEase };

            // Capsule re-emerges briskly as the fullscreen sheet converges back onto it
            var capsuleFade = new DoubleAnimation(_capsuleSource.Opacity, 1.0, TimeSpan.FromMilliseconds(135))
            {
                BeginTime = TimeSpan.FromMilliseconds(55),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            var capsuleScaleX = new DoubleAnimation(1.03, 1.0, TimeSpan.FromMilliseconds(150))
            {
                BeginTime = TimeSpan.FromMilliseconds(45),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            var capsuleScaleY = new DoubleAnimation(1.03, 1.0, TimeSpan.FromMilliseconds(150))
            {
                BeginTime = TimeSpan.FromMilliseconds(45),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };

            rectAnim.Completed += (_, _) =>
            {
                if (token == _animationToken)
                {
                    _fullscreenOverlay.Visibility = Visibility.Collapsed;
                    _fullscreenOverlay.Clip = null;
                    _fullscreenOverlay.BeginAnimation(UIElement.OpacityProperty, null);
                    _fullscreenOverlay.Opacity = 1.0;

                    overlayScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
                    overlayScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
                    overlayScale.ScaleX = 1.0;
                    overlayScale.ScaleY = 1.0;

                    overlayTranslate.BeginAnimation(TranslateTransform.YProperty, null);
                    overlayTranslate.Y = 0.0;
                }
            };

            capsuleFade.Completed += (_, _) =>
            {
                if (token == _animationToken)
                {
                    _capsuleSource.BeginAnimation(UIElement.OpacityProperty, null);
                    _capsuleSource.Opacity = 1.0;
                }
            };

            capsuleScaleX.Completed += (_, _) =>
            {
                if (token == _animationToken)
                {
                    capsuleScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
                    capsuleScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
                    capsuleScale.ScaleX = 1.0;
                    capsuleScale.ScaleY = 1.0;
                }
            };

            clip.BeginAnimation(RectangleGeometry.RectProperty, rectAnim);
            clip.BeginAnimation(RectangleGeometry.RadiusXProperty, rxAnim);
            clip.BeginAnimation(RectangleGeometry.RadiusYProperty, ryAnim);

            _fullscreenOverlay.BeginAnimation(UIElement.OpacityProperty, overlayFade);
            overlayScale.BeginAnimation(ScaleTransform.ScaleXProperty, overlayScaleX);
            overlayScale.BeginAnimation(ScaleTransform.ScaleYProperty, overlayScaleY);
            overlayTranslate.BeginAnimation(TranslateTransform.YProperty, overlayOffsetY);

            _capsuleSource.BeginAnimation(UIElement.OpacityProperty, capsuleFade);
            capsuleScale.BeginAnimation(ScaleTransform.ScaleXProperty, capsuleScaleX);
            capsuleScale.BeginAnimation(ScaleTransform.ScaleYProperty, capsuleScaleY);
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
}
