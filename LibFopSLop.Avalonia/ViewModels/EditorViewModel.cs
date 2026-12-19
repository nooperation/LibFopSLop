using System.Collections.ObjectModel;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    public enum EditorKind
    {
        Notecard,
        Script,
    }

    /// <summary>A script inside an object (LLLiveLSLEditor): the object, and what its contents listing reported.</summary>
    public sealed record ObjectScriptTarget(Guid ObjectId, string ObjectName, string? Runtime, bool? Running);

    /// <summary>One entry of the compile-target combo (panel_script_ed.xml:245-257).</summary>
    public sealed record ScriptCompileTarget(string Value, string Label)
    {
        public override string ToString() => Label;
    }

    /// <summary>
    /// Reads and saves one notecard or script: from personal inventory, or (with an <see cref="ObjectScriptTarget"/>) a
    /// script inside an object with Running and Reset as LLLiveLSLEditor offers them.
    /// </summary>
    public sealed class EditorViewModel : ObservableObject
    {
        private readonly MainViewModel _owner;
        private string _text = string.Empty;
        private string _status = "Loading…";
        private string _errorMessage = string.Empty;
        private bool _isBusy;
        private bool _canSave;

        public EditorViewModel(MainViewModel owner, Guid itemId, string name, EditorKind kind, InventorySource source, ObjectScriptTarget? live = null)
        {
            _owner = owner;
            ItemId = itemId;
            ItemName = name;
            Kind = kind;
            Source = source;
            Live = live;
            _canSave = source == InventorySource.Personal || live is not null;
            _isRunning = live?.Running ?? false;
            SaveCommand = new AsyncRelayCommand(SaveAsync, () => CanSave && !IsBusy, ReportError);
            ReloadCommand = new AsyncRelayCommand(LoadAsync, () => !IsBusy, ReportError);
            ResetCommand = new AsyncRelayCommand(ResetAsync, () => Live is not null && !IsBusy, ReportError);
            CompileTargets = BuildCompileTargets(live?.Runtime);
            _compileTarget = PickCompileTarget(CompileTargets, live?.Runtime);
        }

        /// <summary>The object holding the script, or null for a personal inventory item.</summary>
        public ObjectScriptTarget? Live { get; }

        /// <summary>A script inside an object: Running and Reset are offered.</summary>
        public bool IsLive => Live is not null;

        // ---- Compile target, Running, Reset (LLLiveLSLEditor) ------------------------------------------------------

        private ScriptCompileTarget _compileTarget;
        private bool _isRunning;
        private bool _applyingRunning;

        public IReadOnlyList<ScriptCompileTarget> CompileTargets { get; }

        /// <summary>The compile target sent with a save ("mono" unless the item says otherwise).</summary>
        public ScriptCompileTarget CompileTarget
        {
            get => _compileTarget;
            set
            {
                if (value is not null)
                {
                    SetProperty(ref _compileTarget, value);
                }
            }
        }

        /// <summary>
        /// LSL on Mono and LSL Legacy always; a Lua target only when the item already uses one, since those need a Lua
        /// region (set_compile_target, llpreviewscript.cpp:157-166).
        /// </summary>
        internal static IReadOnlyList<ScriptCompileTarget> BuildCompileTargets(string? runtime)
        {
            var targets = new List<ScriptCompileTarget> { new("mono", "LSL on Mono (recommended)"), new("lsl2", "LSL Legacy") };
            if (runtime is "lsl-luau" or "luau")
            {
                targets.Add(new(runtime, runtime == "luau" ? "Lua" : "LSL on Lua"));
            }

            return targets;
        }

        /// <summary>The item's runtime picks the target; no runtime means Mono (llpreviewscript.cpp:2481-2498).</summary>
        internal static ScriptCompileTarget PickCompileTarget(IReadOnlyList<ScriptCompileTarget> targets, string? runtime)
        {
            foreach (var target in targets)
            {
                if (string.Equals(target.Value, runtime, StringComparison.Ordinal))
                {
                    return target;
                }
            }

            return targets[0];
        }

        /// <summary>
        /// The Running checkbox: a change sends SetScriptRunning at once and reverts when it fails
        /// (onRunningCheckboxClicked, llpreviewscript.cpp:2504-2524); a save sends it as the running flag.
        /// </summary>
        public bool IsRunning
        {
            get => _isRunning;
            set
            {
                if (SetProperty(ref _isRunning, value) && _applyingRunning == false && Live is not null)
                {
                    _ = ApplyRunningAsync(value);
                }
            }
        }

        public AsyncRelayCommand ResetCommand { get; }

        private void SetRunningQuietly(bool running)
        {
            _applyingRunning = true;
            try
            {
                IsRunning = running;
            }
            finally
            {
                _applyingRunning = false;
            }
        }

        private async Task ApplyRunningAsync(bool running)
        {
            if (Live is not { } live || _owner.Client is not { } client)
            {
                SetRunningQuietly(!running);
                return;
            }

            try
            {
                var state = await client.Objects.SetScriptRunningAsync(live.ObjectId, ItemId, running, _owner.SessionToken).ConfigureAwait(true);
                SetRunningQuietly(state.Running);
                Status = state.Running ? "Script running." : "Script stopped.";
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                // CouldNotStartStopScript.
                SetRunningQuietly(!running);
                ErrorMessage = $"Could not start or stop the script: {ErrorText.Describe(exception)}";
            }
        }

        /// <summary>onReset (llpreviewscript.cpp:2526-2543): ScriptReset to the object's region.</summary>
        private async Task ResetAsync()
        {
            if (Live is not { } live || _owner.Client is not { } client)
            {
                return;
            }

            await client.Objects.RequestScriptResetAsync(live.ObjectId, ItemId, _owner.SessionToken).ConfigureAwait(true);
            Status = "Script reset.";
        }

        public Guid ItemId { get; }
        public string ItemName { get; }
        public EditorKind Kind { get; }
        public InventorySource Source { get; }
        public string WindowTitle => Live is { } live
            ? $"Script — {ItemName} (in {live.ObjectName})"
            : $"{(Kind == EditorKind.Notecard ? "Notecard" : "Script")} — {ItemName}";
        public bool IsScript => Kind == EditorKind.Script;

        public string Text
        {
            get => _text;
            set => SetProperty(ref _text, value);
        }

        public string Status
        {
            get => _status;
            private set => SetProperty(ref _status, value);
        }

        public string ErrorMessage
        {
            get => _errorMessage;
            private set
            {
                if (SetProperty(ref _errorMessage, value))
                {
                    OnPropertyChanged(nameof(HasError));
                }
            }
        }

        public bool HasError => ErrorMessage.Length > 0;

        public bool IsBusy
        {
            get => _isBusy;
            private set
            {
                if (SetProperty(ref _isBusy, value))
                {
                    SaveCommand.RaiseCanExecuteChanged();
                    ReloadCommand.RaiseCanExecuteChanged();
                    ResetCommand?.RaiseCanExecuteChanged();
                }
            }
        }

        public bool CanSave
        {
            get => _canSave;
            private set
            {
                if (SetProperty(ref _canSave, value))
                {
                    SaveCommand.RaiseCanExecuteChanged();
                }
            }
        }

        public AsyncRelayCommand SaveCommand { get; }
        public AsyncRelayCommand ReloadCommand { get; }

        // ---- Script editor (LLScriptEdCore) --------------------------------------------------------------------

        private string _compileStatus = string.Empty;
        private string _cursorText = string.Empty;
        private bool _isSearchOpen;
        private bool _isGotoOpen;
        private string _searchText = string.Empty;
        private string _replaceText = string.Empty;
        private string _gotoLineText = string.Empty;

        /// <summary>The compiler's messages from the last save (mErrorList); a row with a position jumps there.</summary>
        public ObservableCollection<ScriptErrorRow> Errors { get; } = [];

        /// <summary>The error list's comment text: "Compile successful!", "Save complete." (callbackLSLCompileSucceeded).</summary>
        public string CompileStatus
        {
            get => _compileStatus;
            private set => SetProperty(ref _compileStatus, value);
        }

        /// <summary>"Line N, Column M" (CursorPos, 0-based for LSL) while the text has focus, empty otherwise.</summary>
        public string CursorText
        {
            get => _cursorText;
            private set => SetProperty(ref _cursorText, value);
        }

        public bool IsSearchOpen
        {
            get => _isSearchOpen;
            set => SetProperty(ref _isSearchOpen, value);
        }

        public bool IsGotoOpen
        {
            get => _isGotoOpen;
            set => SetProperty(ref _isGotoOpen, value);
        }

        public string SearchText
        {
            get => _searchText;
            set => SetProperty(ref _searchText, value ?? string.Empty);
        }

        public string ReplaceText
        {
            get => _replaceText;
            set => SetProperty(ref _replaceText, value ?? string.Empty);
        }

        public string GotoLineText
        {
            get => _gotoLineText;
            set => SetProperty(ref _gotoLineText, value ?? string.Empty);
        }

        /// <summary>LSLFindCaseInsensitivity, saved with the viewer settings.</summary>
        public bool CaseInsensitive
        {
            get => _owner.Settings.LslFindCaseInsensitive;
            set
            {
                if (_owner.Settings.LslFindCaseInsensitive != value)
                {
                    _owner.Settings.LslFindCaseInsensitive = value;
                    _owner.Settings.Save();
                    OnPropertyChanged();
                }
            }
        }

        /// <summary>Updates the line/column readout; the window calls it on caret moves while the text has focus.</summary>
        public void UpdateCursor(int caretIndex, bool focused)
        {
            if (focused == false)
            {
                CursorText = string.Empty;
                return;
            }

            var (line, column) = ScriptEditorText.LineColumnOf(Text, caretIndex);
            CursorText = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"Line {line}, Column {column}");
        }

        /// <summary>Replaces the text from a file (loadScriptFromFile): only when the file has something in it.</summary>
        public bool LoadFromFileText(string fileText)
        {
            var text = ScriptEditorText.NormalizeLoadedScript(fileText);
            if (text.Length == 0)
            {
                return false;
            }

            Text = text;
            Status = "Loaded from file. Save to compile it.";
            return true;
        }

        private void ShowCompileResult(bool compiled, IReadOnlyList<string> errors)
        {
            Errors.Clear();
            if (compiled)
            {
                CompileStatus = "Save complete.";
                return;
            }

            CompileStatus = string.Empty;
            foreach (var error in errors)
            {
                Errors.Add(ScriptEditorText.ToErrorRow(error));
            }
        }

        public async Task LoadAsync()
        {
            var client = _owner.Client;
            if (client is null)
            {
                ErrorMessage = "Sign in to Second Life first.";
                return;
            }

            IsBusy = true;
            ErrorMessage = string.Empty;
            Status = Kind == EditorKind.Notecard ? "Reading notecard…" : "Reading script…";
            try
            {
                if (Live is { } liveTarget)
                {
                    // LLLiveLSLEditor::loadAsset: the source through the task inventory, then the running/Mono state.
                    var liveScript = await client.Objects.GetScriptSourceAsync(liveTarget.ObjectId, ItemId, _owner.SessionToken).ConfigureAwait(true);
                    Text = liveScript.Source;
                    Errors.Clear();
                    CompileStatus = string.Empty;
                    var state = await client.Objects.GetScriptStateAsync(liveTarget.ObjectId, ItemId, _owner.SessionToken).ConfigureAwait(true);
                    SetRunningQuietly(state.Running);
                    if (liveTarget.Runtime is null && state.Mono is { } mono)
                    {
                        CompileTarget = CompileTargets[mono ? 0 : 1];
                    }

                    Status = state.Running ? "Script loaded (running)." : "Script loaded (not running).";
                    return;
                }

                if (Source != InventorySource.Personal)
                {
                    Text = "Library items are read-only in this viewer.";
                    CanSave = false;
                    Status = "Library item.";
                    return;
                }

                if (Kind == EditorKind.Notecard)
                {
                    var notecard = await client.Inventory.GetNotecardAsync(ItemId, _owner.SessionToken).ConfigureAwait(true);
                    Text = notecard.Text;
                    if (notecard.AssetId == Guid.Empty)
                    {
                        Status = "New notecard. Save to create its first asset.";
                    }
                    else if (notecard.HasUnparsedEmbeddedItems)
                    {
                        CanSave = false;
                        Status = "Notecard loaded read-only: its embedded-item block could not be decoded.";
                    }
                    else
                    {
                        Status = "Notecard loaded.";
                    }
                }
                else
                {
                    var script = await client.Inventory.GetScriptSourceAsync(ItemId, _owner.SessionToken).ConfigureAwait(true);
                    Text = script.Source;
                    Errors.Clear();
                    CompileStatus = string.Empty;
                    Status = "Script loaded.";
                }
            }
            catch (Exception exception)
            {
                ErrorMessage = ErrorText.Describe(exception);
                Status = "Could not load the item.";
                _owner.Announcer.Announce(ErrorMessage, AnnouncementPriority.Assertive);
            }
            finally
            {
                IsBusy = false;
            }
        }

        private async Task SaveAsync()
        {
            var client = _owner.Client;
            if (client is null)
            {
                return;
            }

            IsBusy = true;
            ErrorMessage = string.Empty;
            Status = "Saving…";
            try
            {
                if (Kind == EditorKind.Notecard)
                {
                    await client.Inventory.SaveNotecardAsync(ItemId, Text, _owner.SessionToken).ConfigureAwait(true);
                    Status = "Notecard saved.";
                    _owner.Announcer.Announce("Notecard saved.", AnnouncementPriority.Polite);
                }
                else
                {
                    var (compiled, errors) = Live is { } liveTarget
                        ? await UploadLiveAsync(client, liveTarget).ConfigureAwait(true)
                        : await UploadPersonalAsync(client).ConfigureAwait(true);
                    var result = (Compiled: compiled, Errors: errors);
                    ShowCompileResult(result.Compiled, result.Errors);
                    FirstErrorReady?.Invoke(this, EventArgs.Empty);
                    if (result.Compiled)
                    {
                        Status = "Script compiled and saved.";
                        _owner.Announcer.Announce("Script compiled and saved.", AnnouncementPriority.Polite);
                    }
                    else
                    {
                        // The messages go to the error list; the banner only says why nothing compiled.
                        ErrorMessage = result.Errors.Count == 0 ? "The script did not compile." : string.Empty;
                        Status = result.Errors.Count == 1 ? "Script did not compile: 1 error." : $"Script did not compile: {result.Errors.Count} errors.";
                        _owner.Announcer.Announce("The script did not compile. See the errors in the editor.", AnnouncementPriority.Assertive);
                    }
                }
            }
            catch (Exception exception)
            {
                ErrorMessage = ErrorText.Describe(exception);
                Status = "Could not save the item.";
                _owner.Announcer.Announce(ErrorMessage, AnnouncementPriority.Assertive);
            }
            finally
            {
                IsBusy = false;
            }
        }

        private async Task<(bool Compiled, IReadOnlyList<string> Errors)> UploadPersonalAsync(SecondLifeClient client)
        {
            var result = await client.Inventory.UploadScriptAsync(ItemId, Text, CompileTarget.Value, _owner.SessionToken).ConfigureAwait(true);
            return (result.Compiled, result.Errors);
        }

        /// <summary>LLLiveLSLEditor::saveIfNeeded (llpreviewscript.cpp:2684-2700): the running checkbox goes with the upload.</summary>
        private async Task<(bool Compiled, IReadOnlyList<string> Errors)> UploadLiveAsync(SecondLifeClient client, ObjectScriptTarget live)
        {
            var result = await client.Objects.UploadScriptAsync(live.ObjectId, ItemId, Text, IsRunning, CompileTarget.Value, Guid.Empty, _owner.SessionToken).ConfigureAwait(true);
            if (result.State is { } state)
            {
                SetRunningQuietly(state.Running);
            }

            return (result.Compiled, result.Errors);
        }

        /// <summary>A file load or save failed in the window.</summary>
        public void ReportFileError(string message)
        {
            ErrorMessage = message;
        }

        /// <summary>A save finished with compiler output: the window selects the first error (selectFirstError).</summary>
        public event EventHandler? FirstErrorReady;

        private void ReportError(Exception exception)
        {
            ErrorMessage = ErrorText.Describe(exception);
        }
    }
}
