using System.Globalization;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>A calculator line: + - * / % ^, brackets, pi, and sqrt, abs, round, sin, cos and tan (in degrees).</summary>
    public static class Arithmetic
    {
        private const int MaximumDepth = 64;

        /// <summary>The value of <paramref name="text"/>, or null when it is not a calculation or has no finite result.</summary>
        public static double? Evaluate(string text)
        {
            var parser = new Parser(text);
            return parser.Sum(0) is { } value && parser.IsAtEnd && double.IsFinite(value) ? value : null;
        }

        /// <summary>The value the way a person writes it: without the last digits that binary fractions add.</summary>
        public static string Format(double value) => Math.Round(value, 10).ToString("0.##########", CultureInfo.InvariantCulture);

        private struct Parser(string text)
        {
            private int _position;

            public bool IsAtEnd
            {
                get
                {
                    SkipSpaces();
                    return _position == text.Length;
                }
            }

            public double? Sum(int depth)
            {
                var left = Product(depth);
                while (left is not null)
                {
                    if (Take('+'))
                    {
                        left += Product(depth);
                    }
                    else if (Take('-'))
                    {
                        left -= Product(depth);
                    }
                    else
                    {
                        break;
                    }
                }

                return left;
            }

            private double? Product(int depth)
            {
                var left = Signed(depth);
                while (left is not null)
                {
                    if (Take('*'))
                    {
                        left *= Signed(depth);
                    }
                    else if (Take('/'))
                    {
                        left /= Signed(depth);
                    }
                    else if (Take('%'))
                    {
                        left %= Signed(depth);
                    }
                    else
                    {
                        break;
                    }
                }

                return left;
            }

            private double? Signed(int depth)
            {
                if (depth > MaximumDepth)
                {
                    return null;
                }

                if (Take('-'))
                {
                    return -Signed(depth + 1);
                }

                if (Take('+'))
                {
                    return Signed(depth + 1);
                }

                var value = Value(depth);
                return value is { } number && Take('^') ? Signed(depth + 1) is { } power ? Math.Pow(number, power) : null : value;
            }

            private double? Value(int depth)
            {
                SkipSpaces();
                if (Take('('))
                {
                    var inner = Sum(depth + 1);
                    return Take(')') ? inner : null;
                }

                var start = _position;
                while (_position < text.Length && (char.IsAsciiDigit(text[_position]) || text[_position] == '.'))
                {
                    _position++;
                }

                if (_position > start)
                {
                    return double.TryParse(text.AsSpan(start, _position - start), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var number) ? number : null;
                }

                while (_position < text.Length && char.IsAsciiLetter(text[_position]))
                {
                    _position++;
                }

                var name = text[start.._position].ToLowerInvariant();
                if (name == "pi")
                {
                    return Math.PI;
                }

                if (name.Length == 0 || Take('(') == false || Sum(depth + 1) is not { } argument || Take(')') == false)
                {
                    return null;
                }

                return name switch
                {
                    "sqrt" => Math.Sqrt(argument),
                    "abs" => Math.Abs(argument),
                    "round" => Math.Round(argument, MidpointRounding.AwayFromZero),
                    "sin" => Math.Sin(argument * Math.PI / 180),
                    "cos" => Math.Cos(argument * Math.PI / 180),
                    "tan" => Math.Tan(argument * Math.PI / 180),
                    _ => null,
                };
            }

            private bool Take(char symbol)
            {
                SkipSpaces();
                if (_position >= text.Length || text[_position] != symbol)
                {
                    return false;
                }

                _position++;
                return true;
            }

            private void SkipSpaces()
            {
                while (_position < text.Length && text[_position] == ' ')
                {
                    _position++;
                }
            }
        }
    }
}
