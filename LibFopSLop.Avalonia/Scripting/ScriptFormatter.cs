using System.Text;

namespace LibFopSLop.Avalonia.Scripting
{
    /// <summary>
    /// Code ▸ Format document: re-indents every line from the code's own nesting (LSL braces and brace-less if / else /
    /// loop bodies; Luau blocks), four spaces per level, and trims trailing spaces. Text inside multi-line strings and
    /// block comments is left alone. Beyond upstream (the official editor has no formatter).
    /// </summary>
    public static class ScriptFormatter
    {
        public static string Format(string text, bool luau)
        {
            var mask = ScriptCodeMask.Build(text, luau);
            var output = new StringBuilder(text.Length + 64);
            var depth = 0;
            var pendingBody = false;   // LSL: the previous line was "if (...)" / "else" / a loop head with no '{' or ';'
            var lineStart = 0;
            while (lineStart <= text.Length)
            {
                var lineEnd = text.IndexOf('\n', lineStart);
                if (lineEnd < 0)
                {
                    lineEnd = text.Length;
                }

                var contentEnd = lineEnd;
                if (contentEnd > lineStart && text[contentEnd - 1] == '\r')
                {
                    contentEnd--;
                }

                var first = lineStart;
                while (first < contentEnd && text[first] is ' ' or '\t')
                {
                    first++;
                }

                var last = contentEnd;
                while (last > first && text[last - 1] is ' ' or '\t')
                {
                    last--;
                }

                // A line that starts inside a multi-line string or block comment keeps its text exactly.
                var keep = ContinuesLiteral(text, mask, lineStart);
                if (keep)
                {
                    output.Append(text, lineStart, contentEnd - lineStart);
                }
                else if (first < last)
                {
                    var leadingClosers = luau ? LuauLeadingDedent(text, first, last) : LslLeadingClosers(text, first, last, mask);
                    var level = Math.Max(0, depth - leadingClosers);
                    var opensBrace = luau == false && FirstCode(text, first, last, mask) == '{';
                    if (pendingBody && opensBrace == false && leadingClosers == 0)
                    {
                        level++;
                    }

                    output.Append(' ', level * ScriptCodeAssist.TabSize);
                    output.Append(text, first, last - first);
                    depth = Math.Max(0, depth + (luau ? LuauNet(text, first, last, mask) : LslNet(text, first, last, mask)));
                    pendingBody = luau == false && IsBracelessHead(text, first, last, mask);
                }

                if (lineEnd >= text.Length)
                {
                    break;
                }

                output.Append(text, contentEnd, lineEnd + 1 - contentEnd);
                lineStart = lineEnd + 1;
            }

            return output.ToString();
        }

        /// <summary>Format as one edit, with the caret kept on the same code (same line, same column in its text).</summary>
        public static ScriptTextEdit FormatEdit(string text, int caret, bool luau)
        {
            var formatted = Format(text, luau);
            caret = Math.Clamp(caret, 0, text.Length);
            var line = text.AsSpan(0, caret).Count('\n');
            var oldLineStart = ScriptCodeAssist.LineStart(text, caret);
            var oldIndent = ScriptCodeAssist.LeadingWhitespace(text, oldLineStart).Length;
            var column = Math.Max(0, caret - oldLineStart - oldIndent);
            var newLineStart = 0;
            for (var index = 0; index < line; index++)
            {
                var next = formatted.IndexOf('\n', newLineStart);
                if (next < 0)
                {
                    break;
                }

                newLineStart = next + 1;
            }

            var newIndent = ScriptCodeAssist.LeadingWhitespace(formatted, newLineStart).Length;
            var newCaret = Math.Min(newLineStart + newIndent + column, ScriptCodeAssist.LineEnd(formatted, newLineStart));
            return new ScriptTextEdit(0, text.Length, formatted, newCaret);
        }

        /// <summary>The line break before <paramref name="lineStart"/> is inside a block comment or multi-line string.</summary>
        private static bool ContinuesLiteral(string text, ScriptCodeMask mask, int lineStart)
        {
            if (lineStart == 0 || mask.IsCode(lineStart - 1))
            {
                return false;
            }

            var spans = mask.Spans;
            int low = 0, high = spans.Count - 1;
            while (low <= high)
            {
                var middle = (low + high) >> 1;
                var span = spans[middle];
                if (lineStart - 1 < span.Start)
                {
                    high = middle - 1;
                }
                else if (lineStart - 1 >= span.End)
                {
                    low = middle + 1;
                }
                else
                {
                    // Line comments end at their line; only a literal that carries on past this break holds the next line.
                    return span.End > lineStart && (text.AsSpan(span.Start).StartsWith("//") || (text.AsSpan(span.Start).StartsWith("--") && text.AsSpan(span.Start).StartsWith("--[") == false)) == false;
                }
            }

            return false;
        }

        private static char FirstCode(string text, int first, int last, ScriptCodeMask mask)
        {
            for (var index = first; index < last; index++)
            {
                if (mask.IsCode(index) && char.IsWhiteSpace(text[index]) == false)
                {
                    return text[index];
                }
            }

            return '\0';
        }

        private static int LslLeadingClosers(string text, int first, int last, ScriptCodeMask mask)
        {
            var count = 0;
            for (var index = first; index < last && mask.IsCode(index); index++)
            {
                if (text[index] == '}')
                {
                    count++;
                }
                else if (char.IsWhiteSpace(text[index]) == false)
                {
                    break;
                }
            }

            return count;
        }

        private static int LslNet(string text, int first, int last, ScriptCodeMask mask)
        {
            var net = 0;
            for (var index = first; index < last; index++)
            {
                if (mask.IsCode(index))
                {
                    net += text[index] == '{' ? 1 : text[index] == '}' ? -1 : 0;
                }
            }

            return net;
        }

        /// <summary>"if (x)", "else", "while (x)", "for (...)" with nothing after: the next line is its one-statement body.</summary>
        private static bool IsBracelessHead(string text, int first, int last, ScriptCodeMask mask)
        {
            var end = last;
            while (end > first && (mask.IsCode(end - 1) == false || char.IsWhiteSpace(text[end - 1])))
            {
                end--;
            }

            if (end <= first)
            {
                return false;
            }

            var word = ReadWord(text, first, end);
            if (word == "else")
            {
                var rest = text.AsSpan(first + 4, end - first - 4).Trim();
                return rest.Length == 0 || (rest.StartsWith("if") && text[end - 1] == ')' && ParensClose(text, first, end, mask));
            }

            return word is "if" or "while" or "for" && text[end - 1] == ')' && ParensClose(text, first, end, mask);
        }

        /// <summary>The line's first '(' is closed by its last ')' (so "if (a) b();" is not a head).</summary>
        private static bool ParensClose(string text, int first, int end, ScriptCodeMask mask)
        {
            var depth = 0;
            var opened = false;
            for (var index = first; index < end; index++)
            {
                if (mask.IsCode(index) == false)
                {
                    continue;
                }

                if (text[index] == '(')
                {
                    depth++;
                    opened = true;
                }
                else if (text[index] == ')')
                {
                    depth--;
                    if (depth == 0 && opened && index != end - 1)
                    {
                        return false;
                    }
                }
            }

            return opened && depth == 0;
        }

        private static string ReadWord(string text, int start, int end)
        {
            var stop = start;
            while (stop < end && ScriptCodeAssist.IsWordChar(text[stop]))
            {
                stop++;
            }

            return text[start..stop];
        }

        private static int LuauLeadingDedent(string text, int first, int last)
        {
            var word = ReadWord(text, first, last);
            if (word is "end" or "else" or "elseif" or "until")
            {
                return 1;
            }

            return text[first] == '}' ? 1 : 0;
        }

        private static int LuauNet(string text, int first, int last, ScriptCodeMask mask)
        {
            var net = 0;
            var index = first;
            while (index < last)
            {
                if (mask.IsCode(index) == false)
                {
                    index++;
                    continue;
                }

                var c = text[index];
                if (ScriptCodeAssist.IsWordChar(c) && (index == 0 || ScriptCodeAssist.IsWordChar(text[index - 1]) == false) && (index == 0 || text[index - 1] != '.'))
                {
                    var word = ReadWord(text, index, last);
                    net += word switch
                    {
                        "function" or "then" or "repeat" => 1,
                        "do" => 1,
                        "end" or "until" => -1,
                        _ => 0,
                    };
                    index += Math.Max(1, word.Length);
                    continue;
                }

                // Tables nest; parentheses do not (`f(function() ... end)` indents once, for the function).
                net += c == '{' ? 1 : c == '}' ? -1 : 0;
                index++;
            }

            // "while x do" / "for ... do" count one block; "elseif x then" re-opens the block "if" opened.
            var firstWord = ReadWord(text, first, last);
            if (firstWord is "elseif")
            {
                net--;
            }

            return net;
        }
    }
}
