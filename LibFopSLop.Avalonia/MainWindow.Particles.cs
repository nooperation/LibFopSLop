using LibFopSLop.Avalonia.Views;

namespace LibFopSLop.Avalonia;

/// <summary>The particle editor. One at a time, because each shows its own particles on an object.</summary>
public partial class MainWindow
{
    private ParticleEditorWindow? _particleEditor;

    public ParticleEditorWindow? ShowParticleEditor(Guid objectId, string objectName)
    {
        if (_viewModel is null)
        {
            return null;
        }

        if (_particleEditor?.ObjectId == objectId)
        {
            _particleEditor.Activate();
            return _particleEditor;
        }

        _particleEditor?.Close();
        var window = new ParticleEditorWindow(_viewModel, objectId, objectName);
        _particleEditor = window;
        window.Closed += (_, _) =>
        {
            if (ReferenceEquals(_particleEditor, window))
            {
                _particleEditor = null;
            }
        };
        window.Show(this);
        return window;
    }
}
