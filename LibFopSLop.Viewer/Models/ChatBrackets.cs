namespace LibFopSLop.Avalonia.Models
{
    /// <summary>Closes the brackets of a line said out of character: "((back in five" becomes "((back in five))".</summary>
    public static class ChatBrackets
    {
        public static string Close(string text)
        {
            return Close(Close(text, '(', ')'), '[', ']');
        }

        private static string Close(string text, char open, char close)
        {
            var start = text.StartsWith("/me ", StringComparison.OrdinalIgnoreCase) ? text[4..].TrimStart() : text;
            // Lines of code in chat such as [[a, b], c] have their own closing brackets
            if (start.StartsWith($"{open}{open}", StringComparison.Ordinal) == false || text.Contains($"{close}{close}", StringComparison.Ordinal))
            {
                return text;
            }

            return text.EndsWith(close) ? text + close : text + close + close;
        }
    }
}
