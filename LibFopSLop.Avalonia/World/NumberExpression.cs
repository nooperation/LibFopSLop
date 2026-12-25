using System.Globalization;

namespace LibFopSLop.Avalonia.World
{
    /// <summary>
    /// The sums the official number fields take (LLCalc::evalString, llmath/llcalc.cpp:119, grammar llcalcparser.h:80-168):
    /// + - * / % ^, brackets, a leading "=", the functions SIN COS TAN ASIN ACOS ATAN SQRT LOG EXP ABS FLR CEIL ATAN2 MIN
    /// MAX, constants such as PI, and names for the other fields. Letters count the same in either case. Angles are in
    /// degrees, except for ATAN2, which the official parser leaves in radians. A minus sign binds tighter than ^, so
    /// -2^2 is 4, and ^ works from left to right, both as in the official grammar.
    /// </summary>
    public static class NumberExpression
    {
        private const int MostDepth = 32;
        private const int MostLength = 256;

        private static readonly Dictionary<string, double> s_constants = new(StringComparer.OrdinalIgnoreCase)
        {
            ["PI"] = Math.PI,
            ["TWO_PI"] = Math.PI * 2,
            ["PI_BY_TWO"] = Math.PI / 2,
            ["SQRT_TWO_PI"] = Math.Sqrt(Math.PI * 2),
            ["SQRT2"] = Math.Sqrt(2),
            ["SQRT3"] = Math.Sqrt(3),
            ["DEG_TO_RAD"] = Math.PI / 180,
            ["RAD_TO_DEG"] = 180 / Math.PI,
            ["GRAVITY"] = -9.8,
        };

        /// <summary>The text is a number already, so there is nothing to work out.</summary>
        public static bool IsPlainNumber(string? text, out float value)
        {
            return float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && float.IsFinite(value);
        }

        /// <summary>Works out <paramref name="text"/>; false when it is not a sum or its answer is not a finite number.</summary>
        public static bool TryEvaluate(string? text, IReadOnlyDictionary<string, float>? names, out float value)
        {
            value = 0;
            if (string.IsNullOrWhiteSpace(text) || text.Length > MostLength)
            {
                return false;
            }

            var parser = new Parser(text, names);
            if (parser.TryStatement(out var result) == false)
            {
                return false;
            }

            value = (float)result;
            return float.IsFinite(value);
        }

        private ref struct Parser(string text, IReadOnlyDictionary<string, float>? names)
        {
            private int _position;
            private int _depth;

            public bool TryStatement(out double value)
            {
                Take('=');
                return TryExpression(out value) && AtEnd();
            }

            private bool TryExpression(out double value)
            {
                value = 0;
                if (_depth >= MostDepth)
                {
                    return false;
                }

                _depth++;
                var read = TryTerm(out value);
                while (read)
                {
                    if (Take('+'))
                    {
                        read = TryTerm(out var more);
                        value += more;
                    }
                    else if (Take('-'))
                    {
                        read = TryTerm(out var less);
                        value -= less;
                    }
                    else
                    {
                        break;
                    }
                }

                _depth--;
                return read;
            }

            private bool TryTerm(out double value)
            {
                var read = TryPower(out value);
                while (read)
                {
                    if (Take('*'))
                    {
                        read = TryPower(out var factor);
                        value *= factor;
                    }
                    else if (Take('/'))
                    {
                        read = TryPower(out var divisor);
                        value /= divisor;
                    }
                    else if (Take('%'))
                    {
                        read = TryPower(out var modulus);
                        value = value % modulus;
                    }
                    else
                    {
                        break;
                    }
                }

                return read;
            }

            private bool TryPower(out double value)
            {
                var read = TryUnary(out value);
                while (read && Take('^'))
                {
                    read = TryUnary(out var exponent);
                    value = Math.Pow(value, exponent);
                }

                return read;
            }

            private bool TryUnary(out double value)
            {
                if (Take('-'))
                {
                    var read = TryFactor(out value);
                    value = -value;
                    return read;
                }

                Take('+');
                return TryFactor(out value);
            }

            private bool TryFactor(out double value)
            {
                value = 0;
                SkipSpaces();
                if (_position >= text.Length)
                {
                    return false;
                }

                var next = text[_position];
                bool read;
                if (next == '(')
                {
                    _position++;
                    read = TryExpression(out value) && Take(')');
                }
                else if (char.IsAsciiDigit(next) || next == '.')
                {
                    read = TryNumber(out value);
                }
                else if (char.IsAsciiLetter(next) || next == '_')
                {
                    read = TryName(out value);
                }
                else
                {
                    return false;
                }

                // The official parser refuses a step that is not a number, such as SQRT(-1).
                return read && double.IsNaN(value) == false;
            }

            private bool TryNumber(out double value)
            {
                var start = _position;
                SkipDigits();
                if (_position < text.Length && text[_position] == '.')
                {
                    _position++;
                    SkipDigits();
                }

                // An "e" belongs to the number only when an exponent follows it.
                if (_position < text.Length && text[_position] is 'e' or 'E')
                {
                    var beforeExponent = _position;
                    _position++;
                    if (_position < text.Length && text[_position] is '+' or '-')
                    {
                        _position++;
                    }

                    var digits = _position;
                    SkipDigits();
                    if (_position == digits)
                    {
                        _position = beforeExponent;
                    }
                }

                return double.TryParse(text.AsSpan(start, _position - start), NumberStyles.Float, CultureInfo.InvariantCulture, out value);
            }

            private bool TryName(out double value)
            {
                value = 0;
                var start = _position;
                while (_position < text.Length && (char.IsAsciiLetterOrDigit(text[_position]) || text[_position] == '_'))
                {
                    _position++;
                }

                var name = text[start.._position];
                if (Take('('))
                {
                    return TryFunction(name.ToUpperInvariant(), out value) && Take(')');
                }

                if (s_constants.TryGetValue(name, out value))
                {
                    return true;
                }

                if (names is not null && names.TryGetValue(name.ToUpperInvariant(), out var known))
                {
                    value = known;
                    return true;
                }

                return false;
            }

            private bool TryFunction(string name, out double value)
            {
                if (TryExpression(out value) == false)
                {
                    return false;
                }

                if (name is "ATAN2" or "MIN" or "MAX")
                {
                    if (Take(',') == false || TryExpression(out var second) == false)
                    {
                        return false;
                    }

                    value = name switch
                    {
                        "ATAN2" => Math.Atan2(value, second),
                        "MIN" => Math.Min(value, second),
                        _ => Math.Max(value, second),
                    };
                    return true;
                }

                const double toRadians = Math.PI / 180;
                double? result = name switch
                {
                    "SIN" => Math.Sin(value * toRadians),
                    "COS" => Math.Cos(value * toRadians),
                    "TAN" => Math.Tan(value * toRadians),
                    "ASIN" => Math.Asin(value) / toRadians,
                    "ACOS" => Math.Acos(value) / toRadians,
                    "ATAN" => Math.Atan(value) / toRadians,
                    "SQRT" => Math.Sqrt(value),
                    "LOG" => Math.Log(value),
                    "EXP" => Math.Exp(value),
                    "ABS" => Math.Abs(value),
                    "FLR" => Math.Floor(value),
                    "CEIL" => Math.Ceiling(value),
                    _ => null,
                };
                value = result ?? 0;
                return result is not null;
            }

            private void SkipDigits()
            {
                while (_position < text.Length && char.IsAsciiDigit(text[_position]))
                {
                    _position++;
                }
            }

            private void SkipSpaces()
            {
                while (_position < text.Length && char.IsWhiteSpace(text[_position]))
                {
                    _position++;
                }
            }

            private bool Take(char wanted)
            {
                SkipSpaces();
                if (_position >= text.Length || text[_position] != wanted)
                {
                    return false;
                }

                _position++;
                return true;
            }

            private bool AtEnd()
            {
                SkipSpaces();
                return _position >= text.Length;
            }
        }
    }
}
