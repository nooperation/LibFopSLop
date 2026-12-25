using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using LibFopSLop.Avalonia.Controls;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>
    /// Notecard and script editor. Scripts get LLScriptEdCore's menus, the compiler's error list, the line/column readout,
    /// Search / Replace and Go to line (llpreviewscript.cpp); the text rules live in <see cref="ScriptEditorText"/>.
    /// </summary>
    public partial class EditorWindow : Window
    {
        private static readonly FilePickerFileType ScriptFiles = new("Script files (*.lsl; *.lua; *.luau)") { Patterns = ["*.lsl", "*.lua", "*.luau"] };

        public EditorWindow()
        {
            InitializeComponent();
            EditorText.PropertyChanged += (_, e) =>
            {
                if (e.Property == TextBox.CaretIndexProperty || e.Property == TextBox.TextProperty)
                {
                    UpdateCursor();
                    OnEditorStateChanged();
                }
                else if (e.Property == TextBox.SelectionStartProperty || e.Property == TextBox.SelectionEndProperty)
                {
                    OnEditorStateChanged();
                }
            };
            EditorText.GotFocus += (_, _) => UpdateCursor();
            EditorText.LostFocus += (_, _) => UpdateCursor();
            EditorText.TemplateApplied += (_, e) =>
            {
                _presenter = e.NameScope.Find<SyntaxTextPresenter>("PART_TextPresenter");
                ApplyKeywords();
                AttachCodeAssistTemplate(e.NameScope);
            };
            AddHandler(KeyDownEvent, OnWindowKeyDown, RoutingStrategies.Tunnel);
            InitializeCodeAssist();
        }

        private SyntaxTextPresenter? _presenter;
        private bool _insertResetting;

        /// <summary>The colouring presenter inside the text box (diagnostics and tests).</summary>
        internal SyntaxTextPresenter? SyntaxPresenter => _presenter;

        private void ApplyKeywords()
        {
            if (_presenter is not null)
            {
                _presenter.Keywords = ViewModel?.IsScript == true ? ViewModel.Keywords : null;
            }
        }

        /// <summary>onBtnInsertFunction (llpreviewscript.cpp:1132-1143): inserts the chosen name at the cursor and refocuses.</summary>
        private void OnInsertSelected(object? sender, SelectionChangedEventArgs e)
        {
            if (_insertResetting || InsertCombo.SelectedItem is not string name)
            {
                return;
            }

            InsertAtCursor(name);
            _insertResetting = true;
            InsertCombo.SelectedItem = null;
            _insertResetting = false;
            EditorText.Focus();
        }

        /// <summary>Replaces the selection (or inserts at the caret) with <paramref name="text"/>.</summary>
        internal void InsertAtCursor(string text)
        {
            if (ViewModel is not { CanSave: true })
            {
                return;
            }

            var current = EditorText.Text ?? string.Empty;
            var start = Math.Clamp(Math.Min(EditorText.SelectionStart, EditorText.SelectionEnd), 0, current.Length);
            var end = Math.Clamp(Math.Max(EditorText.SelectionStart, EditorText.SelectionEnd), start, current.Length);
            if (end == start)
            {
                start = end = Math.Clamp(EditorText.CaretIndex, 0, current.Length);
            }

            // Through the text box's input path so Undo takes the insert back.
            ApplyEdit(new Scripting.ScriptTextEdit(start, end, text, start + text.Length));
        }

        public EditorWindow(
            MainViewModel owner,
            Guid itemId,
            string name,
            EditorKind kind,
            InventorySource source,
            ObjectScriptTarget? live = null)
            : this()
        {
            var viewModel = new EditorViewModel(owner, itemId, name, kind, source, live);
            DataContext = viewModel;
            viewModel.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(EditorViewModel.Keywords))
                {
                    ApplyKeywords();
                    UpdateLanguageChrome();
                }
                else if (e.PropertyName is nameof(EditorViewModel.CompileTarget) or nameof(EditorViewModel.IsLuauLanguage))
                {
                    UpdateLanguageChrome();
                }
                else if (e.PropertyName is nameof(EditorViewModel.SearchText) or nameof(EditorViewModel.IsSearchOpen) or nameof(EditorViewModel.CaseInsensitive))
                {
                    RequestRefresh();
                }
            };
            viewModel.Errors.CollectionChanged += (_, _) =>
            {
                _errorsDirty = true;
                RequestRefresh();
            };
            viewModel.FirstErrorReady += (_, _) => Dispatcher.UIThread.Post(SelectFirstError);
            viewModel.FirstErrorReady += (_, _) => UpdateExternalFile();
            InitializeExternalEditor();
            viewModel.ConfirmDiscardAsync = async (title, message) =>
                await new ConfirmWindow(title, message, "Revert", "Cancel").ShowDialog<bool?>(this) == true;
            Closing += OnEditorClosing;
            _draftTimer.Tick += (_, _) => WriteDraftNow();
            EditorText.PropertyChanged += (_, e) =>
            {
                if (e.Property == TextBox.TextProperty)
                {
                    ScheduleDraft();
                }
            };
            Closed += (_, _) =>
            {
                // Closing with unsaved text (viewer shutdown) keeps it for next time; a clean close removes any draft.
                if (_draftDiscarded == false && (_draftTimer.IsEnabled || viewModel.IsDirty))
                {
                    WriteDraftNow();
                }

                _draftTimer.Stop();
            };
            Opened += (_, _) =>
            {
                if (viewModel.ReloadCommand.CanExecute(null))
                {
                    viewModel.ReloadCommand.Execute(null);
                }
            };
        }

        public EditorViewModel? ViewModel => DataContext as EditorViewModel;

        private bool _forceClose;
        private bool _closePromptShown;

        /// <summary>Writes the unsaved text to the draft store two seconds after typing stops.</summary>
        private readonly DispatcherTimer _draftTimer = new() { Interval = TimeSpan.FromSeconds(2) };

        private string? _draftedText;
        private bool _draftDiscarded;

        private void ScheduleDraft()
        {
            if (ViewModel is { CanSave: true } && ReferenceEquals(_draftedText, EditorText.Text) == false)
            {
                _draftTimer.Stop();
                _draftTimer.Start();
            }
        }

        private void WriteDraftNow()
        {
            _draftTimer.Stop();
            _draftedText = EditorText.Text;
            ViewModel?.SaveDraft();
        }

        private void OnRestoreDraftClick(object? sender, RoutedEventArgs e)
        {
            if (ViewModel?.RestoreDraft() is { } draft)
            {
                // Through the text box's input path so Ctrl+Z goes back to the stored copy.
                ApplyEdit(new Scripting.ScriptTextEdit(0, (EditorText.Text ?? string.Empty).Length, draft, 0));
                WriteDraftNow();
            }
        }

        private void OnDiscardDraftClick(object? sender, RoutedEventArgs e) => ViewModel?.DiscardDraft();

        internal void RestoreDraftForDiagnostics() => OnRestoreDraftClick(this, new RoutedEventArgs());

        internal void WriteDraftForDiagnostics() => WriteDraftNow();

        /// <summary>Closes the way the title bar's X does, then answers a Save changes? prompt with Cancel (diagnostics).</summary>
        internal async Task<object> TryCloseForDiagnosticsAsync()
        {
            Close();
            await Task.Delay(700);
            var prompt = OwnedWindows.OfType<ConfirmWindow>().FirstOrDefault();
            var title = prompt?.Title;
            prompt?.Close(-1);
            await Task.Delay(300);
            return new { prompted = prompt is not null, title, stillOpen = IsVisible };
        }

        /// <summary>Closes without the Save Changes prompt (diagnostics, viewer shutdown).</summary>
        internal void CloseWithoutAsking(bool discardDraft = false)
        {
            _forceClose = true;
            _draftDiscarded |= discardDraft;
            if (discardDraft)
            {
                _draftTimer.Stop();
                ViewModel?.DiscardDraft();
            }

            Close();
        }

        /// <summary>
        /// LLScriptEdCore::canClose / handleSaveChangesDialog (llpreviewscript.cpp:961-1007, notification "SaveChanges"):
        /// unsaved edits ask Save / Don't Save / Cancel; Save closes once the save finished (even with compile errors,
        /// since the text is stored), and stays open if the upload itself failed.
        /// </summary>
        private async void OnEditorClosing(object? sender, WindowClosingEventArgs e)
        {
            if (_forceClose || ViewModel is not { IsDirty: true } view || e.CloseReason is WindowCloseReason.ApplicationShutdown or WindowCloseReason.OwnerWindowClosing)
            {
                return;
            }

            e.Cancel = true;
            if (_closePromptShown)
            {
                return;
            }

            _closePromptShown = true;
            try
            {
                var choice = await ConfirmWindow.Choice("Save changes?", $"\"{view.ItemName}\" has changes that are not saved.", "Save", "Don't Save")
                    .ShowDialog<int?>(this);
                if (choice == 0)
                {
                    if (view.SaveCommand.CanExecute(null))
                    {
                        await view.SaveNowAsync();
                    }

                    if (view.IsDirty)
                    {
                        return;
                    }
                }
                else if (choice != 1)
                {
                    return;
                }
                else
                {
                    // Don't Save: the edits are deliberately thrown away, so no draft is offered next time.
                    CloseWithoutAsking(discardDraft: true);
                    return;
                }

                CloseWithoutAsking();
            }
            finally
            {
                _closePromptShown = false;
            }
        }

        /// <summary>The text box, for diagnostics (caret, selection).</summary>
        public TextBox TextEditor => EditorText;

        private void UpdateCursor() => ViewModel?.UpdateCursor(EditorText.CaretIndex, EditorText.IsFocused);

        /// <summary>
        /// LLScriptEdCore::handleKeyHere (llpreviewscript.cpp:1340-1366): Ctrl+S saves, Ctrl+F opens Search / Replace.
        /// Beyond upstream: Ctrl+H opens Search / Replace too, Ctrl+G opens Go to line, F3 finds the next match, and notecards,
        /// which upstream only has Ctrl+S for (LLPreviewNotecard::handleKeyHere), can be searched as well.
        /// </summary>
        private void OnWindowKeyDown(object? sender, KeyEventArgs e)
        {
            if (ViewModel is not { } view)
            {
                return;
            }

            if (e.Key == Key.F3 && e.KeyModifiers == KeyModifiers.None)
            {
                OnFindNextClick(this, e);
                e.Handled = true;
                return;
            }

            if (e.Key == Key.F3 && e.KeyModifiers == KeyModifiers.Shift)
            {
                OnFindPreviousClick(this, e);
                e.Handled = true;
                return;
            }

            if (e.KeyModifiers != KeyModifiers.Control)
            {
                return;
            }

            if (e.Key == Key.H)
            {
                OpenSearch();
                e.Handled = true;
            }
            else if (e.Key == Key.G && view.IsScript)
            {
                OnOpenGotoClick(this, e);
                e.Handled = true;
            }
            else if (e.Key == Key.S)
            {
                if (view.SaveCommand.CanExecute(null))
                {
                    view.SaveCommand.Execute(null);
                }

                e.Handled = true;
            }
            else if (e.Key == Key.F)
            {
                OpenSearch();
                e.Handled = true;
            }
        }

        // ---- Error list ------------------------------------------------------------------------------------------

        /// <summary>selectFirstError (llpreviewscript.cpp:1310-1315).</summary>
        public void SelectFirstError()
        {
            if (ErrorList.ItemCount > 0)
            {
                ErrorList.SelectedIndex = 0;
            }
        }

        /// <summary>The selected error row, -1 for none (diagnostics).</summary>
        public int SelectedErrorIndex => ErrorList.SelectedIndex;

        /// <summary>Selects an error row as a click would (diagnostics).</summary>
        public void SelectErrorForDiagnostics(int index)
        {
            ErrorList.SelectedIndex = -1;
            ErrorList.SelectedIndex = Math.Clamp(index, -1, ErrorList.ItemCount - 1);
        }

        private void OnErrorSelected(object? sender, SelectionChangedEventArgs e)
        {
            if (ErrorList.SelectedItem is ScriptErrorRow { HasPosition: true } row)
            {
                // onErrorList (llpreviewscript.cpp:1281): Luau messages count lines from 1. Beyond upstream, a message
                // whose code moved since the compile jumps to where that code is now.
                if (ErrorAnchorOf(row) is { } anchored)
                {
                    MoveToOffset(anchored);
                }
                else
                {
                    MoveCaretTo(ErrorLineIndex(row), row.Column);
                }
            }
        }

        /// <summary>setCursor(row, column) plus focus: the caret moves to the 0-based line and column.</summary>
        public void MoveCaretTo(int line, int column)
        {
            var text = EditorText.Text ?? string.Empty;
            var offset = ScriptEditorText.OffsetOf(text, line, column);
            // ScrollToLine moves the presenter's caret to the line start, so scroll first and place the caret after.
            EditorText.ScrollToLine(Math.Max(0, ScriptEditorText.LineColumnOf(text, offset).Line));
            EditorText.ClearSelection();
            EditorText.CaretIndex = offset;
            EditorText.Focus();
        }

        // ---- Search / Replace --------------------------------------------------------------------------------------

        public void OpenSearch()
        {
            if (ViewModel is not { } view)
            {
                return;
            }

            view.IsSearchOpen = true;
            Dispatcher.UIThread.Post(() => SearchBox.Focus());
        }

        private void OnOpenSearchClick(object? sender, RoutedEventArgs e) => OpenSearch();

        private void OnCloseSearchClick(object? sender, RoutedEventArgs e)
        {
            if (ViewModel is { } view)
            {
                view.IsSearchOpen = false;
                EditorText.Focus();
            }
        }

        private void OnSearchBoxKeyDown(object? sender, KeyEventArgs e)
        {
            // onSearchBoxCommit: Enter searches (search_btn is the default button).
            if (e.Key == Key.Enter)
            {
                SearchNext();
                e.Handled = true;
            }
        }

        private void OnExperienceProfileClick(object? sender, RoutedEventArgs e) => (DataContext as EditorViewModel)?.OpenExperience();

        private void OnSearchClick(object? sender, RoutedEventArgs e) => SearchNext();

        private void OnReplaceClick(object? sender, RoutedEventArgs e) => ReplaceNext();

        private void OnReplaceAllClick(object? sender, RoutedEventArgs e) => ReplaceAll();

        /// <summary>handleBtnSearch: select the next match (wrapping); an unfound search clears the selection.</summary>
        public bool SearchNext()
        {
            if (ViewModel is not { } view)
            {
                return false;
            }

            var text = EditorText.Text ?? string.Empty;
            var (start, length) = Selection();
            var found = ScriptEditorText.FindNext(text, view.SearchText, EditorText.CaretIndex, start, length, view.CaseInsensitive);
            Select(found, view.SearchText.Length);
            return found >= 0;
        }

        /// <summary>Shift+F3: select the previous match (wrapping to the last).</summary>
        public bool SearchPrevious()
        {
            if (ViewModel is not { } view)
            {
                return false;
            }

            var (start, length) = Selection();
            var found = ScriptEditorText.FindPrevious(EditorText.Text ?? string.Empty, view.SearchText, EditorText.CaretIndex, start, length, view.CaseInsensitive);
            Select(found, view.SearchText.Length);
            return found >= 0;
        }

        /// <summary>handleBtnReplace: replace the selected match, then select the next one.</summary>
        public bool ReplaceNext()
        {
            if (ViewModel is not { CanSave: true } view)
            {
                return false;
            }

            var (start, length) = Selection();
            var (text, replaced, next) = ScriptEditorText.ReplaceNext(
                EditorText.Text ?? string.Empty, view.SearchText, view.ReplaceText, start, length, view.CaseInsensitive, kept: view.KeptRanges);
            if (replaced)
            {
                view.Text = text;
            }

            Select(next, view.SearchText.Length);
            return replaced;
        }

        /// <summary>handleBtnReplaceAll: every match from the top, no wrap.</summary>
        public int ReplaceAll()
        {
            if (ViewModel is not { CanSave: true } view)
            {
                return 0;
            }

            var (text, count) = ScriptEditorText.ReplaceAll(EditorText.Text ?? string.Empty, view.SearchText, view.ReplaceText, view.CaseInsensitive, view.KeptRanges);
            if (count > 0)
            {
                view.Text = text;
            }

            Select(-1, 0);
            return count;
        }

        private (int Start, int Length) Selection()
        {
            var start = Math.Min(EditorText.SelectionStart, EditorText.SelectionEnd);
            return (start, Math.Abs(EditorText.SelectionEnd - EditorText.SelectionStart));
        }

        private void Select(int start, int length)
        {
            if (start < 0)
            {
                EditorText.ClearSelection();
                return;
            }

            // ScrollToLine moves the presenter's caret, and setting CaretIndex collapses the selection: scroll, then
            // place the caret, then select (SelectionEnd keeps the caret at the end).
            EditorText.ScrollToLine(ScriptEditorText.LineColumnOf(EditorText.Text ?? string.Empty, start).Line);
            EditorText.CaretIndex = start + length;
            EditorText.SelectionStart = start;
            EditorText.SelectionEnd = start + length;
        }

        // ---- Go to line --------------------------------------------------------------------------------------------

        private void OnOpenGotoClick(object? sender, RoutedEventArgs e)
        {
            if (ViewModel is { } view)
            {
                view.IsGotoOpen = true;
                Dispatcher.UIThread.Post(() => GotoBox.Focus());
            }
        }

        private void OnCloseGotoClick(object? sender, RoutedEventArgs e)
        {
            if (ViewModel is { } view)
            {
                view.IsGotoOpen = false;
            }
        }

        private void OnGotoClick(object? sender, RoutedEventArgs e) => GoToLine(closeWhenMoved: false);

        private void OnGotoBoxKeyDown(object? sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                GoToLine(closeWhenMoved: true);
                e.Handled = true;
            }
        }

        /// <summary>
        /// handleBtnGoto / onGotoBoxCommit (llfloatergotoline.cpp:103-175): a non-negative line moves the caret to its
        /// start; Enter also closes the box when the caret landed there.
        /// </summary>
        public bool GoToLine(bool closeWhenMoved)
        {
            if (ViewModel is not { } view
                || int.TryParse(view.GotoLineText.Trim(), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var line) == false
                || line < 0)
            {
                return false;
            }

            MoveCaretTo(line, 0);
            var landed = ScriptEditorText.LineColumnOf(EditorText.Text ?? string.Empty, EditorText.CaretIndex);
            if (closeWhenMoved && landed.Line == line && landed.Column == 0)
            {
                view.IsGotoOpen = false;
            }

            return true;
        }

        // ---- Edit menu -------------------------------------------------------------------------------------------------

        private void OnUndoClick(object? sender, RoutedEventArgs e) => EditorText.Undo();

        private void OnRedoClick(object? sender, RoutedEventArgs e) => EditorText.Redo();

        private void OnCutClick(object? sender, RoutedEventArgs e) => EditorText.Cut();

        private void OnCopyClick(object? sender, RoutedEventArgs e) => EditorText.Copy();

        private void OnPasteClick(object? sender, RoutedEventArgs e) => EditorText.Paste();

        private void OnSelectAllClick(object? sender, RoutedEventArgs e) => EditorText.SelectAll();

        private void OnDeselectClick(object? sender, RoutedEventArgs e) => EditorText.ClearSelection();

        // ---- Files ---------------------------------------------------------------------------------------------------

        private async void OnLoadFromFileClick(object? sender, RoutedEventArgs e)
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Load script from file",
                AllowMultiple = false,
                FileTypeFilter = [ScriptFiles],
            });
            if (files.Count == 0 || ViewModel is not { } view)
            {
                return;
            }

            try
            {
                await using var stream = await files[0].OpenReadAsync();
                using var reader = new StreamReader(stream);
                view.LoadFromFileText(await reader.ReadToEndAsync());
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                view.ReportFileError($"Could not load the file: {error.Message}");
            }
        }

        private async void OnSaveToFileClick(object? sender, RoutedEventArgs e)
        {
            if (ViewModel is not { } view)
            {
                return;
            }

            var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Save script to file",
                SuggestedFileName = $"{string.Concat(view.ItemName.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c))}.lsl",
                DefaultExtension = "lsl",
                FileTypeChoices = [ScriptFiles],
            });
            if (file is null)
            {
                return;
            }

            try
            {
                await using (var stream = await file.OpenWriteAsync())
                await using (var writer = new StreamWriter(stream, new System.Text.UTF8Encoding(false)))
                {
                    await writer.WriteAsync(view.Text);
                }

                // saveScriptToFile ends with mSaveCallback (llpreviewscript.cpp:1414-1425): the script is saved too.
                if (view.SaveCommand.CanExecute(null))
                {
                    view.SaveCommand.Execute(null);
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                view.ReportFileError($"Could not save the file: {error.Message}");
            }
        }

        private void OnCloseClick(object? sender, RoutedEventArgs e)
        {
            Close();
        }

        private NotecardEmbeddedRow? SelectedEmbedded => EmbeddedList.SelectedItem as NotecardEmbeddedRow
            ?? (ViewModel?.EmbeddedItems.Count == 1 ? ViewModel.EmbeddedItems[0] : null);

        private void OnOpenEmbeddedClick(object? sender, RoutedEventArgs e)
        {
            if (SelectedEmbedded is { } row)
            {
                _ = OpenEmbeddedAsync(row);
            }
        }

        private void OnCopyEmbeddedClick(object? sender, RoutedEventArgs e)
        {
            if (SelectedEmbedded is { } row && ViewModel is { } viewModel)
            {
                _ = RunEmbeddedAsync(() => viewModel.CopyEmbeddedItemAsync(row));
            }
        }

        private void OnEmbeddedDoubleTapped(object? sender, TappedEventArgs e)
        {
            if (EmbeddedList.SelectedItem is NotecardEmbeddedRow row)
            {
                _ = OpenEmbeddedAsync(row);
            }
        }

        private void OnEmbeddedKeyDown(object? sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter && EmbeddedList.SelectedItem is NotecardEmbeddedRow row)
            {
                e.Handled = true;
                _ = OpenEmbeddedAsync(row);
            }
        }

        /// <summary>LLViewerTextEditor::openEmbeddedItem (llviewertexteditor.cpp:1154-1192) per asset type.</summary>
        public async Task OpenEmbeddedAsync(NotecardEmbeddedRow row)
        {
            if (ViewModel is not { } viewModel || viewModel.Owner.Client is not { } client)
            {
                return;
            }

            var owner = viewModel.Owner;
            var item = row.Item;
            DiagnosticsHub.Record("notecard-embedded", "Embedded item opened.", new { action = "open", notecard = viewModel.ItemId, embedded = item.ItemId, item.AssetType, row.Name, open = row.OpenAction.ToString() });
            switch (row.OpenAction)
            {
                case NotecardEmbeddedOpen.Texture:
                {
                    // RLV @viewtexture: the preview_texture floater is filtered wherever it is opened from.
                    if (owner.RlvPermits(RlvViewerFeature.Texture) == false)
                    {
                        return;
                    }

                    // openEmbeddedTexture previews the asset itself (LLPreviewTexture keyed by the asset id).
                    var viewer = new ImageViewerWindow($"Texture — {row.Name}", item.Description, $"Embedded texture: {row.Name}");
                    viewer.Show(this);
                    await viewer.LoadAsync(async () =>
                    {
                        var image = await owner.Textures.GetTextureAsync(client, item.AssetId, owner.SessionToken, maximumDimension: 0).ConfigureAwait(true);
                        return new ImageViewerLoadResult(image, item.AssetId, Error: image is null ? "The texture could not be loaded." : null);
                    }).ConfigureAwait(true);
                    break;
                }

                case NotecardEmbeddedOpen.Sound:
                    owner.PlayUiSound(item.AssetId);
                    await ConfirmCopyAsync(viewModel, row).ConfigureAwait(true);
                    break;

                case NotecardEmbeddedOpen.Landmark:
                    // openEmbeddedLandmark reads the landmark asset by its id (gLandmarkList.getAsset) and shows the place;
                    // upstream also copies it into Landmarks when no owned landmark points there. Copy to inventory does that here.
                    await LandmarkPlaceWindow.ShowAsync(owner, this, row.Name, item.ItemId, async () =>
                    {
                        var asset = await client.Inventory.GetAssetAsync(item.AssetId, ViewerAssetType.Landmark, owner.SessionToken).ConfigureAwait(true);
                        return await LandmarkService.ResolveAssetAsync(client, asset, row.Name, owner.SessionToken).ConfigureAwait(true);
                    }).ConfigureAwait(true);
                    break;

                case NotecardEmbeddedOpen.CallingCard:
                    if (NotecardEmbeddedText.CallingCardProfileId(item) is var profile && profile != Guid.Empty)
                    {
                        owner.RequestResidentProfile(profile, row.Name);
                    }

                    break;

                case NotecardEmbeddedOpen.CopyDialog:
                case NotecardEmbeddedOpen.Material:
                    await ConfirmCopyAsync(viewModel, row).ConfigureAwait(true);
                    break;
            }
        }

        /// <summary>showCopyToInvDialog: the ConfirmItemCopy alert ("Copy this item to your inventory?", Copy/Cancel).</summary>
        private async Task ConfirmCopyAsync(EditorViewModel viewModel, NotecardEmbeddedRow row)
        {
            if (viewModel.Owner.ConfirmAsync is { } confirm
                && await confirm($"Copy {row.Name}", "Copy this item to your inventory?").ConfigureAwait(true) == false)
            {
                return;
            }

            await RunEmbeddedAsync(() => viewModel.CopyEmbeddedItemAsync(row)).ConfigureAwait(true);
        }

        private async Task RunEmbeddedAsync(Func<Task<Guid?>> action)
        {
            try
            {
                await action().ConfigureAwait(true);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                ViewModel?.ReportFileError($"Could not copy the item: {ErrorText.Describe(exception)}");
            }
        }
    }
}
