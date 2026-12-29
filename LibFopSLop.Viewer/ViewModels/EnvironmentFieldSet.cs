using System.Globalization;
using System.Numerics;
using Avalonia.Media;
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
                _ => "0.00#",
            },
            CultureInfo.InvariantCulture);

        /// <summary>Takes a typed number, moved into the slider's range; anything else leaves the value alone.</summary>
        public bool TrySetText(string? text)
        {
            var trimmed = text?.Trim() ?? string.Empty;
            if ((double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) == false
                    && double.TryParse(trimmed, NumberStyles.Float, CultureInfo.CurrentCulture, out number) == false)
                || double.IsFinite(number) == false)
            {
                return false;
            }

            // The text shows fewer digits than the value has; leaving the box must not round it.
            if (trimmed != ValueText)
            {
                Value = number;
            }

            return true;
        }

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
        private string _error = string.Empty;

        internal EnvironmentEditorTextureRow(SettingsEditorTexture texture, Func<EnvironmentEditorTextureRow, bool> commit)
        {
            Texture = texture;
            CommitCommand = new RelayCommand(() => commit(this));
        }

        public SettingsEditorTexture Texture { get; }
        public string Label => Texture.Label;
        public string Text { get => _text; set => SetProperty(ref _text, value ?? string.Empty); }

        /// <summary>Why the text was not taken; empty when it was.</summary>
        public string Error
        {
            get => _error;
            internal set
            {
                if (SetProperty(ref _error, value))
                {
                    OnPropertyChanged(nameof(HasError));
                }
            }
        }

        public bool HasError => _error.Length > 0;
        public RelayCommand CommitCommand { get; }
    }

    /// <summary>One colour swatch (LLColorSwatchCtrl) over its red, green and blue rows.</summary>
    public sealed class EnvironmentEditorColorRow : ObservableObject
    {
        private readonly EnvironmentEditorFieldRow[] _parts;

        internal EnvironmentEditorColorRow(string label, EnvironmentEditorFieldRow[] parts)
        {
            Label = label;
            _parts = parts;
            foreach (var part in parts)
            {
                part.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName == nameof(EnvironmentEditorFieldRow.Value))
                    {
                        OnPropertyChanged(nameof(Brush));
                        OnPropertyChanged(nameof(Hex));
                    }
                };
            }
        }

        public string Label { get; }

        public Vector3 Color => new((float)_parts[0].Value, (float)_parts[1].Value, (float)_parts[2].Value);

        public string Hex => $"#{Byte(0):X2}{Byte(1):X2}{Byte(2):X2}";

        public IBrush Brush => new SolidColorBrush(global::Avalonia.Media.Color.FromRgb(Byte(0), Byte(1), Byte(2)));

        public void SetColor(Vector3 color)
        {
            _parts[0].Value = color.X;
            _parts[1].Value = color.Y;
            _parts[2].Value = color.Z;
        }

        private byte Byte(int part) => (byte)Math.Round(Math.Clamp(_parts[part].Value, 0, 1) * 255);
    }

    /// <summary>The rows of one tab. The parts of a colour are in <see cref="Colors"/> only.</summary>
    public sealed record EnvironmentEditorTab(
        string Header,
        IReadOnlyList<EnvironmentEditorFieldRow> Fields,
        IReadOnlyList<EnvironmentEditorTextureRow> Textures,
        IReadOnlyList<EnvironmentEditorColorRow> Colors);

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
            : this(kind, WorldSettingsEditorFields.Fields(kind), WorldSettingsEditorFields.Textures(kind), fieldChanged, textureChanged)
        {
        }

        internal EnvironmentFieldSet(
            SettingsEditorKind kind,
            IReadOnlyList<SettingsEditorField> fields,
            IReadOnlyList<SettingsEditorTexture> textures,
            Action<string, float> fieldChanged,
            Action<string, Guid> textureChanged)
        {
            Kind = kind;
            _fieldChanged = fieldChanged;
            _textureChanged = textureChanged;
            var tabs = new List<EnvironmentEditorTab>();
            foreach (var header in fields.Select(field => field.Tab).Concat(textures.Select(texture => texture.Tab)).Distinct())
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

                var colors = FindColors(rows);
                var single = rows.Where(row => IsColorPart(row.Field) == false).ToArray();
                tabs.Add(new EnvironmentEditorTab(header, single, textureRows, colors));
            }

            Tabs = tabs;
        }

        private static bool IsColorPart(SettingsEditorField field) =>
            field.Label.EndsWith(" red", StringComparison.Ordinal) || field.Label.EndsWith(" green", StringComparison.Ordinal)
            || field.Label.EndsWith(" blue", StringComparison.Ordinal);

        private static EnvironmentEditorColorRow[] FindColors(EnvironmentEditorFieldRow[] rows)
        {
            var parts = rows.Where(row => IsColorPart(row.Field)).ToArray();
            return parts.Chunk(3).Select(color => new EnvironmentEditorColorRow(color[0].Label[..^" red".Length], color)).ToArray();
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
                row.Error = string.Empty;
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
                row.Error = LastError;
                return false;
            }

            LastError = null;
            row.Error = string.Empty;
            row.Text = id.ToString("D");
            _textureChanged(row.Texture.Key, id);
            return true;
        }
    }
}
