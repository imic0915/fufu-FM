using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using AppleMusicDesktop.Models;
using AppleMusicDesktop.ViewModels;

namespace AppleMusicDesktop.Controls;

public partial class QueueDrawerControl : UserControl
{
    public static readonly DependencyProperty ShowCardChromeProperty =
        DependencyProperty.Register(nameof(ShowCardChrome), typeof(bool), typeof(QueueDrawerControl), new PropertyMetadata(true));

    private Point _dragStartPoint;
    private QueueItem? _draggedItem;

    public bool ShowCardChrome
    {
        get => (bool)GetValue(ShowCardChromeProperty);
        set => SetValue(ShowCardChromeProperty, value);
    }

    public QueueDrawerControl()
    {
        InitializeComponent();
    }

    private void OnQueueMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (FindAncestor<Button>(e.OriginalSource as DependencyObject) is not null)
        {
            _draggedItem = null;
            return;
        }

        _dragStartPoint = e.GetPosition(QueueListBox);
        var container = FindAncestor<ListBoxItem>(e.OriginalSource as DependencyObject);
        _draggedItem = container?.DataContext as QueueItem;
    }

    private void OnQueueMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _draggedItem is null)
        {
            return;
        }

        var pos = e.GetPosition(QueueListBox);
        if (Math.Abs(pos.X - _dragStartPoint.X) > SystemParameters.MinimumHorizontalDragDistance ||
            Math.Abs(pos.Y - _dragStartPoint.Y) > SystemParameters.MinimumVerticalDragDistance)
        {
            DragDrop.DoDragDrop(QueueListBox, _draggedItem, DragDropEffects.Move);
            _draggedItem = null;
        }
    }

    private void OnQueueDrop(object sender, DragEventArgs e)
    {
        if (DataContext is not PlayerViewModel vm)
        {
            return;
        }

        if (e.Data.GetData(typeof(QueueItem)) is not QueueItem sourceItem)
        {
            return;
        }

        var targetContainer = FindAncestor<ListBoxItem>(e.OriginalSource as DependencyObject);
        if (targetContainer?.DataContext is not QueueItem targetItem || ReferenceEquals(sourceItem, targetItem))
        {
            return;
        }

        var oldIndex = vm.QueueItems.IndexOf(sourceItem);
        var newIndex = vm.QueueItems.IndexOf(targetItem);
        if (oldIndex >= 0 && newIndex >= 0)
        {
            vm.MoveQueueItem(oldIndex, newIndex);
        }
    }

    private void OnQueueDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (DataContext is not PlayerViewModel vm ||
            FindAncestor<Button>(e.OriginalSource as DependencyObject) is not null)
        {
            return;
        }

        var container = FindAncestor<ListBoxItem>(e.OriginalSource as DependencyObject);
        if (container?.DataContext is QueueItem item)
        {
            var index = vm.QueueItems.IndexOf(item);
            if (index >= 0 && vm.PlayQueueIndexCommand.CanExecute(index))
            {
                vm.PlayQueueIndexCommand.Execute(index);
            }
        }
    }

    private static T? FindAncestor<T>(DependencyObject? current) where T : DependencyObject
    {
        while (current is not null)
        {
            if (current is T match)
            {
                return match;
            }
            current = VisualTreeHelper.GetParent(current);
        }

        return null;
    }
}
