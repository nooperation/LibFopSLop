using System.Collections.Frozen;
using System.Globalization;
using System.Reflection;
using System.Text;
using System.Xml.Linq;
using LibFopSLop.Protocol;

namespace LibFopSLop.Avalonia.Scripting
{
    /// <summary>The official syntax colour groups (colors.xml SyntaxLsl*, LLKeywords::getColorGroup, llkeywords.cpp:172-214).</summary>
    public enum SyntaxColor : byte
    {
        Text,
        Comment,
        StringLiteral,
        Constant,
        ControlFlow,
        DataType,
        Deprecated,
        Event,
        Function,
        GodMode,
    }

    /// <summary>LLKeywordToken's word types that the keyword files define.</summary>
    public enum ScriptKeywordKind : byte
    {
        Constant,
        Control,
        Event,
        Function,
        Type,
    }

    /// <summary>One keyword: its group, colour and the tooltip LLKeywords::processTokensGroup builds (llkeywords.cpp:276-390).</summary>
    public sealed record ScriptKeyword(string Name, ScriptKeywordKind Kind, SyntaxColor Color, string Tooltip)
    {
        /// <summary>Function and event arguments in order (the keyword file's "arguments" array).</summary>
        public IReadOnlyList<ScriptParameter> Parameters { get; init; } = [];

        /// <summary>A function's return type ("void" / "()" when it returns nothing); empty for other kinds.</summary>
        public string ReturnType { get; init; } = string.Empty;

        /// <summary>The keyword file's own "tooltip" text: what the function, event or constant does.</summary>
        public string Description { get; init; } = string.Empty;

        /// <summary>A constant's type and value (empty for other kinds).</summary>
        public string ConstantType { get; init; } = string.Empty;

        public string ConstantValue { get; init; } = string.Empty;

        /// <summary>The call or handler shape: "void llSay(integer channel, string msg)", "touch_start(integer num_detected)".</summary>
        public string Signature => Kind switch
        {
            ScriptKeywordKind.Function => $"{ReturnType} {Name}({string.Join(", ", Parameters.Select(parameter => parameter.Label))})".TrimStart(),
            ScriptKeywordKind.Event => $"{Name}({string.Join(", ", Parameters.Select(parameter => parameter.Label))})",
            ScriptKeywordKind.Constant => $"{ConstantType} {Name} = {ConstantValue}".TrimStart(),
            _ => Name,
        };
    }

    /// <summary>One function or event argument: its name, type and the keyword file's description.</summary>
    public sealed record ScriptParameter(string Name, string Type, string Description)
    {
        /// <summary>"type name" (LSL) or "name: type" when the type reads as a Luau annotation.</summary>
        public string Label => Type.Length == 0 ? Name : $"{Type} {Name}";
    }

    /// <summary>
    /// A parsed keyword file (lsl_keywords.xml / lua_keywords.xml, the LLSD the region's ScriptDefinitions or LSLSyntax
    /// capability sends, or the bundled defaults from secondlife/lsl-definitions). Immutable and shared between editors.
    /// </summary>
    public sealed class ScriptKeywords
    {
        private const string ResourcePrefix = "LibFopSLop.Avalonia.Scripting.Assets.";
        private static readonly Lazy<ScriptKeywords> s_defaultLsl = new(() => LoadDefault("lsl_keywords.xml", luau: false), LazyThreadSafetyMode.ExecutionAndPublication);
        private static readonly Lazy<ScriptKeywords> s_defaultLua = new(() => LoadDefault("lua_keywords.xml", luau: true), LazyThreadSafetyMode.ExecutionAndPublication);

        private readonly FrozenDictionary<string, ScriptKeyword> _words;
        private readonly FrozenDictionary<string, ScriptKeyword>.AlternateLookup<ReadOnlySpan<char>> _lookup;

        private ScriptKeywords(bool luau, Dictionary<string, ScriptKeyword> words)
        {
            IsLuau = luau;
            _words = words.ToFrozenDictionary(StringComparer.Ordinal);
            _lookup = _words.GetAlternateLookup<ReadOnlySpan<char>>();
            // LLScriptEdCore::processKeywords (llpreviewscript.cpp:585-619): functions first, then every other keyword,
            // each in the keyword map's sorted order.
            InsertList = words.Values
                .OrderBy(keyword => keyword.Kind == ScriptKeywordKind.Function ? 0 : 1)
                .ThenBy(keyword => keyword.Name, StringComparer.Ordinal)
                .Select(keyword => keyword.Name)
                .ToArray();
            All = words.Values.OrderBy(keyword => keyword.Name, StringComparer.OrdinalIgnoreCase).ToArray();
        }

        /// <summary>Every keyword, sorted case-insensitively by name (the completion list's source).</summary>
        public IReadOnlyList<ScriptKeyword> All { get; }

        /// <summary>True for the SLua (Luau) keyword set, which changes the comment, string and namespace rules.</summary>
        public bool IsLuau { get; }

        public int Count => _words.Count;

        /// <summary>The Insert list of the script editor: functions, then the other keywords.</summary>
        public IReadOnlyList<string> InsertList { get; }

        public static ScriptKeywords DefaultLsl => s_defaultLsl.Value;

        public static ScriptKeywords DefaultLua => s_defaultLua.Value;

        public static ScriptKeywords Default(bool luau) => luau ? DefaultLua : DefaultLsl;

        public bool TryGet(ReadOnlySpan<char> word, out ScriptKeyword keyword)
        {
            return _lookup.TryGetValue(word, out keyword!);
        }

        public ScriptKeyword? Find(string word) => _words.GetValueOrDefault(word);

        /// <summary>Parses a keyword file (LLSD XML or binary).</summary>
        public static ScriptKeywords Parse(ReadOnlySpan<byte> data, bool luau)
        {
            var document = LlsdBinary.IsBinary(data)
                ? LlsdBinary.Read(data)
                : LlsdXml.Read(XDocument.Parse(Encoding.UTF8.GetString(data)));
            return FromLlsd(document, luau);
        }

        public static ScriptKeywords FromLlsd(LlsdXml.Value document, bool luau)
        {
            var words = new Dictionary<string, ScriptKeyword>(StringComparer.Ordinal);
            if (document is LlsdXml.Map root)
            {
                foreach (var (group, tokens) in root.Entries)
                {
                    // LLKeywords::processTokens (llkeywords.cpp:254-273) skips anything that is not a token group.
                    ScriptKeywordKind? kind = group switch
                    {
                        "constants" => ScriptKeywordKind.Constant,
                        "controls" => ScriptKeywordKind.Control,
                        "events" => ScriptKeywordKind.Event,
                        "functions" => ScriptKeywordKind.Function,
                        "types" => ScriptKeywordKind.Type,
                        _ => null,
                    };
                    if (kind is not { } groupKind || tokens is not LlsdXml.Map entries)
                    {
                        continue;
                    }

                    foreach (var (name, value) in entries.Entries)
                    {
                        if (value is LlsdXml.Map attributes && name.Length > 0)
                        {
                            words[name] = BuildKeyword(name, groupKind, attributes);
                        }
                    }
                }
            }

            return new ScriptKeywords(luau, words);
        }

        private static ScriptKeyword BuildKeyword(string name, ScriptKeywordKind kind, LlsdXml.Map attributes)
        {
            var tooltip = kind switch
            {
                ScriptKeywordKind.Constant => $"Type: {Attribute(attributes, "type")}, Value: {Attribute(attributes, "value")}",
                ScriptKeywordKind.Event => $"{name}({Arguments(attributes)})",
                ScriptKeywordKind.Function => FunctionTooltip(name, attributes),
                _ => string.Empty,
            };
            var extra = Attribute(attributes, "tooltip");
            if (extra.Length > 0)
            {
                tooltip = tooltip.Length > 0 ? tooltip + "\n" + extra : extra;
            }

            // LLKeywords::addToken (llkeywords.cpp:76-82).
            tooltip = tooltip.Replace("\\n", "\n", StringComparison.Ordinal).Replace('\t', ' ');
            if (tooltip.Length == 0)
            {
                tooltip = "[no info]";
            }

            var color = kind switch
            {
                ScriptKeywordKind.Constant => SyntaxColor.Constant,
                ScriptKeywordKind.Control => SyntaxColor.ControlFlow,
                ScriptKeywordKind.Event => SyntaxColor.Event,
                ScriptKeywordKind.Function => SyntaxColor.Function,
                _ => SyntaxColor.DataType,
            };
            if (Attribute(attributes, "deprecated") == "true")
            {
                color = SyntaxColor.Deprecated;
            }

            if (Attribute(attributes, "god-mode") == "true")
            {
                color = SyntaxColor.GodMode;
            }

            return new ScriptKeyword(name, kind, color, tooltip)
            {
                Parameters = kind is ScriptKeywordKind.Function or ScriptKeywordKind.Event ? ParameterList(attributes) : [],
                ReturnType = kind == ScriptKeywordKind.Function ? Attribute(attributes, "return") : string.Empty,
                Description = Attribute(attributes, "tooltip").Replace("\\n", "\n", StringComparison.Ordinal).Replace('\t', ' '),
                ConstantType = kind == ScriptKeywordKind.Constant ? Attribute(attributes, "type") : string.Empty,
                ConstantValue = kind == ScriptKeywordKind.Constant ? Attribute(attributes, "value") : string.Empty,
            };
        }

        private static ScriptParameter[] ParameterList(LlsdXml.Map attributes)
        {
            if (attributes.Entries.GetValueOrDefault("arguments") is not LlsdXml.Array arguments)
            {
                return [];
            }

            var list = new List<ScriptParameter>(arguments.Items.Count);
            foreach (var argument in arguments.Items)
            {
                if (argument is not LlsdXml.Map map)
                {
                    continue;
                }

                foreach (var (argumentName, details) in map.Entries)
                {
                    var detailMap = details as LlsdXml.Map;
                    list.Add(new ScriptParameter(
                        argumentName,
                        detailMap is null ? string.Empty : Attribute(detailMap, "type"),
                        detailMap is null ? string.Empty : Attribute(detailMap, "tooltip").Replace("\\n", "\n", StringComparison.Ordinal)));
                }
            }

            return [.. list];
        }

        private static string FunctionTooltip(string name, LlsdXml.Map attributes)
        {
            var builder = new StringBuilder();
            builder.Append(Attribute(attributes, "return")).Append(' ').Append(name).Append('(').Append(Arguments(attributes)).Append(");");
            var energy = Attribute(attributes, "energy");
            if (energy.Length == 0 || (double.TryParse(energy, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && value >= 0))
            {
                builder.Append("\nEnergy: ").Append(energy.Length == 0 ? "0.0" : energy);
            }

            var sleep = Attribute(attributes, "sleep");
            if (sleep.Length > 0)
            {
                builder.Append(", Sleep: ").Append(sleep);
            }

            return builder.ToString();
        }

        /// <summary>LLKeywords::getArguments (llkeywords.cpp:129-163): "type name, type name".</summary>
        private static string Arguments(LlsdXml.Map attributes)
        {
            if (attributes.Entries.GetValueOrDefault("arguments") is not LlsdXml.Array arguments)
            {
                return string.Empty;
            }

            var builder = new StringBuilder();
            foreach (var argument in arguments.Items)
            {
                if (argument is not LlsdXml.Map map)
                {
                    continue;
                }

                foreach (var (argumentName, details) in map.Entries)
                {
                    if (builder.Length > 0)
                    {
                        builder.Append(", ");
                    }

                    var type = details is LlsdXml.Map detailMap ? Attribute(detailMap, "type") : string.Empty;
                    builder.Append(type).Append(' ').Append(argumentName);
                }
            }

            return builder.ToString();
        }

        private static string Attribute(LlsdXml.Map attributes, string key)
        {
            return attributes.Entries.GetValueOrDefault(key) switch
            {
                LlsdXml.Scalar<string> text => text.Data,
                LlsdXml.Scalar<bool> flag => flag.Data ? "true" : "false",
                LlsdXml.Scalar<int> number => number.Data.ToString(CultureInfo.InvariantCulture),
                LlsdXml.Scalar<long> number => number.Data.ToString(CultureInfo.InvariantCulture),
                LlsdXml.Scalar<double> real => real.Data.ToString("0.0##########", CultureInfo.InvariantCulture),
                LlsdXml.Scalar<Guid> id => id.Data.ToString("D"),
                _ => string.Empty,
            };
        }

        private static ScriptKeywords LoadDefault(string file, bool luau)
        {
            using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(ResourcePrefix + file)
                ?? throw new InvalidOperationException($"The bundled keyword file {file} is missing.");
            using var memory = new MemoryStream();
            stream.CopyTo(memory);
            return Parse(memory.GetBuffer().AsSpan(0, (int)memory.Length), luau);
        }
    }
}
