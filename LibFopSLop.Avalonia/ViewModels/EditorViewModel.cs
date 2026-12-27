using System.Collections.ObjectModel;
using LibFopSLop.Avalonia.Scripting;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    public enum EditorKind
    {
        Notecard,
        Script,
    }

    /// <summary>A script or notecard inside an object: the object, and what its contents listing reported.</summary>
    public sealed record ObjectScriptTarget(Guid ObjectId, string ObjectName, string? Runtime, bool? Running)
    {
        /// <summary>False opens the item without Save (LLPreview::canModify: the object's and the item's modify right).</summary>
        public bool CanSave { get; init; } = true;
    }

    /// <summary>One entry of the compile-target combo (panel_script_ed.xml:245-257).</summary>
    public sealed record ScriptCompileTarget(string Value, string Label)
    {
        public override string ToString() => Label;
    }

    /// <summary>
    /// Reads and saves one notecard or script: from personal inventory, or (with an <see cref="ObjectScriptTarget"/>) a
    /// script inside an object with Running and Reset as LLLiveLSLEditor offers them.
    /// </summary>
    public sealed partial class EditorViewModel : ObservableObject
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
            _canSave = live?.CanSave ?? source == InventorySource.Personal;
            _isRunning = live?.Running ?? false;
            SaveCommand = new AsyncRelayCommand(SaveAsync, () => CanSave && !IsBusy, ReportError);
            ReloadCommand = new AsyncRelayCommand(ReloadAsync, () => !IsBusy, ReportError);
            ResetCommand = new AsyncRelayCommand(ResetAsync, () => IsLive && !IsBusy, ReportError);
            CompileTargets = BuildCompileTargets(live?.Runtime);
            _compileTarget = PickCompileTarget(CompileTargets, live?.Runtime);
        }

        /// <summary>The object holding the script or notecard, or null for a personal inventory item.</summary>
        public ObjectScriptTarget? Live { get; }

        /// <summary>A script inside an object: Running and Reset are offered.</summary>
        public bool IsLive => Live is not null && Kind == EditorKind.Script;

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
                    var wasLuau = IsLuauLanguage;
                    if (SetProperty(ref _compileTarget, value) && wasLuau != IsLuauLanguage && _keywords is not null)
                    {
                        // setLuauLanguage on a target change (llpreviewscript.cpp:2098-2099) reloads the keywords.
                        _ = LoadKeywordsAsync();
                    }
                }
            }
        }

        // ---- Syntax colouring, Insert and keyword help (LLScriptEdCore::processKeywords / updateDynamicHelp) ------

        private ScriptKeywords? _keywords;
        private ScriptKeywordOrigin _keywordOrigin;
        private string _keywordHelp = string.Empty;
        private int _keywordLoad;

        /// <summary>The "luau" target colours and inserts SLua keywords; every other target uses LSL.</summary>
        public bool IsLuauLanguage => string.Equals(CompileTarget.Value, "luau", StringComparison.Ordinal);

        /// <summary>The keyword set the script text is coloured with; null until loaded and for notecards.</summary>
        public ScriptKeywords? Keywords
        {
            get => _keywords;
            private set
            {
                if (SetProperty(ref _keywords, value))
                {
                    OnPropertyChanged(nameof(InsertList));
                    OnPropertyChanged(nameof(HasKeywords));
                }
            }
        }

        public bool HasKeywords => _keywords is not null;

        /// <summary>Whether the keywords came from the region or the bundled defaults.</summary>
        public ScriptKeywordOrigin KeywordOrigin => _keywordOrigin;

        /// <summary>The Insert list: functions, then the other keywords (llpreviewscript.cpp:592-618).</summary>
        public IReadOnlyList<string> InsertList => _keywords?.InsertList ?? [];

        /// <summary>The tooltip of the keyword at the cursor; the official live help shows that keyword's wiki page.</summary>
        public string KeywordHelp
        {
            get => _keywordHelp;
            private set => SetProperty(ref _keywordHelp, value);
        }

        /// <summary>Loads the keyword set for the current language; a later call wins over an earlier one.</summary>
        public async Task LoadKeywordsAsync()
        {
            if (IsScript == false)
            {
                return;
            }

            var load = ++_keywordLoad;
            var (keywords, origin) = await ScriptKeywordSource.ResolveAsync(_owner.Client, IsLuauLanguage, _owner.SessionToken).ConfigureAwait(true);
            if (load != _keywordLoad)
            {
                return;
            }

            _keywordOrigin = origin;
            Keywords = keywords;
            DiagnosticsHub.Record("script-editor", "Script keywords loaded.", new { itemId = ItemId, luau = keywords.IsLuau, origin = origin.ToString(), count = keywords.Count });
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

        /// <summary>The main view model, for windows the editor opens (embedded item previews and profiles).</summary>
        public MainViewModel Owner => _owner;

        public string ItemName { get; }
        public EditorKind Kind { get; }
        public InventorySource Source { get; }
        public string WindowTitle => (IsDirty ? "• " : string.Empty) + (Live is { } live
            ? $"{(Kind == EditorKind.Notecard ? "Notecard" : "Script")} — {ItemName} (in {live.ObjectName})"
            : $"{(Kind == EditorKind.Notecard ? "Notecard" : "Script")} — {ItemName}");
        public bool IsScript => Kind == EditorKind.Script;

        public string Text
        {
            get => _text;
            set
            {
                if (SetProperty(ref _text, value))
                {
                    RaiseDirtyChanged();
                    SizeText = ItemTextSize.Describe(_embeddedRows.Count > 0 ? NotecardEmbeddedText.ToStored(value, _embeddedRows) : value, IsScript);
                }
            }
        }

        private string _sizeText = string.Empty;

        /// <summary>The size beside the most the grid takes, while the text is near or over it.</summary>
        public string SizeText
        {
            get => _sizeText;
            private set => SetProperty(ref _sizeText, value);
        }

        // ---- Unsaved changes (LLScriptEdCore::hasChanged / canClose, llpreviewscript.cpp:782, 961-1007) ---------

        private string? _savedText;

        /// <summary>The text differs from what was last loaded or saved (and the item can be saved).</summary>
        public bool IsDirty => _savedText is not null && _canSave && string.Equals(_text, _savedText, StringComparison.Ordinal) == false;

        /// <summary>Asks before Reload throws edits away (the window shows the dialog); null reloads without asking.</summary>
        public Func<string, string, Task<bool>>? ConfirmDiscardAsync { get; set; }

        /// <summary>A save of <paramref name="saved"/> finished; edits typed while it ran stay unsaved.</summary>
        private void MarkSaved(string saved)
        {
            KeepVersion(_savedText, saved);
            _savedText = saved;
            _owner.ItemTexts.Forget(ItemId);
            RaiseDirtyChanged();
            if (IsDirty == false)
            {
                DiscardDraft();
            }
        }

        // ---- Drafts kept between sessions (ScriptDraftStore) -----------------------------------------------------------

        private ScriptDraftStore? _drafts;
        private string? _pendingDraft;
        private string _pendingDraftNote = string.Empty;

        private ScriptDraftStore? Drafts => _canSave ? _drafts ??= ScriptDraftStore.ForAccount(_owner.Settings.PathAccountName) : null;

        private Guid DraftObjectId => Live?.ObjectId ?? Guid.Empty;

        /// <summary>Unsaved text from an earlier session that differs from the stored copy, waiting for Restore / Discard.</summary>
        public bool HasPendingDraft => _pendingDraft is not null;

        public string PendingDraftNote => _pendingDraftNote;

        /// <summary>Keeps the current text on disk while it differs from the stored copy (the window calls this after a pause).</summary>
        public void SaveDraft()
        {
            if (Drafts is not { } drafts || _savedText is null || HasPendingDraft)
            {
                return;
            }

            if (IsDirty)
            {
                drafts.Write(ItemId, DraftObjectId, _text);
            }
            else
            {
                drafts.Delete(ItemId, DraftObjectId);
            }
        }

        /// <summary>After a load: offers a kept draft that differs from what was loaded.</summary>
        private void CheckForDraft()
        {
            if (Drafts?.Read(ItemId, DraftObjectId) is not var (draft, savedUtc))
            {
                return;
            }

            if (string.Equals(draft, _text, StringComparison.Ordinal))
            {
                DiscardDraft();
                return;
            }

            _pendingDraft = draft;
            var age = DateTime.UtcNow - savedUtc;
            var when = age.TotalMinutes < 1 ? "moments ago" : age.TotalHours < 1 ? $"{(int)age.TotalMinutes} min ago" : age.TotalDays < 1 ? $"{(int)age.TotalHours} h ago" : savedUtc.ToLocalTime().ToString("g", System.Globalization.CultureInfo.CurrentCulture);
            _pendingDraftNote = $"Unsaved changes from an earlier session were found (kept {when}).";
            OnPropertyChanged(nameof(PendingDraftNote));
            OnPropertyChanged(nameof(HasPendingDraft));
        }

        /// <summary>Puts the kept draft into the editor (still unsaved; Save stores it).</summary>
        public string? RestoreDraft()
        {
            if (_pendingDraft is not { } draft)
            {
                return null;
            }

            _pendingDraft = null;
            OnPropertyChanged(nameof(HasPendingDraft));
            Status = "Restored the unsaved changes. Save to keep them.";
            return draft;
        }

        /// <summary>Throws the kept draft away.</summary>
        public void DiscardDraft()
        {
            Drafts?.Delete(ItemId, DraftObjectId);
            if (_pendingDraft is not null)
            {
                _pendingDraft = null;
                OnPropertyChanged(nameof(HasPendingDraft));
            }
        }

        /// <summary>The text now matches the item's stored copy.</summary>
        private void MarkClean()
        {
            _savedText = _text;
            RaiseDirtyChanged();
        }

        private void RaiseDirtyChanged()
        {
            OnPropertyChanged(nameof(IsDirty));
            OnPropertyChanged(nameof(WindowTitle));
        }

        private async Task ReloadAsync()
        {
            if (IsDirty && ConfirmDiscardAsync is { } confirm
                && await confirm("Revert all changes?", "Reloading replaces the text with the saved copy. Your unsaved changes will be lost.").ConfigureAwait(true) == false)
            {
                return;
            }

            if (IsDirty)
            {
                DiscardDraft();
            }

            await LoadAsync().ConfigureAwait(true);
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

        /// <summary>The notecard's embedded inventory items (LLEmbeddedItems), shown as tokens in <see cref="Text"/>.</summary>
        public ObservableCollection<NotecardEmbeddedRow> EmbeddedItems { get; } = [];

        public bool HasEmbeddedItems => EmbeddedItems.Count > 0;

        /// <summary>The parts of the text a replacement leaves alone: the names of embedded items.</summary>
        public IReadOnlyList<(int Start, int End)> KeptRanges => NotecardEmbeddedText.TokenRanges(Text, _embeddedRows);

        private IReadOnlyList<NotecardEmbeddedRow> _embeddedRows = [];

        private void SetEmbeddedItems(IReadOnlyList<LibFopSLop.Protocol.NotecardEmbeddedItem> items)
        {
            _embeddedRows = NotecardEmbeddedText.Rows(items);
            EmbeddedItems.Clear();
            foreach (var row in _embeddedRows)
            {
                EmbeddedItems.Add(row);
            }

            OnPropertyChanged(nameof(HasEmbeddedItems));
        }

        /// <summary>
        /// copyInventory (llviewertexteditor.cpp:1337-1352): copy_inventory_from_notecard into the item type's default folder
        /// (get_folder_by_itemtype). Returns the new item's id once AIS lists it, or null when it did not appear in time.
        /// The grid enforces the copy permission and answers nothing for a refused copy.
        /// </summary>
        public async Task<Guid?> CopyEmbeddedItemAsync(NotecardEmbeddedRow row)
        {
            ArgumentNullException.ThrowIfNull(row);
            if (_owner.Client is not { } client)
            {
                return null;
            }

            var token = _owner.SessionToken;
            var skeleton = client.Inventory.GetSkeleton();
            var typeCode = row.AssetTypeCode;
            var folderId = skeleton?.Folders.FirstOrDefault(folder => folder.ParentId == skeleton.RootId && folder.PreferredType == typeCode)?.Id
                ?? skeleton?.RootId
                ?? Guid.Empty;
            HashSet<Guid>? before = null;
            if (folderId != Guid.Empty)
            {
                before = (await client.Inventory.FetchFolderAsync(folderId, InventorySource.Personal, token).ConfigureAwait(true))
                    .Items.Select(item => item.Id).ToHashSet();
            }

            Status = $"Copying {row.Name} to your inventory…";
            await client.Inventory.CopyFromNotecardAsync(ItemId, row.Item.ItemId, objectId: Live?.ObjectId ?? Guid.Empty, destinationFolderId: folderId, cancellationToken: token).ConfigureAwait(true);
            Guid? copied = null;
            for (var attempt = 0; before is not null && attempt < 30 && copied is null; attempt++)
            {
                await Task.Delay(500, token).ConfigureAwait(true);
                var contents = await client.Inventory.FetchFolderAsync(folderId, InventorySource.Personal, token).ConfigureAwait(true);
                copied = contents.Items.FirstOrDefault(item => before.Contains(item.Id) == false && item.Name == row.Name)?.Id;
            }

            Status = copied is null
                ? $"Asked to copy {row.Name}; it has not appeared in your inventory yet."
                : $"Copied {row.Name} to your inventory.";
            DiagnosticsHub.Record("notecard-embedded", Status, new { action = "copy", notecard = ItemId, embedded = row.Item.ItemId, row.Item.AssetType, row.Name, folderId, copied });
            _owner.Announcer.Announce(Status, AnnouncementPriority.Polite);
            return copied;
        }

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

            if (_keywords is { } keywords)
            {
                KeywordHelp = ScriptSyntaxHighlighter.KeywordAt(Text, caretIndex, keywords) is { } keyword
                    ? keyword.Name + ": " + keyword.Tooltip
                    : string.Empty;
            }

            // updateCursorPos (llpreviewscript.cpp:794-796): 0-based for LSL like its compiler messages, 1-based for Luau.
            var (line, column) = ScriptEditorText.LineColumnOf(Text, caretIndex);
            var first = IsLuauLanguage ? 1 : 0;
            CursorText = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"Line {line + first}, Column {column + first}");
        }

        /// <summary>Replaces the text from a file (loadScriptFromFile): only when the file has something in it.</summary>
        public bool LoadFromFileText(string fileText)
        {
            var text = ScriptEditorText.NormalizeLoadedScript(Scripting.ScriptSourceEnvelope.Unwrap(fileText).Source);
            if (text.Length == 0)
            {
                return false;
            }

            Text = text;
            Status = "Loaded from file. Save to compile it.";
            return true;
        }

        /// <summary>Another program saved this item: its text comes in here, unless something is unsaved.</summary>
        internal void TakeSavedElsewhere(string text)
        {
            if (IsBusy || _savedText is null)
            {
                return;
            }

            if (IsDirty)
            {
                Status = "Saved from another program. Your unsaved changes are still here; saving them replaces that.";
                return;
            }

            _savedText = text;
            Text = text;
            RaiseDirtyChanged();
            Status = "Saved from another program.";
        }

        private void ShowCompileResult(bool compiled, IReadOnlyList<ScriptErrorRow> errors, string preparation)
        {
            Errors.Clear();
            if (compiled)
            {
                CompileStatus = $"Save complete.{preparation}";
                return;
            }

            CompileStatus = string.Empty;
            foreach (var error in errors)
            {
                Errors.Add(error);
            }
        }

        public async Task LoadAsync()
        {
            await LoadTextAsync().ConfigureAwait(true);
            // After the item set its compile target, so the language is right (LLScriptEdCore::processKeywords).
            if (IsScript && _keywords is null)
            {
                await LoadKeywordsAsync().ConfigureAwait(true);
            }
        }

        private async Task LoadTextAsync()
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
                if (Live is { } liveTarget && IsScript)
                {
                    // LLLiveLSLEditor::loadAsset: the source through the task inventory, then the running/Mono state.
                    var liveScript = await client.Objects.GetScriptSourceAsync(liveTarget.ObjectId, ItemId, _owner.SessionToken).ConfigureAwait(true);
                    SetScriptSource(liveScript.Source);
                    MarkClean();
                    CheckForDraft();
                    Errors.Clear();
                    CompileStatus = string.Empty;
                    var state = await client.Objects.GetScriptStateAsync(liveTarget.ObjectId, ItemId, _owner.SessionToken).ConfigureAwait(true);
                    SetRunningQuietly(state.Running);
                    if (liveTarget.Runtime is null && state.Mono is { } mono)
                    {
                        CompileTarget = CompileTargets[mono ? 0 : 1];
                    }

                    await LoadExperienceAsync(client, liveTarget).ConfigureAwait(true);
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
                    var notecard = await ReadNotecardAsync(client).ConfigureAwait(true);
                    SetEmbeddedItems(notecard.Items);
                    Text = NotecardEmbeddedText.ToDisplay(notecard.Text, _embeddedRows);
                    MarkClean();
                    CheckForDraft();
                    if (notecard.AssetId == Guid.Empty)
                    {
                        Status = "New notecard. Save to create its first asset.";
                    }
                    else if (notecard.Unparsed)
                    {
                        CanSave = false;
                        Status = "Notecard loaded read-only: its embedded-item block could not be decoded.";
                    }
                    else
                    {
                        Status = notecard.Items.Count == 0
                            ? "Notecard loaded."
                            : $"Notecard loaded with {notecard.Items.Count} embedded item{(notecard.Items.Count == 1 ? string.Empty : "s")}.";
                    }
                }
                else
                {
                    var script = await client.Inventory.GetScriptSourceAsync(ItemId, _owner.SessionToken).ConfigureAwait(true);
                    SetScriptSource(script.Source);
                    MarkClean();
                    CheckForDraft();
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

        private async Task<(Guid AssetId, string Text, IReadOnlyList<LibFopSLop.Protocol.NotecardEmbeddedItem> Items, bool Unparsed)> ReadNotecardAsync(SecondLifeClient client)
        {
            if (Live is { } live)
            {
                var inside = await client.Objects.GetNotecardAsync(live.ObjectId, ItemId, _owner.SessionToken).ConfigureAwait(true);
                return (inside.AssetId, inside.Text, inside.Items, inside.HasUnparsedEmbeddedItems);
            }

            var own = await client.Inventory.GetNotecardAsync(ItemId, _owner.SessionToken).ConfigureAwait(true);
            return (own.AssetId, own.Text, own.Items, own.HasUnparsedEmbeddedItems);
        }

        /// <summary>Saves and waits for the result (the close prompt's Save button).</summary>
        public Task SaveNowAsync() => SaveAsync();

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
            var savingText = _text;
            try
            {
                var prepared = IsScript ? await PrepareAsync().ConfigureAwait(true) : null;
                var tooLong = ItemTextSize.DescribeTooLong(prepared?.Upload ?? NotecardEmbeddedText.ToStored(savingText, _embeddedRows), IsScript);
                if (tooLong is not null)
                {
                    ErrorMessage = prepared?.Result is null ? tooLong : $"{tooLong} It is stored together with what the preprocessor makes of it.";
                    Status = "Not saved.";
                    _owner.Announcer.Announce(ErrorMessage, AnnouncementPriority.Assertive);
                    return;
                }

                if (Kind == EditorKind.Notecard)
                {
                    var stored = NotecardEmbeddedText.ToStored(Text, _embeddedRows);
                    if (Live is { } live)
                    {
                        await client.Objects.SaveNotecardAsync(live.ObjectId, ItemId, stored, _owner.SessionToken).ConfigureAwait(true);
                    }
                    else
                    {
                        await client.Inventory.SaveNotecardAsync(ItemId, stored, _owner.SessionToken).ConfigureAwait(true);
                    }

                    if (_embeddedRows.Count > 0)
                    {
                        // The grid stores embedded items under new item ids on every save; copies need the stored ids.
                        var saved = await ReadNotecardAsync(client).ConfigureAwait(true);
                        SetEmbeddedItems(saved.Items);
                    }

                    Status = "Notecard saved.";
                    _owner.Announcer.Announce("Notecard saved.", AnnouncementPriority.Polite);
                    MarkSaved(savingText);
                }
                else
                {
                    var upload = prepared!.Upload;
                    var (compiled, errors) = Live is { } liveTarget
                        ? await UploadLiveAsync(client, liveTarget, upload).ConfigureAwait(true)
                        : await UploadPersonalAsync(client, upload).ConfigureAwait(true);
                    var result = (Compiled: compiled, Errors: DescribeErrors(prepared, errors));
                    // The text is stored even when it does not compile (the upload comes first).
                    MarkSaved(savingText);
                    ShowCompileResult(result.Compiled, result.Errors, DescribePreparation(prepared));
                    if (result.Compiled == false && prepared.IsLibrary)
                    {
                        // What the compiler says about a script without a state helps no one
                        Errors.Clear();
                        CompileStatus = "Saved. It has no default state, so it does not run by itself; other scripts can #include it.";
                        Status = "Script saved for #include.";
                        _owner.Announcer.Announce(CompileStatus, AnnouncementPriority.Polite);
                        FirstErrorReady?.Invoke(this, EventArgs.Empty);
                        return;
                    }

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

        private async Task<(bool Compiled, IReadOnlyList<string> Errors)> UploadPersonalAsync(SecondLifeClient client, string text)
        {
            var result = await client.Inventory.UploadScriptAsync(ItemId, text, CompileTarget.Value, _owner.SessionToken).ConfigureAwait(true);
            return (result.Compiled, result.Errors);
        }

        /// <summary>LLLiveLSLEditor::saveIfNeeded (llpreviewscript.cpp:2684-2700): the running checkbox goes with the upload.</summary>
        private async Task<(bool Compiled, IReadOnlyList<string> Errors)> UploadLiveAsync(SecondLifeClient client, ObjectScriptTarget live, string text)
        {
            var experience = await ExperienceForSaveAsync(client, live).ConfigureAwait(true);
            var result = await client.Objects.UploadScriptAsync(live.ObjectId, ItemId, text, IsRunning, CompileTarget.Value, experience, _owner.SessionToken).ConfigureAwait(true);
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

        /// <summary>A one-line note in the status line (template applied, document formatted).</summary>
        public void ReportStatus(string message)
        {
            Status = message;
        }

        /// <summary>A save finished with compiler output: the window selects the first error (selectFirstError).</summary>
        public event EventHandler? FirstErrorReady;

        private void ReportError(Exception exception)
        {
            ErrorMessage = ErrorText.Describe(exception);
        }
    }
}
