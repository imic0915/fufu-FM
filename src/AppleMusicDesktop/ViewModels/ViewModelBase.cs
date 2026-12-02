using CommunityToolkit.Mvvm.ComponentModel;

namespace AppleMusicDesktop.ViewModels;

public abstract partial class ViewModelBase : ObservableObject
{
    [ObservableProperty]
    private bool _isBusy;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string _errorMessage = string.Empty;

    public bool HasError => !string.IsNullOrWhiteSpace(ErrorMessage);

    public virtual Task InitializeAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
}
