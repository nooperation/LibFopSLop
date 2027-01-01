using System.Collections.Concurrent;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>
    /// Finds rows by the first letters typed, as the official lists and folder views do (llscrolllistctrl.cpp:2520-2613,
    /// llfolderview.cpp:1354-1478). Letters typed shortly after each other make one word; the same letter again goes to the next row.
    /// </summary>
    public sealed class TypeAhead
    {
        /// <summary>TypeAheadTimeout of settings.xml.</summary>
        public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(1.5);

        private static readonly ConcurrentDictionary<Type, Func<object, string?>?> s_textOf = new();

        private string _typed = string.Empty;
        private DateTime _last;

        /// <summary>The words by which a row is found: those a screen reader says for it, or its <c>FindText</c> when these begin with something else.</summary>
        public static string TextOf(object? row) => row switch
        {
            null => string.Empty,
            string text => text,
            _ => s_textOf.GetOrAdd(row.GetType(), ReaderOf)?.Invoke(row) ?? string.Empty,
        };

        /// <summary>Rows of this kind can be found by typing.</summary>
        public static bool HasWords(Type row) => ReaderOf(row) is not null;

        /// <summary>Letters typed just now belong to a word that is still being written.</summary>
        public bool IsGoingOn(DateTime now) => _typed.Length > 0 && now - _last <= Timeout;

        /// <summary>The row to go to, or -1 when none begins with what was typed.</summary>
        /// <param name="current">The row that is chosen now, or -1.</param>
        public int Find(string letters, IReadOnlyList<string> rows, int current, DateTime now)
        {
            if (letters.Length == 0 || letters.Any(char.IsControl) || rows.Count == 0)
            {
                return -1;
            }

            var goesOn = IsGoingOn(now);
            var typed = goesOn ? _typed + letters : letters;
            if (string.IsNullOrWhiteSpace(typed))
            {
                return -1;
            }

            // A new word looks behind the chosen row first, a longer one stays on it as long as it fits
            var found = Search(typed, rows, goesOn ? Math.Max(current, 0) : current + 1);
            if (found < 0 && goesOn && typed.All(letter => char.ToUpperInvariant(letter) == char.ToUpperInvariant(typed[0])))
            {
                found = Search(letters, rows, current + 1);
            }

            if (found >= 0)
            {
                _typed = typed;
                _last = now;
            }

            return found;
        }

        private static int Search(string typed, IReadOnlyList<string> rows, int from)
        {
            for (var step = 0; step < rows.Count; step++)
            {
                var index = (from + step) % rows.Count;
                if (BeginsWith(rows[index], typed))
                {
                    return index;
                }
            }

            return -1;
        }

        /// <summary>"lovers" finds "[LOVERS LANE]" too: many names in Second Life are decorated.</summary>
        private static bool BeginsWith(string text, string typed)
        {
            const CompareOptions Loose = CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace;
            var compare = CultureInfo.CurrentCulture.CompareInfo;
            if (compare.IsPrefix(text, typed, Loose))
            {
                return true;
            }

            var start = 0;
            foreach (var sign in text.EnumerateRunes())
            {
                if (Rune.IsLetterOrDigit(sign))
                {
                    break;
                }

                start += sign.Utf16SequenceLength;
            }

            return start > 0 && start < text.Length && compare.IsPrefix(text.AsSpan(start), typed, Loose);
        }

        private static Func<object, string?>? ReaderOf(Type type)
        {
            foreach (var name in new[] { "FindText", "AccessibleName", "AccessibleText", "Name" })
            {
                if (type.GetProperty(name, BindingFlags.Public | BindingFlags.Instance) is { } property && property.PropertyType == typeof(string))
                {
                    return row => property.GetValue(row) as string;
                }
            }

            // Without words of its own a row would be found by the name of its class, a record too
            return type.GetMethod(nameof(ToString), Type.EmptyTypes) is { } words && words.DeclaringType != typeof(object) && words.DeclaringType != typeof(ValueType)
                && words.IsDefined(typeof(CompilerGeneratedAttribute), inherit: false) == false
                ? static row => row.ToString()
                : null;
        }
    }
}
