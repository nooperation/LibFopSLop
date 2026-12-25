using System.Text;

namespace LibFopSLop.Avalonia.Scripting
{
    /// <summary>The language rules the editor applies: plain text (notecards), LSL or SLua (Luau).</summary>
    public enum ScriptLanguage : byte
    {
        Plain,
        Lsl,
        Luau,
    }

    /// <summary>
    /// One editor change: replace [<see cref="Start"/>, <see cref="End"/>) with <see cref="Text"/>, then put the caret at
    /// <see cref="Caret"/> (an offset in the new text) and, when both are set, select
    /// [<see cref="SelectionStart"/>, <see cref="SelectionEnd"/>). An empty range with empty text only moves the caret.
    /// </summary>
    public readonly record struct ScriptTextEdit(int Start, int End, string Text, int Caret, int SelectionStart = -1, int SelectionEnd = -1)
    {
        public bool HasSelection => SelectionStart >= 0 && SelectionEnd >= 0 && SelectionStart != SelectionEnd;

        public bool ChangesText => End > Start || Text.Length > 0;

        public string ApplyTo(string text) => string.Concat(text.AsSpan(0, Start), Text, text.AsSpan(End));
    }

    /// <summary>The strings and comments of one text instance, for "is this bracket code?" questions.</summary>
    public sealed class ScriptCodeMask
    {
        private readonly List<SyntaxSpan> _spans = [];
        private readonly string _text;

        private ScriptCodeMask(string text)
        {
            _text = text;
        }

        public static ScriptCodeMask Build(string text, bool luau)
        {
            var mask = new ScriptCodeMask(text);
            ScriptSyntaxHighlighter.FindLiterals(text, luau, mask._spans);
            return mask;
        }

        /// <summary>A mask for text without strings or comments (notecards).</summary>
        public static ScriptCodeMask Empty(string text) => new(text);

        public string Text => _text;

        public IReadOnlyList<SyntaxSpan> Spans => _spans;

        /// <summary>The span holding the character at <paramref name="index"/>, or -1.</summary>
        private int SpanIndexAt(int index)
        {
            int low = 0, high = _spans.Count - 1;
            while (low <= high)
            {
                var mid = (low + high) >>> 1;
                var span = _spans[mid];
                if (index < span.Start)
                {
                    high = mid - 1;
                }
                else if (index >= span.End)
                {
                    low = mid + 1;
                }
                else
                {
                    return mid;
                }
            }

            return -1;
        }

        /// <summary>True when the character at <paramref name="index"/> is code (not inside a string or comment).</summary>
        public bool IsCode(int index) => index >= 0 && index < _text.Length && SpanIndexAt(index) < 0;

        /// <summary>
        /// True when a caret at <paramref name="caret"/> (between characters) sits inside a string or comment: typing
        /// there extends the literal. The end of a line comment and of an unterminated string still count as inside.
        /// </summary>
        public bool IsInLiteral(int caret)
        {
            if (caret > 0 && SpanIndexAt(caret - 1) is var index and >= 0)
            {
                var span = _spans[index];
                if (caret < span.End)
                {
                    return true;
                }

                return IsOpenEnded(span);
            }

            return false;
        }

        /// <summary>The string literal span holding <paramref name="index"/>, if any.</summary>
        public SyntaxSpan? StringAt(int index)
        {
            var spanIndex = SpanIndexAt(index);
            return spanIndex >= 0 && _spans[spanIndex].Color == SyntaxColor.StringLiteral ? _spans[spanIndex] : null;
        }

        private bool IsOpenEnded(SyntaxSpan span)
        {
            var first = _text[span.Start];
            if (span.Color == SyntaxColor.Comment)
            {
                // Line comments end at the newline; a caret at their end is still on the comment's line.
                var second = span.Start + 1 < _text.Length ? _text[span.Start + 1] : '\0';
                return (first == '/' && second == '/') || (first == '-' && second == '-' && span.End <= _text.Length
                    && (span.End == _text.Length || _text[span.End] == '\n') && _text.AsSpan(span.Start, span.Length).EndsWith("]]", StringComparison.Ordinal) == false);
            }

            // A quoted string is closed when it is at least two characters long and ends with its quote.
            if (first is '"' or '\'' or '`')
            {
                return span.Length < 2 || _text[span.End - 1] != first;
            }

            return false;
        }
    }

    /// <summary>A completion list entry's kind (drives its glyph and how accepting it inserts text).</summary>
    public enum ScriptCompletionKind : byte
    {
        Function,
        Event,
        Constant,
        Type,
        Keyword,
        UserFunction,
        Variable,
        State,
    }

    /// <summary>One completion list entry.</summary>
    public sealed record ScriptCompletionItem(string Name, ScriptCompletionKind Kind, string Detail, string Description, IReadOnlyList<ScriptParameter> Parameters)
    {
        public override string ToString() => Detail.Length == 0 ? Name : $"{Name}, {Detail}";

        /// <summary>A short kind marker for the list (no icon fonts needed).</summary>
        public string Glyph => Kind switch
        {
            ScriptCompletionKind.Function => "ƒ",
            ScriptCompletionKind.Event => "⚡",
            ScriptCompletionKind.Constant => "π",
            ScriptCompletionKind.Type => "T",
            ScriptCompletionKind.Keyword => "K",
            ScriptCompletionKind.UserFunction => "ƒ",
            ScriptCompletionKind.Variable => "x",
            _ => "S",
        };

        public string KindLabel => Kind switch
        {
            ScriptCompletionKind.Function => "function",
            ScriptCompletionKind.Event => "event",
            ScriptCompletionKind.Constant => "constant",
            ScriptCompletionKind.Type => "type",
            ScriptCompletionKind.Keyword => "keyword",
            ScriptCompletionKind.UserFunction => "your function",
            ScriptCompletionKind.Variable => "variable",
            _ => "state",
        };

        public bool IsCallable => Kind is ScriptCompletionKind.Function or ScriptCompletionKind.UserFunction;
    }

    /// <summary>A function the signature popup shows, with the argument the caret is in.</summary>
    public sealed record ScriptSignature(string Name, string ReturnType, IReadOnlyList<ScriptParameter> Parameters, string Description);

    /// <summary>An open call around the caret: the called name, where it starts, its '(' and the 0-based argument.</summary>
    public readonly record struct ScriptCallContext(string Name, int NameStart, int OpenParen, int ArgumentIndex);

    /// <summary>Where the caret is in an LSL script: outside every block, directly in a state, or in code.</summary>
    public enum ScriptScope : byte
    {
        Global,
        State,
        Code,
    }

    public sealed record ScriptUserFunction(string Name, string ReturnType, IReadOnlyList<ScriptParameter> Parameters, int Offset);

    public sealed record ScriptUserVariable(string Name, string Type, int Offset);

    /// <summary>One "Jump to" entry: its label (indented for handlers inside a state) and where it starts.</summary>
    public sealed record ScriptOutlineEntry(string Label, int Offset)
    {
        public override string ToString() => Label;
    }

    /// <summary>The functions, variables and states a script declares (a light scan, not a parser).</summary>
    public sealed class ScriptDocumentSymbols
    {
        public List<ScriptUserFunction> Functions { get; } = [];

        public List<ScriptUserVariable> Variables { get; } = [];

        public List<string> States { get; } = [];

        /// <summary>The script's outline in text order: functions, states and (LSL) their event handlers.</summary>
        public List<ScriptOutlineEntry> Outline { get; } = [];

        public ScriptUserFunction? FindFunction(string name)
        {
            foreach (var function in Functions)
            {
                if (string.Equals(function.Name, name, StringComparison.Ordinal))
                {
                    return function;
                }
            }

            return null;
        }

        public ScriptUserVariable? FindVariable(string name)
        {
            foreach (var variable in Variables)
            {
                if (string.Equals(variable.Name, name, StringComparison.Ordinal))
                {
                    return variable;
                }
            }

            return null;
        }
    }

    /// <summary>
    /// The script editor's code-editing rules (auto-indent, bracket pairs, comment toggling, line moves, bracket
    /// matching, call context, document symbols and completion) on plain strings, so the window only applies the
    /// returned <see cref="ScriptTextEdit"/>s and everything here is unit-tested. Indentation is four spaces, the
    /// official editor's tab (LLTextEditor SPACES_PER_TAB).
    /// </summary>
    public static class ScriptCodeAssist
    {
        public const int TabSize = 4;
        public const string IndentUnit = "    ";

        private static readonly HashSet<string> s_lslTypes = new(StringComparer.Ordinal)
        {
            "integer", "float", "string", "key", "vector", "rotation", "quaternion", "list",
        };

        private static readonly HashSet<string> s_callKeywords = new(StringComparer.Ordinal)
        {
            "if", "while", "for", "return", "do", "until", "elseif", "jump", "not", "and", "or", "function", "local",
        };

        // ---- Lines -----------------------------------------------------------------------------------------------

        public static int LineStart(string text, int offset)
        {
            offset = Math.Clamp(offset, 0, text.Length);
            return offset == 0 ? 0 : text.LastIndexOf('\n', offset - 1) + 1;
        }

        /// <summary>The end of the line holding <paramref name="offset"/>, before its newline.</summary>
        public static int LineEnd(string text, int offset)
        {
            offset = Math.Clamp(offset, 0, text.Length);
            var newline = text.IndexOf('\n', offset);
            return newline < 0 ? text.Length : newline;
        }

        public static string LeadingWhitespace(string text, int lineStart)
        {
            var end = lineStart;
            while (end < text.Length && text[end] is ' ' or '\t')
            {
                end++;
            }

            return text.Substring(lineStart, end - lineStart);
        }

        /// <summary>The visual width of an indentation string, tabs to the next multiple of <see cref="TabSize"/>.</summary>
        public static int IndentWidth(ReadOnlySpan<char> indent)
        {
            var width = 0;
            foreach (var c in indent)
            {
                width = c == '\t' ? (width / TabSize + 1) * TabSize : width + 1;
            }

            return width;
        }

        /// <summary>The first and last line starts a selection touches; a selection ending at column 0 leaves that line out.</summary>
        private static (int First, int LastStart, int End) LineBlock(string text, int start, int end)
        {
            var first = LineStart(text, start);
            var last = end > start && end > 0 && LineStart(text, end) == end ? end - 1 : end;
            var lastStart = LineStart(text, Math.Max(start, last));
            return (first, lastStart, LineEnd(text, lastStart));
        }

        private static bool IsBlank(ReadOnlySpan<char> line)
        {
            foreach (var c in line)
            {
                if (c is not (' ' or '\t' or '\r'))
                {
                    return false;
                }
            }

            return true;
        }

        public static bool IsWordChar(char c) => char.IsLetterOrDigit(c) || c == '_';

        // ---- Enter ---------------------------------------------------------------------------------------------

        /// <summary>
        /// A new line that keeps the indentation; code also indents after an opening bracket or block keyword, splits
        /// "{|}" onto three lines, closes an unbalanced block, and dedents after a brace-less if/while/for body.
        /// Whitespace left behind at the end of the old line is trimmed.
        /// </summary>
        public static ScriptTextEdit Enter(string text, int selectionStart, int selectionEnd, ScriptLanguage language, ScriptCodeMask? mask = null)
        {
            var a = Math.Clamp(Math.Min(selectionStart, selectionEnd), 0, text.Length);
            var b = Math.Clamp(Math.Max(selectionStart, selectionEnd), a, text.Length);
            var lineStart = LineStart(text, a);
            var indent = LeadingWhitespace(text, lineStart);
            if (indent.Length > a - lineStart)
            {
                indent = indent[..(a - lineStart)];
            }

            var before = text.AsSpan(lineStart, a - lineStart);
            var beforeTrimmed = before.TrimEnd();
            var replaceStart = beforeTrimmed.Length == 0 ? lineStart : lineStart + beforeTrimmed.Length;
            if (replaceStart > a)
            {
                replaceStart = a;
            }

            // Spaces after the caret would start the new line; drop them.
            var afterStart = b;
            while (afterStart < text.Length && text[afterStart] is ' ' or '\t')
            {
                afterStart++;
            }

            var lineEnd = LineEnd(text, afterStart);
            var afterRest = text.AsSpan(afterStart, lineEnd - afterStart).TrimEnd('\r');
            if (language == ScriptLanguage.Plain)
            {
                var plain = "\n" + indent;
                return new ScriptTextEdit(replaceStart, afterStart, plain, replaceStart + plain.Length);
            }

            mask ??= ScriptCodeMask.Build(text, language == ScriptLanguage.Luau);
            var code = CodeBefore(text, lineStart, a, mask);
            var newIndent = indent;
            var opener = '\0';
            var blockKeyword = string.Empty;
            if (code.Length > 0 && code[^1] is '{' or '(' or '[')
            {
                opener = code[^1];
                newIndent = indent + IndentUnit;
            }
            else if (language == ScriptLanguage.Luau && LuauBlockOpener(code) is { Length: > 0 } keyword)
            {
                blockKeyword = keyword;
                newIndent = indent + IndentUnit;
            }
            else if (language == ScriptLanguage.Lsl && IsBracelessHeader(code))
            {
                newIndent = indent + IndentUnit;
            }
            else if (language == ScriptLanguage.Lsl && code.EndsWith(';') && PreviousHeaderIndent(text, lineStart, mask) is { } headerIndent
                && IndentWidth(headerIndent) < IndentWidth(indent))
            {
                // The one statement of a brace-less if/while/for ended: back to the header's level.
                newIndent = headerIndent;
            }

            var insert = new StringBuilder("\n").Append(newIndent);
            var caret = replaceStart + insert.Length;
            var closer = opener switch { '{' => '}', '(' => ')', '[' => ']', _ => '\0' };
            if (closer != '\0' && afterRest.Length > 0 && afterRest[0] == closer)
            {
                // "{|}" → the closer goes to its own line at the opener's indentation.
                insert.Append('\n').Append(indent);
            }
            else if (opener == '{' && afterRest.Length == 0 && BraceBalance(text, mask) > 0)
            {
                insert.Append('\n').Append(indent).Append('}');
            }
            else if (blockKeyword.Length > 0 && afterRest.StartsWith("end", StringComparison.Ordinal))
            {
                insert.Append('\n').Append(indent);
            }
            else if (blockKeyword is "then" or "do" or "function" && afterRest.Length == 0 && LuauBlockBalance(text, mask) > 0)
            {
                insert.Append('\n').Append(indent).Append("end");
            }

            return new ScriptTextEdit(replaceStart, afterStart, insert.ToString(), caret);
        }

        /// <summary>The code on a line up to <paramref name="end"/>, comments and trailing spaces removed.</summary>
        private static string CodeBefore(string text, int lineStart, int end, ScriptCodeMask mask)
        {
            var builder = new StringBuilder(end - lineStart);
            for (var index = lineStart; index < end; index++)
            {
                var c = text[index];
                if (mask.IsCode(index) || mask.StringAt(index) is not null)
                {
                    builder.Append(c);
                }
            }

            return builder.ToString().Trim();
        }

        /// <summary>"then", "do", "else", "repeat" or "function" when the Luau line opens a block.</summary>
        private static string LuauBlockOpener(string code)
        {
            foreach (var keyword in (ReadOnlySpan<string>)["then", "do", "else", "repeat"])
            {
                if (EndsWithWord(code, keyword))
                {
                    return keyword;
                }
            }

            // function name(args) / local function name(args) / x = function(args)
            return code.EndsWith(')') && ContainsWord(code, "function") && code.Contains("end", StringComparison.Ordinal) == false
                ? "function"
                : string.Empty;
        }

        private static bool EndsWithWord(string code, string word)
        {
            return code.EndsWith(word, StringComparison.Ordinal)
                && (code.Length == word.Length || IsWordChar(code[^(word.Length + 1)]) == false);
        }

        private static bool ContainsWord(string code, string word)
        {
            var index = 0;
            while ((index = code.IndexOf(word, index, StringComparison.Ordinal)) >= 0)
            {
                var end = index + word.Length;
                if ((index == 0 || IsWordChar(code[index - 1]) == false) && (end == code.Length || IsWordChar(code[end]) == false))
                {
                    return true;
                }

                index = end;
            }

            return false;
        }

        /// <summary>An LSL if/while/for header (or else / else if) whose body is one statement without braces.</summary>
        private static bool IsBracelessHeader(string code)
        {
            if (code == "else")
            {
                return true;
            }

            var rest = code.AsSpan();
            if (rest.StartsWith("else", StringComparison.Ordinal) && rest.Length > 4 && IsWordChar(rest[4]) == false)
            {
                rest = rest[4..].TrimStart();
            }

            string? keyword = null;
            foreach (var candidate in (ReadOnlySpan<string>)["if", "while", "for"])
            {
                if (rest.StartsWith(candidate, StringComparison.Ordinal) && (rest.Length == candidate.Length || IsWordChar(rest[candidate.Length]) == false))
                {
                    keyword = candidate;
                    break;
                }
            }

            if (keyword is null)
            {
                return false;
            }

            rest = rest[keyword.Length..].TrimStart();
            if (rest.Length < 2 || rest[0] != '(' || rest[^1] != ')')
            {
                return false;
            }

            // The parentheses after the keyword must close exactly at the end.
            var depth = 0;
            for (var index = 0; index < rest.Length; index++)
            {
                depth += rest[index] == '(' ? 1 : rest[index] == ')' ? -1 : 0;
                if (depth == 0 && index < rest.Length - 1)
                {
                    return false;
                }
            }

            return depth == 0;
        }

        /// <summary>The indentation of the brace-less header just above <paramref name="lineStart"/>'s line, if any.</summary>
        private static string? PreviousHeaderIndent(string text, int lineStart, ScriptCodeMask mask)
        {
            var cursor = lineStart;
            while (cursor > 0)
            {
                var previousStart = LineStart(text, cursor - 1);
                var previousCode = CodeBefore(text, previousStart, LineEnd(text, previousStart), mask);
                if (previousCode.Length > 0)
                {
                    return IsBracelessHeader(previousCode) ? LeadingWhitespace(text, previousStart) : null;
                }

                cursor = previousStart;
            }

            return null;
        }

        /// <summary>Open '{' minus '}' in code.</summary>
        public static int BraceBalance(string text, ScriptCodeMask mask)
        {
            var balance = 0;
            for (var index = 0; index < text.Length; index++)
            {
                var c = text[index];
                if (c is '{' or '}' && mask.IsCode(index))
                {
                    balance += c == '{' ? 1 : -1;
                }
            }

            return balance;
        }

        /// <summary>Luau blocks opened (function, if, do, repeat) minus closed (end, until), in code.</summary>
        public static int LuauBlockBalance(string text, ScriptCodeMask mask)
        {
            var balance = 0;
            var index = 0;
            while (index < text.Length)
            {
                if (IsWordChar(text[index]) == false || mask.IsCode(index) == false || (index > 0 && (IsWordChar(text[index - 1]) || text[index - 1] == '.')))
                {
                    index++;
                    continue;
                }

                var start = index;
                while (index < text.Length && IsWordChar(text[index]))
                {
                    index++;
                }

                switch (text.AsSpan(start, index - start))
                {
                    case "function" or "if" or "do" or "repeat":
                        balance++;
                        break;
                    case "end" or "until":
                        balance--;
                        break;
                }
            }

            return balance;
        }

        // ---- Typing ----------------------------------------------------------------------------------------------

        private static char CloserOf(char opener) => opener switch
        {
            '(' => ')',
            '[' => ']',
            '{' => '}',
            _ => opener,
        };

        /// <summary>
        /// What typing <paramref name="c"/> does beyond inserting it, or null for a plain insert: wrap a selection in a
        /// bracket or quote pair, add the closing bracket or quote, step over a closer that is already there, re-indent a
        /// '}' typed on an empty line, and dedent a Luau end / else / elseif / until.
        /// </summary>
        public static ScriptTextEdit? TypeChar(string text, int selectionStart, int selectionEnd, char c, ScriptLanguage language, ScriptCodeMask mask)
        {
            if (language == ScriptLanguage.Plain)
            {
                return null;
            }

            var a = Math.Clamp(Math.Min(selectionStart, selectionEnd), 0, text.Length);
            var b = Math.Clamp(Math.Max(selectionStart, selectionEnd), a, text.Length);
            var isQuote = c == '"' || (language == ScriptLanguage.Luau && c == '\'');
            var isOpener = c is '(' or '[' or '{';
            if (b > a && (isOpener || isQuote))
            {
                var wrapped = c + text[a..b] + CloserOf(c);
                return new ScriptTextEdit(a, b, wrapped, b + 2, a + 1, b + 1);
            }

            if (b > a)
            {
                return null;
            }

            var next = a < text.Length ? text[a] : '\0';
            var previous = a > 0 ? text[a - 1] : '\0';
            var inLiteral = mask.IsInLiteral(a);
            if (isQuote)
            {
                // Inside a string, typing its closing quote steps over the one already there.
                if (inLiteral)
                {
                    return next == c && mask.StringAt(a) is { } literal && literal.End == a + 1 && text[literal.Start] == c
                        ? new ScriptTextEdit(a, a, string.Empty, a + 1)
                        : null;
                }

                if (next == c)
                {
                    return new ScriptTextEdit(a, a, string.Empty, a + 1);
                }

                return IsWordChar(previous) || previous == c || (next != '\0' && IsAutoCloseBoundary(next) == false)
                    ? null
                    : new ScriptTextEdit(a, a, new string(c, 2), a + 1);
            }

            if (inLiteral)
            {
                return null;
            }

            if (c is ')' or ']' or '}' && next == c && mask.IsCode(a))
            {
                return new ScriptTextEdit(a, a, string.Empty, a + 1);
            }

            if (isOpener)
            {
                return next == '\0' || IsAutoCloseBoundary(next)
                    ? new ScriptTextEdit(a, a, $"{c}{CloserOf(c)}", a + 1)
                    : null;
            }

            var lineStart = LineStart(text, a);
            if (c == '}' && language == ScriptLanguage.Lsl && IsBlank(text.AsSpan(lineStart, a - lineStart))
                && MatchingOpenerIndent(text, a, mask, '{', '}') is { } openerIndent)
            {
                var line = openerIndent + "}";
                return new ScriptTextEdit(lineStart, a, line, lineStart + line.Length);
            }

            if (language == ScriptLanguage.Luau && char.IsLetter(c))
            {
                return LuauDedent(text, a, c, lineStart);
            }

            return null;
        }

        private static bool IsAutoCloseBoundary(char next) => next is ' ' or '\t' or '\r' or '\n' or ')' or ']' or '}' or ';' or ',';

        /// <summary>The indentation of the line holding the unmatched opener before <paramref name="caret"/>.</summary>
        private static string? MatchingOpenerIndent(string text, int caret, ScriptCodeMask mask, char open, char close)
        {
            var stack = new Stack<int>();
            for (var index = 0; index < caret; index++)
            {
                var c = text[index];
                if ((c == open || c == close) && mask.IsCode(index))
                {
                    if (c == open)
                    {
                        stack.Push(index);
                    }
                    else if (stack.Count > 0)
                    {
                        stack.Pop();
                    }
                }
            }

            return stack.Count > 0 ? LeadingWhitespace(text, LineStart(text, stack.Peek())) : null;
        }

        private static ScriptTextEdit? LuauDedent(string text, int caret, char c, int lineStart)
        {
            var lineEnd = LineEnd(text, caret);
            if (IsBlank(text.AsSpan(caret, lineEnd - caret)) == false)
            {
                return null;
            }

            var word = string.Concat(text.AsSpan(lineStart, caret - lineStart).Trim(), c.ToString());
            if (word is not ("end" or "else" or "elseif" or "until"))
            {
                return null;
            }

            var indent = LeadingWhitespace(text, lineStart);
            var width = IndentWidth(indent);
            if (width == 0)
            {
                return null;
            }

            // Only when the line still sits at the previous line's level, i.e. nobody dedented it yet.
            string? previousIndent = null;
            string? target = null;
            var cursor = lineStart;
            while (cursor > 0)
            {
                var previousStart = LineStart(text, cursor - 1);
                var previousEnd = LineEnd(text, previousStart);
                if (IsBlank(text.AsSpan(previousStart, previousEnd - previousStart)) == false)
                {
                    var candidate = LeadingWhitespace(text, previousStart);
                    previousIndent ??= candidate;
                    if (IndentWidth(candidate) < width)
                    {
                        target = candidate;
                        break;
                    }
                }

                cursor = previousStart;
            }

            if (previousIndent is null || IndentWidth(previousIndent) < width)
            {
                return null;
            }

            target ??= string.Empty;
            var line = target + word;
            return new ScriptTextEdit(lineStart, caret, line, lineStart + line.Length);
        }

        /// <summary>Backspace that deletes an empty bracket or quote pair, or a whole indentation step.</summary>
        public static ScriptTextEdit? Backspace(string text, int selectionStart, int selectionEnd, ScriptLanguage language)
        {
            if (selectionStart != selectionEnd)
            {
                return null;
            }

            var caret = Math.Clamp(selectionStart, 0, text.Length);
            if (caret == 0)
            {
                return null;
            }

            var previous = text[caret - 1];
            var next = caret < text.Length ? text[caret] : '\0';
            if (language != ScriptLanguage.Plain && previous is '(' or '[' or '{' or '"' or '\'' && next == CloserOf(previous)
                && (previous != '\'' || language == ScriptLanguage.Luau))
            {
                return new ScriptTextEdit(caret - 1, caret + 1, string.Empty, caret - 1);
            }

            var lineStart = LineStart(text, caret);
            var before = text.AsSpan(lineStart, caret - lineStart);
            if (before.Length == 0 || before.ContainsAnyExcept(' '))
            {
                return null;
            }

            var target = (before.Length - 1) / TabSize * TabSize;
            return new ScriptTextEdit(lineStart + target, caret, string.Empty, lineStart + target);
        }

        // ---- Tab, indent and outdent ------------------------------------------------------------------------------

        /// <summary>Tab: indent the selected lines, or insert spaces to the next tab stop. Shift+Tab: outdent.</summary>
        public static ScriptTextEdit Tab(string text, int selectionStart, int selectionEnd, bool outdent)
        {
            var a = Math.Clamp(Math.Min(selectionStart, selectionEnd), 0, text.Length);
            var b = Math.Clamp(Math.Max(selectionStart, selectionEnd), a, text.Length);
            if (outdent || (b > a && text.AsSpan(a, b - a).Contains('\n')))
            {
                return IndentLines(text, a, b, outdent);
            }

            var lineStart = LineStart(text, a);
            var column = IndentWidth(text.AsSpan(lineStart, a - lineStart));
            var spaces = new string(' ', TabSize - column % TabSize);
            return new ScriptTextEdit(a, b, spaces, a + spaces.Length);
        }

        /// <summary>Adds or removes one indentation step on every selected line, keeping the selection on the same text.</summary>
        public static ScriptTextEdit IndentLines(string text, int selectionStart, int selectionEnd, bool outdent)
        {
            var a = Math.Clamp(Math.Min(selectionStart, selectionEnd), 0, text.Length);
            var b = Math.Clamp(Math.Max(selectionStart, selectionEnd), a, text.Length);
            var (first, _, end) = LineBlock(text, a, b);
            var builder = new StringBuilder(end - first + 64);
            var newA = a;
            var newB = b;
            var lineStart = first;
            while (lineStart <= end)
            {
                var lineEnd = LineEnd(text, lineStart);
                var line = text.AsSpan(lineStart, lineEnd - lineStart);
                var delta = 0;
                if (outdent)
                {
                    var remove = 0;
                    while (remove < line.Length && remove < TabSize && line[remove] == ' ')
                    {
                        remove++;
                    }

                    if (remove == 0 && line.Length > 0 && line[0] == '\t')
                    {
                        remove = 1;
                    }

                    builder.Append(line[remove..]);
                    delta = -remove;
                    newA -= a > lineStart && a <= lineEnd ? Math.Min(remove, a - lineStart) : a > lineEnd ? remove : 0;
                    newB -= b > lineStart && b <= lineEnd ? Math.Min(remove, b - lineStart) : b > lineEnd ? remove : 0;
                }
                else if (IsBlank(line))
                {
                    builder.Append(line);
                }
                else
                {
                    builder.Append(IndentUnit).Append(line);
                    delta = IndentUnit.Length;
                    newA += a > lineStart && a <= lineEnd ? delta : a > lineEnd ? delta : 0;
                    newB += b > lineStart && b <= lineEnd ? delta : b > lineEnd ? delta : 0;
                }

                if (lineEnd >= end)
                {
                    break;
                }

                builder.Append('\n');
                lineStart = lineEnd + 1;
            }

            // With no selection, an indent at column 0 of a line still moves the caret with its text.
            if (a == b && outdent == false && a == first && IsBlank(text.AsSpan(first, LineEnd(text, first) - first)) == false)
            {
                newA = newB = a + IndentUnit.Length;
            }

            var replaced = builder.ToString();
            return a == b
                ? new ScriptTextEdit(first, end, replaced, Math.Max(first, newA))
                : new ScriptTextEdit(first, end, replaced, Math.Max(first, newB), Math.Max(first, newA), Math.Max(first, newB));
        }

        // ---- Line commands -----------------------------------------------------------------------------------------

        /// <summary>Comments the selected lines out ("// " or "-- " at the shallowest indentation) or back in.</summary>
        public static ScriptTextEdit ToggleComment(string text, int selectionStart, int selectionEnd, ScriptLanguage language)
        {
            var token = language == ScriptLanguage.Luau ? "--" : "//";
            var a = Math.Clamp(Math.Min(selectionStart, selectionEnd), 0, text.Length);
            var b = Math.Clamp(Math.Max(selectionStart, selectionEnd), a, text.Length);
            var (first, _, end) = LineBlock(text, a, b);
            var lines = text[first..end].Split('\n');
            var allCommented = true;
            var minimumIndent = int.MaxValue;
            foreach (var line in lines)
            {
                if (IsBlank(line))
                {
                    continue;
                }

                var trimmed = line.AsSpan().TrimStart(" \t");
                minimumIndent = Math.Min(minimumIndent, line.Length - trimmed.Length);
                allCommented &= trimmed.StartsWith(token, StringComparison.Ordinal);
            }

            if (minimumIndent == int.MaxValue)
            {
                return new ScriptTextEdit(a, a, string.Empty, a);
            }

            var caretDelta = 0;
            var caretLine = LineStart(text, a);
            var lineOffset = first;
            for (var index = 0; index < lines.Length; index++)
            {
                var line = lines[index];
                var before = line.Length;
                if (IsBlank(line) == false)
                {
                    if (allCommented)
                    {
                        var at = line.IndexOf(token, StringComparison.Ordinal);
                        var length = token.Length + (at + token.Length < line.Length && line[at + token.Length] == ' ' ? 1 : 0);
                        line = line.Remove(at, length);
                    }
                    else
                    {
                        line = line.Insert(minimumIndent, token + " ");
                    }
                }

                if (lineOffset == caretLine)
                {
                    caretDelta = line.Length - before;
                }

                lineOffset += before + 1;
                lines[index] = line;
            }

            var replaced = string.Join('\n', lines);
            if (a == b)
            {
                var caret = Math.Max(caretLine, a + caretDelta);
                return new ScriptTextEdit(first, end, replaced, caret);
            }

            return new ScriptTextEdit(first, end, replaced, first + replaced.Length, first, first + replaced.Length);
        }

        /// <summary>Copies the selected lines below themselves; the selection or caret moves to the copy.</summary>
        public static ScriptTextEdit DuplicateLines(string text, int selectionStart, int selectionEnd)
        {
            var a = Math.Clamp(Math.Min(selectionStart, selectionEnd), 0, text.Length);
            var b = Math.Clamp(Math.Max(selectionStart, selectionEnd), a, text.Length);
            var (first, _, end) = LineBlock(text, a, b);
            var block = text[first..end];
            var shift = block.Length + 1;
            return a == b
                ? new ScriptTextEdit(end, end, "\n" + block, a + shift)
                : new ScriptTextEdit(end, end, "\n" + block, b + shift, a + shift, b + shift);
        }

        /// <summary>Swaps the selected lines with the line above or below; null at the top or bottom.</summary>
        public static ScriptTextEdit? MoveLines(string text, int selectionStart, int selectionEnd, bool up)
        {
            var a = Math.Clamp(Math.Min(selectionStart, selectionEnd), 0, text.Length);
            var b = Math.Clamp(Math.Max(selectionStart, selectionEnd), a, text.Length);
            var (first, _, end) = LineBlock(text, a, b);
            var block = text[first..end];
            if (up)
            {
                if (first == 0)
                {
                    return null;
                }

                var previousStart = LineStart(text, first - 1);
                var previous = text[previousStart..(first - 1)];
                var shift = -(previous.Length + 1);
                var replaced = block + "\n" + previous;
                return a == b
                    ? new ScriptTextEdit(previousStart, end, replaced, a + shift)
                    : new ScriptTextEdit(previousStart, end, replaced, b + shift, a + shift, b + shift);
            }

            if (end >= text.Length)
            {
                return null;
            }

            var nextEnd = LineEnd(text, end + 1);
            var next = text[(end + 1)..nextEnd];
            var down = next.Length + 1;
            var moved = next + "\n" + block;
            return a == b
                ? new ScriptTextEdit(first, nextEnd, moved, a + down)
                : new ScriptTextEdit(first, nextEnd, moved, b + down, a + down, b + down);
        }

        /// <summary>Deletes the selected lines with their line break.</summary>
        public static ScriptTextEdit DeleteLines(string text, int selectionStart, int selectionEnd)
        {
            var a = Math.Clamp(Math.Min(selectionStart, selectionEnd), 0, text.Length);
            var b = Math.Clamp(Math.Max(selectionStart, selectionEnd), a, text.Length);
            var (first, _, end) = LineBlock(text, a, b);
            if (end < text.Length)
            {
                return new ScriptTextEdit(first, end + 1, string.Empty, first);
            }

            var start = first > 0 ? first - 1 : first;
            return new ScriptTextEdit(start, end, string.Empty, LineStart(text, start));
        }

        /// <summary>Ctrl+Enter / Ctrl+Shift+Enter: a new indented line below or above, whatever the caret's column.</summary>
        public static ScriptTextEdit InsertLine(string text, int caret, bool above, ScriptLanguage language, ScriptCodeMask? mask = null)
        {
            caret = Math.Clamp(caret, 0, text.Length);
            var lineStart = LineStart(text, caret);
            if (above)
            {
                var indent = LeadingWhitespace(text, lineStart);
                return new ScriptTextEdit(lineStart, lineStart, indent + "\n", lineStart + indent.Length);
            }

            var lineEnd = LineEnd(text, caret);
            return Enter(text, lineEnd, lineEnd, language, mask);
        }

        /// <summary>Home: to the first non-blank character, or to column 0 when already there.</summary>
        public static int SmartHome(string text, int caret)
        {
            caret = Math.Clamp(caret, 0, text.Length);
            var lineStart = LineStart(text, caret);
            var firstCode = lineStart + LeadingWhitespace(text, lineStart).Length;
            return caret == firstCode ? lineStart : firstCode;
        }

        /// <summary>The whole line(s) under the selection, newline included (Ctrl+L).</summary>
        public static (int Start, int End) LineSelection(string text, int selectionStart, int selectionEnd)
        {
            var a = Math.Clamp(Math.Min(selectionStart, selectionEnd), 0, text.Length);
            var b = Math.Clamp(Math.Max(selectionStart, selectionEnd), a, text.Length);
            var (first, _, end) = LineBlock(text, a, b);
            return (first, Math.Min(text.Length, end + 1));
        }

        // ---- Edit tracking -----------------------------------------------------------------------------------------

        /// <summary>The one changed range between two texts: [Start, OldEnd) in the old text became [Start, NewEnd).</summary>
        public static (int Start, int OldEnd, int NewEnd) Diff(string oldText, string newText)
        {
            var prefix = oldText.AsSpan().CommonPrefixLength(newText.AsSpan());
            var limit = Math.Min(oldText.Length, newText.Length) - prefix;
            var suffix = 0;
            while (suffix < limit && oldText[oldText.Length - 1 - suffix] == newText[newText.Length - 1 - suffix])
            {
                suffix++;
            }

            return (prefix, oldText.Length - suffix, newText.Length - suffix);
        }

        /// <summary>
        /// Moves a range through an edit (see <see cref="Diff"/>): ranges before the edit stay, ranges after it shift,
        /// and a range the edit touched is gone (null), e.g. an error squiggle on code being fixed.
        /// </summary>
        public static (int Start, int Length)? ShiftRange(int start, int length, (int Start, int OldEnd, int NewEnd) change)
        {
            if (change.Start == change.OldEnd && change.OldEnd == change.NewEnd)
            {
                return (start, length);
            }

            var end = start + Math.Max(1, length);
            if (end <= change.Start)
            {
                return (start, length);
            }

            return start >= change.OldEnd ? (start + change.NewEnd - change.OldEnd, length) : null;
        }

        /// <summary>
        /// <see cref="ShiftRange"/> for a compiler message: any edit on its line removes it too, because LSL points at
        /// the token after the mistake ("missing)" reports the ")"), so fixing the line has to clear it.
        /// </summary>
        public static (int Start, int Length)? ShiftAnchor(string oldText, int start, int length, (int Start, int OldEnd, int NewEnd) change)
        {
            if (change.Start == change.OldEnd && change.OldEnd == change.NewEnd)
            {
                return (start, length);
            }

            var lineStart = LineStart(oldText, start);
            var lineEnd = LineEnd(oldText, start);
            if (change.Start <= lineEnd && change.OldEnd > lineStart)
            {
                return null;
            }

            // A pure insertion right at the line start (Enter at column 0) only pushes the line down.
            return ShiftRange(start, length, change);
        }

        // ---- Live checks ---------------------------------------------------------------------------------------------

        /// <summary>
        /// Brackets that cannot be right, in code only: a closer with no opener, a closer of the wrong kind, and openers
        /// still open at the end. Sorted offsets. A closer that matches an opener deeper in the stack reports the
        /// openers above it instead (they are the ones left open).
        /// </summary>
        public static List<int> FindBracketProblems(string text, ScriptCodeMask mask)
        {
            var problems = new List<int>();
            var stack = new List<int>();
            for (var index = 0; index < text.Length; index++)
            {
                var c = text[index];
                if (c is not ('(' or '[' or '{' or ')' or ']' or '}') || mask.IsCode(index) == false)
                {
                    continue;
                }

                if (c is '(' or '[' or '{')
                {
                    stack.Add(index);
                    continue;
                }

                var open = c == ')' ? '(' : c == ']' ? '[' : '{';
                var match = stack.FindLastIndex(position => text[position] == open);
                if (match < 0)
                {
                    problems.Add(index);
                    continue;
                }

                for (var unclosed = match + 1; unclosed < stack.Count; unclosed++)
                {
                    problems.Add(stack[unclosed]);
                }

                stack.RemoveRange(match, stack.Count - match);
            }

            problems.AddRange(stack);
            problems.Sort();
            return problems;
        }

        /// <summary>Whole-word uses of <paramref name="word"/> in code (not strings or comments), up to <paramref name="limit"/>.</summary>
        public static List<int> WordOccurrences(string text, string word, ScriptCodeMask mask, int limit = int.MaxValue)
        {
            var found = new List<int>();
            if (word.Length == 0)
            {
                return found;
            }

            var index = 0;
            while (found.Count < limit && (index = text.IndexOf(word, index, StringComparison.Ordinal)) >= 0)
            {
                var after = index + word.Length;
                if ((index == 0 || (IsWordChar(text[index - 1]) == false && text[index - 1] != '.'))
                    && (after == text.Length || IsWordChar(text[after]) == false)
                    && mask.IsCode(index))
                {
                    found.Add(index);
                }

                index = after;
            }

            return found;
        }

        public static bool IsIdentifier(string name)
        {
            if (name.Length == 0 || char.IsDigit(name[0]))
            {
                return false;
            }

            foreach (var c in name)
            {
                if (IsWordChar(c) == false)
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>
        /// Renames every whole-word code use of the identifier at [<paramref name="start"/>, <paramref name="end"/>) as one
        /// edit (one Undo step); the caret stays on the renamed word. Null when the new name is not an identifier.
        /// </summary>
        public static ScriptTextEdit? Rename(string text, int start, int end, string newName, ScriptCodeMask mask)
        {
            var word = text[start..end];
            if (IsIdentifier(newName) == false || word == newName)
            {
                return null;
            }

            var uses = WordOccurrences(text, word, mask);
            if (uses.Count == 0)
            {
                return null;
            }

            var first = uses[0];
            var last = uses[^1] + word.Length;
            var builder = new StringBuilder(last - first + uses.Count * Math.Max(0, newName.Length - word.Length));
            var cursor = first;
            var caret = start;
            var shift = 0;
            foreach (var use in uses)
            {
                builder.Append(text, cursor, use - cursor).Append(newName);
                if (use < start)
                {
                    shift += newName.Length - word.Length;
                }

                cursor = use + word.Length;
            }

            caret = start + shift + newName.Length;
            return new ScriptTextEdit(first, last, builder.ToString(), caret);
        }

        /// <summary>
        /// A multi-line paste re-indented for where it lands, or null for a single line (the text box pastes those).
        /// Lines keep their indentation relative to the paste's shallowest line, starting from the target line's
        /// indentation. Whole lines (ending in a line break) pasted with the caret in leading whitespace go in above
        /// the caret's line; on an empty line the target is the indentation a new line there would get.
        /// </summary>
        public static ScriptTextEdit? PasteEdit(string text, int selectionStart, int selectionEnd, string paste)
        {
            paste = paste.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
            if (paste.Contains('\n') == false)
            {
                return null;
            }

            var a = Math.Clamp(Math.Min(selectionStart, selectionEnd), 0, text.Length);
            var b = Math.Clamp(Math.Max(selectionStart, selectionEnd), a, text.Length);
            var lineStart = LineStart(text, a);
            var beforeBlank = IsBlank(text.AsSpan(lineStart, a - lineStart));
            var restEnd = LineEnd(text, b);
            var restBlank = IsBlank(text.AsSpan(b, restEnd - b));
            var target = beforeBlank && restBlank ? ExpectedIndent(text, lineStart) : LeadingWhitespace(text, lineStart);
            var wholeLines = paste.EndsWith('\n');
            string body;
            if (beforeBlank == false)
            {
                body = Reindent(paste, target, firstAsIs: true);
                return new ScriptTextEdit(a, b, body, a + body.Length);
            }

            body = target + Reindent(paste, target, firstAsIs: false);
            if (wholeLines && restBlank == false && a == b)
            {
                // Whole lines with the caret in the indentation: they go in above this line, which stays intact.
                return new ScriptTextEdit(lineStart, lineStart, body, lineStart + body.Length);
            }

            return new ScriptTextEdit(lineStart, b, body, lineStart + body.Length);
        }

        /// <summary>The indentation a new line at <paramref name="lineStart"/> gets: the previous code line's, plus a level after an opener.</summary>
        private static string ExpectedIndent(string text, int lineStart)
        {
            var cursor = lineStart;
            while (cursor > 0)
            {
                var previousStart = LineStart(text, cursor - 1);
                var previous = text.AsSpan(previousStart, cursor - 1 - previousStart);
                if (IsBlank(previous) == false)
                {
                    var indent = LeadingWhitespace(text, previousStart);
                    return previous.TrimEnd()[^1] is '{' or '(' or '[' ? indent + IndentUnit : indent;
                }

                cursor = previousStart;
            }

            return string.Empty;
        }

        private static string Reindent(string paste, string target, bool firstAsIs)
        {
            var lines = paste.Split('\n');
            // A copy that started mid-line has no indentation on its first line, so it does not set the base, unless
            // the paste is whole lines (ends with a line break).
            var firstIndented = (lines[0].Length > 0 && lines[0][0] is ' ' or '\t') || paste.EndsWith('\n');
            var minimum = int.MaxValue;
            for (var index = firstIndented ? 0 : 1; index < lines.Length; index++)
            {
                if (IsBlank(lines[index]) == false)
                {
                    minimum = Math.Min(minimum, IndentWidth(lines[index].AsSpan(0, lines[index].Length - lines[index].AsSpan().TrimStart(" \t").Length)));
                }
            }

            if (minimum == int.MaxValue)
            {
                minimum = 0;
            }

            var builder = new StringBuilder(paste.Length + lines.Length * target.Length);
            for (var index = 0; index < lines.Length; index++)
            {
                var line = lines[index];
                var body = line.AsSpan().TrimStart(" \t");
                if (index == 0)
                {
                    builder.Append(firstAsIs ? line.AsSpan() : body);
                    continue;
                }

                builder.Append('\n');
                if (IsBlank(line))
                {
                    continue;
                }

                var width = IndentWidth(line.AsSpan(0, line.Length - body.Length));
                builder.Append(target).Append(' ', Math.Max(0, width - minimum)).Append(body);
            }

            return builder.ToString();
        }

        // ---- Brackets ----------------------------------------------------------------------------------------------

        /// <summary>
        /// The bracket pair at the caret: the bracket just before it, else the one just after it, with its partner.
        /// Brackets in strings and comments are ignored. Null when there is no bracket or it is unmatched.
        /// </summary>
        public static (int Open, int Close)? MatchBracket(string text, int caret, ScriptCodeMask mask)
        {
            foreach (var index in (ReadOnlySpan<int>)[caret - 1, caret])
            {
                if (index < 0 || index >= text.Length || mask.IsCode(index) == false)
                {
                    continue;
                }

                var c = text[index];
                var (open, close, forward) = c switch
                {
                    '(' => ('(', ')', true),
                    '[' => ('[', ']', true),
                    '{' => ('{', '}', true),
                    ')' => ('(', ')', false),
                    ']' => ('[', ']', false),
                    '}' => ('{', '}', false),
                    _ => ('\0', '\0', true),
                };
                if (open == '\0')
                {
                    continue;
                }

                var depth = 0;
                var step = forward ? 1 : -1;
                for (var scan = index; scan >= 0 && scan < text.Length; scan += step)
                {
                    var s = text[scan];
                    if ((s == open || s == close) && mask.IsCode(scan))
                    {
                        depth += s == (forward ? open : close) ? 1 : -1;
                        if (depth == 0)
                        {
                            return forward ? (index, scan) : (scan, index);
                        }
                    }
                }

                return null;
            }

            return null;
        }

        // ---- Words, calls and scope ------------------------------------------------------------------------------

        private static bool IsNameChar(char c, bool luau) => IsWordChar(c) || (luau && (c == '.' || c == ':'));

        /// <summary>The start of the identifier being typed before <paramref name="caret"/> (Luau names keep their dots).</summary>
        public static int WordStart(string text, int caret, bool luau)
        {
            caret = Math.Clamp(caret, 0, text.Length);
            var start = caret;
            while (start > 0 && IsNameChar(text[start - 1], luau))
            {
                start--;
            }

            return start;
        }

        public static int WordEnd(string text, int offset, bool luau)
        {
            var end = Math.Clamp(offset, 0, text.Length);
            while (end < text.Length && IsWordChar(text[end]))
            {
                end++;
            }

            return end;
        }

        /// <summary>The identifier (Luau: dotted name) around <paramref name="offset"/>, or null.</summary>
        public static (int Start, int End)? WordAt(string text, int offset, bool luau)
        {
            offset = Math.Clamp(offset, 0, text.Length);
            var start = offset;
            while (start > 0 && IsNameChar(text[start - 1], luau))
            {
                start--;
            }

            var end = offset;
            while (end < text.Length && IsWordChar(text[end]))
            {
                end++;
            }

            while (start < end && text[start] is '.' or ':')
            {
                start++;
            }

            return end > start && char.IsDigit(text[start]) == false ? (start, end) : null;
        }

        /// <summary>
        /// The open calls around the caret, innermost first: each '(' still open at the caret whose preceding name is not
        /// a control keyword, with the argument index (commas at that call's own depth).
        /// </summary>
        public static List<ScriptCallContext> CallContexts(string text, int caret, ScriptCodeMask mask, bool luau)
        {
            caret = Math.Clamp(caret, 0, text.Length);
            var frames = new List<(char Open, int Position, string Name, int NameStart, int Commas)>();
            for (var index = 0; index < caret; index++)
            {
                var c = text[index];
                if (c is not ('(' or '[' or '{' or ')' or ']' or '}' or ',' or '<' or '>') || mask.IsCode(index) == false)
                {
                    continue;
                }

                switch (c)
                {
                    // LSL vector / rotation literals: '<' where an operand starts opens one, so its commas are not
                    // arguments of the call around it; the next '>' while it is innermost closes it.
                    case '<':
                        if (luau == false && IsOperandStart(text, index, mask))
                        {
                            frames.Add(('<', index, string.Empty, index, 0));
                        }

                        break;
                    case '>':
                        if (frames.Count > 0 && frames[^1].Open == '<')
                        {
                            frames.RemoveAt(frames.Count - 1);
                        }

                        break;
                    case '(':
                    {
                        var nameEnd = index;
                        while (nameEnd > 0 && text[nameEnd - 1] is ' ' or '\t')
                        {
                            nameEnd--;
                        }

                        var nameStart = nameEnd;
                        while (nameStart > 0 && IsNameChar(text[nameStart - 1], luau))
                        {
                            nameStart--;
                        }

                        frames.Add(('(', index, text[nameStart..nameEnd].Trim('.', ':'), nameStart, 0));
                        break;
                    }

                    case '[' or '{':
                        frames.Add((c, index, string.Empty, index, 0));
                        break;
                    case ',':
                        if (frames.Count > 0)
                        {
                            var top = frames[^1];
                            frames[^1] = top with { Commas = top.Commas + 1 };
                        }

                        break;
                    default:
                    {
                        var open = c == ')' ? '(' : c == ']' ? '[' : '{';
                        for (var frame = frames.Count - 1; frame >= 0; frame--)
                        {
                            if (frames[frame].Open == open)
                            {
                                frames.RemoveRange(frame, frames.Count - frame);
                                break;
                            }
                        }

                        break;
                    }
                }
            }

            var contexts = new List<ScriptCallContext>();
            for (var frame = frames.Count - 1; frame >= 0; frame--)
            {
                var (open, position, name, nameStart, commas) = frames[frame];
                if (open == '(' && name.Length > 0 && char.IsDigit(name[0]) == false && s_callKeywords.Contains(name) == false && s_lslTypes.Contains(name) == false)
                {
                    contexts.Add(new ScriptCallContext(name, nameStart, position, commas));
                }
            }

            return contexts;
        }

        /// <summary>True when the code before <paramref name="index"/> ends where an operand may start ("(", ",", "=", "return"…).</summary>
        private static bool IsOperandStart(string text, int index, ScriptCodeMask mask)
        {
            var cursor = index - 1;
            while (cursor >= 0 && (char.IsWhiteSpace(text[cursor]) || mask.IsCode(cursor) == false))
            {
                cursor--;
            }

            if (cursor < 0)
            {
                return true;
            }

            var previous = text[cursor];
            if (previous is '(' or ',' or '=' or '[' or '{' or '+' or '-' or '*' or '/' or '%' or '!' or '<' or '>' or '&' or '|' or ';' or ':' or '?')
            {
                return true;
            }

            return cursor >= 5 && text.AsSpan(cursor - 5, 6).SequenceEqual("return") && (cursor == 5 || IsWordChar(text[cursor - 6]) == false);
        }

        /// <summary>Whether the caret is outside every block, directly inside an LSL state, or in code.</summary>
        public static ScriptScope ScopeAt(string text, int caret, ScriptCodeMask mask)
        {
            caret = Math.Clamp(caret, 0, text.Length);
            var stack = new List<bool>();
            var statementStart = 0;
            for (var index = 0; index < caret; index++)
            {
                var c = text[index];
                if (c is not ('{' or '}' or ';') || mask.IsCode(index) == false)
                {
                    continue;
                }

                if (c == '{')
                {
                    var header = StripLiterals(text, statementStart, index, mask).Trim();
                    var isState = stack.Count == 0 && (header == "default" || IsStateHeader(header));
                    stack.Add(isState);
                }
                else if (c == '}' && stack.Count > 0)
                {
                    stack.RemoveAt(stack.Count - 1);
                }

                statementStart = index + 1;
            }

            return stack.Count == 0 ? ScriptScope.Global : stack.Count == 1 && stack[0] ? ScriptScope.State : ScriptScope.Code;
        }

        private static bool IsStateHeader(string header)
        {
            if (header.StartsWith("state", StringComparison.Ordinal) == false || header.Length < 7 || char.IsWhiteSpace(header[5]) == false)
            {
                return false;
            }

            var name = header.AsSpan(6).Trim();
            foreach (var ch in name)
            {
                if (IsWordChar(ch) == false)
                {
                    return false;
                }
            }

            return name.Length > 0;
        }

        private static string StripLiterals(string text, int start, int end, ScriptCodeMask mask)
        {
            var builder = new StringBuilder(end - start);
            for (var index = start; index < end; index++)
            {
                if (mask.IsCode(index))
                {
                    builder.Append(text[index]);
                }
            }

            return builder.ToString();
        }

        /// <summary>True when the word before the caret's word is "state" (completion offers state names).</summary>
        public static bool AfterStateKeyword(string text, int wordStart)
        {
            var end = wordStart;
            while (end > 0 && text[end - 1] is ' ' or '\t')
            {
                end--;
            }

            return end >= 5 && end < wordStart + 1 && text.AsSpan(end - 5, 5).SequenceEqual("state")
                && (end == 5 || IsWordChar(text[end - 6]) == false) && end != wordStart;
        }

        // ---- Document symbols ------------------------------------------------------------------------------------

        private readonly record struct Token(int Start, int Length, bool Word);

        private static List<Token> Lex(string text, ScriptCodeMask mask, bool luau)
        {
            var tokens = new List<Token>();
            var index = 0;
            while (index < text.Length)
            {
                var c = text[index];
                if (mask.IsCode(index) == false || char.IsWhiteSpace(c))
                {
                    index++;
                    continue;
                }

                if (IsWordChar(c))
                {
                    var start = index;
                    while (index < text.Length && (IsWordChar(text[index]) || (luau && text[index] is '.' or ':' && index + 1 < text.Length && IsWordChar(text[index + 1]))))
                    {
                        index++;
                    }

                    tokens.Add(new Token(start, index - start, true));
                    continue;
                }

                tokens.Add(new Token(index, 1, false));
                index++;
            }

            return tokens;
        }

        /// <summary>The script's own functions (with parameters), variables and states.</summary>
        public static ScriptDocumentSymbols CollectSymbols(string text, ScriptCodeMask mask, bool luau)
        {
            var symbols = new ScriptDocumentSymbols();
            var tokens = Lex(text, mask, luau);
            string Word(int index) => index >= 0 && index < tokens.Count && tokens[index].Word ? text.Substring(tokens[index].Start, tokens[index].Length) : string.Empty;
            bool Is(int index, char c) => index >= 0 && index < tokens.Count && tokens[index].Word == false && text[tokens[index].Start] == c;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            void AddVariable(string name, string type, int offset)
            {
                if (name.Length > 0 && seen.Add("v:" + name))
                {
                    symbols.Variables.Add(new ScriptUserVariable(name, type, offset));
                }
            }

            if (luau == false)
            {
                var depth = 0;
                var inState = false;
                for (var index = 0; index < tokens.Count; index++)
                {
                    if (Is(index, '{'))
                    {
                        // A block opened at the top level right after "default" or "state name" is a state body.
                        if (depth == 0)
                        {
                            inState = Word(index - 1) == "default" || (Word(index - 2) == "state" && Word(index - 1).Length > 0);
                        }

                        depth++;
                        continue;
                    }

                    if (Is(index, '}'))
                    {
                        depth = Math.Max(0, depth - 1);
                        continue;
                    }

                    var word = Word(index);
                    if (word.Length == 0)
                    {
                        continue;
                    }

                    if (word == "state" && depth == 0 && Word(index + 1) is { Length: > 0 } stateName && Is(index + 2, '{'))
                    {
                        if (symbols.States.Contains(stateName) == false)
                        {
                            symbols.States.Add(stateName);
                        }

                        symbols.Outline.Add(new ScriptOutlineEntry("state " + stateName, tokens[index].Start));
                        continue;
                    }

                    if (word == "default" && depth == 0 && Is(index + 1, '{'))
                    {
                        symbols.Outline.Add(new ScriptOutlineEntry("default", tokens[index].Start));
                        continue;
                    }

                    // An event handler directly inside a state: name ( ... ) {
                    if (depth == 1 && inState && Is(index + 1, '('))
                    {
                        var close = index + 2;
                        while (close < tokens.Count && Is(close, ')') == false)
                        {
                            if (s_lslTypes.Contains(Word(close)) && Word(close + 1) is { Length: > 0 } parameterName)
                            {
                                AddVariable(parameterName, Word(close), tokens[close + 1].Start);
                            }

                            close++;
                        }

                        if (Is(close + 1, '{'))
                        {
                            symbols.Outline.Add(new ScriptOutlineEntry("    " + word, tokens[index].Start));
                        }

                        continue;
                    }

                    // [type] name ( params ) {  at the top level: a user function.
                    if (depth == 0 && Is(index + 1, '(') && s_lslTypes.Contains(word) == false && word is not ("default" or "state"))
                    {
                        var close = index + 2;
                        var parameters = new List<ScriptParameter>();
                        while (close < tokens.Count && Is(close, ')') == false)
                        {
                            if (s_lslTypes.Contains(Word(close)) && Word(close + 1) is { Length: > 0 } parameterName)
                            {
                                parameters.Add(new ScriptParameter(parameterName, Word(close), string.Empty));
                                AddVariable(parameterName, Word(close), tokens[close + 1].Start);
                                close += 2;
                                continue;
                            }

                            close++;
                        }

                        if (Is(close + 1, '{'))
                        {
                            var returnType = index > 0 && s_lslTypes.Contains(Word(index - 1)) ? Word(index - 1) : string.Empty;
                            if (seen.Add("f:" + word))
                            {
                                symbols.Functions.Add(new ScriptUserFunction(word, returnType, parameters, tokens[index].Start));
                                symbols.Outline.Add(new ScriptOutlineEntry(word + "()", tokens[index].Start));
                            }
                        }

                        continue;
                    }

                    if (s_lslTypes.Contains(word) && Word(index + 1) is { Length: > 0 } variable && Is(index + 2, '(') == false
                        && s_lslTypes.Contains(variable) == false)
                    {
                        AddVariable(variable, word, tokens[index + 1].Start);
                    }
                }

                AddMacros(symbols, text, tokens, seen);
                return symbols;
            }

            for (var index = 0; index < tokens.Count; index++)
            {
                var word = Word(index);
                if (word == "function" && Word(index + 1) is { Length: > 0 } functionName && Is(index + 2, '('))
                {
                    var parameters = LuauParameters(tokens, index + 3, Word, Is, text);
                    if (seen.Add("f:" + functionName))
                    {
                        symbols.Functions.Add(new ScriptUserFunction(functionName, string.Empty, parameters, tokens[index + 1].Start));
                        symbols.Outline.Add(new ScriptOutlineEntry(functionName + "()", tokens[index].Start));
                    }

                    foreach (var parameter in parameters)
                    {
                        AddVariable(parameter.Name, parameter.Type, tokens[index].Start);
                    }
                }
                else if (word.Length > 0 && Is(index + 1, '=') && Word(index + 2) == "function" && Is(index + 3, '('))
                {
                    var parameters = LuauParameters(tokens, index + 4, Word, Is, text);
                    if (seen.Add("f:" + word))
                    {
                        symbols.Functions.Add(new ScriptUserFunction(word, string.Empty, parameters, tokens[index].Start));
                        symbols.Outline.Add(new ScriptOutlineEntry(word + "()", tokens[index].Start));
                    }
                }
                else if (word == "local" && Word(index + 1) is { Length: > 0 } local && local != "function")
                {
                    // local a, b: number = ...
                    var cursor = index + 1;
                    while (Word(cursor) is { Length: > 0 } name)
                    {
                        var type = Is(cursor + 1, ':') ? Word(cursor + 2) : string.Empty;
                        AddVariable(name, type, tokens[cursor].Start);
                        cursor += type.Length > 0 ? 3 : 1;
                        if (Is(cursor, ',') == false)
                        {
                            break;
                        }

                        cursor++;
                    }
                }
                else if (word == "for")
                {
                    var cursor = index + 1;
                    while (Word(cursor) is { Length: > 0 } name && name is not ("in" or "do"))
                    {
                        AddVariable(name, string.Empty, tokens[cursor].Start);
                        if (Is(cursor + 1, ',') == false)
                        {
                            break;
                        }

                        cursor += 2;
                    }
                }
            }

            return symbols;
        }

        /// <summary>The names #define gives: with arguments as functions, the others as variables.</summary>
        private static void AddMacros(ScriptDocumentSymbols symbols, string text, List<Token> tokens, HashSet<string> seen)
        {
            string Word(int index) => index < tokens.Count && tokens[index].Word ? text.Substring(tokens[index].Start, tokens[index].Length) : string.Empty;
            for (var index = 0; index + 2 < tokens.Count; index++)
            {
                if (tokens[index].Word || text[tokens[index].Start] != '#' || Word(index + 1) != "define" || Word(index + 2) is not { Length: > 0 } name
                    || ScriptSyntaxHighlighter.DirectiveLength(text, tokens[index].Start) == 0)
                {
                    continue;
                }

                var after = tokens[index + 2].Start + tokens[index + 2].Length;
                if (after >= text.Length || text[after] != '(')
                {
                    if (seen.Contains("f:" + name) == false && seen.Add("v:" + name))
                    {
                        symbols.Variables.Add(new ScriptUserVariable(name, "#define", tokens[index + 2].Start));
                    }

                    continue;
                }

                var parameters = new List<ScriptParameter>();
                for (var at = index + 4; at < tokens.Count && text[tokens[at].Start] != ')'; at++)
                {
                    if (Word(at) is { Length: > 0 } parameter)
                    {
                        parameters.Add(new ScriptParameter(parameter, string.Empty, string.Empty));
                    }
                }

                if (seen.Add("f:" + name))
                {
                    symbols.Functions.Add(new ScriptUserFunction(name, "#define", parameters, tokens[index + 2].Start));
                }
            }
        }

        private static List<ScriptParameter> LuauParameters(List<Token> tokens, int start, Func<int, string> word, Func<int, char, bool> isChar, string text)
        {
            var parameters = new List<ScriptParameter>();
            var cursor = start;
            while (cursor < tokens.Count && isChar(cursor, ')') == false)
            {
                if (word(cursor) is { Length: > 0 } name)
                {
                    var type = isChar(cursor + 1, ':') ? word(cursor + 2) : string.Empty;
                    parameters.Add(new ScriptParameter(name, type, string.Empty));
                    cursor += type.Length > 0 ? 3 : 1;
                    continue;
                }

                if (isChar(cursor, '.') && cursor + 2 < tokens.Count && isChar(cursor + 1, '.') && isChar(cursor + 2, '.'))
                {
                    parameters.Add(new ScriptParameter("...", string.Empty, string.Empty));
                    cursor += 3;
                    continue;
                }

                cursor++;
            }

            return parameters;
        }

        // ---- Completion and signatures -------------------------------------------------------------------------

        /// <summary>
        /// The completion list for <paramref name="prefix"/>: names starting with it (exact case first), then names
        /// containing it (three characters or more), alphabetically within each group. LSL filters by scope: a state
        /// offers its events, the top level offers no function calls, "state " offers state names.
        /// </summary>
        public static List<ScriptCompletionItem> Complete(
            string prefix,
            ScriptKeywords? keywords,
            ScriptDocumentSymbols symbols,
            ScriptLanguage language,
            ScriptScope scope,
            bool afterState,
            int limit = 300)
        {
            var ranked = new List<(int Rank, ScriptCompletionItem Item)>();
            var names = new HashSet<string>(StringComparer.Ordinal);
            void Consider(string name, Func<ScriptCompletionItem> build)
            {
                var rank = Rank(name, prefix);
                if (rank < 0 || names.Contains(name))
                {
                    return;
                }

                names.Add(name);
                ranked.Add((rank, build()));
            }

            if (afterState && language == ScriptLanguage.Lsl)
            {
                Consider("default", () => new ScriptCompletionItem("default", ScriptCompletionKind.State, "state", "The script's starting state.", []));
                foreach (var state in symbols.States)
                {
                    Consider(state, () => new ScriptCompletionItem(state, ScriptCompletionKind.State, "state", string.Empty, []));
                }

                return Order(ranked, limit);
            }

            if (language == ScriptLanguage.Lsl ? scope != ScriptScope.State : true)
            {
                foreach (var function in symbols.Functions)
                {
                    if (language == ScriptLanguage.Lsl && scope == ScriptScope.Global)
                    {
                        break;
                    }

                    Consider(function.Name, () => new ScriptCompletionItem(
                        function.Name,
                        ScriptCompletionKind.UserFunction,
                        UserSignature(function),
                        "Declared in this script.",
                        function.Parameters));
                }

                foreach (var variable in symbols.Variables)
                {
                    Consider(variable.Name, () => new ScriptCompletionItem(
                        variable.Name, ScriptCompletionKind.Variable, variable.Type.Length > 0 ? $"{variable.Type} {variable.Name}" : variable.Name, "Declared in this script.", []));
                }
            }

            if (keywords is not null)
            {
                foreach (var keyword in keywords.All)
                {
                    if (language == ScriptLanguage.Lsl)
                    {
                        var allowed = scope switch
                        {
                            ScriptScope.State => keyword.Kind == ScriptKeywordKind.Event,
                            ScriptScope.Global => keyword.Kind is ScriptKeywordKind.Type or ScriptKeywordKind.Constant or ScriptKeywordKind.Control,
                            _ => keyword.Kind != ScriptKeywordKind.Event,
                        };
                        if (allowed == false)
                        {
                            continue;
                        }
                    }

                    Consider(keyword.Name, () => new ScriptCompletionItem(
                        keyword.Name,
                        keyword.Kind switch
                        {
                            ScriptKeywordKind.Function => ScriptCompletionKind.Function,
                            ScriptKeywordKind.Event => ScriptCompletionKind.Event,
                            ScriptKeywordKind.Constant => ScriptCompletionKind.Constant,
                            ScriptKeywordKind.Type => ScriptCompletionKind.Type,
                            _ => ScriptCompletionKind.Keyword,
                        },
                        keyword.Kind is ScriptKeywordKind.Function or ScriptKeywordKind.Event or ScriptKeywordKind.Constant ? keyword.Signature : string.Empty,
                        keyword.Description,
                        keyword.Parameters));
                }
            }

            return Order(ranked, limit);
        }

        private static List<ScriptCompletionItem> Order(List<(int Rank, ScriptCompletionItem Item)> ranked, int limit)
        {
            ranked.Sort((x, y) =>
            {
                var byRank = x.Rank.CompareTo(y.Rank);
                return byRank != 0 ? byRank : StringComparer.OrdinalIgnoreCase.Compare(x.Item.Name, y.Item.Name);
            });
            var list = new List<ScriptCompletionItem>(Math.Min(limit, ranked.Count));
            for (var index = 0; index < ranked.Count && index < limit; index++)
            {
                list.Add(ranked[index].Item);
            }

            return list;
        }

        /// <summary>0: starts with the prefix in the same case; 1: ignoring case; 2: contains it; -1: no match.</summary>
        private static int Rank(string name, string prefix)
        {
            if (prefix.Length == 0)
            {
                return 0;
            }

            if (name.StartsWith(prefix, StringComparison.Ordinal))
            {
                return 0;
            }

            if (name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return 1;
            }

            // Luau: "Say" finds "ll.Say".
            var dot = name.LastIndexOf('.');
            if (dot >= 0 && name.AsSpan(dot + 1).StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return 1;
            }

            return prefix.Length >= 3 && name.Contains(prefix, StringComparison.OrdinalIgnoreCase) ? 2 : -1;
        }

        public static string UserSignature(ScriptUserFunction function)
        {
            var parameters = string.Join(", ", function.Parameters.Select(parameter => parameter.Label));
            return $"{function.ReturnType} {function.Name}({parameters})".TrimStart();
        }

        /// <summary>
        /// What accepting <paramref name="item"/> types over [<paramref name="wordStart"/>, <paramref name="wordEnd"/>):
        /// the name; a function call adds "()" with the caret inside (after it with no arguments) unless a '(' follows;
        /// an LSL event inside a state becomes a whole handler with its parameters and braces.
        /// </summary>
        public static ScriptTextEdit AcceptCompletion(string text, int wordStart, int wordEnd, ScriptCompletionItem item, ScriptLanguage language, ScriptScope scope)
        {
            var next = wordEnd < text.Length ? text[wordEnd] : '\0';
            if (item.Kind == ScriptCompletionKind.Event && language == ScriptLanguage.Lsl && scope == ScriptScope.State)
            {
                var lineStart = LineStart(text, wordStart);
                var indent = LeadingWhitespace(text, lineStart);
                var parameters = string.Join(", ", item.Parameters.Select(parameter => parameter.Label));
                var head = $"{item.Name}({parameters})\n{indent}{{\n{indent}{IndentUnit}";
                var snippet = head + $"\n{indent}}}";
                return new ScriptTextEdit(wordStart, wordEnd, snippet, wordStart + head.Length);
            }

            if (item.IsCallable && next != '(')
            {
                var call = item.Name + "()";
                return new ScriptTextEdit(wordStart, wordEnd, call, wordStart + call.Length - (item.Parameters.Count > 0 ? 1 : 0));
            }

            return new ScriptTextEdit(wordStart, wordEnd, item.Name, wordStart + item.Name.Length);
        }

        /// <summary>The signature of a called name: a keyword function, or one the script declares.</summary>
        public static ScriptSignature? ResolveSignature(string name, ScriptKeywords? keywords, ScriptDocumentSymbols? symbols)
        {
            if (keywords?.Find(name) is { Kind: ScriptKeywordKind.Function } keyword)
            {
                return new ScriptSignature(keyword.Name, keyword.ReturnType, keyword.Parameters, keyword.Description);
            }

            if (symbols?.FindFunction(name) is { } function)
            {
                return new ScriptSignature(function.Name, function.ReturnType, function.Parameters, "Declared in this script.");
            }

            return null;
        }

        /// <summary>Hover text for a word: a keyword's tooltip, a script function's signature, or a variable's declaration.</summary>
        public static string? DescribeWord(string word, ScriptKeywords? keywords, ScriptDocumentSymbols? symbols)
        {
            if (keywords is not null)
            {
                var keyword = keywords.Find(word);
                if (keyword is null && word.LastIndexOf('.') is var dot and > 0)
                {
                    keyword = keywords.Find(word[(dot + 1)..]);
                }

                if (keyword is not null)
                {
                    var head = keyword.Kind is ScriptKeywordKind.Function or ScriptKeywordKind.Event or ScriptKeywordKind.Constant
                        ? keyword.Signature
                        : keyword.Name;
                    return keyword.Description.Length > 0 && keyword.Description != head ? head + "\n" + keyword.Description : keyword.Tooltip.Length > 0 ? head + "\n" + keyword.Tooltip : head;
                }
            }

            if (symbols?.FindFunction(word) is { } function)
            {
                return UserSignature(function) + "\nDeclared in this script.";
            }

            if (symbols?.FindVariable(word) is { } variable)
            {
                return (variable.Type.Length > 0 ? $"{variable.Type} {variable.Name}" : variable.Name) + "\nDeclared in this script.";
            }

            return null;
        }
    }
}
