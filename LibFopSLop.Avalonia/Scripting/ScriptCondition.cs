using System.Globalization;

namespace LibFopSLop.Avalonia.Scripting
{
    /// <summary>Works out the condition of an #if: whole numbers with the operators of C. A name that is not defined counts as 0.</summary>
    internal static class ScriptCondition
    {
        /// <exception cref="FormatException">The condition is not one.</exception>
        public static long Evaluate(IReadOnlyList<ScriptToken> tokens)
        {
            var position = 0;
            if (tokens.Count == 0)
            {
                throw new FormatException("it is empty.");
            }

            var value = Choice(tokens, ref position);
            if (position < tokens.Count)
            {
                throw new FormatException($"\"{tokens[position].Text}\" is not expected there.");
            }

            return value;
        }

        private static long Choice(IReadOnlyList<ScriptToken> tokens, ref int position)
        {
            var condition = Binary(tokens, ref position, 1);
            if (Take(tokens, ref position, "?") == false)
            {
                return condition;
            }

            var first = Choice(tokens, ref position);
            Need(tokens, ref position, ":");
            var second = Choice(tokens, ref position);
            return condition != 0 ? first : second;
        }

        private static int Strength(string symbol) => symbol switch
        {
            "||" => 1,
            "&&" => 2,
            "|" => 3,
            "^" => 4,
            "&" => 5,
            "==" or "!=" => 6,
            "<" or ">" or "<=" or ">=" => 7,
            "<<" or ">>" => 8,
            "+" or "-" => 9,
            "*" or "/" or "%" => 10,
            _ => 0,
        };

        private static long Binary(IReadOnlyList<ScriptToken> tokens, ref int position, int weakest)
        {
            var left = Single(tokens, ref position);
            while (position < tokens.Count && tokens[position].Kind == ScriptTokenKind.Symbol && Strength(tokens[position].Text) is var strength && strength >= weakest)
            {
                var symbol = tokens[position++].Text;
                var right = Binary(tokens, ref position, strength + 1);
                left = unchecked(symbol switch
                {
                    "||" => left != 0 || right != 0 ? 1 : 0,
                    "&&" => left != 0 && right != 0 ? 1 : 0,
                    "|" => left | right,
                    "^" => left ^ right,
                    "&" => left & right,
                    "==" => left == right ? 1 : 0,
                    "!=" => left != right ? 1 : 0,
                    "<" => left < right ? 1 : 0,
                    ">" => left > right ? 1 : 0,
                    "<=" => left <= right ? 1 : 0,
                    ">=" => left >= right ? 1 : 0,
                    "<<" => left << (int)right,
                    ">>" => left >> (int)right,
                    "+" => left + right,
                    "-" => left - right,
                    "*" => left * right,
                    _ => Divide(symbol, left, right),
                });
            }

            return left;
        }

        /// <summary>Division by zero gives 0: the side of &amp;&amp; that does not count is worked out too. -1 is apart because the lowest number has no opposite.</summary>
        private static long Divide(string symbol, long left, long right) => (symbol, right) switch
        {
            (_, 0) => 0,
            ("/", -1) => unchecked(-left),
            (_, -1) => 0,
            ("/", _) => left / right,
            _ => left % right,
        };

        private static long Single(IReadOnlyList<ScriptToken> tokens, ref int position)
        {
            if (position >= tokens.Count)
            {
                throw new FormatException("something is missing at its end.");
            }

            var token = tokens[position++];
            switch (token.Text)
            {
                case "!":
                    return Single(tokens, ref position) == 0 ? 1 : 0;
                case "-":
                    return unchecked(-Single(tokens, ref position));
                case "+":
                    return Single(tokens, ref position);
                case "~":
                    return ~Single(tokens, ref position);
                case "(":
                    var value = Choice(tokens, ref position);
                    Need(tokens, ref position, ")");
                    return value;
                case "TRUE":
                    return 1;
            }

            if (token.IsWord)
            {
                return 0;
            }

            if (token.Kind == ScriptTokenKind.Number)
            {
                var hex = token.Text.StartsWith("0x", StringComparison.OrdinalIgnoreCase);
                if (long.TryParse(hex ? token.Text.AsSpan(2) : token.Text, hex ? NumberStyles.AllowHexSpecifier : NumberStyles.None, CultureInfo.InvariantCulture, out var number))
                {
                    return number;
                }
            }

            throw new FormatException($"\"{token.Text}\" is not a whole number.");
        }

        private static bool Take(IReadOnlyList<ScriptToken> tokens, ref int position, string symbol)
        {
            if (position < tokens.Count && tokens[position].Is(symbol))
            {
                position++;
                return true;
            }

            return false;
        }

        private static void Need(IReadOnlyList<ScriptToken> tokens, ref int position, string symbol)
        {
            if (Take(tokens, ref position, symbol) == false)
            {
                throw new FormatException($"\"{symbol}\" is missing.");
            }
        }
    }
}
