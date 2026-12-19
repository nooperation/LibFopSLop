using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client;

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
                }
            };
            EditorText.GotFocus += (_, _) => UpdateCursor();
            EditorText.LostFocus += (_, _) => UpdateCursor();
            AddHandler(KeyDownEvent, OnWindowKeyDown, RoutingStrategies.Tunnel);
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
            viewModel.FirstErrorReady += (_, _) => Dispatcher.UIThread.Post(SelectFirstError);
            Opened += (_, _) =>
            {
                if (viewModel.ReloadCommand.CanExecute(null))
                {
                    viewModel.ReloadCommand.Execute(null);
                }
            };
        }

        public EditorViewModel? ViewModel => DataContext as EditorViewModel;

        /// <summary>The text box, for diagnostics (caret, selection).</summary>
        public TextBox TextEditor => EditorText;

        private void UpdateCursor() => ViewModel?.UpdateCursor(EditorText.CaretIndex, EditorText.IsFocused);

        /// <summary>LLScriptEdCore::handleKeyHere (llpreviewscript.cpp:1340-1366): Ctrl+S saves, Ctrl+F opens Search / Replace.</summary>
        private void OnWindowKeyDown(object? sender, KeyEventArgs e)
        {
            if (ViewModel is not { IsScript: true } view || e.KeyModifiers != KeyModifiers.Control)
            {
                return;
            }

            if (e.Key == Key.S)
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
                MoveCaretTo(row.Line, row.Column);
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

        /// <summary>handleBtnReplace: replace the selected match, then select the next one.</summary>
        public bool ReplaceNext()
        {
            if (ViewModel is not { } view)
            {
                return false;
            }

            var (start, length) = Selection();
            var (text, replaced, next) = ScriptEditorText.ReplaceNext(
                EditorText.Text ?? string.Empty, view.SearchText, view.ReplaceText, start, length, view.CaseInsensitive);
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
            if (ViewModel is not { } view)
            {
                return 0;
            }

            var (text, count) = ScriptEditorText.ReplaceAll(EditorText.Text ?? string.Empty, view.SearchText, view.ReplaceText, view.CaseInsensitive);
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
    }
}
