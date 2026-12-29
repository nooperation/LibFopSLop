using System.Globalization;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>
    /// LLFloaterIMNearbyChat::stripChannelNumber (llfloaterimnearbychat.cpp:908-958): a leading
    /// "/20 text" or "/20text" speaks on chat channel 20, "/-5 text" on channel -5, and "//text"
    /// repeats the last explicit channel. Everything else is normal channel-0 chat. The number may be
    /// followed by any amount of whitespace, which is skipped.
    /// </summary>
    public static class ChatChannelParser
    {
        /// <summary>
        /// Returns the text with any channel prefix removed and sets the channel. <paramref name="lastSpecialChannel"/>
        /// is the viewer's session-local sLastSpecialChatChannel: it is updated whenever a number is parsed,
        /// including an explicit "/0".
        /// </summary>
        public static string Strip(string text, ref int lastSpecialChannel, out int channel)
        {
            ArgumentNullException.ThrowIfNull(text);
            channel = 0;
            if (text.Length < 2 || text[0] != '/')
            {
                return text;
            }

            if (text[1] == '/')
            {
                // "/ /" repeat: the remainder speaks on the last explicit channel.
                channel = lastSpecialChannel;
                return text[2..];
            }

            if (char.IsAsciiDigit(text[1]) == false
                && (text[1] != '-' || text.Length < 3 || char.IsAsciiDigit(text[2]) == false))
            {
                return text;
            }

            var position = 1;
            var numberStart = position;
            if (text[position] == '-')
            {
                position++;
            }

            var digitsStart = position;
            while (position < text.Length && position < 64 && char.IsAsciiDigit(text[position]))
            {
                position++;
            }

            if (position == digitsStart
                || int.TryParse(text.AsSpan(numberStart, position - numberStart), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var parsed) == false)
            {
                return text;
            }

            // The official skips the whitespace after the number, so "/33foo" and "/33 foo" are both
            // channel 33; unlike its loop, this does not drop the first letter of the unspaced form.
            while (position < text.Length && char.IsWhiteSpace(text[position]))
            {
                position++;
            }

            lastSpecialChannel = parsed;
            channel = parsed;
            return text[position..];
        }
    }
}
