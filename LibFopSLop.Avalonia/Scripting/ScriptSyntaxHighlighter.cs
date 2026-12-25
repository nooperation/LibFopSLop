namespace LibFopSLop.Avalonia.Scripting
{
    /// <summary>A coloured range of script text.</summary>
    public readonly record struct SyntaxSpan(int Start, int Length, SyntaxColor Color)
    {
        public int End => Start + Length;
    }

    /// <summary>
    /// The official script colouring pass (LLKeywords::findSegments, llkeywords.cpp:495-830) over a whole script: strings
    /// and comments first, then keyword words. Spans come out sorted and non-overlapping; text between them is plain.
    /// One pass, no allocation beyond the output list, so it can run on every edit of a 64 KB script.
    /// </summary>
    public static class ScriptSyntaxHighlighter
    {
        public static void Tokenize(string text, ScriptKeywords keywords, List<SyntaxSpan> spans)
        {
            spans.Clear();
            var luau = keywords.IsLuau;
            var length = text.Length;
            var cur = 0;
            while (cur < length)
            {
                var c = text[cur];
                if (TryDelimiter(text, cur, luau, out var end, out var color))
                {
                    spans.Add(new SyntaxSpan(cur, end - cur, color));
                    cur = end;
                    continue;
                }

                if (luau == false && c == '#' && DirectiveLength(text, cur) is > 0 and var directive)
                {
                    spans.Add(new SyntaxSpan(cur, directive, SyntaxColor.ControlFlow));
                    cur += directive;
                    continue;
                }

                // Words start after anything that is not a word character or a dot (llkeywords.cpp:752-756).
                var prev = cur > 0 ? text[cur - 1] : '\0';
                if (char.IsLetterOrDigit(prev) == false && prev != '_' && prev != '.' && IsWordChar(c))
                {
                    var start = cur;
                    var lastDot = -1;
                    while (cur < length && (IsWordChar(text[cur])
                        || (luau && text[cur] == '.' && cur + 1 < length && char.IsLetterOrDigit(text[cur + 1]))))
                    {
                        if (text[cur] == '.')
                        {
                            lastDot = cur;
                        }

                        cur++;
                    }

                    var word = text.AsSpan(start, cur - start);
                    if (luau == false && word is "switch" or "case" or "break")
                    {
                        // What the preprocessor adds (ScriptExtensions)
                        spans.Add(new SyntaxSpan(start, word.Length, SyntaxColor.ControlFlow));
                    }
                    else if (keywords.TryGet(word, out var keyword))
                    {
                        spans.Add(new SyntaxSpan(start, word.Length, keyword.Color));
                    }
                    else if (lastDot > start)
                    {
                        // A Lua namespace call: colour the prefix ("ll") and the member after the last dot separately.
                        if (keywords.TryGet(text.AsSpan(start, lastDot - start), out var prefix))
                        {
                            spans.Add(new SyntaxSpan(start, lastDot - start, prefix.Color));
                        }

                        if (cur > lastDot + 1 && keywords.TryGet(text.AsSpan(lastDot + 1, cur - lastDot - 1), out var member))
                        {
                            spans.Add(new SyntaxSpan(lastDot + 1, cur - lastDot - 1, member.Color));
                        }
                    }

                    continue;
                }

                cur++;
            }
        }

        /// <summary>
        /// Only the strings and comments of <paramref name="text"/> (the same delimiter rules as <see cref="Tokenize"/>),
        /// for editing logic that must skip brackets and quotes inside them. Sorted, non-overlapping.
        /// </summary>
        public static void FindLiterals(string text, bool luau, List<SyntaxSpan> spans)
        {
            spans.Clear();
            var cur = 0;
            while (cur < text.Length)
            {
                if (TryDelimiter(text, cur, luau, out var end, out var color))
                {
                    spans.Add(new SyntaxSpan(cur, end - cur, color));
                    cur = end;
                    continue;
                }

                cur++;
            }
        }

        /// <summary>The keyword at or just before <paramref name="caret"/> (the segment LLScriptEdCore::updateDynamicHelp uses).</summary>
        public static ScriptKeyword? KeywordAt(string text, int caret, ScriptKeywords keywords)
        {
            caret = Math.Clamp(caret, 0, text.Length);
            var start = caret;
            var luau = keywords.IsLuau;
            while (start > 0 && (IsWordChar(text[start - 1]) || (luau && text[start - 1] == '.')))
            {
                start--;
            }

            var end = caret;
            while (end < text.Length && (IsWordChar(text[end]) || (luau && text[end] == '.' && end + 1 < text.Length && char.IsLetterOrDigit(text[end + 1]))))
            {
                end++;
            }

            if (end <= start)
            {
                return null;
            }

            var word = text.AsSpan(start, end - start).Trim('.');
            if (keywords.TryGet(word, out var keyword))
            {
                return keyword;
            }

            // A namespaced word: the member under the caret.
            var dot = word.LastIndexOf('.');
            return dot >= 0 && keywords.TryGet(word[(dot + 1)..], out var member) ? member : null;
        }

        /// <summary>The length of a preprocessor directive ("#include") that starts a line at <paramref name="hash"/>, or 0.</summary>
        internal static int DirectiveLength(string text, int hash)
        {
            for (var before = hash - 1; before >= 0 && text[before] != '\n'; before--)
            {
                if (char.IsWhiteSpace(text[before]) == false)
                {
                    return 0;
                }
            }

            var end = hash + 1;
            while (end < text.Length && text[end] is ' ' or '\t')
            {
                end++;
            }

            var start = end;
            while (end < text.Length && char.IsAsciiLetter(text[end]))
            {
                end++;
            }

            return end > start ? end - hash : 0;
        }

        private static bool IsWordChar(char c) => char.IsLetterOrDigit(c) || c == '_';

        /// <summary>
        /// Strings and comments (LLKeywords::initialize, llkeywords.cpp:229-252, and the delimiter pass, 588-748). LSL:
        /// "…", // and /* */. SLua: "…", '…', `…`, --[[ ]] / --[==[ ]==] comments, [[ ]] strings and -- comments.
        /// An unterminated string or comment runs to the end of the text, as in the official viewer.
        /// </summary>
        private static bool TryDelimiter(string text, int cur, bool luau, out int end, out SyntaxColor color)
        {
            var length = text.Length;
            var c = text[cur];
            var next = cur + 1 < length ? text[cur + 1] : '\0';
            color = SyntaxColor.StringLiteral;
            if (c == '"' || (luau && (c == '\'' || c == '`')))
            {
                end = QuotedEnd(text, cur + 1, c);
                return true;
            }

            if (luau == false)
            {
                if (c == '/' && next == '*')
                {
                    color = SyntaxColor.Comment;
                    var close = text.IndexOf("*/", cur + 2, StringComparison.Ordinal);
                    end = close < 0 ? length : close + 2;
                    return true;
                }

                if (c == '/' && next == '/')
                {
                    color = SyntaxColor.Comment;
                    end = LineEnd(text, cur);
                    return true;
                }

                end = 0;
                return false;
            }

            if (c == '-' && next == '-')
            {
                color = SyntaxColor.Comment;
                // "--[" checks first (it was added after "--", llkeywords.cpp:240-242). The official viewer then skips
                // one character when the long bracket is malformed ("--[x"), leaving the line uncoloured; this treats it
                // as the ordinary line comment Lua reads it as.
                end = cur + 2 < length && text[cur + 2] == '[' && LongBracketEnd(text, cur + 2) is var longEnd and > 0
                    ? longEnd
                    : LineEnd(text, cur);
                return true;
            }

            if (c == '[' && LongBracketEnd(text, cur) is var stringEnd and > 0)
            {
                end = stringEnd;
                return true;
            }

            end = 0;
            return false;
        }

        /// <summary>The end of a quoted string; a quote after an odd run of backslashes is escaped.</summary>
        private static int QuotedEnd(string text, int cur, char quote)
        {
            var length = text.Length;
            while (cur < length)
            {
                var c = text[cur];
                if (c == '\\')
                {
                    var run = 0;
                    while (cur < length && text[cur] == '\\')
                    {
                        run++;
                        cur++;
                    }

                    if (cur < length && text[cur] == quote && run % 2 == 1)
                    {
                        cur++;
                    }

                    continue;
                }

                if (c == quote)
                {
                    return cur + 1;
                }

                cur++;
            }

            return length;
        }

        /// <summary>
        /// A Lua long bracket starting at '[': "[" "="* "[" … "]" "="* "]" with the same level. Returns 0 when the opening
        /// is not a long bracket, the text length when it is never closed.
        /// </summary>
        private static int LongBracketEnd(string text, int open)
        {
            var length = text.Length;
            var p = open + 1;
            var level = 0;
            while (p < length && text[p] == '=')
            {
                level++;
                p++;
            }

            if (p >= length || text[p] != '[')
            {
                return 0;
            }

            p++;
            while (p < length)
            {
                var close = text.IndexOf(']', p);
                if (close < 0)
                {
                    break;
                }

                var q = close + 1;
                var equals = 0;
                while (q < length && text[q] == '=')
                {
                    equals++;
                    q++;
                }

                if (equals == level && q < length && text[q] == ']')
                {
                    return q + 1;
                }

                p = close + 1;
            }

            return length;
        }

        private static int LineEnd(string text, int cur)
        {
            var newline = text.IndexOf('\n', cur);
            return newline < 0 ? text.Length : newline;
        }
    }
}
