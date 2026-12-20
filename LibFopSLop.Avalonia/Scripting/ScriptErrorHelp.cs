namespace LibFopSLop.Avalonia.Scripting
{
    /// <summary>A one-click repair for a compiler message: what it does, in words, and the edit.</summary>
    public sealed record ScriptQuickFix(string Label, ScriptTextEdit Edit);

    /// <summary>
    /// Plain-language help for the compiler's terse messages ("Syntax error", "Name not defined within scope") and the
    /// common repairs a beginner needs: a misspelt or wrongly-capitalised name, and a missing ';'. Beyond upstream: the
    /// official editor lists the raw message only (LLScriptEdCore::onErrorList, llpreviewscript.cpp:1264-1285).
    /// </summary>
    public static class ScriptErrorHelp
    {
        // The LSL compiler's messages (matched by contained text, case-insensitive) and what they mean.
        private static readonly (string Match, string Help)[] s_explanations =
        [
            ("Syntax error", "The compiler could not read the code here. Usually a ';' is missing at the end of the line before, a bracket or quote is not closed, or a word is misspelt. The real mistake is often just before the marked spot."),
            ("Name not defined", "This name is not a known function, variable or constant here. Check the spelling: names are case-sensitive (llSay, not llsay). Variables must be declared before use, and a variable declared inside { } only exists inside those braces."),
            ("previously declared", "Something with this name already exists here. Choose another name, or remove the second declaration."),
            ("Function call mismatches", "This call has the wrong number or types of arguments. Type '(' after the function name, or hover over it, to see what it expects."),
            ("Return statement type", "The value returned does not match the type the function declares. Return a value of that type, or change the function's type."),
            ("Not all code paths return", "The function declares a return type, but it can reach its end without 'return'. Add a return statement at the end."),
            ("Type mismatch", "A value of the wrong type is used here, for example a string where a number is needed. Convert it with a cast such as (string)count or (integer)text."),
            ("initializer", "A global variable can only start with a plain value (a number, string, vector or list of those), not a function call. Set it in state_entry instead."),
            ("vector or quaternion method", ".x, .y, .z and .s only work on vectors and rotations."),
            ("Lists can't be included in lists", "A list cannot contain another list. Join lists with + instead."),
            ("requires a new scope", "A variable cannot be declared directly under if, else, for or while. Put the statement in braces: if (x) { integer y = 1; }"),
            ("state change", "Changing state inside a function is not allowed (only inside an event handler)."),
            ("memory", "The script is too large. Split it into two scripts that talk with llMessageLinked, or shorten long lists and strings."),
            ("CIL", "The server could not finish compiling. Save again; if it keeps failing, try the other compile target."),
        ];

        /// <summary>
        /// build_script_help_url (llpreviewscript.cpp:111-126, LSLHelpURL in settings.xml): the wiki page of an LSL word
        /// (or an SLua "ll." function's LSL page), the Luau library page for library namespaces, else the portal.
        /// </summary>
        public static string HelpUrl(string word, bool luau)
        {
            if (luau == false || word.StartsWith("ll.", StringComparison.Ordinal))
            {
                var page = luau ? word.Remove(2, 1) : word;
                return "https://wiki.secondlife.com/wiki/" + Uri.EscapeDataString(page.Length == 0 ? "LSL_Portal" : page);
            }

            string[] library = ["bit32.", "buffer.", "coroutine.", "debug.", "math.", "os.", "string.", "table.", "utf8."];
            return library.Any(prefix => word.StartsWith(prefix, StringComparison.Ordinal))
                ? "https://luau.org/library"
                : "https://wiki.secondlife.com/wiki/Lua_Alpha";
        }

        /// <summary>What a compiler message means, in plain words; null when the message is not one we know.</summary>
        public static string? Explain(string message)
        {
            foreach (var (match, help) in s_explanations)
            {
                if (message.Contains(match, StringComparison.OrdinalIgnoreCase))
                {
                    return help;
                }
            }

            return null;
        }

        /// <summary>
        /// A repair for the compiler message at <paramref name="offset"/> (where it points now), or null. Unknown names get
        /// the closest known name (keywords, the script's own functions and variables); a syntax error right after a line
        /// that ends without ';' gets the ';'.
        /// </summary>
        public static ScriptQuickFix? SuggestFix(string text, int offset, string message, ScriptCodeMask mask, ScriptKeywords? keywords, ScriptDocumentSymbols? symbols)
        {
            offset = Math.Clamp(offset, 0, text.Length);
            if (message.Contains("Name not defined", StringComparison.OrdinalIgnoreCase))
            {
                return SuggestName(text, offset, mask, keywords, symbols);
            }

            if (message.Contains("Syntax error", StringComparison.OrdinalIgnoreCase))
            {
                return SuggestSemicolon(text, offset, mask, keywords);
            }

            return null;
        }

        private static ScriptQuickFix? SuggestName(string text, int offset, ScriptCodeMask mask, ScriptKeywords? keywords, ScriptDocumentSymbols? symbols)
        {
            // The compiler points at the name or just after it; take the nearest unknown word on that line.
            var lineStart = ScriptCodeAssist.LineStart(text, offset);
            var lineEnd = ScriptCodeAssist.LineEnd(text, offset);
            (int Start, int End)? best = null;
            var bestDistance = int.MaxValue;
            for (var index = lineStart; index < lineEnd;)
            {
                if (ScriptCodeAssist.IsWordChar(text[index]) == false || mask.IsCode(index) == false)
                {
                    index++;
                    continue;
                }

                var end = index;
                while (end < lineEnd && ScriptCodeAssist.IsWordChar(text[end]))
                {
                    end++;
                }

                var word = text[index..end];
                var known = char.IsDigit(word[0]) || keywords?.Find(word) is not null || symbols?.FindFunction(word) is not null
                    || symbols?.FindVariable(word) is not null || symbols?.States.Contains(word) == true || (index > 0 && text[index - 1] == '.');
                if (known == false)
                {
                    var distance = offset < index ? index - offset : offset > end ? offset - end : 0;
                    if (distance < bestDistance)
                    {
                        best = (index, end);
                        bestDistance = distance;
                    }
                }

                index = end;
            }

            if (best is not var (start, stop))
            {
                return null;
            }

            var unknown = text[start..stop];
            if (ClosestName(unknown, keywords, symbols) is not { } replacement)
            {
                return null;
            }

            return new ScriptQuickFix($"Change '{unknown}' to '{replacement}'",
                new ScriptTextEdit(start, stop, replacement, start + replacement.Length));
        }

        /// <summary>The known name closest to <paramref name="word"/>: same letters in another case first, then small typos.</summary>
        public static string? ClosestName(string word, ScriptKeywords? keywords, ScriptDocumentSymbols? symbols)
        {
            var candidates = new List<string>();
            if (keywords is not null)
            {
                foreach (var keyword in keywords.All)
                {
                    if (keyword.Kind is ScriptKeywordKind.Function or ScriptKeywordKind.Constant or ScriptKeywordKind.Control or ScriptKeywordKind.Type)
                    {
                        candidates.Add(keyword.Name);
                    }
                }
            }

            if (symbols is not null)
            {
                candidates.AddRange(symbols.Functions.Select(function => function.Name));
                candidates.AddRange(symbols.Variables.Select(variable => variable.Name));
            }

            foreach (var candidate in candidates)
            {
                if (string.Equals(candidate, word, StringComparison.OrdinalIgnoreCase) && candidate != word)
                {
                    return candidate;
                }
            }

            // Typos: at most one edit per four letters (and at most 3), the closest wins; ties go to the shorter name.
            var limit = Math.Clamp(word.Length / 4, 1, 3);
            string? best = null;
            var bestDistance = limit + 1;
            var lowered = word.ToLowerInvariant();
            foreach (var candidate in candidates)
            {
                if (Math.Abs(candidate.Length - word.Length) > limit || candidate == word)
                {
                    continue;
                }

                var distance = EditDistance(lowered, candidate.ToLowerInvariant(), bestDistance);
                if (distance < bestDistance || (distance == bestDistance && best is not null && candidate.Length < best.Length))
                {
                    best = candidate;
                    bestDistance = distance;
                }
            }

            return best;
        }

        /// <summary>Optimal-string-alignment distance (swaps of neighbours count once), stopping early past <paramref name="cap"/>.</summary>
        public static int EditDistance(string a, string b, int cap = int.MaxValue)
        {
            var previous2 = new int[b.Length + 1];
            var previous = new int[b.Length + 1];
            var current = new int[b.Length + 1];
            for (var j = 0; j <= b.Length; j++)
            {
                previous[j] = j;
            }

            for (var i = 1; i <= a.Length; i++)
            {
                current[0] = i;
                var rowMinimum = current[0];
                for (var j = 1; j <= b.Length; j++)
                {
                    var cost = a[i - 1] == b[j - 1] ? 0 : 1;
                    var value = Math.Min(Math.Min(previous[j] + 1, current[j - 1] + 1), previous[j - 1] + cost);
                    if (i > 1 && j > 1 && a[i - 1] == b[j - 2] && a[i - 2] == b[j - 1])
                    {
                        value = Math.Min(value, previous2[j - 2] + 1);
                    }

                    current[j] = value;
                    rowMinimum = Math.Min(rowMinimum, value);
                }

                if (rowMinimum > cap)
                {
                    return rowMinimum;
                }

                (previous2, previous, current) = (previous, current, previous2);
            }

            return previous[b.Length];
        }

        private static ScriptQuickFix? SuggestSemicolon(string text, int offset, ScriptCodeMask mask, ScriptKeywords? keywords)
        {
            // The last code character before the reported token.
            var before = offset - 1;
            while (before >= 0 && (char.IsWhiteSpace(text[before]) || mask.IsCode(before) == false))
            {
                before--;
            }

            if (before < 0)
            {
                return null;
            }

            var errorLine = ScriptEditorTextLines.LineOf(text, offset);
            var previousLine = ScriptEditorTextLines.LineOf(text, before);
            var reported = offset < text.Length ? text[offset] : '\0';
            if (previousLine >= errorLine || reported == '{' || ";{},([<=+-*/%|&!:?".Contains(text[before]))
            {
                return null;
            }

            // Not after a header that continues on the next line: if (...), while (...), else, a declaration "f(...)".
            var headerStart = ScriptCodeAssist.LineStart(text, before);
            var header = text[headerStart..(before + 1)].TrimStart();
            var firstWord = new string(header.TakeWhile(ScriptCodeAssist.IsWordChar).ToArray());
            if (firstWord is "if" or "else" or "while" or "for" or "do" or "default" or "state")
            {
                return null;
            }

            if (text[before] == ')' && LooksLikeDeclaration(text, headerStart, header, keywords))
            {
                return null;
            }

            return new ScriptQuickFix($"Add the missing ';' at the end of line {ScriptEditorTextLines.LineOf(text, before)}",
                new ScriptTextEdit(before + 1, before + 1, ";", offset + 1));
        }

        private static readonly HashSet<string> s_types = ["integer", "float", "string", "key", "vector", "rotation", "quaternion", "list"];

        /// <summary>An event or function header ("touch_start(integer n)", "foo()" at the top level), not a call.</summary>
        private static bool LooksLikeDeclaration(string text, int lineStart, string header, ScriptKeywords? keywords)
        {
            var open = header.IndexOf('(');
            if (open <= 0)
            {
                return false;
            }

            var names = header[..open].Split(' ', '\t', StringSplitOptions.RemoveEmptyEntries);
            if (names.Length == 0)
            {
                return false;
            }

            if (names.Length == 2 && s_types.Contains(names[0]))
            {
                return true;
            }

            // User functions start at column 0; event handlers are named by the keyword file.
            if (lineStart < text.Length && ScriptCodeAssist.IsWordChar(text[lineStart]))
            {
                return true;
            }

            if (keywords?.Find(names[^1]) is { Kind: ScriptKeywordKind.Event })
            {
                return true;
            }

            var inside = header[(open + 1)..^1].Trim();
            return inside.Length > 0 && s_types.Contains(inside.Split(' ', ',')[0]);
        }
    }

    /// <summary>Line arithmetic shared with the error help (0-based, like LSL's compiler messages).</summary>
    internal static class ScriptEditorTextLines
    {
        public static int LineOf(string text, int offset) => text.AsSpan(0, Math.Clamp(offset, 0, text.Length)).Count('\n');
    }
}
