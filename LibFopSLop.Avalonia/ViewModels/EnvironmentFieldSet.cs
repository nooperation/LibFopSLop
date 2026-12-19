using System.Globalization;
using LibFopSLop.Avalonia.World;
using LibFopSLop.Protocol;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>One slider row of an environment settings panel.</summary>
    public sealed class EnvironmentEditorFieldRow : ObservableObject
    {
        private readonly Action<EnvironmentEditorFieldRow> _changed;
        private double _value;

        internal EnvironmentEditorFieldRow(SettingsEditorField field, Action<EnvironmentEditorFieldRow> changed)
        {
            Field = field;
            _changed = changed;
        }

        public SettingsEditorField Field { get; }
        public string Label => Field.Label;
        public double Minimum => Field.Minimum;
        public double Maximum => Field.Maximum;
        public double SmallChange => (Field.Maximum - Field.Minimum) / 500.0;
        public double LargeChange => (Field.Maximum - Field.Minimum) / 20.0;

        public double Value
        {
            get => _value;
            set
            {
                var clamped = Math.Clamp(value, Field.Minimum, Field.Maximum);
                if (SetProperty(ref _value, clamped))
                {
                    OnPropertyChanged(nameof(ValueText));
                    _changed(this);
                }
            }
        }

        // Density-profile terms span ranges like 0..0.00001 (panel_settings_sky_density.xml increments down to 1e-7).
        public string ValueText => _value.ToString(
            (Field.Maximum - Field.Minimum) switch
            {
                < 0.1f => "0.0########",
                <= 2.5f => "0.000",
                _ => "0.00",
            },
            CultureInfo.InvariantCulture);

        /// <summary>Shows the document's value without writing it back.</summary>
        internal void Load(float value)
        {
            _value = Math.Clamp(value, Field.Minimum, Field.Maximum);
            OnPropertyChanged(nameof(Value));
            OnPropertyChanged(nameof(ValueText));
        }
    }

    /// <summary>One texture id row (LLTextureCtrl as a UUID field); Set or Enter commits it.</summary>
    public sealed class EnvironmentEditorTextureRow : ObservableObject
    {
        private string _text = string.Empty;

        internal EnvironmentEditorTextureRow(SettingsEditorTexture texture, Func<EnvironmentEditorTextureRow, bool> commit)
        {
            Texture = texture;
            CommitCommand = new RelayCommand(() => commit(this));
        }

        public SettingsEditorTexture Texture { get; }
        public string Label => Texture.Label;
        public string Text { get => _text; set => SetProperty(ref _text, value ?? string.Empty); }
        public RelayCommand CommitCommand { get; }
    }

    /// <summary>The rows of one tab.</summary>
    public sealed record EnvironmentEditorTab(string Header, IReadOnlyList<EnvironmentEditorFieldRow> Fields, IReadOnlyList<EnvironmentEditorTextureRow> Textures);

    /// <summary>
    /// The sky or water panels (llpaneleditsky.cpp / llpaneleditwater.cpp) as tabs of rows built once from
    /// <see cref="WorldSettingsEditorFields"/>. <see cref="Load"/> shows a frame without echoing; user edits call back with
    /// the field id and value (or texture key and id), so the owner decides which frame they change (the fixed
    /// editor's frame, or the selected day cycle keyframe).
    /// </summary>
    public sealed class EnvironmentFieldSet : ObservableObject
    {
        private readonly Dictionary<string, EnvironmentEditorFieldRow> _fields = new(StringComparer.Ordinal);
        private readonly Dictionary<string, EnvironmentEditorTextureRow> _textures = new(StringComparer.Ordinal);
        private readonly Action<string, float> _fieldChanged;
        private readonly Action<string, Guid> _textureChanged;
        private bool _isEditable = true;

        public EnvironmentFieldSet(SettingsEditorKind kind, Action<string, float> fieldChanged, Action<string, Guid> textureChanged)
        {
            Kind = kind;
            _fieldChanged = fieldChanged;
            _textureChanged = textureChanged;
            var fields = WorldSettingsEditorFields.Fields(kind);
            var textures = WorldSettingsEditorFields.Textures(kind);
            var tabs = new List<EnvironmentEditorTab>();
            foreach (var header in fields.Select(field => field.Tab).Distinct())
            {
                var rows = fields.Where(field => field.Tab == header).Select(field => new EnvironmentEditorFieldRow(field, OnRowChanged)).ToArray();
                foreach (var row in rows)
                {
                    _fields[row.Field.Id] = row;
                }

                var textureRows = textures.Where(texture => texture.Tab == header).Select(texture => new EnvironmentEditorTextureRow(texture, Commit)).ToArray();
                foreach (var row in textureRows)
                {
                    _textures[row.Texture.Key] = row;
                }

                tabs.Add(new EnvironmentEditorTab(header, rows, textureRows));
            }

            Tabs = tabs;
        }

        public SettingsEditorKind Kind { get; }

        public IReadOnlyList<EnvironmentEditorTab> Tabs { get; }

        /// <summary>False while the panels show a blend between keyframes (read-only, like upstream's disabled tabs).</summary>
        public bool IsEditable { get => _isEditable; set => SetProperty(ref _isEditable, value); }

        /// <summary>The last texture text that did not parse, for the owner's status line.</summary>
        public string? LastError { get; private set; }

        public bool Contains(string id) => _fields.ContainsKey(id);

        public void Load(LlsdXml.Map frame)
        {
            foreach (var row in _fields.Values)
            {
                row.Load(WorldSettingsEditorFields.Get(Kind, frame, row.Field.Id));
            }

            foreach (var row in _textures.Values)
            {
                row.Text = WorldSettingsEditorFields.GetTexture(frame, row.Texture.Key).ToString("D");
            }
        }

        public bool SetValue(string id, double value)
        {
            if (_isEditable == false || _fields.TryGetValue(id, out var row) == false)
            {
                return false;
            }

            row.Value = value;
            return true;
        }

        public bool SetTexture(string key, string text)
        {
            if (_textures.TryGetValue(key, out var row) == false)
            {
                return false;
            }

            row.Text = text;
            return Commit(row);
        }

        public Dictionary<string, double> Values() => _fields.Values.ToDictionary(row => row.Field.Id, row => Math.Round(row.Value, 4));

        public Dictionary<string, string> TextureValues() => _textures.Values.ToDictionary(row => row.Texture.Key, row => row.Text);

        private void OnRowChanged(EnvironmentEditorFieldRow row)
        {
            if (_isEditable)
            {
                _fieldChanged(row.Field.Id, (float)row.Value);
            }
        }

        private bool Commit(EnvironmentEditorTextureRow row)
        {
            if (_isEditable == false)
            {
                return false;
            }

            if (Guid.TryParse(row.Text.Trim(), out var id) == false)
            {
                LastError = $"\"{row.Text}\" is not a texture UUID.";
                return false;
            }

            LastError = null;
            row.Text = id.ToString("D");
            _textureChanged(row.Texture.Key, id);
            return true;
        }
    }
}
