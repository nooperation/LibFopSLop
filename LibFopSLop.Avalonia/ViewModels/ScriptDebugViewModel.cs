using System.Collections.ObjectModel;
using System.Text;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>
    /// One tab of the Script Debug window: "All", or one object's debug-channel output
    /// (official <c>LLFloaterScriptDebugOutput</c>, keyed by source object id).
    /// </summary>
    public sealed class ScriptDebugSource : ObservableObject
    {
        /// <summary>Lines kept per tab; older lines are dropped so a looping error cannot grow the text without bound.</summary>
        public const int MaximumLines = 500;

        private readonly Queue<string> _lines = new();
        private readonly StringBuilder _builder = new();
        private string _label;
        private string _text = string.Empty;

        public ScriptDebugSource(Guid objectId, string label)
        {
            ObjectId = objectId;
            _label = label;
        }

        /// <summary>The source object, or <see cref="Guid.Empty"/> for the "All" tab.</summary>
        public Guid ObjectId { get; }

        public bool IsAll => ObjectId == Guid.Empty;

        /// <summary>"All", or <c>name(x, y, z)</c> with the object's region position when the error arrived.</summary>
        public string Label
        {
            get => _label;
            set => SetProperty(ref _label, value);
        }

        public string Text => _text;

        public int LineCount => _lines.Count;

        public void Append(string line)
        {
            _lines.Enqueue(line);
            while (_lines.Count > MaximumLines)
            {
                _lines.Dequeue();
            }

            _builder.Clear();
            foreach (var kept in _lines)
            {
                if (_builder.Length > 0)
                {
                    _builder.Append('\n');
                }

                _builder.Append(kept);
            }

            _text = _builder.ToString();
            OnPropertyChanged(nameof(Text));
            OnPropertyChanged(nameof(LineCount));
        }

        public void Clear()
        {
            _lines.Clear();
            _text = string.Empty;
            OnPropertyChanged(nameof(Text));
            OnPropertyChanged(nameof(LineCount));
        }
    }

    /// <summary>
    /// Script Debug window state (official <c>LLFloaterScriptDebug</c>, <c>newview/llfloaterscriptdebug.cpp</c>): the agent's
    /// own debug-channel chat, routed here instead of nearby chat while <c>ShowScriptErrorsLocation</c> is 1 (the default).
    /// It lives for the session so errors are kept while the window is closed.
    /// </summary>
    public sealed class ScriptDebugViewModel : ObservableObject
    {
        private ScriptDebugSource _selectedSource;

        public ScriptDebugViewModel()
        {
            All = new ScriptDebugSource(Guid.Empty, "All");
            Sources.Add(All);
            _selectedSource = All;
            ClearCommand = new RelayCommand(ClearSelected);
        }

        public ObservableCollection<ScriptDebugSource> Sources { get; } = [];

        public ScriptDebugSource All { get; }

        public ScriptDebugSource SelectedSource
        {
            get => _selectedSource;
            set => SetProperty(ref _selectedSource, value ?? All);
        }

        public RelayCommand ClearCommand { get; }

        /// <summary>
        /// Adds one message to "All" and to the object's own tab, whose label it refreshes
        /// (<c>LLFloaterScriptDebug::addScriptLine</c>; <c>LLFloaterScriptDebugOutput::addLine</c> appends only the message).
        /// Returns the object's tab, or "All" without an object id.
        /// </summary>
        public ScriptDebugSource Add(Guid objectId, string senderName, string label, string message)
        {
            // Handle /me messages as the official viewer does.
            var text = message.StartsWith("/me ", StringComparison.Ordinal) || message.StartsWith("/me'", StringComparison.Ordinal)
                ? senderName + message[3..]
                : message;
            All.Append(text);
            if (objectId == Guid.Empty)
            {
                return All;
            }

            var source = Find(objectId);
            if (source is null)
            {
                source = new ScriptDebugSource(objectId, label);
                Sources.Add(source);
            }
            else
            {
                source.Label = label;
            }

            source.Append(text);
            return source;
        }

        public ScriptDebugSource? Find(Guid objectId)
        {
            foreach (var source in Sources)
            {
                if (source.ObjectId == objectId)
                {
                    return source;
                }
            }

            return null;
        }

        /// <summary>Selects the object's tab (or "All" when it has none), as <c>LLFloaterScriptDebug::show</c> does.</summary>
        public void Select(Guid objectId)
        {
            SelectedSource = Find(objectId) ?? All;
        }

        private void ClearSelected()
        {
            SelectedSource.Clear();
        }
    }
}
