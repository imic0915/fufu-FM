using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace AppleMusicDesktop.Controls;

public partial class TitleBarControl : UserControl
{
    public static readonly DependencyProperty IsWindowMaximizedProperty =
        DependencyProperty.Register(nameof(IsWindowMaximized), typeof(bool), typeof(TitleBarControl), new PropertyMetadata(false));

    public bool IsWindowMaximized
    {
        get => (bool)GetValue(IsWindowMaximizedProperty);
        set => SetValue(IsWindowMaximizedProperty, value);
    }

    public FrameworkElement MaximizeButtonElement => MaximizeButton;

    public event EventHandler? MinimizeRequested;
    public event EventHandler? MaximizeRestoreRequested;
    public event EventHandler? CloseRequested;
    public event EventHandler<string>? SearchSubmitted;

    public TitleBarControl()
    {
        InitializeComponent();
    }

    private void OnMinimizeClick(object sender, RoutedEventArgs e) => MinimizeRequested?.Invoke(this, EventArgs.Empty);
    private void OnMaximizeRestoreClick(object sender, RoutedEventArgs e) => MaximizeRestoreRequested?.Invoke(this, EventArgs.Empty);
    private void OnCloseClick(object sender, RoutedEventArgs e) => CloseRequested?.Invoke(this, EventArgs.Empty);

    private void OnQuickSearchKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            SearchSubmitted?.Invoke(this, QuickSearchBox.Text);
        }
    }
}
