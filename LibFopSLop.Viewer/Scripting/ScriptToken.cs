using System.Collections.Immutable;
using System.Text;

namespace LibFopSLop.Avalonia.Scripting
{
    /// <summary>What a piece of LSL text is.</summary>
    public enum ScriptTokenKind : byte
    {
        Word,
        Number,
        Text,
        Symbol,
    }

    /// <summary>
    /// One piece of an LSL script for the preprocessor, with the place it was written at. A piece that came out of a macro
    /// keeps the place of the call (<see cref="Placed"/> is false).
    /// </summary>
    public readonly record struct ScriptToken(ScriptTokenKind Kind, string Text, int File, int Line, int Column)
    {
        /// <summary>The space before the piece on its line; empty when it follows the previous piece directly.</summary>
        public string Lead { get; init; } = string.Empty;

        /// <summary>The first piece of its line.</summary>
        public bool StartsLine { get; init; }

        /// <summary>The text stands at exactly this place in the source.</summary>
        public bool Placed { get; init; } = true;

        /// <summary>The macros this piece came out of; they do not expand again in it.</summary>
        public ImmutableHashSet<string> Hidden { get; init; } = ImmutableHashSet<string>.Empty;

        public bool Is(string text) => Kind is ScriptTokenKind.Symbol or ScriptTokenKind.Word && string.Equals(Text, text, StringComparison.Ordinal);

        public bool IsWord => Kind == ScriptTokenKind.Word;

        /// <summary>The same place in the layout as <paramref name="other"/>.</summary>
        public ScriptToken LaidOutAs(ScriptToken other) => this with { Lead = other.Lead, StartsLine = other.StartsLine };
    }

    /// <summary>Splits LSL text into pieces and puts them together again.</summary>
    public static class ScriptTokens
    {
        private static readonly string[] s_longSymbols = ["<<=", ">>=", "...", "##", "==", "!=", "<=", ">=", "&&", "||", "++", "--", "+=", "-=", "*=", "/=", "%=", "<<", ">>"];

        /// <summary>
        /// Splits a text; comments become space. <paramref name="report"/> gets text and comments that are never closed.
        /// </summary>
        public static List<ScriptToken> Split(string text, int file, Action<string, int, int>? report = null)
        {
            var tokens = new List<ScriptToken>(text.Length / 4);
            var lead = new StringBuilder();
            var startsLine = true;
            var inDirective = false;
            var line = 0;
            var lineStart = 0;
            var index = 0;

            void Add(ScriptTokenKind kind, int end)
            {
                tokens.Add(new ScriptToken(kind, text[index..end], file, line, index - lineStart) { Lead = lead.ToString(), StartsLine = startsLine });
                inDirective |= startsLine && kind == ScriptTokenKind.Symbol && text[index] == '#';
                startsLine = false;
                lead.Clear();
                for (var inside = index; inside < end; inside++)
                {
                    if (text[inside] == '\n')
                    {
                        line++;
                        lineStart = inside + 1;
                    }
                }

                index = end;
            }

            while (index < text.Length)
            {
                var c = text[index];
                var next = index + 1 < text.Length ? text[index + 1] : '\0';
                if (c == '\n')
                {
                    index++;
                    line++;
                    lineStart = index;
                    startsLine = true;
                    inDirective = false;
                    lead.Clear();
                }
                else if (c == '\\' && (next == '\n' || (next == '\r' && index + 2 < text.Length && text[index + 2] == '\n')))
                {
                    // A line that goes on below
                    index += next == '\n' ? 2 : 3;
                    line++;
                    lineStart = index;
                    lead.Append(' ');
                }
                else if (char.IsWhiteSpace(c))
                {
                    lead.Append(c == '\t' ? "    " : c == '\r' ? string.Empty : " ");
                    index++;
                }
                else if (c == '/' && next == '/')
                {
                    var end = text.IndexOf('\n', index);
                    index = end < 0 ? text.Length : end;
                }
                else if (c == '/' && next == '*')
                {
                    var end = text.IndexOf("*/", index + 2, StringComparison.Ordinal);
                    if (end < 0)
                    {
                        report?.Invoke("This comment is never closed with */.", line, index - lineStart);
                    }

                    var stop = end < 0 ? text.Length : end + 2;
                    for (; index < stop; index++)
                    {
                        if (text[index] == '\n')
                        {
                            line++;
                            lineStart = index + 1;
                        }
                    }

                    if (startsLine == false)
                    {
                        lead.Append(' ');
                    }
                }
                else if (c == '"')
                {
                    var end = TextEnd(text, index, inDirective, out var closed);
                    if (closed == false && inDirective == false)
                    {
                        report?.Invoke("This text is never closed with a quotation mark.", line, index - lineStart);
                    }

                    Add(closed ? ScriptTokenKind.Text : ScriptTokenKind.Symbol, end);
                }
                else if (char.IsLetter(c) || c == '_')
                {
                    var end = index + 1;
                    while (end < text.Length && (char.IsLetterOrDigit(text[end]) || text[end] == '_'))
                    {
                        end++;
                    }

                    Add(ScriptTokenKind.Word, end);
                }
                else if (char.IsDigit(c) || (c == '.' && char.IsDigit(next)))
                {
                    Add(ScriptTokenKind.Number, NumberEnd(text, index));
                }
                else
                {
                    var length = 1;
                    foreach (var symbol in s_longSymbols)
                    {
                        if (string.CompareOrdinal(text, index, symbol, 0, symbol.Length) == 0)
                        {
                            length = symbol.Length;
                            break;
                        }
                    }

                    Add(ScriptTokenKind.Symbol, index + length);
                }
            }

            return tokens;
        }

        private static int TextEnd(string text, int start, bool oneLine, out bool closed)
        {
            for (var index = start + 1; index < text.Length; index++)
            {
                if (text[index] == '\\' && index + 1 < text.Length)
                {
                    index++;
                }
                else if (text[index] == '"')
                {
                    closed = true;
                    return index + 1;
                }
                else if (oneLine && text[index] == '\n')
                {
                    closed = false;
                    return index;
                }
            }

            closed = false;
            return text.Length;
        }

        private static int NumberEnd(string text, int start)
        {
            var hex = text[start] == '0' && start + 1 < text.Length && text[start + 1] is 'x' or 'X';
            var end = start + 1;
            while (end < text.Length)
            {
                var c = text[end];
                var signAfterExponent = c is '+' or '-' && (hex ? text[end - 1] is 'p' or 'P' : text[end - 1] is 'e' or 'E');
                if (char.IsLetterOrDigit(c) == false && c != '_' && c != '.' && signAfterExponent == false)
                {
                    break;
                }

                end++;
            }

            return end;
        }

        /// <summary>Whether two pieces written side by side would be read as something else.</summary>
        internal static bool WouldJoin(string left, string right)
        {
            var a = left[^1];
            var b = right[0];
            if (char.IsLetterOrDigit(a) || a == '_')
            {
                return char.IsLetterOrDigit(b) || b == '_' || (b == '.' && char.IsDigit(a) && right.Length > 1);
            }

            return b switch
            {
                '=' => a is '=' or '!' or '<' or '>' or '+' or '-' or '*' or '/' or '%',
                '+' or '-' or '&' or '|' or '<' or '>' => a == b,
                '/' or '*' => a == '/',
                _ => a == '.' && char.IsDigit(b),
            };
        }

        /// <summary>The bracket that closes the one at <paramref name="open"/>, or -1.</summary>
        public static int Closing(IReadOnlyList<ScriptToken> tokens, int open)
        {
            var depth = 0;
            for (var index = open; index < tokens.Count; index++)
            {
                if (tokens[index].Kind != ScriptTokenKind.Symbol)
                {
                    continue;
                }

                switch (tokens[index].Text)
                {
                    case "(" or "[" or "{":
                        depth++;
                        break;
                    case ")" or "]" or "}":
                        if (--depth == 0)
                        {
                            return index;
                        }

                        break;
                }
            }

            return -1;
        }
    }
}
