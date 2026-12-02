using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using AppleMusicDesktop.ViewModels;

namespace AppleMusicDesktop.Controls;

public partial class LyricsControl : UserControl
{
    private LyricsViewModel? _currentVm;

    public LyricsControl()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_currentVm is not null)
        {
            _currentVm.PropertyChanged -= OnViewModelPropertyChanged;
        }

        _currentVm = e.NewValue as LyricsViewModel;
        if (_currentVm is not null)
        {
            _currentVm.PropertyChanged += OnViewModelPropertyChanged;
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(LyricsViewModel.ActiveLineIndex) || _currentVm is null)
        {
            return;
        }

        var idx = _currentVm.ActiveLineIndex;
        if (idx < 0 || idx >= _currentVm.Lines.Count)
        {
            return;
        }

        Dispatcher.BeginInvoke(() =>
        {
            if (LyricsItemsControl.ItemContainerGenerator.ContainerFromIndex(idx) is FrameworkElement element)
            {
                element.BringIntoView();
            }
        });
    }
}
