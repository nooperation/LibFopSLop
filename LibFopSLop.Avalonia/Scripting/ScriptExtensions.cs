namespace LibFopSLop.Avalonia.Scripting
{
    /// <summary>
    /// What the preprocessor adds to LSL itself: switch, lists indexed with brackets, and leaving out unused code. Each pass
    /// takes the pieces of a script and gives back others that keep their places in the source.
    /// </summary>
    internal sealed class ScriptExtensions(Action<string, ScriptToken, bool> report)
    {
        private const string ListSetName = "lazy_list_set";

        // The name other preprocessors use, so a script's own version of it is taken instead
        private const string ListSetFunction = """
            list lazy_list_set(list items, integer index, list value)
            {
                while (llGetListLength(items) < index)
                {
                    items += 0;
                }

                return llListReplaceList(items, value, index, index);
            }

            """;

        private static readonly Dictionary<string, string> s_readers = new(StringComparer.Ordinal)
        {
            ["integer"] = "llList2Integer",
            ["float"] = "llList2Float",
            ["string"] = "llList2String",
            ["key"] = "llList2Key",
            ["vector"] = "llList2Vector",
            ["rotation"] = "llList2Rot",
            ["quaternion"] = "llList2Rot",
            ["list"] = "llList2List",
        };

        private readonly Action<string, ScriptToken, bool> _report = report;
        private int _labels;
        private bool _setsLists;

        /// <summary>A pass found something to replace.</summary>
        public bool Changed { get; private set; }

        private static ScriptToken Made(string text, ScriptToken at, string lead = "", bool startsLine = false) =>
            new(char.IsLetter(text[0]) || text[0] == '_' ? ScriptTokenKind.Word : ScriptTokenKind.Symbol, text, at.File, at.Line, at.Column) { Lead = lead, StartsLine = startsLine, Placed = false };

        // ---- Lists --------------------------------------------------------------------------------------------------

        /// <summary>"(type)name[index]" reads and "name[index] = value" writes one entry of a list.</summary>
        public List<ScriptToken> ReplaceLazyLists(List<ScriptToken> tokens)
        {
            var result = LazyLists(tokens);
            if (_setsLists && result.Where((token, index) => token.Is(ListSetName) && index > 0 && result[index - 1].Is("list")).Any() == false)
            {
                var function = ScriptTokens.Split(ListSetFunction, -1);
                if (result.Count > 0)
                {
                    result[0] = result[0] with { StartsLine = true };
                }

                result.InsertRange(0, function);
            }

            return result;
        }

        private List<ScriptToken> LazyLists(List<ScriptToken> tokens)
        {
            if (tokens.Exists(static token => token.Is("[")) == false)
            {
                return tokens;
            }

            var result = new List<ScriptToken>(tokens.Count);
            for (var index = 0; index < tokens.Count;)
            {
                if (ReadsEntry(tokens, index, out var name, out var close, out var end))
                {
                    var type = tokens[index + 1].Text;
                    var entry = LazyLists(tokens.GetRange(name + 2, close - name - 2));
                    result.Add(Made(s_readers[type], tokens[index]).LaidOutAs(tokens[index]));
                    result.Add(Made("(", tokens[index]));
                    result.Add(tokens[name] with { Lead = string.Empty, StartsLine = false });
                    result.Add(Made(",", tokens[name + 1]));
                    result.AddRange(entry);
                    if (type == "list" && HasOuterComma(entry) == false)
                    {
                        // A list of one entry
                        result.Add(Made(",", tokens[name + 1]));
                        result.AddRange(entry);
                    }

                    result.Add(Made(")", tokens[close]));
                    Changed = true;
                    index = end + 1;
                    continue;
                }

                if (index + 1 < tokens.Count && tokens[index].IsWord && tokens[index + 1].Is("[") && tokens[index].Text is not ("return" or "do" or "else")
                    && ScriptTokens.Closing(tokens, index + 1) is > 0 and var closing)
                {
                    if (closing + 1 < tokens.Count && tokens[closing + 1].Is("="))
                    {
                        var stop = EndOfValue(tokens, closing + 2);
                        var list = tokens[index];
                        result.Add(list);
                        result.Add(Made("=", tokens[closing + 1], " "));
                        result.Add(Made(ListSetName, list, " "));
                        result.Add(Made("(", list));
                        result.Add(list with { Lead = string.Empty, StartsLine = false });
                        result.Add(Made(",", tokens[index + 1]));
                        result.AddRange(LazyLists(tokens.GetRange(index + 2, closing - index - 2)));
                        result.Add(Made(",", tokens[closing], string.Empty));
                        result.Add(Made("[", tokens[closing], " "));
                        var value = LazyLists(tokens.GetRange(closing + 2, stop - closing - 2));
                        result.AddRange(value.Select((token, at) => at == 0 ? token with { Lead = string.Empty, StartsLine = false } : token));
                        result.Add(Made("]", tokens[closing]));
                        result.Add(Made(")", tokens[closing]));
                        _setsLists = true;
                        Changed = true;
                        index = stop;
                        continue;
                    }

                    if (Changed)
                    {
                        _report($"Say what to read from the list, as in (integer){tokens[index].Text}[0].", tokens[index], true);
                    }
                }

                result.Add(tokens[index]);
                index++;
            }

            return result;
        }

        /// <summary>"(type)name[...]" or "(type)(name[...])" at <paramref name="start"/>.</summary>
        private static bool ReadsEntry(List<ScriptToken> tokens, int start, out int name, out int close, out int end)
        {
            name = close = end = 0;
            if (start + 5 >= tokens.Count || tokens[start].Is("(") == false || tokens[start + 1].IsWord == false || s_readers.ContainsKey(tokens[start + 1].Text) == false || tokens[start + 2].Is(")") == false)
            {
                return false;
            }

            var bracket = tokens[start + 3].Is("(");
            name = start + (bracket ? 4 : 3);
            if (name + 2 >= tokens.Count || tokens[name].IsWord == false || tokens[name + 1].Is("[") == false)
            {
                return false;
            }

            close = ScriptTokens.Closing(tokens, name + 1);
            end = bracket ? close + 1 : close;
            return close > name + 2 && (bracket == false || (end < tokens.Count && tokens[end].Is(")")));
        }

        private static bool HasOuterComma(List<ScriptToken> tokens)
        {
            for (var index = 0; index < tokens.Count; index++)
            {
                if (tokens[index].Is(","))
                {
                    return true;
                }

                if (tokens[index].Kind == ScriptTokenKind.Symbol && tokens[index].Text is "(" or "[" && ScriptTokens.Closing(tokens, index) is > 0 and var close)
                {
                    index = close;
                }
            }

            return false;
        }

        private static int EndOfValue(List<ScriptToken> tokens, int start)
        {
            for (var index = start; index < tokens.Count; index++)
            {
                if (tokens[index].Kind != ScriptTokenKind.Symbol)
                {
                    continue;
                }

                if (tokens[index].Text is ";" or ")" or "," or "}")
                {
                    return index;
                }

                if (tokens[index].Text is "(" or "[" && ScriptTokens.Closing(tokens, index) is > 0 and var close)
                {
                    index = close;
                }
            }

            return tokens.Count;
        }

        // ---- switch -------------------------------------------------------------------------------------------------

        /// <summary>"switch (value) { case 1: ... break; default: ... }" as jumps. "case 1 { ... }" without a colon works too.</summary>
        public List<ScriptToken> ReplaceSwitches(List<ScriptToken> tokens)
        {
            // A script may have a function of its own with this name
            var depth = 0;
            for (var index = 0; index + 1 < tokens.Count; index++)
            {
                depth += tokens[index].Is("{") ? 1 : tokens[index].Is("}") ? -1 : 0;
                if (depth == 0 && tokens[index].Is("switch"))
                {
                    return tokens;
                }
            }

            return Switches(tokens);
        }

        private List<ScriptToken> Switches(List<ScriptToken> tokens)
        {
            var result = new List<ScriptToken>(tokens.Count);
            for (var index = 0; index < tokens.Count; index++)
            {
                if (index + 1 >= tokens.Count || tokens[index].Is("switch") == false || tokens[index + 1].Is("(") == false)
                {
                    result.Add(tokens[index]);
                    continue;
                }

                var close = ScriptTokens.Closing(tokens, index + 1);
                var end = close > 0 && close + 1 < tokens.Count && tokens[close + 1].Is("{") ? ScriptTokens.Closing(tokens, close + 1) : -1;
                if (end < 0)
                {
                    _report("switch needs a value in round brackets and then a block in curly brackets.", tokens[index], true);
                    result.Add(tokens[index]);
                    continue;
                }

                Changed = true;
                Switch(result, tokens[index], tokens.GetRange(index + 1, close - index), Switches(tokens.GetRange(close + 2, end - close - 2)), tokens[end]);
                index = end;
            }

            return result;
        }

        private void Switch(List<ScriptToken> result, ScriptToken start, List<ScriptToken> value, List<ScriptToken> body, ScriptToken end)
        {
            var number = ++_labels;
            var leave = $"_switch{number}_end";
            var other = $"_switch{number}_default";
            var indent = start.StartsLine ? start.Lead + "    " : "    ";
            var labelled = new List<ScriptToken>(body.Count);
            var cases = new List<(List<ScriptToken> Value, string Label, ScriptToken At)>();
            var hasDefault = false;
            var leaves = false;
            var depth = 0;
            for (var index = 0; index < body.Count; index++)
            {
                var token = body[index];
                depth += token.Kind != ScriptTokenKind.Symbol ? 0 : token.Text is "{" ? 1 : token.Text is "}" ? -1 : 0;
                var next = index + 1 < body.Count ? body[index + 1] : default;
                if (token.Is("case") && next.Text is not null)
                {
                    var stop = EndOfCase(body, index + 1);
                    if (stop < 0 || stop == index + 1)
                    {
                        _report("case needs a value and then a colon.", token, true);
                        return;
                    }

                    if (depth > 0)
                    {
                        _report("This case stands inside a block of its own, where the script cannot jump to.", token, true);
                    }

                    var label = $"_switch{number}_case{cases.Count + 1}";
                    cases.Add((body.GetRange(index + 1, stop - index - 1), label, token));
                    AddLabel(labelled, label, token);
                    index = body[stop].Is(":") ? stop : stop - 1;
                }
                else if (token.Is("default") && (next.Is(":") || next.Is("{")))
                {
                    if (hasDefault)
                    {
                        _report("This switch has a second default.", token, true);
                    }

                    hasDefault = true;
                    AddLabel(labelled, other, token);
                    index += next.Is(":") ? 1 : 0;
                }
                else if (token.Is("break") && next.Is(";"))
                {
                    leaves = true;
                    labelled.Add(Made("jump", token).LaidOutAs(token));
                    labelled.Add(Made(leave, token, " "));
                }
                else
                {
                    labelled.Add(token);
                }
            }

            if (cases.Count > 1 && HasEffect(value))
            {
                _report("The value of this switch is worked out once for every case. Put it in a variable first.", start, false);
            }

            result.Add(Made("{", start).LaidOutAs(start));
            foreach (var (wanted, label, at) in cases)
            {
                result.Add(Made("if", at, indent, true));
                result.Add(Made("(", at, " "));
                result.AddRange(value.Select((token, index) => index == 0 ? token with { Lead = string.Empty, StartsLine = false } : token));
                result.Add(Made("==", at, " "));
                result.Add(Made("(", at, " "));
                result.AddRange(wanted.Select((token, index) => index == 0 ? token with { Lead = string.Empty, StartsLine = false } : token));
                result.Add(Made(")", at));
                result.Add(Made(")", at));
                result.Add(Made("jump", at, " "));
                result.Add(Made(label, at, " "));
                result.Add(Made(";", at));
            }

            leaves |= hasDefault == false;
            result.Add(Made("jump", start, indent, true));
            result.Add(Made(hasDefault ? other : leave, start, " "));
            result.Add(Made(";", start));
            result.AddRange(labelled);
            if (leaves)
            {
                result.Add(Made("@", end, indent, true));
                result.Add(Made(leave, end));
                result.Add(Made(";", end));
            }

            result.Add(end);
        }

        private static void AddLabel(List<ScriptToken> tokens, string label, ScriptToken at)
        {
            tokens.Add(Made("@", at).LaidOutAs(at));
            tokens.Add(Made(label, at));
            tokens.Add(Made(";", at));
        }

        private static int EndOfCase(List<ScriptToken> tokens, int start)
        {
            for (var index = start; index < tokens.Count; index++)
            {
                if (tokens[index].Kind != ScriptTokenKind.Symbol)
                {
                    continue;
                }

                if (tokens[index].Text is ":" or "{")
                {
                    return index;
                }

                if (tokens[index].Text is ";" or "}")
                {
                    return -1;
                }

                if (tokens[index].Text is "(" or "[" && ScriptTokens.Closing(tokens, index) is > 0 and var close)
                {
                    index = close;
                }
            }

            return -1;
        }

        /// <summary>Whether working out a value more than once may do something more than once: a call or an assignment.</summary>
        private static bool HasEffect(List<ScriptToken> value)
        {
            for (var index = 0; index < value.Count; index++)
            {
                if (value[index].Kind == ScriptTokenKind.Symbol && value[index].Text is "++" or "--" or "=" or "+=" or "-=" or "*=" or "/=" or "%=")
                {
                    return true;
                }

                // Reading from a list or asking for a length is only slower, not different
                if (value[index].IsWord && index + 1 < value.Count && value[index + 1].Is("(")
                    && value[index].Text.StartsWith("llList2", StringComparison.Ordinal) == false && value[index].Text.StartsWith("llGet", StringComparison.Ordinal) == false)
                {
                    return true;
                }
            }

            return false;
        }

        // ---- Unused code --------------------------------------------------------------------------------------------

        private sealed record Declaration(string Name, int Start, int End, bool IsFunction);

        /// <summary>Leaves out functions and global variables that no state reaches. A script it cannot follow stays as it is.</summary>
        public List<ScriptToken> RemoveUnused(List<ScriptToken> tokens)
        {
            var declarations = new List<Declaration>();
            var index = 0;
            while (index < tokens.Count && tokens[index].Is("default") == false && tokens[index].Is("state") == false)
            {
                var start = index;
                if (tokens[index].IsWord && s_readers.ContainsKey(tokens[index].Text))
                {
                    index++;
                }

                if (index + 1 >= tokens.Count || tokens[index].IsWord == false)
                {
                    return tokens;
                }

                var name = tokens[index++].Text;
                var isFunction = tokens[index].Is("(");
                if (isFunction)
                {
                    index = ScriptTokens.Closing(tokens, index) + 1;
                    if (index <= 0 || index >= tokens.Count || tokens[index].Is("{") == false)
                    {
                        return tokens;
                    }

                    index = ScriptTokens.Closing(tokens, index);
                }
                else
                {
                    index = tokens.FindIndex(index, static token => token.Is(";"));
                }

                if (index < 0)
                {
                    return tokens;
                }

                declarations.Add(new Declaration(name, start, ++index, isFunction));
            }

            if (index >= tokens.Count || declarations.Count == 0)
            {
                return tokens;
            }

            var byName = declarations.ToLookup(static declaration => declaration.Name, StringComparer.Ordinal);
            var used = new HashSet<string>(StringComparer.Ordinal);
            var waiting = new Queue<(int Start, int End)>([(index, tokens.Count)]);
            while (waiting.TryDequeue(out var range))
            {
                for (var at = range.Start; at < range.End; at++)
                {
                    if (tokens[at].IsWord && byName.Contains(tokens[at].Text) && used.Add(tokens[at].Text))
                    {
                        foreach (var declaration in byName[tokens[at].Text])
                        {
                            waiting.Enqueue((declaration.Start, declaration.End));
                        }
                    }
                }
            }

            var unused = declarations.Where(declaration => used.Contains(declaration.Name) == false).ToArray();
            if (unused.Length == 0)
            {
                return tokens;
            }

            var result = new List<ScriptToken>(tokens.Count);
            var from = 0;
            foreach (var declaration in unused)
            {
                result.AddRange(tokens.GetRange(from, declaration.Start - from));
                from = declaration.End;
            }

            result.AddRange(tokens.GetRange(from, tokens.Count - from));
            LeftOut = unused.Select(static declaration => declaration.Name + (declaration.IsFunction ? "()" : string.Empty)).ToArray();
            return result;
        }

        /// <summary>The names <see cref="RemoveUnused"/> left out.</summary>
        public IReadOnlyList<string> LeftOut { get; private set; } = [];
    }
}
