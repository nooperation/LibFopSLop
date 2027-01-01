using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using LibFopSLop.Avalonia.Controls;
using LibFopSLop.Avalonia.Scripting;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>
    /// The code-editor conveniences of the script editor: auto-indent, bracket and quote pairs, block indent and comment
    /// toggling, line commands, completion list, parameter info, hover help, bracket matching, word highlights, error
    /// squiggles, the line-number gutter and zoom. The rules live in <see cref="ScriptCodeAssist"/>; this file maps keys
    /// to them and applies the edits through <see cref="TextBox.SelectedText"/> so Undo / Redo keep working.
    /// Notecards keep the stock text box apart from indentation-preserving Enter, smart Home and zoom.
    /// </summary>
    public partial class EditorWindow
    {
        private const double MinimumFontSize = 8;
        private const double MaximumFontSize = 40;
        private const int MaximumOccurrences = 2000;

        private readonly DispatcherTimer _hoverTimer = new() { Interval = TimeSpan.FromMilliseconds(450) };
        private readonly DispatcherTimer _lintTimer = new() { Interval = TimeSpan.FromMilliseconds(600) };
        private readonly List<(ScriptErrorRow Row, int Start, int Length)> _errorAnchors = [];
        private string _anchorText = string.Empty;
        private bool _errorsDirty = true;
        private string? _lintText;
        private int _renameStart = -1;
        private int _renameEnd = -1;
        private ScriptLineGutter? _gutter;
        private ScrollViewer? _scrollViewer;
        private double _defaultFontSize;
        private ScriptCodeMask? _mask;
        private bool _maskLuau;
        private ScriptDocumentSymbols? _symbols;
        private string? _symbolsText;
        private bool _symbolsLuau;
        private bool _applyingEdit;
        private bool _refreshPending;
        private char _pendingTyped;
        private int _completionStart = -1;
        private bool _completionExplicit;
        private bool _signatureWanted;
        private Point _hoverPoint;
        private int _hoverWordStart = -1;
        private bool _outlineResetting;

        private ScriptLanguage Language => ViewModel is { IsScript: true } view
            ? view.IsLuauLanguage ? ScriptLanguage.Luau : ScriptLanguage.Lsl
            : ScriptLanguage.Plain;

        private bool IsLuau => Language == ScriptLanguage.Luau;

        private bool CanEdit => ViewModel is { CanSave: true } && EditorText.IsReadOnly == false;

        private string CurrentText => EditorText.Text ?? string.Empty;

        private int SelectionLow => Math.Min(EditorText.SelectionStart, EditorText.SelectionEnd);

        private int SelectionHigh => Math.Max(EditorText.SelectionStart, EditorText.SelectionEnd);

        private void InitializeCodeAssist()
        {
            // Every line break the editor writes is "\n", like the loaded script text (ScriptEditorText.NormalizeLoadedScript).
            EditorText.NewLine = "\n";
            EditorText.AddHandler(KeyDownEvent, OnEditorKeyDown, RoutingStrategies.Tunnel);
            EditorText.AddHandler(TextInputEvent, OnEditorTextInput, RoutingStrategies.Tunnel);
            EditorText.AddHandler(PointerWheelChangedEvent, OnEditorPointerWheel, RoutingStrategies.Tunnel);
            EditorText.AddHandler(PointerPressedEvent, (_, _) => { HideHover(); CloseCompletion(); }, RoutingStrategies.Tunnel, handledEventsToo: true);
            EditorText.PointerMoved += OnEditorPointerMoved;
            EditorText.PointerExited += (_, _) => HideHover();
            EditorText.LostFocus += (_, _) => Dispatcher.UIThread.Post(() =>
            {
                if (EditorText.IsFocused == false && CompletionPopup.Child?.IsPointerOver != true)
                {
                    CloseCompletion();
                    CloseSignature();
                }

                RequestRefresh();
            });
            EditorText.GotFocus += (_, _) => RequestRefresh();
            Deactivated += (_, _) =>
            {
                CloseCompletion();
                CloseSignature();
                HideHover();
            };
            _hoverTimer.Tick += OnHoverTimerTick;
            _lintTimer.Tick += OnLintTimerTick;
            Closed += (_, _) =>
            {
                _hoverTimer.Stop();
                _lintTimer.Stop();
            };
            EditorText.AddHandler(TextBox.PastingFromClipboardEvent, OnEditorPasting, RoutingStrategies.Bubble, handledEventsToo: false);
            EditorText.AddHandler(PointerPressedEvent, OnEditorPointerPressedForDefinition, RoutingStrategies.Tunnel);
            RebuildSnippetMenus();
        }

        /// <summary>Called from TemplateApplied: finds the gutter and scroll viewer next to the presenter.</summary>
        private void AttachCodeAssistTemplate(INameScope scope)
        {
            _gutter = scope.Find<ScriptLineGutter>("PART_Gutter");
            if (scope.Find<ScriptDecorationLayer>("PART_Decorations") is { } decorations)
            {
                decorations.Presenter = _presenter;
            }

            if (_scrollViewer is not null)
            {
                _scrollViewer.ScrollChanged -= OnEditorScrollChanged;
            }

            _scrollViewer = scope.Find<ScrollViewer>("PART_ScrollViewer");
            if (_scrollViewer is not null)
            {
                _scrollViewer.ScrollChanged += OnEditorScrollChanged;
            }

            if (_gutter is not null && _presenter is not null)
            {
                _gutter.Attach(EditorText, _presenter);
                _gutter.LineClicked += (_, line) => SelectLineNumber(line);
            }

            if (_defaultFontSize <= 0)
            {
                _defaultFontSize = EditorText.FontSize;
                // The zoom is shared by every editor window and kept with the viewer settings.
                if (ViewModel?.Owner.Settings.ScriptEditorFontSize is > 0 and var saved)
                {
                    EditorText.FontSize = Math.Clamp(saved, MinimumFontSize, MaximumFontSize);
                }
            }

            UpdateLanguageChrome();
        }

        /// <summary>Shows the gutter for scripts and resets per-language caches.</summary>
        private void UpdateLanguageChrome()
        {
            if (_gutter is not null)
            {
                _gutter.IsVisible = ViewModel?.IsScript == true;
            }

            _mask = null;
            _symbols = null;
            CloseCompletion();
            CloseSignature();
            RebuildSnippetMenus();
            RequestRefresh();
        }

        private void OnEditorScrollChanged(object? sender, ScrollChangedEventArgs e)
        {
            _gutter?.InvalidateVisual();
            HideHover();
            if (CompletionPopup.IsOpen || SignaturePopup.IsOpen)
            {
                RequestRefresh();
            }
        }

        // ---- Caches ------------------------------------------------------------------------------------------------

        private ScriptCodeMask Mask(string text)
        {
            var luau = IsLuau;
            if (_mask is null || ReferenceEquals(_mask.Text, text) == false || _maskLuau != luau)
            {
                _mask = Language == ScriptLanguage.Plain ? ScriptCodeMask.Empty(text) : ScriptCodeMask.Build(text, luau);
                _maskLuau = luau;
            }

            return _mask;
        }

        private ScriptDocumentSymbols Symbols(string text)
        {
            var luau = IsLuau;
            if (_symbols is null || ReferenceEquals(_symbolsText, text) == false || _symbolsLuau != luau)
            {
                _symbols = ScriptCodeAssist.CollectSymbols(text, Mask(text), luau);
                _symbolsText = text;
                _symbolsLuau = luau;
            }

            return _symbols;
        }

        // ---- Applying edits --------------------------------------------------------------------------------------------

        /// <summary>Applies one edit through the text box's own input path (kept in Undo), then places caret / selection.</summary>
        internal void ApplyEdit(ScriptTextEdit edit)
        {
            _applyingEdit = true;
            try
            {
                if (edit.ChangesText)
                {
                    EditorText.CaretIndex = edit.End;
                    EditorText.SelectionStart = edit.Start;
                    EditorText.SelectionEnd = edit.End;
                    EditorText.SelectedText = edit.Text;
                }

                if (edit.HasSelection)
                {
                    EditorText.CaretIndex = edit.SelectionEnd;
                    EditorText.SelectionStart = edit.SelectionStart;
                    EditorText.SelectionEnd = edit.SelectionEnd;
                }
                else
                {
                    EditorText.ClearSelection();
                    EditorText.CaretIndex = Math.Clamp(edit.Caret, 0, CurrentText.Length);
                }
            }
            finally
            {
                _applyingEdit = false;
            }

            RequestRefresh();
        }

        private void SelectRange(int anchor, int active)
        {
            var length = CurrentText.Length;
            anchor = Math.Clamp(anchor, 0, length);
            active = Math.Clamp(active, 0, length);
            EditorText.CaretIndex = active;
            EditorText.SelectionStart = anchor;
            EditorText.SelectionEnd = active;
        }

        private void MoveToOffset(int offset, int length = 0)
        {
            var text = CurrentText;
            offset = Math.Clamp(offset, 0, text.Length);
            EditorText.ScrollToLine(ScriptEditorText.LineColumnOf(text, offset).Line);
            if (length > 0)
            {
                SelectRange(offset, offset + length);
            }
            else
            {
                EditorText.ClearSelection();
                EditorText.CaretIndex = offset;
            }

            EditorText.Focus();
        }

        private void SelectLineNumber(int line)
        {
            var text = CurrentText;
            var start = ScriptEditorText.OffsetOf(text, line, 0);
            var (lineStart, lineEnd) = ScriptCodeAssist.LineSelection(text, start, start);
            SelectRange(lineStart, lineEnd);
        }

        // ---- Keys --------------------------------------------------------------------------------------------------

        private void OnEditorKeyDown(object? sender, KeyEventArgs e)
        {
            if (ViewModel is null || e.Handled)
            {
                return;
            }

            HideHover();
            var modifiers = e.KeyModifiers;
            if (CompletionPopup.IsOpen && modifiers == KeyModifiers.None)
            {
                switch (e.Key)
                {
                    case Key.Down:
                        MoveCompletionSelection(1);
                        e.Handled = true;
                        return;
                    case Key.Up:
                        MoveCompletionSelection(-1);
                        e.Handled = true;
                        return;
                    case Key.PageDown:
                        MoveCompletionSelection(8);
                        e.Handled = true;
                        return;
                    case Key.PageUp:
                        MoveCompletionSelection(-8);
                        e.Handled = true;
                        return;
                    case Key.Tab when TryExpandSnippet():
                        e.Handled = true;
                        return;
                    case Key.Enter when CompletionMatchesTypedWord():
                        // The word is already complete ("default⏎"): Enter is a new line, not an accept.
                        CloseCompletion();
                        break;
                    case Key.Enter or Key.Tab:
                        AcceptCompletion();
                        e.Handled = true;
                        return;
                    case Key.Escape:
                        CloseCompletion();
                        e.Handled = true;
                        return;
                }
            }

            if (e.Key == Key.Escape && SignaturePopup.IsOpen)
            {
                CloseSignature();
                e.Handled = true;
                return;
            }

            var command = CommandFor(e.Key, modifiers);
            if (command is not null && RunCodeCommand(command))
            {
                e.Handled = true;
            }
        }

        private static string? CommandFor(Key key, KeyModifiers modifiers)
        {
            const KeyModifiers ctrl = KeyModifiers.Control;
            const KeyModifiers ctrlShift = KeyModifiers.Control | KeyModifiers.Shift;
            return (key, modifiers) switch
            {
                (Key.Enter, KeyModifiers.None or KeyModifiers.Shift) => "enter",
                (Key.Enter, ctrl) => "lineBelow",
                (Key.Enter, ctrlShift) => "lineAbove",
                (Key.Tab, KeyModifiers.None) => "tab",
                (Key.Tab, KeyModifiers.Shift) => "outdent",
                (Key.Back, KeyModifiers.None) => "backspace",
                (Key.Home, KeyModifiers.None) => "home",
                (Key.Home, KeyModifiers.Shift) => "homeSelect",
                (Key.Oem2 or Key.Divide, ctrl) => "comment",
                (Key.D, ctrl) => "duplicate",
                (Key.K, ctrlShift) => "deleteLine",
                (Key.Up, KeyModifiers.Alt) => "moveUp",
                (Key.Down, KeyModifiers.Alt) => "moveDown",
                (Key.L, ctrl) => "selectLine",
                (Key.Oem6, ctrl) => "indent",
                (Key.Oem4, ctrl) => "outdent",
                (Key.M, ctrl) or (Key.Oem5, ctrlShift) => "bracket",
                (Key.Space, ctrl) => "complete",
                (Key.Space, ctrlShift) => "signature",
                (Key.F12, KeyModifiers.None) => "definition",
                (Key.F2, KeyModifiers.None) => "rename",
                (Key.OemPeriod, ctrl) => "quickFix",
                (Key.F1, KeyModifiers.None) => "help",
                (Key.F, ctrlShift) => "format",
                (Key.OemPlus or Key.Add, ctrl) => "zoomIn",
                (Key.OemMinus or Key.Subtract, ctrl) => "zoomOut",
                (Key.D0 or Key.NumPad0, ctrl) => "zoomReset",
                _ => null,
            };
        }

        /// <summary>Runs one named editor command (keys, the Code menu and diagnostics); false when it did nothing.</summary>
        internal bool RunCodeCommand(string command)
        {
            var language = Language;
            var script = language != ScriptLanguage.Plain;
            var text = CurrentText;
            var low = Math.Clamp(SelectionLow, 0, text.Length);
            var high = Math.Clamp(SelectionHigh, low, text.Length);
            var caret = Math.Clamp(EditorText.CaretIndex, 0, text.Length);
            if (low == high)
            {
                low = high = caret;
            }

            switch (command)
            {
                case "zoomIn":
                    Zoom(1);
                    return true;
                case "zoomOut":
                    Zoom(-1);
                    return true;
                case "zoomReset":
                    Zoom(0);
                    return true;
                case "home":
                {
                    EditorText.ClearSelection();
                    EditorText.CaretIndex = ScriptCodeAssist.SmartHome(text, caret);
                    return true;
                }

                case "homeSelect":
                {
                    var anchor = EditorText.SelectionStart != EditorText.SelectionEnd ? EditorText.SelectionStart : caret;
                    SelectRange(anchor, ScriptCodeAssist.SmartHome(text, caret));
                    return true;
                }

                case "enter" when CanEdit:
                    CloseCompletion();
                    ApplyEdit(ScriptCodeAssist.Enter(text, low, high, language, Mask(text)));
                    return true;
            }

            if (script == false)
            {
                return false;
            }

            switch (command)
            {
                case "selectLine":
                {
                    var (start, end) = ScriptCodeAssist.LineSelection(text, low, high);
                    SelectRange(start, end);
                    return true;
                }

                case "bracket":
                {
                    if (ScriptCodeAssist.MatchBracket(text, caret, Mask(text)) is not var (open, close))
                    {
                        return false;
                    }

                    var touchedBefore = caret > 0 && (caret - 1 == open || caret - 1 == close);
                    var touched = touchedBefore ? caret - 1 : caret;
                    var partner = touched == open ? close : open;
                    MoveToOffset(partner + (touchedBefore ? 1 : 0));
                    return true;
                }

                case "complete":
                    OpenCompletion(explicitRequest: true);
                    return true;
                case "signature":
                    _signatureWanted = true;
                    UpdateSignature();
                    return true;
                case "definition":
                    return GoToDefinition();
                case "rename":
                    return BeginRename();
                case "quickFix":
                    return ApplyQuickFix();
                case "help":
                    OpenHelpForCaret();
                    return true;
            }

            if (CanEdit == false)
            {
                return false;
            }

            if (command == "tab" && TryExpandSnippet())
            {
                return true;
            }

            if (command == "format")
            {
                var formatted = ScriptFormatter.FormatEdit(text, caret, IsLuau);
                if (formatted.Text == text)
                {
                    ViewModel?.ReportStatus("The indentation is already tidy.");
                    return true;
                }

                CloseCompletion();
                ApplyEdit(formatted);
                ViewModel?.ReportStatus("Document formatted. Ctrl+Z undoes it.");
                return true;
            }

            ScriptTextEdit? edit = command switch
            {
                "lineBelow" => ScriptCodeAssist.InsertLine(text, caret, above: false, language, Mask(text)),
                "lineAbove" => ScriptCodeAssist.InsertLine(text, caret, above: true, language, Mask(text)),
                "tab" => ScriptCodeAssist.Tab(text, low, high, outdent: false),
                "outdent" => ScriptCodeAssist.IndentLines(text, low, high, outdent: true),
                "indent" => ScriptCodeAssist.IndentLines(text, low, high, outdent: false),
                "backspace" => ScriptCodeAssist.Backspace(text, low, high, language),
                "comment" => ScriptCodeAssist.ToggleComment(text, low, high, language),
                "duplicate" => ScriptCodeAssist.DuplicateLines(text, low, high),
                "deleteLine" => ScriptCodeAssist.DeleteLines(text, low, high),
                "moveUp" => ScriptCodeAssist.MoveLines(text, low, high, up: true),
                "moveDown" => ScriptCodeAssist.MoveLines(text, low, high, up: false),
                _ => null,
            };
            if (edit is not { } change)
            {
                // Backspace with nothing special falls through to the text box; the list follows on the next refresh.
                return false;
            }

            if (command != "backspace")
            {
                CloseCompletion();
            }

            ApplyEdit(change);
            return true;
        }

        private void OnEditorTextInput(object? sender, TextInputEventArgs e)
        {
            if (e.Handled || e.Text is not { Length: 1 } typed || Language == ScriptLanguage.Plain || CanEdit == false)
            {
                return;
            }

            var c = typed[0];
            _pendingTyped = c;
            RequestRefresh();

            // '(' commits the highlighted function, the way an IDE list does, and opens its parameters.
            if (c == '(' && CompletionPopup.IsOpen && CompletionList.SelectedItem is ScriptCompletionItem { IsCallable: true })
            {
                AcceptCompletion();
                e.Handled = true;
                return;
            }

            var text = CurrentText;
            if (ScriptCodeAssist.TypeChar(text, EditorText.SelectionStart, EditorText.SelectionEnd, c, Language, Mask(text)) is { } edit)
            {
                e.Handled = true;
                ApplyEdit(edit);
            }
        }

        private void OnEditorPointerWheel(object? sender, PointerWheelEventArgs e)
        {
            if (e.KeyModifiers == KeyModifiers.Control && e.Delta.Y != 0)
            {
                Zoom(e.Delta.Y > 0 ? 1 : -1);
                e.Handled = true;
            }
        }

        private void Zoom(int direction)
        {
            if (_defaultFontSize <= 0)
            {
                _defaultFontSize = EditorText.FontSize;
            }

            EditorText.FontSize = direction == 0
                ? _defaultFontSize
                : Math.Clamp(EditorText.FontSize + direction, MinimumFontSize, MaximumFontSize);
            if (ViewModel?.Owner.Settings is { } settings)
            {
                var stored = direction == 0 ? 0 : EditorText.FontSize;
                if (settings.ScriptEditorFontSize != stored)
                {
                    settings.ScriptEditorFontSize = stored;
                    settings.Save();
                }
            }

            _gutter?.InvalidateMeasure();
            _gutter?.InvalidateVisual();
            RequestRefresh();
        }

        private bool GoToDefinition() => GoToDefinitionAt(EditorText.CaretIndex);

        private bool GoToDefinitionAt(int offset)
        {
            var text = CurrentText;
            if (ScriptCodeAssist.WordAt(text, offset, IsLuau) is not var (start, end))
            {
                return false;
            }

            var word = text[start..end];
            var symbols = Symbols(text);
            var target = symbols.FindFunction(word)?.Offset ?? symbols.FindVariable(word)?.Offset ?? -1;
            if (target < 0)
            {
                // A state name jumps to its "state name {" line.
                var entry = symbols.Outline.FirstOrDefault(item => item.Label == "state " + word || (word == "default" && item.Label == "default"));
                target = entry?.Offset ?? -1;
            }

            if (target < 0)
            {
                return false;
            }

            var nameStart = text.IndexOf(word, target, StringComparison.Ordinal);
            MoveToOffset(nameStart >= 0 ? nameStart : target, word.Length);
            return true;
        }

        /// <summary>Ctrl+click on a name goes to its definition, as in an IDE.</summary>
        private void OnEditorPointerPressedForDefinition(object? sender, PointerPressedEventArgs e)
        {
            if (Language == ScriptLanguage.Plain || _presenter is null || e.KeyModifiers != KeyModifiers.Control
                || e.GetCurrentPoint(EditorText).Properties.IsLeftButtonPressed == false)
            {
                return;
            }

            var hit = _presenter.TextLayout.HitTestPoint(e.GetPosition(_presenter));
            if (hit.IsInside && GoToDefinitionAt(hit.TextPosition))
            {
                e.Handled = true;
            }
        }

        // ---- Paste -------------------------------------------------------------------------------------------------

        /// <summary>A multi-line paste is re-indented for where it lands (<see cref="ScriptCodeAssist.PasteEdit"/>).</summary>
        private async void OnEditorPasting(object? sender, RoutedEventArgs e)
        {
            if (Language == ScriptLanguage.Plain || CanEdit == false || Clipboard is not { } clipboard)
            {
                return;
            }

            // The text box would read the clipboard itself; take over, and fall back to its paste for one line.
            e.Handled = true;
            string? paste;
            try
            {
                paste = await clipboard.TryGetTextAsync().ConfigureAwait(true);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                paste = null;
            }

            if (string.IsNullOrEmpty(paste))
            {
                return;
            }

            PasteText(paste);
        }

        /// <summary>Pastes <paramref name="paste"/> at the selection with the paste rules (diagnostics too).</summary>
        internal void PasteText(string paste)
        {
            var text = CurrentText;
            var edit = ScriptCodeAssist.PasteEdit(text, EditorText.SelectionStart, EditorText.SelectionEnd, paste);
            if (edit is null)
            {
                var low = Math.Clamp(SelectionLow, 0, text.Length);
                var high = Math.Clamp(SelectionHigh, low, text.Length);
                if (low == high)
                {
                    low = high = Math.Clamp(EditorText.CaretIndex, 0, text.Length);
                }

                edit = new ScriptTextEdit(low, high, paste, low + paste.Length);
            }

            CloseCompletion();
            ApplyEdit(edit.Value);
        }

        // ---- Rename ------------------------------------------------------------------------------------------------

        /// <summary>F2: a small box over the name; Enter renames every use in code (one Undo step), Esc cancels.</summary>
        private bool BeginRename()
        {
            var text = CurrentText;
            if (CanEdit == false || ScriptCodeAssist.WordAt(text, EditorText.CaretIndex, false) is not var (start, end)
                || Mask(text).IsCode(start) == false || CharacterRect(start) is not { } rect)
            {
                return false;
            }

            var word = text[start..end];
            if (ViewModel?.Keywords?.Find(word) is not null)
            {
                // Keywords, library functions and constants are not the script's to rename.
                ShowHoverMessage(start, word, "is a built-in name and cannot be renamed.");
                return true;
            }

            _renameStart = start;
            _renameEnd = end;
            CloseCompletion();
            CloseSignature();
            HideHover();
            RenameBox.Text = word;
            var uses = ScriptCodeAssist.WordOccurrences(text, word, Mask(text)).Count;
            RenameHint.Text = $"Renames {uses} {(uses == 1 ? "use" : "uses")} · Enter to apply, Esc to cancel";
            ShowPopup(RenamePopup, rect);
            Dispatcher.UIThread.Post(() =>
            {
                RenameBox.Focus();
                RenameBox.SelectAll();
            });
            return true;
        }

        /// <summary>Renames the identifier at <paramref name="offset"/> (diagnostics, and Enter in the rename box).</summary>
        internal bool RenameAt(int offset, string newName)
        {
            var text = CurrentText;
            if (CanEdit == false || ScriptCodeAssist.WordAt(text, offset, false) is not var (start, end)
                || ScriptCodeAssist.Rename(text, start, end, newName.Trim(), Mask(text)) is not { } edit)
            {
                return false;
            }

            ApplyEdit(edit);
            return true;
        }

        private void OnRenameBoxKeyDown(object? sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                var start = _renameStart;
                var name = RenameBox.Text ?? string.Empty;
                EndRename();
                if (start >= 0 && RenameAt(start, name) == false && ScriptCodeAssist.IsIdentifier(name.Trim()) == false)
                {
                    ShowHoverMessage(start, name.Trim(), "is not a valid name: use letters, digits and _, not starting with a digit.");
                }
            }
            else if (e.Key == Key.Escape)
            {
                e.Handled = true;
                EndRename();
            }
        }

        private void OnRenameBoxLostFocus(object? sender, RoutedEventArgs e)
        {
            if (RenamePopup.IsOpen)
            {
                EndRename();
            }
        }

        private void EndRename()
        {
            _renameStart = _renameEnd = -1;
            RenamePopup.IsOpen = false;
            EditorText.Focus();
        }

        private void OnCodeCommandClick(object? sender, RoutedEventArgs e)
        {
            if (sender is MenuItem { Tag: string command })
            {
                EditorText.Focus();
                Dispatcher.UIThread.Post(() => RunCodeCommand(command));
            }
        }

        private void OnFindPreviousClick(object? sender, RoutedEventArgs e)
        {
            if (string.IsNullOrEmpty(ViewModel?.SearchText))
            {
                OpenSearch();
                return;
            }

            SearchPrevious();
        }

        private void OnFindNextClick(object? sender, RoutedEventArgs e)
        {
            if (string.IsNullOrEmpty(ViewModel?.SearchText))
            {
                OpenSearch();
                return;
            }

            SearchNext();
        }

        // ---- Refresh (decorations, completion and parameter info follow every caret or text change) ---------------

        /// <summary>Called from the caret / text / selection property hook.</summary>
        private void OnEditorStateChanged()
        {
            if (_applyingEdit == false)
            {
                RequestRefresh();
            }
        }

        private void RequestRefresh()
        {
            if (_refreshPending)
            {
                return;
            }

            _refreshPending = true;
            // After the text box has applied the input and laid out, so caret rectangles and scroll offsets are current.
            Dispatcher.UIThread.Post(RefreshAssist, DispatcherPriority.Background);
        }

        private void RefreshAssist()
        {
            _refreshPending = false;
            var typed = _pendingTyped;
            _pendingTyped = '\0';
            UpdateDecorations();
            if (Language == ScriptLanguage.Plain)
            {
                CloseCompletion();
                CloseSignature();
                return;
            }

            if (typed != '\0')
            {
                if (ScriptCodeAssist.IsWordChar(typed) || (IsLuau && typed == '.'))
                {
                    if (CompletionPopup.IsOpen)
                    {
                        UpdateCompletion();
                    }
                    else
                    {
                        OpenCompletion(explicitRequest: false);
                    }
                }
                else
                {
                    CloseCompletion();
                }

                if (typed is '(' or ',')
                {
                    _signatureWanted = true;
                }
            }
            else if (CompletionPopup.IsOpen)
            {
                UpdateCompletion();
            }

            if (_signatureWanted || SignaturePopup.IsOpen)
            {
                UpdateSignature();
            }
        }

        private void UpdateDecorations()
        {
            if (_presenter is null)
            {
                return;
            }

            var script = Language != ScriptLanguage.Plain;
            _presenter.ShowCurrentLine = script && EditorText.IsFocused;
            if (script == false)
            {
                _presenter.SetBracketPair(-1, -1);
                _presenter.SetOccurrences([]);
                _presenter.SetErrorRanges([]);
                _presenter.SetWarningRanges([]);
                _presenter.SetSearchMatches([]);
                return;
            }

            var text = CurrentText;
            var caret = Math.Clamp(EditorText.CaretIndex, 0, text.Length);
            var mask = Mask(text);
            var noSelection = EditorText.SelectionStart == EditorText.SelectionEnd;
            if (noSelection && ScriptCodeAssist.MatchBracket(text, caret, mask) is var (open, close))
            {
                _presenter.SetBracketPair(open, close);
            }
            else
            {
                _presenter.SetBracketPair(-1, -1);
            }

            _presenter.SetOccurrences(noSelection ? FindOccurrences(text, caret, mask) : []);

            // Compiler messages: a squiggle under the word at each reported position (moved along as the text is
            // edited, gone once its code is touched) and a marker in the gutter.
            TrackErrorAnchors(text);
            var errorLines = new HashSet<int>();
            var errors = new (int Start, int Length)[_errorAnchors.Count];
            for (var index = 0; index < _errorAnchors.Count; index++)
            {
                var anchor = _errorAnchors[index];
                errors[index] = (anchor.Start, anchor.Length);
                errorLines.Add(ScriptEditorText.LineColumnOf(text, anchor.Start).Line);
            }

            _presenter.SetErrorRanges(errors);
            UpdateQuickFix(text, caret);
            _presenter.SetSearchMatches(FindSearchMatches(text));
            if (ReferenceEquals(_lintText, text) == false)
            {
                // Bracket checks wait for a pause in typing so a half-typed call is not flagged.
                _lintTimer.Stop();
                _lintTimer.Start();
            }

            var warningLines = new HashSet<int>();
            foreach (var (start, _) in _presenter.WarningRanges)
            {
                warningLines.Add(ScriptEditorText.LineColumnOf(text, start).Line);
            }

            _presenter.InvalidateDecorations();
            if (_gutter is not null)
            {
                // The same numbering as the status bar and the compiler messages.
                _gutter.FirstLineNumber = IsLuau ? 1 : 0;
                _gutter.LineCount = text.AsSpan().Count('\n') + 1;
                _gutter.CaretLine = ScriptEditorText.LineColumnOf(text, caret).Line;
                _gutter.SetErrorLines(errorLines);
                _gutter.SetWarningLines(warningLines);
            }
        }

        /// <summary>
        /// Keeps the compiler-message anchors on their code: rebuilt from line/column when the message list changes,
        /// otherwise moved through each text change (<see cref="ScriptCodeAssist.ShiftRange"/>).
        /// </summary>
        private void TrackErrorAnchors(string text)
        {
            if (_errorsDirty)
            {
                _errorsDirty = false;
                _errorAnchors.Clear();
                foreach (var row in ViewModel?.Errors ?? [])
                {
                    if (row.HasPosition == false)
                    {
                        continue;
                    }

                    var offset = ScriptEditorText.OffsetOf(text, ErrorLineIndex(row), row.Column);
                    var length = ScriptCodeAssist.WordAt(text, offset, false) is var (wordStart, wordEnd) && wordStart == offset ? wordEnd - wordStart : 1;
                    _errorAnchors.Add((row, offset, length));
                }
            }
            else if (ReferenceEquals(_anchorText, text) == false && _errorAnchors.Count > 0)
            {
                var change = ScriptCodeAssist.Diff(_anchorText, text);
                for (var index = _errorAnchors.Count - 1; index >= 0; index--)
                {
                    var anchor = _errorAnchors[index];
                    if (ScriptCodeAssist.ShiftAnchor(_anchorText, anchor.Start, anchor.Length, change) is var (start, length))
                    {
                        _errorAnchors[index] = (anchor.Row, start, length);
                    }
                    else
                    {
                        _errorAnchors.RemoveAt(index);
                    }
                }
            }

            _anchorText = text;
        }

        /// <summary>Where a compiler message points now (tracked through edits), or null once its code was edited.</summary>
        private int? ErrorAnchorOf(ScriptErrorRow row)
        {
            TrackErrorAnchors(CurrentText);
            foreach (var anchor in _errorAnchors)
            {
                if (ReferenceEquals(anchor.Row, row))
                {
                    return anchor.Start;
                }
            }

            return null;
        }

        private void OnLintTimerTick(object? sender, EventArgs e)
        {
            _lintTimer.Stop();
            if (_presenter is null)
            {
                return;
            }

            var text = CurrentText;
            _lintText = text;
            if (Language == ScriptLanguage.Plain)
            {
                _presenter.SetWarningRanges([]);
                return;
            }

            var problems = ScriptCodeAssist.FindBracketProblems(text, Mask(text));
            var warnings = new (int Start, int Length)[Math.Min(problems.Count, 200)];
            for (var index = 0; index < warnings.Length; index++)
            {
                warnings[index] = (problems[index], 1);
            }

            _presenter.SetWarningRanges(warnings);
            RequestRefresh();
        }

        /// <summary>Every match of the open Search / Replace bar's text (tinted in the editor).</summary>
        private (int Start, int Length)[] FindSearchMatches(string text)
        {
            if (ViewModel is not { IsSearchOpen: true, SearchText: { Length: > 0 } search } view)
            {
                return [];
            }

            var comparison = view.CaseInsensitive ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            var matches = new List<(int, int)>();
            var index = 0;
            while (matches.Count < MaximumOccurrences && (index = text.IndexOf(search, index, comparison)) >= 0)
            {
                matches.Add((index, search.Length));
                index += search.Length;
            }

            return [.. matches];
        }

        /// <summary>The 0-based text line of a compiler message: LSL counts from 0, Luau from 1 (onErrorList).</summary>
        private int ErrorLineIndex(ScriptErrorRow row) => Math.Max(0, IsLuau ? row.Line - 1 : row.Line);

        /// <summary>Other whole-word uses of the identifier at the caret, in code only (empty when it is used once).</summary>
        private (int Start, int Length)[] FindOccurrences(string text, int caret, ScriptCodeMask mask)
        {
            if (ScriptCodeAssist.WordAt(text, caret, false) is not var (start, end) || end - start < 2 || mask.IsCode(start) == false)
            {
                return [];
            }

            var word = text[start..end];
            if (ViewModel?.Keywords?.Find(word) is { Kind: ScriptKeywordKind.Control or ScriptKeywordKind.Type })
            {
                return [];
            }

            var found = ScriptCodeAssist.WordOccurrences(text, word, mask, MaximumOccurrences);
            if (found.Count < 2)
            {
                return [];
            }

            var ranges = new (int Start, int Length)[found.Count];
            for (var index = 0; index < ranges.Length; index++)
            {
                ranges[index] = (found[index], word.Length);
            }

            return ranges;
        }

        // ---- Completion list ---------------------------------------------------------------------------------------

        private void OpenCompletion(bool explicitRequest)
        {
            var text = CurrentText;
            var caret = Math.Clamp(EditorText.CaretIndex, 0, text.Length);
            if (EditorText.SelectionStart != EditorText.SelectionEnd || Mask(text).IsInLiteral(caret))
            {
                return;
            }

            var start = ScriptCodeAssist.WordStart(text, caret, IsLuau);
            var prefix = text[start..caret];
            if (explicitRequest == false)
            {
                if (prefix.Length < 2 || char.IsDigit(prefix[0]) || IsDeclarationName(text, start))
                {
                    return;
                }
            }

            _completionStart = start;
            _completionExplicit = explicitRequest;
            UpdateCompletion();
        }

        /// <summary>"integer na|" or "function na|": the user is naming something new, so the list stays shut.</summary>
        private bool IsDeclarationName(string text, int wordStart)
        {
            var end = wordStart;
            while (end > 0 && text[end - 1] is ' ' or '\t')
            {
                end--;
            }

            if (end == wordStart)
            {
                return false;
            }

            var start = end;
            while (start > 0 && ScriptCodeAssist.IsWordChar(text[start - 1]))
            {
                start--;
            }

            var previous = text[start..end];
            return previous is "integer" or "float" or "string" or "key" or "vector" or "rotation" or "quaternion" or "list" or "local" or "function";
        }

        private void UpdateCompletion()
        {
            var text = CurrentText;
            var caret = Math.Clamp(EditorText.CaretIndex, 0, text.Length);
            if (_completionStart < 0 || caret < _completionStart || EditorText.SelectionStart != EditorText.SelectionEnd)
            {
                CloseCompletion();
                return;
            }

            var start = ScriptCodeAssist.WordStart(text, caret, IsLuau);
            if (start != _completionStart && start > _completionStart)
            {
                CloseCompletion();
                return;
            }

            _completionStart = start;
            var prefix = text[start..caret];
            if (prefix.Length == 0 && _completionExplicit == false)
            {
                CloseCompletion();
                return;
            }

            var language = Language;
            var mask = Mask(text);
            var scope = language == ScriptLanguage.Lsl ? ScriptCodeAssist.ScopeAt(text, start, mask) : ScriptScope.Code;
            var items = ScriptCodeAssist.Complete(
                prefix,
                ViewModel?.Keywords,
                Symbols(text),
                language,
                scope,
                ScriptCodeAssist.AfterStateKeyword(text, start));
            if (items.Count == 0 || (items.Count == 1 && items[0].Name == prefix && _completionExplicit == false))
            {
                CloseCompletion();
                return;
            }

            var previous = CompletionList.SelectedItem as ScriptCompletionItem;
            CompletionList.ItemsSource = items;
            var keep = previous is null ? -1 : items.FindIndex(item => item.Name == previous.Name);
            CompletionList.SelectedIndex = keep >= 0 && prefix.Length == 0 ? keep : 0;
            CompletionList.ScrollIntoView(CompletionList.SelectedIndex);
            if (CharacterRect(start) is not { } rect)
            {
                CloseCompletion();
                return;
            }

            ShowPopup(CompletionPopup, rect);
        }

        private void MoveCompletionSelection(int delta)
        {
            var count = CompletionList.ItemCount;
            if (count == 0)
            {
                return;
            }

            var index = CompletionList.SelectedIndex + delta;
            index = delta is 1 or -1 ? (index % count + count) % count : Math.Clamp(index, 0, count - 1);
            CompletionList.SelectedIndex = index;
            CompletionList.ScrollIntoView(index);
        }

        private bool CompletionMatchesTypedWord()
        {
            var text = CurrentText;
            var caret = Math.Clamp(EditorText.CaretIndex, 0, text.Length);
            return CompletionList.SelectedItem is ScriptCompletionItem item && _completionStart >= 0 && _completionStart <= caret
                && string.Equals(item.Name, text[_completionStart..caret], StringComparison.Ordinal);
        }

        private void AcceptCompletion()
        {
            if (CompletionList.SelectedItem is not ScriptCompletionItem item || CanEdit == false)
            {
                CloseCompletion();
                return;
            }

            var text = CurrentText;
            var caret = Math.Clamp(EditorText.CaretIndex, 0, text.Length);
            var start = Math.Clamp(_completionStart, 0, caret);
            var end = ScriptCodeAssist.WordEnd(text, caret, IsLuau);
            var scope = Language == ScriptLanguage.Lsl ? ScriptCodeAssist.ScopeAt(text, start, Mask(text)) : ScriptScope.Code;
            CloseCompletion();
            ApplyEdit(ScriptCodeAssist.AcceptCompletion(text, start, end, item, Language, scope));
            if (item.IsCallable && item.Parameters.Count > 0)
            {
                _signatureWanted = true;
                RequestRefresh();
            }
        }

        private void CloseCompletion()
        {
            _completionStart = -1;
            _completionExplicit = false;
            if (CompletionPopup.IsOpen)
            {
                CompletionPopup.IsOpen = false;
            }
        }

        private void OnCompletionSelectionChanged(object? sender, SelectionChangedEventArgs e)
        {
            if (CompletionList.SelectedItem is ScriptCompletionItem item)
            {
                CompletionKind.Text = item.KindLabel;
                CompletionDetail.Text = item.Detail.Length > 0 ? item.Detail : item.Name;
                CompletionDescription.Text = item.Description;
                CompletionDescription.IsVisible = item.Description.Length > 0;
                // The focus stays in the script
                SayAside.Say(EditorText, () => CompletionPopup.IsOpen ? SayAside.Row(item.ToString(), CompletionList.SelectedIndex, CompletionList.ItemCount) : string.Empty);
            }
        }

        private void OnCompletionTapped(object? sender, TappedEventArgs e)
        {
            EditorText.Focus();
            AcceptCompletion();
        }

        // ---- Parameter info ----------------------------------------------------------------------------------------

        private void UpdateSignature()
        {
            var text = CurrentText;
            var caret = Math.Clamp(EditorText.CaretIndex, 0, text.Length);
            if (Language == ScriptLanguage.Plain || EditorText.SelectionStart != EditorText.SelectionEnd || EditorText.IsFocused == false)
            {
                CloseSignature();
                return;
            }

            var mask = Mask(text);
            if (mask.IsInLiteral(caret) && mask.StringAt(Math.Max(0, caret - 1)) is null)
            {
                // Inside a comment: nothing to show.
                CloseSignature();
                return;
            }

            ScriptSignature? signature = null;
            ScriptCallContext context = default;
            var symbols = Symbols(text);
            foreach (var candidate in ScriptCodeAssist.CallContexts(text, caret, mask, IsLuau))
            {
                if (ScriptCodeAssist.ResolveSignature(candidate.Name, ViewModel?.Keywords, symbols) is { } resolved)
                {
                    signature = resolved;
                    context = candidate;
                    break;
                }
            }

            if (signature is null || CharacterRect(context.NameStart) is not { } rect)
            {
                CloseSignature();
                return;
            }

            SignatureText.Inlines = BuildSignatureInlines(signature, context.ArgumentIndex);
            ShowPopup(SignaturePopup, rect);
        }

        private static readonly FontFamily s_codeFont = new("Consolas, Cascadia Mono, monospace");

        private static InlineCollection BuildSignatureInlines(ScriptSignature signature, int argument)
        {
            var parameters = signature.Parameters;
            var active = argument < parameters.Count ? argument
                : parameters.Count > 0 && parameters[^1].Name == "..." ? parameters.Count - 1
                : -1;
            var inlines = new InlineCollection();
            var head = signature.ReturnType is { Length: > 0 } returnType && returnType is not ("void" or "()")
                ? $"{returnType} {signature.Name}("
                : $"{signature.Name}(";
            inlines.Add(new Run(head) { FontFamily = s_codeFont });
            for (var index = 0; index < parameters.Count; index++)
            {
                if (index > 0)
                {
                    inlines.Add(new Run(", ") { FontFamily = s_codeFont });
                }

                var run = new Run(parameters[index].Label) { FontFamily = s_codeFont };
                if (index == active)
                {
                    run.FontWeight = FontWeight.Bold;
                    run.TextDecorations = TextDecorations.Underline;
                }

                inlines.Add(run);
            }

            inlines.Add(new Run(")") { FontFamily = s_codeFont });
            if (active >= 0 && parameters[active].Description.Length > 0)
            {
                inlines.Add(new LineBreak());
                inlines.Add(new Run(parameters[active].Name + ": ") { FontWeight = FontWeight.SemiBold });
                inlines.Add(new Run(parameters[active].Description));
            }

            if (signature.Description.Length > 0)
            {
                inlines.Add(new LineBreak());
                var description = signature.Description.Length > 400 ? signature.Description[..400] + "…" : signature.Description;
                inlines.Add(new Run(description) { FontStyle = FontStyle.Italic });
            }

            return inlines;
        }

        private void CloseSignature()
        {
            _signatureWanted = false;
            if (SignaturePopup.IsOpen)
            {
                SignaturePopup.IsOpen = false;
            }
        }

        // ---- Hover help --------------------------------------------------------------------------------------------

        private void OnEditorPointerMoved(object? sender, PointerEventArgs e)
        {
            if (Language == ScriptLanguage.Plain || _presenter is null)
            {
                return;
            }

            _hoverPoint = e.GetPosition(_presenter);
            if (HoverPopup.IsOpen && WordIndexAt(_hoverPoint) is var (start, _) && start == _hoverWordStart)
            {
                return;
            }

            HideHover();
            _hoverTimer.Start();
        }

        private (int Start, int End)? WordIndexAt(Point point)
        {
            if (_presenter is null)
            {
                return null;
            }

            var hit = _presenter.TextLayout.HitTestPoint(point);
            if (hit.IsInside == false)
            {
                return null;
            }

            var text = CurrentText;
            var index = Math.Clamp(hit.TextPosition, 0, text.Length);
            return ScriptCodeAssist.WordAt(text, index, IsLuau) is var (start, end) && index < end ? (start, end) : null;
        }

        private void OnHoverTimerTick(object? sender, EventArgs e)
        {
            _hoverTimer.Stop();
            if (CompletionPopup.IsOpen || EditorText.IsPointerOver == false || _presenter is null)
            {
                return;
            }

            var hit = _presenter.TextLayout.HitTestPoint(_hoverPoint);
            if (hit.IsInside && ShowProblemHover(hit.TextPosition))
            {
                return;
            }

            if (WordIndexAt(_hoverPoint) is var (start, end))
            {
                ShowHoverFor(start, end);
            }
        }

        /// <summary>Over a compiler-error or bracket squiggle: what is wrong, in plain words, and the quick fix if any.</summary>
        internal bool ShowProblemHover(int index)
        {
            var text = CurrentText;
            TrackErrorAnchors(text);
            foreach (var anchor in _errorAnchors)
            {
                if (index < anchor.Start || index >= anchor.Start + Math.Max(1, anchor.Length))
                {
                    continue;
                }

                var inlines = new InlineCollection { new Run(anchor.Row.Text) { FontFamily = s_codeFont, FontWeight = FontWeight.SemiBold } };
                if (anchor.Row.HasHelp)
                {
                    inlines.Add(new LineBreak());
                    inlines.Add(new Run(anchor.Row.Help));
                }

                if (QuickFixFor(text, anchor) is { } fix)
                {
                    inlines.Add(new LineBreak());
                    inlines.Add(new Run("Quick fix (Ctrl+.): " + fix.Label) { FontWeight = FontWeight.SemiBold });
                }

                return ShowHoverInlines(anchor.Start, inlines);
            }

            if (_presenter is not null)
            {
                foreach (var (start, length) in _presenter.WarningRanges)
                {
                    if (index >= start && index < start + Math.Max(1, length))
                    {
                        var bracket = text[start];
                        var message = "([{".Contains(bracket)
                            ? $"This '{bracket}' is never closed. Add the matching '{ClosingOf(bracket)}' where it should end."
                            : $"This '{bracket}' has no matching opening bracket. Remove it, or add the opening bracket it belongs to.";
                        return ShowHoverInlines(start, new InlineCollection { new Run(message) });
                    }
                }
            }

            return false;
        }

        private static char ClosingOf(char open) => open switch { '(' => ')', '[' => ']', _ => '}' };

        private bool ShowHoverInlines(int start, InlineCollection inlines)
        {
            if (CharacterRect(start) is not { } rect)
            {
                return false;
            }

            HoverText.Inlines = inlines;
            _hoverWordStart = start;
            ShowPopup(HoverPopup, rect);
            return true;
        }

        // ---- Quick fixes -------------------------------------------------------------------------------------------

        private ScriptQuickFix? _quickFix;

        private ScriptQuickFix? QuickFixFor(string text, (ScriptErrorRow Row, int Start, int Length) anchor) =>
            Language == ScriptLanguage.Lsl && CanEdit
                ? ScriptErrorHelp.SuggestFix(text, anchor.Start, anchor.Row.Text, Mask(text), ViewModel?.Keywords, Symbols(text))
                : null;

        /// <summary>The fix offered in the bar under the error list: the error on the caret's line, else the selected one.</summary>
        private void UpdateQuickFix(string text, int caret)
        {
            _quickFix = null;
            if (_errorAnchors.Count > 0)
            {
                var caretLine = ScriptEditorText.LineColumnOf(text, caret).Line;
                (ScriptErrorRow Row, int Start, int Length)? chosen = null;
                foreach (var anchor in _errorAnchors)
                {
                    if (ScriptEditorText.LineColumnOf(text, anchor.Start).Line == caretLine)
                    {
                        chosen = anchor;
                        break;
                    }

                    if (chosen is null && ReferenceEquals(anchor.Row, ErrorList.SelectedItem))
                    {
                        chosen = anchor;
                    }
                }

                if (chosen is { } found)
                {
                    _quickFix = QuickFixFor(text, found);
                }
            }

            QuickFixBar.IsVisible = _quickFix is not null;
            QuickFixText.Text = _quickFix is { } fix ? "Suggested fix: " + fix.Label : string.Empty;
        }

        internal bool ApplyQuickFix()
        {
            UpdateQuickFix(CurrentText, Math.Clamp(EditorText.CaretIndex, 0, CurrentText.Length));
            if (_quickFix is not { } fix)
            {
                return false;
            }

            _quickFix = null;
            ApplyEdit(fix.Edit);
            EditorText.Focus();
            return true;
        }

        private void OnQuickFixClick(object? sender, RoutedEventArgs e) => ApplyQuickFix();

        // ---- Snippets and templates ----------------------------------------------------------------------------------

        /// <summary>The help page F1 would open for the word at the caret (diagnostics read it without a browser).</summary>
        internal string HelpUrlForCaret()
        {
            var text = CurrentText;
            var caret = Math.Clamp(EditorText.CaretIndex, 0, text.Length);
            var word = ScriptCodeAssist.WordAt(text, caret, IsLuau) is var (start, end) ? text[start..end] : string.Empty;
            // Only names the keyword file knows get their own page (the official live help does the same).
            if (word.Length > 0 && ViewModel?.Keywords?.Find(word) is null)
            {
                word = string.Empty;
            }

            return ScriptErrorHelp.HelpUrl(word, IsLuau);
        }

        /// <summary>F1: LLScriptEdCore::onBtnHelp / updateDynamicHelp open the keyword's wiki page in a browser.</summary>
        private async void OpenHelpForCaret()
        {
            var url = HelpUrlForCaret();
            if (TopLevel.GetTopLevel(this)?.Launcher is { } launcher && Uri.TryCreate(url, UriKind.Absolute, out var uri))
            {
                try
                {
                    await launcher.LaunchUriAsync(uri);
                    ViewModel?.ReportStatus("Opened " + url);
                }
                catch (Exception exception)
                {
                    ViewModel?.ReportFileError("Could not open the browser: " + exception.Message);
                }
            }
        }

        /// <summary>Tab right after a snippet word ("if", "for", "default"...) at the start of a line expands it.</summary>
        internal bool TryExpandSnippet()
        {
            var text = CurrentText;
            var caret = Math.Clamp(EditorText.CaretIndex, 0, text.Length);
            if (CanEdit == false || Language == ScriptLanguage.Plain || SelectionLow != SelectionHigh)
            {
                return false;
            }

            var mask = Mask(text);
            var scope = IsLuau ? ScriptScope.Code : ScriptCodeAssist.ScopeAt(text, caret, mask);
            if (ScriptSnippets.Find(text, caret, IsLuau, scope, mask) is not { } snippet)
            {
                return false;
            }

            CloseCompletion();
            ApplyEdit(ScriptSnippets.Expand(text, ScriptCodeAssist.WordStart(text, caret, false), caret, snippet));
            return true;
        }

        /// <summary>Code ▸ Insert snippet: the snippet's body at the caret (replacing a selection).</summary>
        private void OnSnippetMenuClick(object? sender, RoutedEventArgs e)
        {
            if (sender is MenuItem { Tag: ScriptSnippet snippet } && CanEdit)
            {
                var text = CurrentText;
                var low = Math.Clamp(SelectionLow, 0, text.Length);
                var high = Math.Clamp(SelectionHigh, low, text.Length);
                ApplyEdit(ScriptSnippets.Insert(text, low, high, snippet.Body));
                EditorText.Focus();
            }
        }

        /// <summary>File ▸ New from template: replaces the text (one Undo step takes it back).</summary>
        private void OnTemplateMenuClick(object? sender, RoutedEventArgs e)
        {
            if (sender is MenuItem { Tag: ScriptTemplate template })
            {
                ApplyTemplate(template);
            }
        }

        internal bool ApplyTemplate(ScriptTemplate template)
        {
            if (CanEdit == false)
            {
                return false;
            }

            ApplyEdit(new ScriptTextEdit(0, CurrentText.Length, template.Body, 0));
            EditorText.ScrollToLine(0);
            EditorText.CaretIndex = 0;
            EditorText.Focus();
            ViewModel?.ReportStatus($"Started from the \"{template.Title}\" template. Ctrl+Z puts the old text back; Save compiles it.");
            return true;
        }

        /// <summary>Fills the template and snippet menus for the current language (they open from the menu bar).</summary>
        private void RebuildSnippetMenus()
        {
            var luau = IsLuau;
            TemplateMenu.Items.Clear();
            foreach (var template in ScriptSnippets.Templates)
            {
                if (template.Luau == luau)
                {
                    var item = new MenuItem { Header = template.Title, Tag = template };
                    ToolTip.SetTip(item, template.Description);
                    item.Click += OnTemplateMenuClick;
                    TemplateMenu.Items.Add(item);
                }
            }

            SnippetMenu.Items.Clear();
            foreach (var snippet in ScriptSnippets.All)
            {
                if (snippet.Luau == luau)
                {
                    var item = new MenuItem { Header = $"{snippet.Title}    ({snippet.Trigger} + Tab)", Tag = snippet };
                    item.Click += OnSnippetMenuClick;
                    SnippetMenu.Items.Add(item);
                }
            }
        }

        /// <summary>Shows the hover help for the name at [start, end); false when there is nothing to say about it.</summary>
        internal bool ShowHoverFor(int start, int end)
        {
            var text = CurrentText;
            if (Mask(text).IsCode(start) == false
                || ScriptCodeAssist.DescribeWord(text[start..end], ViewModel?.Keywords, Symbols(text)) is not { } description
                || CharacterRect(start) is not { } rect)
            {
                return false;
            }

            var newline = description.IndexOf('\n');
            var inlines = new InlineCollection
            {
                new Run(newline < 0 ? description : description[..newline]) { FontFamily = s_codeFont, FontWeight = FontWeight.SemiBold },
            };
            if (newline >= 0)
            {
                inlines.Add(new LineBreak());
                inlines.Add(new Run(description[(newline + 1)..]));
            }

            HoverText.Inlines = inlines;
            _hoverWordStart = start;
            ShowPopup(HoverPopup, rect);
            return true;
        }

        /// <summary>A short note at the word (refused renames); it closes with the next key or pointer move like hover help.</summary>
        private void ShowHoverMessage(int start, string subject, string message)
        {
            if (CharacterRect(start) is not { } rect)
            {
                return;
            }

            HoverText.Inlines = new InlineCollection
            {
                new Run(subject + " ") { FontFamily = s_codeFont, FontWeight = FontWeight.SemiBold },
                new Run(message),
            };
            _hoverWordStart = start;
            ShowPopup(HoverPopup, rect);
        }

        private void HideHover()
        {
            _hoverTimer.Stop();
            _hoverWordStart = -1;
            if (HoverPopup.IsOpen)
            {
                HoverPopup.IsOpen = false;
            }
        }

        // ---- Popups ------------------------------------------------------------------------------------------------

        /// <summary>The character cell at <paramref name="index"/> in text-box coordinates; null when scrolled out of view.</summary>
        private Rect? CharacterRect(int index)
        {
            if (_presenter is null)
            {
                return null;
            }

            var text = CurrentText;
            var cell = _presenter.TextLayout.HitTestTextPosition(Math.Clamp(index, 0, text.Length));
            if (_presenter.TranslatePoint(cell.TopLeft, EditorText) is not { } topLeft)
            {
                return null;
            }

            var rect = new Rect(topLeft, new Size(Math.Max(1, cell.Width), Math.Max(1, cell.Height)));
            var visible = new Rect(EditorText.Bounds.Size);
            return visible.Intersects(rect) ? rect : null;
        }

        private static void ShowPopup(Popup popup, Rect rect)
        {
            if (popup.IsOpen && popup.PlacementRect == rect)
            {
                return;
            }

            popup.PlacementRect = rect;
            if (popup.IsOpen)
            {
                // Re-open so the overlay host takes the new anchor.
                popup.IsOpen = false;
            }

            popup.IsOpen = true;
        }

        // ---- Jump to -------------------------------------------------------------------------------------------------

        private void OnOutlineDropDownOpened(object? sender, EventArgs e)
        {
            _outlineResetting = true;
            OutlineCombo.SelectedItem = null;
            OutlineCombo.ItemsSource = Symbols(CurrentText).Outline.ToArray();
            _outlineResetting = false;
        }

        private void OnOutlineSelected(object? sender, SelectionChangedEventArgs e)
        {
            if (_outlineResetting || OutlineCombo.SelectedItem is not ScriptOutlineEntry entry)
            {
                return;
            }

            MoveToOffset(entry.Offset);
            _outlineResetting = true;
            OutlineCombo.SelectedItem = null;
            _outlineResetting = false;
        }

        // ---- Diagnostics -------------------------------------------------------------------------------------------

        /// <summary>
        /// Plays one input step on the text box the way a keyboard would (diagnostics): "type:text" raises a TextInput per
        /// character; anything else is a key chord such as "Enter", "Ctrl+D", "Shift+Tab" or "Alt+Up".
        /// </summary>
        internal void SimulateInput(string step)
        {
            EditorText.Focus();
            if (step.StartsWith("type:", StringComparison.Ordinal))
            {
                foreach (var c in step[5..])
                {
                    EditorText.RaiseEvent(new TextInputEventArgs { RoutedEvent = TextInputEvent, Text = c.ToString() });
                    RefreshAssist();
                }

                return;
            }

            var modifiers = KeyModifiers.None;
            var parts = step.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            foreach (var part in parts[..^1])
            {
                modifiers |= part.ToLowerInvariant() switch
                {
                    "ctrl" or "control" => KeyModifiers.Control,
                    "shift" => KeyModifiers.Shift,
                    "alt" => KeyModifiers.Alt,
                    _ => throw new ArgumentException($"Unknown modifier '{part}'."),
                };
            }

            var keyName = parts[^1];
            var key = keyName switch
            {
                "/" => Key.Oem2,
                "]" => Key.Oem6,
                "[" => Key.Oem4,
                "\\" => Key.Oem5,
                "=" => Key.OemPlus,
                "-" => Key.OemMinus,
                "0" => Key.D0,
                "." => Key.OemPeriod,
                _ => Enum.Parse<Key>(keyName, ignoreCase: true),
            };
            EditorText.RaiseEvent(new KeyEventArgs { RoutedEvent = KeyDownEvent, Key = key, KeyModifiers = modifiers, Source = EditorText });
            EditorText.RaiseEvent(new KeyEventArgs { RoutedEvent = KeyUpEvent, Key = key, KeyModifiers = modifiers, Source = EditorText });
            RefreshAssist();
        }

        /// <summary>Runs the delayed live checks now (diagnostics read their result straight away).</summary>
        internal void FlushLiveChecks()
        {
            OnLintTimerTick(this, EventArgs.Empty);
            RefreshAssist();
        }

        /// <summary>Hover help for the name at <paramref name="offset"/> (diagnostics).</summary>
        internal bool HoverAt(int offset)
        {
            var text = CurrentText;
            return ScriptCodeAssist.WordAt(text, offset, IsLuau) is var (start, end) && ShowHoverFor(start, end);
        }

        /// <summary>The assist state for the script-editor diagnostics event.</summary>
        internal object CodeAssistState()
        {
            static string InlineText(InlineCollection? inlines) => inlines is null
                ? string.Empty
                : string.Concat(inlines.Select(inline => inline switch
                {
                    Run { FontWeight: >= FontWeight.Bold } run when run.TextDecorations is not null => "[" + run.Text + "]",
                    Run run => run.Text,
                    LineBreak => "\n",
                    _ => string.Empty,
                }));

            var items = CompletionList.ItemsSource as IReadOnlyList<ScriptCompletionItem>;
            return new
            {
                language = Language.ToString(),
                completionOpen = CompletionPopup.IsOpen,
                completionCount = CompletionPopup.IsOpen ? items?.Count ?? 0 : 0,
                completionItems = CompletionPopup.IsOpen ? items?.Take(12).Select(item => item.Name).ToArray() : null,
                completionSelected = CompletionPopup.IsOpen ? (CompletionList.SelectedItem as ScriptCompletionItem)?.Name : null,
                completionDetail = CompletionPopup.IsOpen ? CompletionDetail.Text : null,
                signatureOpen = SignaturePopup.IsOpen,
                signature = SignaturePopup.IsOpen ? InlineText(SignatureText.Inlines) : null,
                hoverOpen = HoverPopup.IsOpen,
                hover = HoverPopup.IsOpen ? InlineText(HoverText.Inlines) : null,
                bracketPair = _presenter is { } presenter && presenter.BracketPair.Open >= 0 ? new[] { presenter.BracketPair.Open, presenter.BracketPair.Close } : null,
                occurrences = _presenter?.Occurrences.Select(item => item.Start).ToArray(),
                errorRanges = _presenter?.ErrorRanges.Select(item => new[] { item.Start, item.Length }).ToArray(),
                warningRanges = _presenter?.WarningRanges.Select(item => item.Start).ToArray(),
                searchMatches = _presenter?.SearchMatches.Select(item => item.Start).ToArray(),
                gutterErrorLines = _gutter?.ErrorLines.Order().ToArray(),
                gutterWarningLines = _gutter?.WarningLines.Order().ToArray(),
                renameOpen = RenamePopup.IsOpen,
                quickFix = QuickFixBar.IsVisible ? _quickFix?.Label : null,
                templates = TemplateMenu.Items.OfType<MenuItem>().Select(item => item.Header as string).ToArray(),
                snippets = SnippetMenu.Items.Count,
                currentLine = _presenter?.ShowCurrentLine,
                gutterVisible = _gutter?.IsVisible,
                gutterWidth = _gutter?.Bounds.Width,
                gutterLines = _gutter?.LineCount,
                gutterCaretLine = _gutter?.CaretLine,
                fontSize = EditorText.FontSize,
                outline = Symbols(CurrentText).Outline.Select(entry => entry.Label.Trim()).ToArray(),
            };
        }
    }
}
