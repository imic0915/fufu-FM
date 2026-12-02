using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Animation;
using AppleMusicDesktop.ViewModels;

namespace AppleMusicDesktop.Controls;

public partial class PlayerBarControl : UserControl
{
    private PlayerViewModel? _vm;
    private string? _lastSongId;

    public FrameworkElement CapsuleElement => CapsuleRoot;

    public PlayerBarControl()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_vm is not null)
        {
            _vm.PropertyChanged -= OnPlayerViewModelPropertyChanged;
        }

        _vm = e.NewValue as PlayerViewModel;
        if (_vm is not null)
        {
            _lastSongId = _vm.CurrentSong?.Id;
            _vm.PropertyChanged += OnPlayerViewModelPropertyChanged;
        }
    }

    private void OnPlayerViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_vm is null || !IsLoaded)
        {
            return;
        }

        if (e.PropertyName == nameof(PlayerViewModel.CurrentSong))
        {
            var nextId = _vm.CurrentSong?.Id;
            if (!string.IsNullOrEmpty(nextId) && !string.Equals(_lastSongId, nextId, StringComparison.Ordinal))
            {
                _lastSongId = nextId;
                PlayTrackSwitchAnimation();
            }
            else if (string.IsNullOrEmpty(nextId))
            {
                _lastSongId = null;
            }
        }
        else if (e.PropertyName == nameof(PlayerViewModel.IsPlaying))
        {
            PlayPlayPausePulseAnimation();
        }
    }

    private void PlayTrackSwitchAnimation()
    {
        var duration = TimeSpan.FromMilliseconds(240);
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };

        ActiveTrackContent.BeginAnimation(OpacityProperty, new DoubleAnimation(0.2, 1.0, duration) { EasingFunction = ease });
        TrackContentOffset.BeginAnimation(System.Windows.Media.TranslateTransform.YProperty, new DoubleAnimation(8.0, 0.0, duration) { EasingFunction = ease });
        TrackContentScale.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleXProperty, new DoubleAnimation(0.96, 1.0, duration) { EasingFunction = ease });
        TrackContentScale.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleYProperty, new DoubleAnimation(0.96, 1.0, duration) { EasingFunction = ease });

        var thumbPop = new DoubleAnimationUsingKeyFrames();
        thumbPop.KeyFrames.Add(new EasingDoubleKeyFrame(0.90, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(0))));
        thumbPop.KeyFrames.Add(new EasingDoubleKeyFrame(1.06, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(140)), ease));
        thumbPop.KeyFrames.Add(new EasingDoubleKeyFrame(1.0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(260)), ease));

        ArtworkThumbScale.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleXProperty, thumbPop);
        ArtworkThumbScale.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleYProperty, thumbPop);
    }

    private void PlayPlayPausePulseAnimation()
    {
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var pulse = new DoubleAnimationUsingKeyFrames();
        pulse.KeyFrames.Add(new EasingDoubleKeyFrame(0.84, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(0))));
        pulse.KeyFrames.Add(new EasingDoubleKeyFrame(1.14, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(100)), ease));
        pulse.KeyFrames.Add(new EasingDoubleKeyFrame(1.0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(200)), ease));

        PlayPauseScale.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleXProperty, pulse);
        PlayPauseScale.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleYProperty, pulse);
    }
}
