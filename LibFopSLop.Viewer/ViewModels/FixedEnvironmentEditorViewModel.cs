using System.Collections.ObjectModel;
using System.Globalization;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.World;
using LibFopSLop.Client;
using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>
    /// The fixed sky / water editor (EV2, <c>LLFloaterFixedEnvironment</c>, floater_fixedenvironment.xml): a name, the
    /// sky's Atmosphere &amp; Lighting / Clouds / Sun &amp; Moon tabs or the water's two tabs, live preview on the local
    /// layer, and the flyout actions Save (modifiable inventory item), Save As (new item in Settings) and Apply only to
    /// myself. Closing without Apply returns the local environment to what it was (the ENV_EDIT layer is dropped).
    /// Parcel and region apply are not offered (this viewer never changes land).
    /// </summary>
    public sealed class FixedEnvironmentEditorViewModel : ObservableObject
    {
        private const uint PermissionModify = 0x4000;
        private const uint PermissionCopy = 0x8000;

        private readonly MainViewModel _owner;
        private string _name;
        private string _status = string.Empty;
        private InventoryItem? _item;
        private InventorySource _source;
        private ObjectItemTarget? _inObject;
        private bool _busy;
        private bool _dirty;
        private bool _applied;
        private bool _active;

        /// <summary>The session, for the pickers of the window.</summary>
        internal MainViewModel Session => _owner;

        public FixedEnvironmentEditorViewModel(MainViewModel owner, SettingsEditorKind kind, InventoryItem? item = null, InventorySource source = InventorySource.Personal, ObjectItemTarget? inObject = null)
        {
            _owner = owner;
            Kind = kind;
            _item = item;
            _source = source;
            _inObject = inObject;
            _name = item?.Name ?? (kind == SettingsEditorKind.Sky ? "New Sky" : "New Water");
            Fields = new EnvironmentFieldSet(kind, OnFieldChanged, OnTextureChanged, _owner.MayShowAssetId);
            SaveCommand = new AsyncRelayCommand(() => SaveAsync(saveAs: false), () => CanSave);
            SaveAsCommand = new AsyncRelayCommand(() => SaveAsync(saveAs: true), () => CanSaveAs);
            ApplyLocalCommand = new RelayCommand(ApplyLocal, () => _active);
        }

        public SettingsEditorKind Kind { get; }

        public string Title => Kind == SettingsEditorKind.Sky ? "Fixed environment: sky" : "Fixed environment: water";

        /// <summary>The panels (shared with the day cycle editor's keyframe panels).</summary>
        public EnvironmentFieldSet Fields { get; }

        public IReadOnlyList<EnvironmentEditorTab> Tabs => Fields.Tabs;

        public AsyncRelayCommand SaveCommand { get; }

        public AsyncRelayCommand SaveAsCommand { get; }

        public RelayCommand ApplyLocalCommand { get; }

        /// <summary>Asks for the Save As name (SaveSettingAs notification); null cancels.</summary>
        public Func<string, Task<string?>>? PromptNameAsync { get; set; }

        public string Name
        {
            get => _name;
            set
            {
                if (SetProperty(ref _name, value ?? string.Empty))
                {
                    _dirty = true;
                    _owner.RenameEditedEnvironment(_name);
                    RaiseCommands();
                }
            }
        }

        public string Status { get => _status; private set => SetProperty(ref _status, value); }

        public bool IsActive => _active;

        public bool IsDirty => _dirty;

        public InventoryItem? Item => _item;

        /// <summary>ACTION_SAVE: an inventory item this agent may modify (refresh(), llfloaterfixedenvironment.cpp:168).</summary>
        public bool CanSave => _active && _busy == false && _item is not null && _source == InventorySource.Personal
            && ((_item.OwnerMask ?? PermissionModify) & PermissionModify) != 0 && _name.Trim().Length > 0;

        /// <summary>ACTION_SAVEAS: needs copy permission on the source item (or no item).</summary>
        public bool CanSaveAs => _active && _busy == false && (_item is null || ((_item.OwnerMask ?? PermissionCopy) & PermissionCopy) != 0);

        /// <summary>Loads the item's document (or captures the current sky/water) into the local layer and the controls.</summary>
        public async Task<bool> BeginAsync()
        {
            LlsdXml.Map? frame = null;
            if (_item is { } item)
            {
                Status = $"Loading {item.Name}…";
                try
                {
                    frame = await _owner.LoadEnvironmentSettingsAsync(item, _source, _inObject).ConfigureAwait(true);
                }
                catch (Exception exception) when (exception is GridException or ObjectException or FormatException or InvalidOperationException or HttpRequestException or OperationCanceledException)
                {
                    Status = $"Could not load {item.Name}: {ErrorText.Describe(exception)}";
                    return false;
                }

                if (frame is null || string.Equals(SettingsCodec.ReadType(frame), WorldSettingsEditorFields.TypeName(Kind), StringComparison.OrdinalIgnoreCase) == false)
                {
                    Status = $"{item.Name} is not a {WorldSettingsEditorFields.TypeName(Kind)} setting.";
                    return false;
                }
            }

            if (_owner.BeginEnvironmentEdit(Kind, frame, _name) is not { } edited)
            {
                Status = "No environment has loaded yet; try again in a moment.";
                return false;
            }

            _active = true;
            Load(edited);
            Status = _item is null ? "Editing a copy of the current environment. Save As stores it in inventory." : $"Editing {_item.Name}.";
            RaiseCommands();
            return true;
        }

        /// <summary>Writes one slider value into the edited frame (live preview).</summary>
        public bool SetValue(string id, double value) => Fields.SetValue(id, value);

        public bool SetTexture(string key, string text)
        {
            var ok = Fields.SetTexture(key, text);
            if (ok == false && Fields.LastError is { } error)
            {
                Status = error;
            }

            return ok;
        }

        public float? GetValue(string id) =>
            _owner.GetEditedEnvironmentFrame(Kind) is { } frame && Fields.Contains(id) ? WorldSettingsEditorFields.Get(Kind, frame, id) : null;

        /// <summary>Apply only to myself (ACTION_APPLY_LOCAL): the edited frame stays as the local environment after closing.</summary>
        public void ApplyLocal()
        {
            if (_active == false)
            {
                return;
            }

            _applied = true;
            Status = "Applied to yourself; it stays after the editor closes.";
            DiagnosticsHub.Record("environment-editor", Status, new { kind = Kind.ToString(), name = _name });
        }

        /// <summary>Ends the edit (window closing): restores the previous local environment unless applied.</summary>
        public void Close()
        {
            if (_active)
            {
                _active = false;
                _owner.EndEnvironmentEdit(_applied);
            }
        }

        public async Task<bool> SaveAsync(bool saveAs)
        {
            if ((saveAs ? CanSaveAs : CanSave) == false || _owner.GetEditedEnvironmentFrame(Kind) is not { } frame)
            {
                return false;
            }

            var name = _name.Trim();
            if (saveAs)
            {
                // SaveSettingAs asks for the new item's name, seeded with the settings name.
                var asked = PromptNameAsync is null ? name : await PromptNameAsync(name).ConfigureAwait(true);
                if (string.IsNullOrWhiteSpace(asked))
                {
                    return false;
                }

                name = asked.Trim();
            }

            _busy = true;
            RaiseCommands();
            Status = $"Saving {name}…";
            try
            {
                var item = await _owner.SaveEnvironmentSettingsAsync(Kind, frame, name, saveAs ? null : _item, _inObject).ConfigureAwait(true);
                _item = item;
                _source = InventorySource.Personal;
                _inObject = saveAs ? null : _inObject;
                _name = item.Name;
                _owner.RenameEditedEnvironment(_name);
                OnPropertyChanged(nameof(Name));
                OnPropertyChanged(nameof(Item));
                _dirty = false;
                Status = saveAs ? $"Saved as {item.Name} in your Settings folder." : $"Saved {item.Name}.";
                DiagnosticsHub.Record("environment-editor", Status, new { kind = Kind.ToString(), item.Name, itemId = item.Id, item.AssetId });
                return true;
            }
            catch (Exception exception) when (exception is GridException or ObjectException or InvalidOperationException or HttpRequestException or TimeoutException or OperationCanceledException)
            {
                Status = $"Could not save {name}: {ErrorText.Describe(exception)}";
                DiagnosticsHub.Record("environment-editor", "Save failed.", new { kind = Kind.ToString(), name, error = exception.Message });
                return false;
            }
            finally
            {
                _busy = false;
                RaiseCommands();
            }
        }

        public object Snapshot() => new
        {
            kind = Kind.ToString(),
            Name,
            active = _active,
            dirty = _dirty,
            applied = _applied,
            item = _item is null ? null : new { _item.Id, _item.Name, _item.AssetId, flags = _item.Flags },
            CanSave,
            CanSaveAs,
            Status,
            tabs = Tabs.Select(tab => tab.Header).ToArray(),
            values = Fields.Values(),
            textures = Fields.TextureValues(),
            localEnvironment = _owner.LocalEnvironmentName,
        };

        private void OnFieldChanged(string id, float value)
        {
            if (_active == false || _owner.GetEditedEnvironmentFrame(Kind) is not { } frame)
            {
                return;
            }

            _owner.SetEditedEnvironmentFrame(Kind, WorldSettingsEditorFields.Set(Kind, frame, id, value));
            MarkDirty();
        }

        private void OnTextureChanged(string key, Guid id)
        {
            if (_active == false || _owner.GetEditedEnvironmentFrame(Kind) is not { } frame)
            {
                return;
            }

            _owner.SetEditedEnvironmentFrame(Kind, WorldSettingsEditorFields.SetTexture(frame, key, id), texturesChanged: true);
            MarkDirty();
        }

        private void Load(LlsdXml.Map frame) => Fields.Load(frame);

        private void MarkDirty()
        {
            if (_dirty == false)
            {
                _dirty = true;
                RaiseCommands();
            }
        }

        private void RaiseCommands()
        {
            OnPropertyChanged(nameof(CanSave));
            OnPropertyChanged(nameof(CanSaveAs));
            OnPropertyChanged(nameof(IsActive));
            OnPropertyChanged(nameof(IsDirty));
            SaveCommand.RaiseCanExecuteChanged();
            SaveAsCommand.RaiseCanExecuteChanged();
            ApplyLocalCommand.RaiseCanExecuteChanged();
        }
    }
}
