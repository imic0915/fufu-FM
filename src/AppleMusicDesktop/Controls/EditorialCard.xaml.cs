using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace AppleMusicDesktop.Controls;

public partial class EditorialCard : UserControl
{
    public static readonly DependencyProperty KickerProperty =
        DependencyProperty.Register(nameof(Kicker), typeof(string), typeof(EditorialCard), new PropertyMetadata("FEATURED"));

    public static readonly DependencyProperty TitleProperty =
        DependencyProperty.Register(nameof(Title), typeof(string), typeof(EditorialCard), new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty SubtitleProperty =
        DependencyProperty.Register(nameof(Subtitle), typeof(string), typeof(EditorialCard), new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty CaptionProperty =
        DependencyProperty.Register(nameof(Caption), typeof(string), typeof(EditorialCard), new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty ImageUrlProperty =
        DependencyProperty.Register(nameof(ImageUrl), typeof(string), typeof(EditorialCard), new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty AccentHexProperty =
        DependencyProperty.Register(nameof(AccentHex), typeof(string), typeof(EditorialCard), new PropertyMetadata("#FA243C"));

    public static readonly DependencyProperty TargetItemProperty =
        DependencyProperty.Register(nameof(TargetItem), typeof(object), typeof(EditorialCard), new PropertyMetadata(null));

    public static readonly DependencyProperty OpenCommandProperty =
        DependencyProperty.Register(nameof(OpenCommand), typeof(ICommand), typeof(EditorialCard), new PropertyMetadata(null));

    public static readonly DependencyProperty PlayCommandProperty =
        DependencyProperty.Register(nameof(PlayCommand), typeof(ICommand), typeof(EditorialCard), new PropertyMetadata(null));

    public string Kicker { get => (string)GetValue(KickerProperty); set => SetValue(KickerProperty, value); }
    public string Title { get => (string)GetValue(TitleProperty); set => SetValue(TitleProperty, value); }
    public string Subtitle { get => (string)GetValue(SubtitleProperty); set => SetValue(SubtitleProperty, value); }
    public string Caption { get => (string)GetValue(CaptionProperty); set => SetValue(CaptionProperty, value); }
    public string ImageUrl { get => (string)GetValue(ImageUrlProperty); set => SetValue(ImageUrlProperty, value); }
    public string AccentHex { get => (string)GetValue(AccentHexProperty); set => SetValue(AccentHexProperty, value); }
    public object? TargetItem { get => GetValue(TargetItemProperty); set => SetValue(TargetItemProperty, value); }
    public ICommand? OpenCommand { get => (ICommand?)GetValue(OpenCommandProperty); set => SetValue(OpenCommandProperty, value); }
    public ICommand? PlayCommand { get => (ICommand?)GetValue(PlayCommandProperty); set => SetValue(PlayCommandProperty, value); }

    public EditorialCard()
    {
        InitializeComponent();
    }

    private void OnCardClick(object sender, MouseButtonEventArgs e)
    {
        if (TargetItem is not null && OpenCommand?.CanExecute(TargetItem) == true)
        {
            OpenCommand.Execute(TargetItem);
        }
    }

    private void OnPlayOverlayClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
    }
}
