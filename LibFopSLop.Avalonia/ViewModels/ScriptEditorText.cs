namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>One compiler message in the script editor's error list.</summary>
    /// <param name="Text">The message as the compiler sent it, non-printable characters stripped.</param>
    /// <param name="Line">0-based line the message names, or -1 when it names none.</param>
    /// <param name="Column">0-based column, or 0.</param>
    public sealed record ScriptErrorRow(string Text, int Line, int Column)
    {
        public bool HasPosition => Line >= 0;

        /// <summary>What the message means in plain words (<see cref="Scripting.ScriptErrorHelp.Explain"/>); empty when unknown.</summary>
        public string Help { get; init; } = string.Empty;

        public bool HasHelp => Help.Length > 0;

        public override string ToString() => HasHelp ? $"{Text}. {Help}" : Text;
    }

    /// <summary>
    /// Text operations of the official script editor (LLScriptEdCore, LLTextEditor) on a plain string, so the window
    /// stays a thin TextBox wrapper and the rules are unit-tested. LSL positions are 0-based in both the compiler's
    /// messages and the line/column readout (llpreviewscript.cpp:794-802, 1275-1282).
    /// </summary>
    public static class ScriptEditorText
    {
        /// <summary>
        /// The "(line, column)" prefix of a compiler message (onErrorList, llpreviewscript.cpp:1264-1285: drop the first
        /// character, read two integers). Null when the message has no position.
        /// </summary>
        public static (int Line, int Column)? ParseErrorPosition(string message)
        {
            var span = message.AsSpan().TrimStart();
            if (span.Length < 2 || span[0] != '(')
            {
                return null;
            }

            var close = span.IndexOf(')');
            if (close < 0)
            {
                return null;
            }

            var inner = span[1..close];
            var comma = inner.IndexOf(',');
            if (comma < 0
                || int.TryParse(inner[..comma].Trim(), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var line) == false
                || int.TryParse(inner[(comma + 1)..].Trim(), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var column) == false)
            {
                return null;
            }

            return (Math.Max(0, line), Math.Max(0, column));
        }

        /// <summary>callbackLSLCompileFailed: one row per message, non-printable characters stripped (llpreviewscript.cpp:1884-1899).</summary>
        public static ScriptErrorRow ToErrorRow(string message)
        {
            var text = StripNonPrintable(message);
            var position = ParseErrorPosition(text);
            return new ScriptErrorRow(text, position?.Line ?? -1, position?.Column ?? 0)
            {
                Help = Scripting.ScriptErrorHelp.Explain(text) ?? string.Empty,
            };
        }

        /// <summary>
        /// The text offset of a 0-based line and column (LLTextEditor::setCursor): lines past the end land on the last
        /// line, columns past the end of a line land on its end.
        /// </summary>
        public static int OffsetOf(string text, int line, int column)
        {
            var start = 0;
            for (var current = 0; current < line; current++)
            {
                var newline = text.IndexOf('\n', start);
                if (newline < 0)
                {
                    break;
                }

                start = newline + 1;
            }

            var end = text.IndexOf('\n', start);
            if (end < 0)
            {
                end = text.Length;
            }
            else if (end > start && text[end - 1] == '\r')
            {
                end--;
            }

            return start + Math.Clamp(column, 0, end - start);
        }

        /// <summary>The 0-based line and column of <paramref name="offset"/> (getCurrentLineAndColumn without word wrap).</summary>
        public static (int Line, int Column) LineColumnOf(string text, int offset)
        {
            offset = Math.Clamp(offset, 0, text.Length);
            var line = 0;
            var lineStart = 0;
            var span = text.AsSpan(0, offset);
            int newline;
            while ((newline = span[lineStart..].IndexOf('\n')) >= 0)
            {
                lineStart += newline + 1;
                line++;
            }

            return (line, offset - lineStart);
        }

        /// <summary>
        /// LLTextEditor::selectNext (lltexteditor.cpp:358-407): when the selection already is the search text, search
        /// from its end; otherwise from the caret; wrap to the start once. Returns the match offset or -1.
        /// </summary>
        public static int FindNext(string text, string search, int caret, int selectionStart, int selectionLength, bool caseInsensitive, bool wrap = true)
        {
            if (search.Length == 0)
            {
                return -1;
            }

            var comparison = caseInsensitive ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            var from = Math.Clamp(caret, 0, text.Length);
            if (selectionLength == search.Length && selectionStart >= 0 && selectionStart + selectionLength <= text.Length
                && string.Compare(text, selectionStart, search, 0, search.Length, comparison) == 0)
            {
                from = Math.Min(text.Length, selectionStart + search.Length);
            }

            var found = text.IndexOf(search, from, comparison);
            if (found < 0 && wrap)
            {
                found = text.IndexOf(search, comparison);
            }

            return found;
        }

        /// <summary>
        /// Shift+F3 (beyond upstream): the match ending before the selection start (or caret), wrapping to the last one.
        /// </summary>
        public static int FindPrevious(string text, string search, int caret, int selectionStart, int selectionLength, bool caseInsensitive)
        {
            if (search.Length == 0 || text.Length < search.Length)
            {
                return -1;
            }

            var comparison = caseInsensitive ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            var before = Math.Clamp(selectionLength > 0 ? selectionStart : caret, 0, text.Length);
            // LastIndexOf(value, startIndex) looks at matches that start at or before startIndex - value.Length + 1.
            var found = before >= search.Length ? text.LastIndexOf(search, before - 1, before, comparison) : -1;
            if (found >= 0 && found + search.Length > before)
            {
                found = found > 0 ? text.LastIndexOf(search, found - 1, found, comparison) : -1;
            }

            return found >= 0 ? found : text.LastIndexOf(search, comparison);
        }

        /// <summary>
        /// LLTextEditor::replaceText (lltexteditor.cpp:409-440): replace the selection when it matches the search text, then
        /// select the next match. Returns the new text, whether it replaced, and the next match (-1 for none).
        /// </summary>
        public static (string Text, bool Replaced, int Next) ReplaceNext(
            string text, string search, string replacement, int selectionStart, int selectionLength, bool caseInsensitive, bool wrap = true,
            IReadOnlyList<(int Start, int End)>? kept = null)
        {
            if (search.Length == 0)
            {
                return (text, false, -1);
            }

            var comparison = caseInsensitive ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            var replaced = false;
            var caret = selectionStart + selectionLength;
            if (selectionLength == search.Length && selectionStart >= 0 && selectionStart + selectionLength <= text.Length
                && string.Compare(text, selectionStart, search, 0, search.Length, comparison) == 0
                && Touches(kept, selectionStart, search.Length) == false)
            {
                text = string.Concat(text.AsSpan(0, selectionStart), replacement, text.AsSpan(selectionStart + selectionLength));
                replaced = true;
                caret = selectionStart + replacement.Length;
            }

            return (text, replaced, FindNext(text, search, caret, -1, 0, caseInsensitive, wrap));
        }

        /// <summary>
        /// LLTextEditor::replaceTextAll (lltexteditor.cpp:442-452): from the start of the document, replace each match
        /// without wrapping, so text inserted by a replacement is never searched again. Returns the text and the count.
        /// </summary>
        public static (string Text, int Count) ReplaceAll(string text, string search, string replacement, bool caseInsensitive, IReadOnlyList<(int Start, int End)>? kept = null)
        {
            if (search.Length == 0)
            {
                return (text, 0);
            }

            var comparison = caseInsensitive ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            var builder = new System.Text.StringBuilder(text.Length);
            var count = 0;
            var position = 0;
            int found;
            while ((found = text.IndexOf(search, position, comparison)) >= 0)
            {
                if (Touches(kept, found, search.Length))
                {
                    builder.Append(text, position, found + 1 - position);
                    position = found + 1;
                    continue;
                }

                builder.Append(text, position, found - position).Append(replacement);
                position = found + search.Length;
                count++;
            }

            if (count == 0)
            {
                return (text, 0);
            }

            builder.Append(text, position, text.Length - position);
            return (builder.ToString(), count);
        }

        private static bool Touches(IReadOnlyList<(int Start, int End)>? kept, int start, int length)
            => kept?.Any(range => start < range.End && start + length > range.Start) == true;

        /// <summary>
        /// loadScriptFromFile (llpreviewscript.cpp:1373-1401) reads text-mode lines and joins them with \n, which keeps
        /// the file as it is apart from line endings (a trailing newline survives the getline loop).
        /// </summary>
        public static string NormalizeLoadedScript(string fileText)
        {
            return fileText.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        }

        private static string StripNonPrintable(string value)
        {
            // LLStringUtil::stripNonprintable drops control characters (below 0x20).
            var span = value.AsSpan();
            var keep = true;
            foreach (var character in span)
            {
                if (character < ' ')
                {
                    keep = false;
                    break;
                }
            }

            if (keep)
            {
                return value;
            }

            var builder = new System.Text.StringBuilder(value.Length);
            foreach (var character in span)
            {
                if (character >= ' ')
                {
                    builder.Append(character);
                }
            }

            return builder.ToString();
        }
    }
}
