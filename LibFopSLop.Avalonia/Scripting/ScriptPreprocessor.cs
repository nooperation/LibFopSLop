using System.Collections.Immutable;
using System.Globalization;
using System.Text;

namespace LibFopSLop.Avalonia.Scripting
{
    /// <summary>A file an #include names, with its text.</summary>
    public sealed record ScriptInclude(string Name, string Text, Guid AssetId);

    /// <summary>What the preprocessor may do, and who runs it.</summary>
    public sealed record ScriptPreprocessorOptions
    {
        public string ScriptName { get; init; } = "script";
        public Guid AgentId { get; init; }
        public string AgentName { get; init; } = string.Empty;
        public DateTimeOffset Now { get; init; } = DateTimeOffset.Now;

        /// <summary>switch / case / break; a script can ask for it with #define USE_SWITCHES.</summary>
        public bool Switches { get; init; } = true;

        /// <summary>(integer)list[index] and list[index] = value; a script can ask for it with #define USE_LAZY_LISTS.</summary>
        public bool LazyLists { get; init; } = true;

        /// <summary>Leaves out functions and global variables nothing uses.</summary>
        public bool RemoveUnused { get; init; } = true;

        /// <summary>Writes the result with as little space as possible.</summary>
        public bool Compact { get; init; }
    }

    /// <summary>Something to tell about a script. The place is 0-based and in the main script: for an included file, its #include.</summary>
    public sealed record ScriptPreprocessorMessage(string Text, int Line, int Column, bool IsError);

    /// <summary>A place in the source of a script: the file (empty for the script itself), and where the script includes it.</summary>
    public readonly record struct ScriptSourcePlace(string File, int Line, int Column, int MainLine, int MainColumn);

    /// <summary>The script as the compiler gets it.</summary>
    public sealed class ScriptPreprocessorResult
    {
        private readonly IReadOnlyList<(int Line, int Column, int Length, ScriptToken Token)> _places;
        private readonly Func<int, int, int, ScriptSourcePlace> _placeOf;

        internal ScriptPreprocessorResult(
            string output,
            bool changed,
            IReadOnlyList<ScriptPreprocessorMessage> messages,
            IReadOnlyList<string> missingIncludes,
            IReadOnlyList<string> files,
            IReadOnlyList<(int Line, int Column, int Length, ScriptToken Token)> places,
            Func<int, int, int, ScriptSourcePlace> placeOf)
        {
            Output = output;
            Changed = changed;
            Messages = messages;
            MissingIncludes = missingIncludes;
            Files = files;
            _places = places;
            _placeOf = placeOf;
        }

        public string Output { get; }

        /// <summary>The script uses the preprocessor. Without it the text can go to the compiler as it is.</summary>
        public bool Changed { get; }

        public IReadOnlyList<ScriptPreprocessorMessage> Messages { get; }

        /// <summary>The same result with more messages before its own.</summary>
        public ScriptPreprocessorResult With(IReadOnlyList<ScriptPreprocessorMessage> more) =>
            new(Output, Changed, [.. more, .. Messages], MissingIncludes, Files, _places, _placeOf) { LeftOut = LeftOut, HasState = HasState };

        public bool HasErrors => Messages.Any(static message => message.IsError);

        /// <summary>Files that were asked for and not given; run again with them.</summary>
        public IReadOnlyList<string> MissingIncludes { get; }

        /// <summary>Functions and variables that nothing uses and that were left out.</summary>
        public IReadOnlyList<string> LeftOut { get; init; } = [];

        /// <summary>There is a default state. A text without one is for others to include and never compiles.</summary>
        public bool HasState { get; init; }

        /// <summary>The files that went in, in the order they were first used.</summary>
        public IReadOnlyList<string> Files { get; }

        /// <summary>Where the text at a place of <see cref="Output"/> came from; null when nothing is written there.</summary>
        public ScriptSourcePlace? PlaceOf(int line, int column)
        {
            var low = 0;
            var high = _places.Count;
            while (low < high)
            {
                var middle = (low + high) / 2;
                if (_places[middle].Line < line || (_places[middle].Line == line && _places[middle].Column <= column))
                {
                    low = middle + 1;
                }
                else
                {
                    high = middle;
                }
            }

            // Text the preprocessor wrote itself has no place: the nearest piece before it counts, else the one after
            var found = low - 1;
            while (found >= 0 && _places[found].Token.File < 0)
            {
                found--;
            }

            if (found < 0)
            {
                found = Math.Max(0, low);
                while (found < _places.Count && _places[found].Token.File < 0)
                {
                    found++;
                }

                if (found >= _places.Count)
                {
                    return null;
                }
            }

            var (atLine, atColumn, length, token) = _places[found];
            var inside = token.Placed && atLine == line ? Math.Clamp(column - atColumn, 0, Math.Max(0, length - 1)) : 0;
            return _placeOf(token.File, token.Line, token.Column + inside);
        }
    }

    /// <summary>
    /// A C-style preprocessor for LSL: #include, #define (with arguments, # and ##), #undef, #if and its relatives, #error,
    /// #warning and #pragma once, plus switch, lists indexed with brackets and leaving out unused code
    /// (<see cref="ScriptExtensions"/>). Scripts written for the preprocessors of other viewers work: the same predefined
    /// names, switches and file format (<see cref="ScriptSourceEnvelope"/>). It never reads files itself.
    /// </summary>
    public sealed class ScriptPreprocessor
    {
        private const int MostTokens = 400_000;
        private const int DeepestInclude = 30;
        private static readonly string[] s_casts = ["integer", "float", "string", "key", "vector", "rotation", "quaternion", "list"];

        private sealed record Macro(string Name, IReadOnlyList<string>? Parameters, bool Variadic, IReadOnlyList<ScriptToken> Body);

        private sealed record SourceFile(string Name, Guid AssetId, int Depth, int MainLine, int MainColumn);

        private sealed class Condition
        {
            public required bool ParentActive { get; init; }
            public required ScriptToken Start { get; init; }
            public bool Active { get; set; }
            public bool Taken { get; set; }
            public bool HadElse { get; set; }
        }

        private sealed class TooLargeException : Exception
        {
        }

        private readonly ScriptPreprocessorOptions _options;
        private readonly IReadOnlyDictionary<string, ScriptInclude?> _includes;
        private readonly Dictionary<string, Macro> _macros = new(StringComparer.Ordinal);
        private readonly List<SourceFile> _files = [];
        private readonly List<ScriptPreprocessorMessage> _messages = [];
        private readonly List<string> _missing = [];
        private readonly HashSet<string> _once = new(StringComparer.Ordinal);
        private readonly List<ScriptToken> _output = [];
        private int _budget = MostTokens;
        private int _counter;
        private IReadOnlyList<string> _leftOut = [];
        private bool _changed;
        private bool _wantsSwitches;
        private bool _wantsLazyLists;

        private ScriptPreprocessor(ScriptPreprocessorOptions options, IReadOnlyDictionary<string, ScriptInclude?> includes)
        {
            _options = options;
            _includes = includes;
        }

        /// <summary>
        /// Runs the preprocessor. <paramref name="includes"/> holds the files known so far by the name they are asked for with;
        /// null marks one that does not exist.
        /// </summary>
        public static ScriptPreprocessorResult Run(string script, ScriptPreprocessorOptions options, IReadOnlyDictionary<string, ScriptInclude?>? includes = null)
        {
            ArgumentNullException.ThrowIfNull(script);
            ArgumentNullException.ThrowIfNull(options);
            return new ScriptPreprocessor(options, includes ?? ImmutableDictionary<string, ScriptInclude?>.Empty).Run(script);
        }

        /// <summary>The marker with which a script asks to be left alone, as other viewers know it.</summary>
        public static bool IsSwitchedOff(string script) => script.Contains("//fspreprocessor off", StringComparison.Ordinal);

        private ScriptPreprocessorResult Run(string script)
        {
            if (IsSwitchedOff(script))
            {
                return new ScriptPreprocessorResult(script, false, [], [], [], [], (_, line, column) => new ScriptSourcePlace(string.Empty, line, column, line, column));
            }

            foreach (var type in s_casts)
            {
                // list(...) is ((list)(...)), as in the other preprocessors
                _macros[type] = new Macro(type, ["__VA_ARGS__"], true, ScriptTokens.Split($"(({type})(__VA_ARGS__))", -1));
            }

            List<ScriptToken> tokens = [];
            try
            {
                _files.Add(new SourceFile(string.Empty, Guid.Empty, 0, 0, 0));
                ProcessFile(script, 0);
                tokens = _output;
                if (_missing.Count == 0 && _messages.Exists(static message => message.IsError) == false)
                {
                    tokens = Extend(tokens);
                }
            }
            catch (TooLargeException)
            {
                _messages.Add(new ScriptPreprocessorMessage("The script grows far too large. Does a macro or an #include repeat itself?", 0, 0, true));
                _changed = true;
                tokens = [];
            }

            var places = new List<(int Line, int Column, int Length, ScriptToken Token)>(tokens.Count);
            var text = Write(tokens, _options.Compact, places);
            return new ScriptPreprocessorResult(text, _changed, _messages, _missing, _files.Skip(1).Select(static file => file.Name).Distinct(StringComparer.Ordinal).ToArray(), places, PlaceOf)
            {
                LeftOut = _leftOut,
                HasState = tokens.Exists(static token => token.Is("default")),
            };
        }

        private List<ScriptToken> Extend(List<ScriptToken> tokens)
        {
            var extensions = new ScriptExtensions((text, token, isError) => Report(text, token, isError));
            if (_options.LazyLists || _wantsLazyLists)
            {
                tokens = extensions.ReplaceLazyLists(tokens);
            }

            if (_options.Switches || _wantsSwitches)
            {
                tokens = extensions.ReplaceSwitches(tokens);
            }

            _changed |= extensions.Changed;
            // An ordinary script stays as it was written
            if (_changed && _options.RemoveUnused)
            {
                tokens = extensions.RemoveUnused(tokens);
                _leftOut = extensions.LeftOut;
            }

            return tokens;
        }

        private ScriptSourcePlace PlaceOf(int file, int line, int column)
        {
            var source = _files[file];
            return file == 0
                ? new ScriptSourcePlace(string.Empty, line, column, line, column)
                : new ScriptSourcePlace(source.Name, line, column, source.MainLine, source.MainColumn);
        }

        private void Report(string text, ScriptToken token, bool isError = true) => Report(text, token.File, token.Line, token.Column, isError);

        private void Report(string text, int file, int line, int column, bool isError = true)
        {
            var place = PlaceOf(Math.Max(0, file), line, column);
            var message = new ScriptPreprocessorMessage(place.File.Length == 0 ? text : $"In \"{place.File}\", line {place.Line}: {text}", place.MainLine, place.MainColumn, isError);
            if (_messages.Count < 100 && _messages.Contains(message) == false)
            {
                _messages.Add(message);
            }
        }

        // ---- Lines and directives ----------------------------------------------------------------------------------

        private void ProcessFile(string text, int file)
        {
            var tokens = ScriptTokens.Split(text, file, (message, line, column) => Report(message, file, line, column));
            Spend(tokens.Count);
            var conditions = new Stack<Condition>();
            var pending = new List<ScriptToken>();

            void Flush()
            {
                _output.AddRange(Expand(pending));
                pending.Clear();
            }

            for (var index = 0; index < tokens.Count;)
            {
                var active = conditions.Count == 0 || conditions.Peek().Active;
                if (tokens[index].StartsLine == false || tokens[index].Is("#") == false)
                {
                    if (active)
                    {
                        pending.Add(tokens[index]);
                    }

                    index++;
                    continue;
                }

                var end = index + 1;
                while (end < tokens.Count && tokens[end].StartsLine == false)
                {
                    end++;
                }

                _changed = true;
                Flush();
                Directive(tokens[index], tokens.GetRange(index + 1, end - index - 1), file, active, conditions);
                index = end;
            }

            Flush();
            foreach (var condition in conditions)
            {
                Report("This condition has no #endif.", condition.Start);
            }
        }

        private void Directive(ScriptToken hash, List<ScriptToken> rest, int file, bool active, Stack<Condition> conditions)
        {
            if (rest.Count == 0)
            {
                return;
            }

            var name = rest[0];
            var arguments = rest.GetRange(1, rest.Count - 1);
            switch (name.Text)
            {
                case "if" or "ifdef" or "ifndef":
                    var holds = active && (name.Text == "if" ? Evaluate(name, arguments) : IsDefined(name, arguments) == (name.Text == "ifdef"));
                    conditions.Push(new Condition { ParentActive = active, Start = hash, Active = holds, Taken = holds });
                    return;
                case "elif" or "else" or "endif":
                    if (conditions.TryPeek(out var condition) == false)
                    {
                        Report($"#{name.Text} without an #if before it.", hash);
                    }
                    else if (name.Text == "endif")
                    {
                        conditions.Pop();
                    }
                    else if (condition.HadElse)
                    {
                        Report($"#{name.Text} after #else.", hash);
                    }
                    else
                    {
                        condition.HadElse = name.Text == "else";
                        condition.Active = condition.ParentActive && condition.Taken == false && (condition.HadElse || Evaluate(name, arguments));
                        condition.Taken |= condition.Active;
                    }

                    return;
            }

            if (active == false)
            {
                return;
            }

            switch (name.Text)
            {
                case "define":
                    Define(name, arguments);
                    break;
                case "undef":
                    if (arguments.Count == 0 || arguments[0].IsWord == false)
                    {
                        Report("#undef needs a name.", name);
                    }
                    else
                    {
                        _macros.Remove(arguments[0].Text);
                    }

                    break;
                case "include":
                    Include(name, arguments, file);
                    break;
                case "error" or "warning":
                    Report(arguments.Count == 0 ? $"#{name.Text}" : WriteLine(arguments).Trim('"'), hash, name.Text == "error");
                    break;
                case "pragma":
                    if (arguments.Count == 1 && arguments[0].Is("once"))
                    {
                        _once.Add(_files[file].Name);
                    }

                    break;
                case "line":
                    break;
                default:
                    Report($"#{name.Text} is not something the preprocessor knows.", hash);
                    break;
            }
        }

        private void Define(ScriptToken directive, List<ScriptToken> arguments)
        {
            if (arguments.Count == 0 || arguments[0].IsWord == false)
            {
                Report("#define needs a name.", directive);
                return;
            }

            var name = arguments[0].Text;
            if (name == "defined")
            {
                Report("The name \"defined\" cannot be used.", arguments[0]);
                return;
            }

            List<string>? parameters = null;
            var variadic = false;
            var body = 1;
            if (arguments.Count > 1 && arguments[1].Is("(") && arguments[1].Lead.Length == 0)
            {
                parameters = [];
                for (body = 2; body < arguments.Count && arguments[body].Is(")") == false; body++)
                {
                    if (arguments[body].IsWord && variadic == false)
                    {
                        parameters.Add(arguments[body].Text);
                    }
                    else if (arguments[body].Is("..."))
                    {
                        // "args..." names the rest itself
                        variadic = true;
                        if (arguments[body - 1].IsWord == false)
                        {
                            parameters.Add("__VA_ARGS__");
                        }
                    }
                    else if (arguments[body].Is(",") == false)
                    {
                        Report($"The arguments of {name} are not a list of names.", arguments[body]);
                        return;
                    }
                }

                if (body >= arguments.Count)
                {
                    Report($"The arguments of {name} have no closing bracket.", arguments[0]);
                    return;
                }

                body++;
            }

            var tokens = arguments.GetRange(body, arguments.Count - body);
            if (_macros.TryGetValue(name, out var before) && s_casts.Contains(name) == false && WriteLine(before.Body) != WriteLine(tokens))
            {
                Report($"{name} was defined before with something else.", arguments[0], isError: false);
            }

            _macros[name] = new Macro(name, parameters, variadic, tokens);
            _wantsSwitches |= name == "USE_SWITCHES";
            _wantsLazyLists |= name == "USE_LAZY_LISTS";
        }

        private void Include(ScriptToken directive, List<ScriptToken> arguments, int file)
        {
            if (arguments.Count > 0 && arguments[0].Kind != ScriptTokenKind.Text && arguments[0].Is("<") == false)
            {
                arguments = Expand(arguments);
            }

            var name = arguments switch
            {
                [{ Kind: ScriptTokenKind.Text } text] => Unquote(text.Text),
                [var open, .., var close] when open.Is("<") && close.Is(">") => WriteLine(arguments.GetRange(1, arguments.Count - 2)).Trim(),
                _ => string.Empty,
            };
            if (name.Length == 0)
            {
                Report("#include needs a name in quotation marks.", directive);
                return;
            }

            if (_once.Contains(name))
            {
                return;
            }

            if (_includes.TryGetValue(name, out var include) == false)
            {
                if (_missing.Contains(name) == false)
                {
                    _missing.Add(name);
                }

                return;
            }

            if (include is null)
            {
                Report($"\"{name}\" was not found: there is no script or notecard with this name in your inventory, nor a file in the folder for includes.", directive);
                return;
            }

            var from = _files[file];
            if (from.Depth >= DeepestInclude)
            {
                Report($"\"{name}\" includes itself.", directive);
                return;
            }

            _files.Add(new SourceFile(name, include.AssetId, from.Depth + 1, file == 0 ? directive.Line : from.MainLine, file == 0 ? 0 : from.MainColumn));
            ProcessFile(ScriptSourceEnvelope.Unwrap(include.Text).Source, _files.Count - 1);
        }

        // ---- Macros -------------------------------------------------------------------------------------------------

        private void Spend(int tokens)
        {
            _budget -= tokens;
            if (_budget < 0)
            {
                throw new TooLargeException();
            }
        }

        /// <summary>Replaces the macros in a run of text (Prosser's algorithm, as the C standard describes it).</summary>
        private List<ScriptToken> Expand(IReadOnlyList<ScriptToken> input)
        {
            var output = new List<ScriptToken>(input.Count);
            var stack = new Stack<ScriptToken>(input.Reverse());
            while (stack.TryPop(out var token))
            {
                if (token.IsWord == false || token.Hidden.Contains(token.Text))
                {
                    output.Add(token);
                    continue;
                }

                if (Predefined(token) is { } known)
                {
                    _changed = true;
                    foreach (var piece in Enumerable.Reverse(known))
                    {
                        stack.Push(piece);
                    }

                    continue;
                }

                if (_macros.TryGetValue(token.Text, out var macro) == false)
                {
                    output.Add(token);
                    continue;
                }

                List<ScriptToken> result;
                if (macro.Parameters is null)
                {
                    result = Substitute(macro, [], token, token.Hidden.Add(macro.Name));
                }
                else
                {
                    if (stack.TryPeek(out var next) == false || next.Is("(") == false)
                    {
                        output.Add(token);
                        continue;
                    }

                    if (TakeArguments(stack, macro, out var arguments, out var close) == false)
                    {
                        Report($"The call of {macro.Name} has no closing bracket.", token);
                        return output;
                    }

                    if (FitArguments(macro, arguments) == false)
                    {
                        Report($"{macro.Name} takes {macro.Parameters.Count - (macro.Variadic ? 1 : 0)}{(macro.Variadic ? " or more" : string.Empty)} arguments, and this call has {arguments.Count}.", token);
                        output.Add(token);
                        continue;
                    }

                    result = Substitute(macro, arguments, token, token.Hidden.Intersect(close.Hidden).Add(macro.Name));
                }

                _changed = true;
                Spend(result.Count + 1);
                for (var index = result.Count - 1; index >= 0; index--)
                {
                    stack.Push(index == 0 ? result[0].LaidOutAs(token) : result[index]);
                }
            }

            return output;
        }

        /// <summary>Takes "( ... )" off the stack. Brackets of lists count, so a list with commas is one argument.</summary>
        private static bool TakeArguments(Stack<ScriptToken> stack, Macro macro, out List<List<ScriptToken>> arguments, out ScriptToken close)
        {
            arguments = [[]];
            close = stack.Pop();
            var depth = 0;
            while (stack.TryPop(out var token))
            {
                if (token.Kind == ScriptTokenKind.Symbol)
                {
                    if (token.Text is "(" or "[")
                    {
                        depth++;
                    }
                    else if (token.Text == ")" && depth == 0)
                    {
                        close = token;
                        return true;
                    }
                    else if (token.Text is ")" or "]")
                    {
                        depth = Math.Max(0, depth - 1);
                    }
                    else if (token.Text == "," && depth == 0 && (macro.Variadic == false || arguments.Count < macro.Parameters!.Count))
                    {
                        arguments.Add([]);
                        continue;
                    }
                }

                // The result of a macro is one line
                arguments[^1].Add(token.StartsLine ? token with { StartsLine = false, Lead = " " } : token);
            }

            return false;
        }

        private static bool FitArguments(Macro macro, List<List<ScriptToken>> arguments)
        {
            var count = macro.Parameters!.Count;
            if (count == 0 && arguments is [{ Count: 0 }])
            {
                arguments.Clear();
            }

            if (macro.Variadic && arguments.Count == count - 1)
            {
                arguments.Add([]);
            }

            return arguments.Count == count;
        }

        private List<ScriptToken> Substitute(Macro macro, List<List<ScriptToken>> arguments, ScriptToken call, ImmutableHashSet<string> hidden)
        {
            var result = new List<ScriptToken>();
            var expanded = new List<ScriptToken>?[arguments.Count];
            var body = macro.Body;
            int Parameter(ScriptToken token) => token.IsWord && macro.Parameters is { } names ? IndexOf(names, token.Text) : -1;
            ScriptToken AtCall(ScriptToken token) => token with { File = call.File, Line = call.Line, Column = call.Column, Placed = false };

            // Joins the next pieces to the last one written; an empty side leaves the other as it is
            void Join(List<ScriptToken> right, bool leftIsEmpty)
            {
                if (leftIsEmpty || result.Count == 0 || right.Count == 0)
                {
                    result.AddRange(right);
                    return;
                }

                var left = result[^1];
                result.RemoveAt(result.Count - 1);
                foreach (var piece in ScriptTokens.Split(left.Text + right[0].Text, call.File))
                {
                    result.Add(AtCall(piece) with { Lead = piece.Column == 0 ? left.Lead : string.Empty, StartsLine = false });
                }

                result.AddRange(right.Skip(1));
            }

            var lastWasEmpty = false;
            for (var index = 0; index < body.Count; index++)
            {
                var token = body[index];
                if (token.Is("#") && index + 1 < body.Count && Parameter(body[index + 1]) is >= 0 and var quoted)
                {
                    result.Add(AtCall(token with { Kind = ScriptTokenKind.Text, Text = Quote(WriteLine(arguments[quoted]).Trim()) }));
                    lastWasEmpty = false;
                    index++;
                    continue;
                }

                if (token.Is("##") && index > 0 && index + 1 < body.Count)
                {
                    var next = body[index + 1];
                    var parameter = Parameter(next);
                    if (parameter >= 0 && macro.Variadic && parameter == macro.Parameters!.Count - 1 && body[index - 1].Is(","))
                    {
                        // ", ## __VA_ARGS__": without arguments the comma goes too
                        if (arguments[parameter].Count == 0)
                        {
                            result.RemoveAt(result.Count - 1);
                        }
                        else
                        {
                            result.AddRange(expanded[parameter] ??= Expand(arguments[parameter]));
                        }
                    }
                    else if (next.Is("#") && index + 2 < body.Count && Parameter(body[index + 2]) is >= 0 and var joined)
                    {
                        Join([AtCall(next with { Kind = ScriptTokenKind.Text, Text = Quote(WriteLine(arguments[joined]).Trim()) })], lastWasEmpty);
                        index++;
                    }
                    else
                    {
                        var right = parameter >= 0 ? arguments[parameter] : [AtCall(next)];
                        Join(right, lastWasEmpty);
                        lastWasEmpty = lastWasEmpty && right.Count == 0;
                        index++;
                        continue;
                    }

                    lastWasEmpty = false;
                    index++;
                    continue;
                }

                if (Parameter(token) is >= 0 and var used)
                {
                    var joins = index + 1 < body.Count && body[index + 1].Is("##");
                    var pieces = joins ? arguments[used] : expanded[used] ??= Expand(arguments[used]);
                    lastWasEmpty = pieces.Count == 0;
                    for (var piece = 0; piece < pieces.Count; piece++)
                    {
                        result.Add(piece == 0 ? pieces[0] with { Lead = token.Lead } : pieces[piece]);
                    }

                    continue;
                }

                lastWasEmpty = false;
                result.Add(AtCall(token));
            }

            for (var index = 0; index < result.Count; index++)
            {
                result[index] = result[index] with { Hidden = result[index].Hidden.Union(hidden) };
            }

            return result;
        }

        private static int IndexOf(IReadOnlyList<string> names, string name)
        {
            for (var index = 0; index < names.Count; index++)
            {
                if (string.Equals(names[index], name, StringComparison.Ordinal))
                {
                    return index;
                }
            }

            return -1;
        }

        private bool IsKnownName(string name) => _macros.ContainsKey(name) || s_predefined.Contains(name);

        private static readonly HashSet<string> s_predefined = new(StringComparer.Ordinal)
        {
            "__LINE__", "__FILE__", "__SHORTFILE__", "__AGENTID__", "__AGENTKEY__", "__AGENTIDRAW__", "__AGENTNAME__", "__ASSETID__",
            "__UNIXTIME__", "__DATE__", "__TIME__", "__COUNTER__",
        };

        /// <summary>The names that are always there, for completion and help.</summary>
        public static IReadOnlyCollection<string> PredefinedNames => s_predefined;

        private List<ScriptToken>? Predefined(ScriptToken token)
        {
            if (token.Text.StartsWith("__", StringComparison.Ordinal) == false || s_predefined.Contains(token.Text) == false || _macros.ContainsKey(token.Text))
            {
                return null;
            }

            var file = _files[Math.Max(0, token.File)];
            var text = token.Text switch
            {
                "__LINE__" => token.Line.ToString(CultureInfo.InvariantCulture),
                "__FILE__" or "__SHORTFILE__" => Quote(file.Name.Length == 0 ? _options.ScriptName : file.Name),
                "__AGENTID__" or "__AGENTKEY__" => Quote(_options.AgentId.ToString("D")),
                "__AGENTIDRAW__" => _options.AgentId.ToString("D"),
                "__AGENTNAME__" => Quote(_options.AgentName),
                "__ASSETID__" => Quote(file.AssetId.ToString("D")),
                "__UNIXTIME__" => _options.Now.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture),
                "__DATE__" => Quote(_options.Now.ToString("MMM dd yyyy", CultureInfo.InvariantCulture)),
                "__TIME__" => Quote(_options.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture)),
                _ => (_counter++).ToString(CultureInfo.InvariantCulture),
            };
            var pieces = ScriptTokens.Split(text, token.File);
            for (var index = 0; index < pieces.Count; index++)
            {
                pieces[index] = pieces[index] with { File = token.File, Line = token.Line, Column = token.Column, Placed = false, StartsLine = false, Hidden = token.Hidden };
            }

            pieces[0] = pieces[0].LaidOutAs(token);
            return pieces;
        }

        // ---- Conditions ---------------------------------------------------------------------------------------------

        private bool IsDefined(ScriptToken directive, List<ScriptToken> arguments)
        {
            if (arguments.Count == 0 || arguments[0].IsWord == false)
            {
                Report($"#{directive.Text} needs a name.", directive);
                return false;
            }

            return IsKnownName(arguments[0].Text);
        }

        private bool Evaluate(ScriptToken directive, List<ScriptToken> arguments)
        {
            // "defined" looks at the names before they are replaced
            var ready = new List<ScriptToken>();
            for (var index = 0; index < arguments.Count; index++)
            {
                if (arguments[index].Is("defined") == false)
                {
                    ready.Add(arguments[index]);
                    continue;
                }

                var bracket = index + 1 < arguments.Count && arguments[index + 1].Is("(");
                var name = index + (bracket ? 2 : 1);
                if (name >= arguments.Count || arguments[name].IsWord == false || (bracket && (name + 1 >= arguments.Count || arguments[name + 1].Is(")") == false)))
                {
                    Report("\"defined\" needs a name.", arguments[index]);
                    return false;
                }

                ready.Add(arguments[index] with { Kind = ScriptTokenKind.Number, Text = IsKnownName(arguments[name].Text) ? "1" : "0" });
                index = bracket ? name + 1 : name;
            }

            try
            {
                return ScriptCondition.Evaluate(Expand(ready)) != 0;
            }
            catch (FormatException exception)
            {
                Report($"This condition cannot be worked out: {exception.Message}", directive);
                return false;
            }
        }

        // ---- Text ---------------------------------------------------------------------------------------------------

        private static string Quote(string text) => $"\"{text.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal)}\"";

        private static string Unquote(string text) => text.Length < 2 ? string.Empty : text[1..^1].Replace("\\\"", "\"", StringComparison.Ordinal).Replace("\\\\", "\\", StringComparison.Ordinal);

        /// <summary>Pieces on one line, with single spaces.</summary>
        internal static string WriteLine(IReadOnlyList<ScriptToken> tokens)
        {
            var text = new StringBuilder();
            foreach (var token in tokens)
            {
                if (text.Length > 0 && (token.Lead.Length > 0 || token.StartsLine))
                {
                    text.Append(' ');
                }

                text.Append(token.Text);
            }

            return text.ToString();
        }

        private static string Write(List<ScriptToken> tokens, bool compact, List<(int Line, int Column, int Length, ScriptToken Token)> places)
        {
            const int CompactLine = 200;
            var text = new StringBuilder();
            var line = 0;
            var lineStart = 0;
            var last = string.Empty;
            foreach (var token in tokens)
            {
                if (last.Length > 0 && (compact ? text.Length - lineStart > CompactLine && last is ";" or "{" or "}" : token.StartsLine))
                {
                    text.Append('\n');
                    line++;
                    lineStart = text.Length;
                    last = string.Empty;
                }

                if (compact == false && token.Lead.Length > 0)
                {
                    text.Append(token.Lead);
                }
                else if (last.Length > 0 && ScriptTokens.WouldJoin(last, token.Text))
                {
                    text.Append(' ');
                }

                places.Add((line, text.Length - lineStart, token.Text.Length, token));
                text.Append(token.Text);
                last = token.Text;
                for (var newline = token.Text.IndexOf('\n', StringComparison.Ordinal); newline >= 0; newline = token.Text.IndexOf('\n', newline + 1))
                {
                    line++;
                    lineStart = text.Length - token.Text.Length + newline + 1;
                }
            }

            if (text.Length > 0)
            {
                text.Append('\n');
            }

            return text.ToString();
        }
    }
}
