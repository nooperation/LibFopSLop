using LibFopSLop.Client.Models;

namespace LibFopSLop.Avalonia.ViewModels;

/// <summary>The user's own file for one level of detail or the physics shape, in the mesh upload window.</summary>
public sealed class ModelLevelFileViewModel : ObservableObject
{
    private readonly Func<bool> _isIdle;

    internal ModelLevelFileViewModel(string label, string ending, Func<bool> isIdle, Func<ModelLevelFileViewModel, Task> choose, Action<ModelLevelFileViewModel> remove, Action<Exception> onError)
    {
        _isIdle = isIdle;
        Label = label;
        Ending = ending;
        ChooseCommand = new AsyncRelayCommand(() => choose(this), isIdle, onError);
        RemoveCommand = new RelayCommand(() => remove(this), () => _isIdle() && HasFile);
    }

    /// <summary>"low level", as it reads in a sentence.</summary>
    public string Label { get; }

    /// <summary>What the name of such a file ends in.</summary>
    public string Ending { get; }

    public AsyncRelayCommand ChooseCommand { get; }
    public RelayCommand RemoveCommand { get; }

    public string Path { get; private set; } = string.Empty;

    public ImportedModel? Model { get; private set; }

    public bool HasFile => Model is not null;

    public bool HasNoFile => Model is null;

    public string FileName => System.IO.Path.GetFileName(Path);

    internal void Set(string path, ImportedModel? model)
    {
        Path = path;
        Model = model;
        OnPropertyChanged(nameof(Path));
        OnPropertyChanged(nameof(FileName));
        OnPropertyChanged(nameof(HasFile));
        OnPropertyChanged(nameof(HasNoFile));
        RaiseCommands();
    }

    internal void RaiseCommands()
    {
        ChooseCommand.RaiseCanExecuteChanged();
        RemoveCommand.RaiseCanExecuteChanged();
    }
}
