using System.Text;
using System.Text.RegularExpressions;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>
    /// A chat line as the speech voice of Windows should read it. As written, it spells out web addresses and names every
    /// sign of a drawing made of characters.
    /// </summary>
    public static partial class SpokenText
    {
        public const int MaximumLength = 400;
        private const int MostRead = 4000;

        public static string For(string text)
        {
            ArgumentNullException.ThrowIfNull(text);
            var read = text.Length > MostRead ? text[..MostRead] : text;
            read = LabelledLink().Replace(read, static match => $"{match.Groups[2].Value}, {Describe(match.Groups[1].Value)}");
            read = Link().Replace(read, static match =>
            {
                // The sign after an address belongs to the sentence
                var address = match.Value.TrimEnd('.', ',', ';', ':', '!', '?', ')', ']', '"', '\'');
                return Describe(address) + match.Value[address.Length..];
            });
            read = Shorten(read);
            if (read.Length <= MaximumLength)
            {
                return read;
            }

            var end = read.LastIndexOf(' ', MaximumLength);
            return $"{read[..(end > MaximumLength / 2 ? end : MaximumLength)]}, and so on";
        }

        private static string Describe(string address)
        {
            var place = Place().Match(address);
            if (place.Success)
            {
                return $"place in {Unescape(place.Groups[1].Value)}";
            }

            if (address.StartsWith("secondlife:", StringComparison.OrdinalIgnoreCase))
            {
                return "Second Life link";
            }

            var full = address.Contains("://", StringComparison.Ordinal) ? address : $"https://{address}";
            if (Uri.TryCreate(full, UriKind.Absolute, out var uri) == false || uri.Host.Length == 0)
            {
                return "link";
            }

            return $"link to {(uri.Host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? uri.Host[4..] : uri.Host)}";
        }

        private static string Unescape(string name)
        {
            try
            {
                return Uri.UnescapeDataString(name).Replace('+', ' ');
            }
            catch (UriFormatException)
            {
                return name;
            }
        }

        /// <summary>Three of a letter are enough ("nooooo"), and four signs in a row are a drawing, not punctuation.</summary>
        private static string Shorten(string text)
        {
            var result = new StringBuilder(text.Length);
            for (var index = 0; index < text.Length;)
            {
                var start = index;
                if (IsSign(text[index]))
                {
                    var isOneSign = true;
                    while (index < text.Length && IsSign(text[index]))
                    {
                        isOneSign &= text[index] == text[start];
                        index++;
                    }

                    if (index - start < 4)
                    {
                        result.Append(text, start, index - start);
                    }
                    else
                    {
                        // "Hello!!!!!!" is still an exclamation
                        Append(isOneSign && text[start] is '.' or '!' or '?' ? text[start] : ' ');
                    }

                    continue;
                }

                while (index < text.Length && text[index] == text[start])
                {
                    index++;
                }

                if (char.IsWhiteSpace(text[start]))
                {
                    Append(' ');
                }
                else
                {
                    result.Append(text[start], char.IsLetter(text[start]) ? Math.Min(3, index - start) : index - start);
                }
            }

            var spoken = result.ToString().Trim();
            return spoken.EndsWith(':') && text.TrimEnd().EndsWith(':') == false ? $"{spoken} a drawing" : spoken;

            void Append(char character)
            {
                if (character != ' ' || result.Length == 0 || result[^1] != ' ')
                {
                    result.Append(character);
                }
            }
        }

        private static bool IsSign(char character) => char.IsLetterOrDigit(character) == false && char.IsWhiteSpace(character) == false;

        [GeneratedRegex(@"\[((?:https?|secondlife)://[^\s\]]+)\s+([^\]]+)\]", RegexOptions.IgnoreCase | RegexOptions.NonBacktracking)]
        private static partial Regex LabelledLink();

        [GeneratedRegex(@"(?:https?://|secondlife://|www\.)\S+", RegexOptions.IgnoreCase | RegexOptions.NonBacktracking)]
        private static partial Regex Link();

        [GeneratedRegex(@"^(?:secondlife://|https?://(?:maps\.secondlife\.com|slurl\.com)/secondlife/)([^/?#]+)", RegexOptions.IgnoreCase | RegexOptions.NonBacktracking)]
        private static partial Regex Place();
    }
}
