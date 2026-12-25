using System.Collections.ObjectModel;
using System.Globalization;
using System.Reflection;
using System.Text;
using System.Xml;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>The value editor a setting gets (LLFloaterSettingsDebug::updateControl picks one per type).</summary>
    public enum DebugSettingKind
    {
        Boolean,
        Number,
        Text,
        Choice,
    }

    /// <summary>One ViewerSettings property in the Debug settings list.</summary>
    public sealed class DebugSettingRow : ObservableObject
    {
        private readonly PropertyInfo _property;
        private readonly object? _default;
        private string _valueText = string.Empty;
        private bool _isChanged;

        internal DebugSettingRow(PropertyInfo property, object? defaultValue, string comment)
        {
            _property = property;
            _default = defaultValue;
            Comment = comment;
            var type = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
            IsNullable = Nullable.GetUnderlyingType(property.PropertyType) is not null;
            Kind = type == typeof(bool)
                ? DebugSettingKind.Boolean
                : type.IsEnum
                    ? DebugSettingKind.Choice
                    : type == typeof(string) ? DebugSettingKind.Text : DebugSettingKind.Number;
            TypeName = (type.IsEnum ? type.Name : TypeLabel(type)) + (IsNullable ? "?" : string.Empty);
            Choices = type.IsEnum ? Enum.GetNames(type) : [];
            DefaultText = Format(defaultValue);
        }

        public string Name => _property.Name;
        public string TypeName { get; }
        public string Comment { get; }
        public DebugSettingKind Kind { get; }
        public bool IsNullable { get; }
        public IReadOnlyList<string> Choices { get; }
        public string DefaultText { get; }
        public bool IsBoolean => Kind == DebugSettingKind.Boolean;
        public bool IsChoice => Kind == DebugSettingKind.Choice;
        public bool IsTextual => Kind is DebugSettingKind.Number or DebugSettingKind.Text;

        /// <summary>The current value as text (invariant culture), refreshed from the settings object.</summary>
        public string ValueText { get => _valueText; private set => SetProperty(ref _valueText, value); }

        /// <summary>The value differs from a fresh ViewerSettings (upstream "show changed only" compares to the default).</summary>
        public bool IsChanged
        {
            get => _isChanged;
            private set
            {
                if (SetProperty(ref _isChanged, value))
                {
                    OnPropertyChanged(nameof(Marker));
                }
            }
        }

        /// <summary>The list's first column: "*" for a non-default value (llfloatersettingsdebug.cpp:506).</summary>
        public string Marker => _isChanged ? "*" : string.Empty;

        public override string ToString() => _isChanged ? $"{Name}, changed" : Name;

        public bool BoolValue => _valueText == "True";

        internal void Refresh(ViewerSettings settings)
        {
            var value = _property.GetValue(settings);
            ValueText = Format(value);
            IsChanged = Equals(value, _default) == false;
            OnPropertyChanged(nameof(BoolValue));
        }

        /// <summary>Parses <paramref name="text"/> for this setting's type; an empty text clears a nullable setting.</summary>
        internal bool TryParse(string? text, out object? value)
        {
            value = null;
            var type = Nullable.GetUnderlyingType(_property.PropertyType) ?? _property.PropertyType;
            text = text?.Trim() ?? string.Empty;
            if (IsNullable && text.Length == 0)
            {
                return true;
            }

            if (type == typeof(string))
            {
                value = text;
                return true;
            }

            if (type == typeof(bool))
            {
                if (bool.TryParse(text, out var flag))
                {
                    value = flag;
                    return true;
                }

                return false;
            }

            if (type.IsEnum)
            {
                if (Enum.TryParse(type, text, ignoreCase: true, out var parsed) && Enum.IsDefined(type, parsed!))
                {
                    value = parsed;
                    return true;
                }

                return false;
            }

            try
            {
                value = Convert.ChangeType(text, type, CultureInfo.InvariantCulture);
                return value is not double and not float || double.IsFinite(Convert.ToDouble(value, CultureInfo.InvariantCulture));
            }
            catch (Exception exception) when (exception is FormatException or OverflowException or InvalidCastException)
            {
                return false;
            }
        }

        internal void Write(ViewerSettings settings, object? value) => _property.SetValue(settings, value);

        internal void ResetTo(ViewerSettings settings) => _property.SetValue(settings, _default);

        internal static string Format(object? value) => value switch
        {
            null => string.Empty,
            bool flag => flag ? "True" : "False",
            IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
            _ => value.ToString() ?? string.Empty,
        };

        private static string TypeLabel(Type type) => Type.GetTypeCode(type) switch
        {
            TypeCode.Boolean => "Boolean",
            TypeCode.Int32 => "S32",
            TypeCode.UInt32 => "U32",
            TypeCode.Int64 => "S64",
            TypeCode.UInt64 => "U64",
            TypeCode.Single => "F32",
            TypeCode.Double => "F64",
            TypeCode.Byte => "U8",
            TypeCode.String => "String",
            _ => type.Name,
        };
    }

    /// <summary>
    /// Debug settings (DS1, <c>LLFloaterSettingsDebug</c>, llfloatersettingsdebug.cpp): every simple ViewerSettings value
    /// with its type, comment (the property's doc summary) and default, a search filter, "show changed only", a typed
    /// editor and Reset to default. Writes go through <see cref="MainViewModel.ApplyPreferences"/> so they persist and
    /// reach the live view models; values read once at startup still need a restart, as some upstream settings do.
    /// </summary>
    public sealed class DebugSettingsViewModel : ObservableObject
    {
        /// <summary>Never listed: the protected password and multi-factor proofs.</summary>
        private static readonly HashSet<string> s_hidden = new(StringComparer.Ordinal)
        {
            nameof(ViewerSettings.ProtectedPassword),
            nameof(ViewerSettings.ProtectedSocksProxyPassword),
            nameof(ViewerSettings.ProtectedChatTranslationKey),
            nameof(ViewerSettings.ProtectedMultifactorHashes),
        };

        private static IReadOnlyDictionary<string, string>? s_comments;

        private readonly MainViewModel _owner;
        private readonly List<DebugSettingRow> _all;
        private string _filter = string.Empty;
        private bool _changedOnly;
        private DebugSettingRow? _selected;
        private string _editText = string.Empty;
        private string _status = string.Empty;

        public DebugSettingsViewModel(MainViewModel owner)
        {
            _owner = owner;
            _all = BuildRows(LoadComments());
            foreach (var row in _all)
            {
                row.Refresh(owner.Settings);
            }

            ApplyFilter();
        }

        public ObservableCollection<DebugSettingRow> Rows { get; } = [];

        public int TotalCount => _all.Count;

        public string Filter
        {
            get => _filter;
            set
            {
                if (SetProperty(ref _filter, value ?? string.Empty))
                {
                    ApplyFilter();
                }
            }
        }

        public bool ChangedOnly
        {
            get => _changedOnly;
            set
            {
                if (SetProperty(ref _changedOnly, value))
                {
                    ApplyFilter();
                }
            }
        }

        public DebugSettingRow? Selected
        {
            get => _selected;
            set
            {
                if (SetProperty(ref _selected, value))
                {
                    EditText = value?.ValueText ?? string.Empty;
                    Status = string.Empty;
                    OnPropertyChanged(nameof(HasSelection));
                }
            }
        }

        public bool HasSelection => _selected is not null;

        /// <summary>The text/number editor's buffer; committed with <see cref="CommitEdit"/>.</summary>
        public string EditText { get => _editText; set => SetProperty(ref _editText, value ?? string.Empty); }

        public string Status { get => _status; private set => SetProperty(ref _status, value); }

        public bool SelectByName(string name)
        {
            var row = _all.FirstOrDefault(candidate => string.Equals(candidate.Name, name, StringComparison.OrdinalIgnoreCase));
            if (row is null)
            {
                return false;
            }

            if (Rows.Contains(row) == false)
            {
                Filter = string.Empty;
                ChangedOnly = false;
            }

            Selected = row;
            return true;
        }

        /// <summary>Parses and writes <see cref="EditText"/> (or <paramref name="text"/>) into the selected setting.</summary>
        public bool CommitEdit(string? text = null)
        {
            if (_selected is not { } row)
            {
                return false;
            }

            text ??= EditText;
            if (row.TryParse(text, out var value) == false)
            {
                Status = $"\"{text}\" is not a valid {row.TypeName} value.";
                return false;
            }

            row.Write(_owner.Settings, value);
            Applied(row, $"{row.Name} set to {DebugSettingRow.Format(value)}.");
            return true;
        }

        public void SetBoolean(bool value)
        {
            if (_selected is { Kind: DebugSettingKind.Boolean } row && row.BoolValue != value)
            {
                row.Write(_owner.Settings, value);
                Applied(row, $"{row.Name} set to {value}.");
            }
        }

        public void SetChoice(string? name)
        {
            if (_selected is { Kind: DebugSettingKind.Choice } row && name is not null && name != row.ValueText)
            {
                CommitEdit(name);
            }
        }

        public void ResetSelected()
        {
            if (_selected is not { } row)
            {
                return;
            }

            row.ResetTo(_owner.Settings);
            Applied(row, $"{row.Name} reset to its default.");
        }

        public object Snapshot() => new
        {
            total = TotalCount,
            shown = Rows.Count,
            Filter,
            ChangedOnly,
            changed = _all.Where(row => row.IsChanged).Select(row => row.Name).ToArray(),
            selected = _selected is { } row
                ? new { row.Name, row.TypeName, row.ValueText, row.DefaultText, row.IsChanged, row.Comment, kind = row.Kind.ToString() }
                : null,
            firstRows = Rows.Take(30).Select(row => new { row.Name, row.TypeName, row.ValueText }).ToArray(),
            Status,
        };

        private void Applied(DebugSettingRow row, string message)
        {
            _owner.ApplyPreferences();
            _owner.NotifySettingChanged(row.Name);
            foreach (var candidate in _all)
            {
                candidate.Refresh(_owner.Settings);
            }

            EditText = row.ValueText;
            Status = message;
            if (_changedOnly)
            {
                ApplyFilter();
            }

            DiagnosticsHub.Record("debug-settings", message, new { row.Name, row.ValueText, row.IsChanged });
        }

        private void ApplyFilter()
        {
            var keep = _selected;
            Rows.Clear();
            foreach (var row in _all)
            {
                if ((_changedOnly == false || row.IsChanged)
                    && (_filter.Length == 0 || row.Name.Contains(_filter, StringComparison.OrdinalIgnoreCase)))
                {
                    Rows.Add(row);
                }
            }

            // Clearing Rows makes a bound ListBox push a null selection back; keep the row when it is still listed.
            Selected = keep is not null && Rows.Contains(keep) ? keep : null;
        }

        internal static bool IsListed(PropertyInfo property)
        {
            if (property.CanRead == false || property.CanWrite == false || property.GetIndexParameters().Length != 0
                || s_hidden.Contains(property.Name) || property.SetMethod?.IsPublic != true)
            {
                return false;
            }

            var type = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
            return type.IsEnum || type == typeof(string) || (type.IsPrimitive && type != typeof(char) && type != typeof(IntPtr) && type != typeof(UIntPtr));
        }

        internal static List<DebugSettingRow> BuildRows(IReadOnlyDictionary<string, string> comments)
        {
            var defaults = new ViewerSettings();
            return typeof(ViewerSettings)
                .GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Where(IsListed)
                .OrderBy(property => property.Name, StringComparer.OrdinalIgnoreCase)
                .Select(property => new DebugSettingRow(
                    property,
                    property.GetValue(defaults),
                    comments.TryGetValue(property.Name, out var comment) ? comment : string.Empty))
                .ToList();
        }

        /// <summary>
        /// The ViewerSettings property summaries from the build's XML documentation file, read once with a streaming reader
        /// that keeps only those members (the file covers the whole assembly).
        /// </summary>
        internal static IReadOnlyDictionary<string, string> LoadComments()
        {
            if (s_comments is { } cached)
            {
                return cached;
            }

            var comments = new Dictionary<string, string>(StringComparer.Ordinal);
            var path = Path.Combine(AppContext.BaseDirectory, "LibFopSLop.Avalonia.xml");
            const string prefix = "P:LibFopSLop.Avalonia.Services.ViewerSettings.";
            try
            {
                using var reader = XmlReader.Create(path, new XmlReaderSettings { IgnoreWhitespace = false, DtdProcessing = DtdProcessing.Ignore });
                while (reader.ReadToFollowing("member"))
                {
                    var name = reader.GetAttribute("name");
                    if (name is null || name.StartsWith(prefix, StringComparison.Ordinal) == false)
                    {
                        continue;
                    }

                    using var member = reader.ReadSubtree();
                    if (member.ReadToFollowing("summary"))
                    {
                        comments[name[prefix.Length..]] = SummaryText(member);
                    }
                }
            }
            catch (Exception exception) when (exception is IOException or XmlException or UnauthorizedAccessException)
            {
            }

            return s_comments = comments;
        }

        /// <summary>The summary's text with &lt;see cref&gt;/&lt;c&gt; content inlined and whitespace collapsed.</summary>
        private static string SummaryText(XmlReader summary)
        {
            var text = new StringBuilder();
            var depth = summary.Depth;
            while (summary.Read() && summary.Depth > depth)
            {
                if (summary.NodeType is XmlNodeType.Text or XmlNodeType.CDATA or XmlNodeType.Whitespace or XmlNodeType.SignificantWhitespace)
                {
                    text.Append(summary.Value);
                }
                else if (summary.NodeType == XmlNodeType.Element && summary.GetAttribute("cref") is { } cref)
                {
                    text.Append(cref[(cref.LastIndexOf('.') + 1)..]);
                }
                else if (summary.NodeType == XmlNodeType.Element && summary.GetAttribute("langword") is { } word)
                {
                    text.Append(word);
                }
            }

            return string.Join(' ', text.ToString().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        }
    }
}
