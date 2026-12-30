namespace LibFopSLop.Avalonia.Audio
{
    /// <summary>
    /// Cuts the sound of a radio station into the frames a decoder takes one by one. A station is joined somewhere in the middle
    /// of a frame, and may send tags between them.
    /// </summary>
    /// <param name="isAac">AAC in ADTS frames; otherwise MP3.</param>
    public sealed class MusicFrames(bool isAac)
    {
        private const int Mp3Header = 4;
        private const int AacHeader = 7;
        private const byte Sync = 0xFF;

        private static readonly int[] s_mp3Rates = [44100, 48000, 32000];
        private static readonly int[] s_mp3Bits = [0, 32, 40, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320];
        private static readonly int[] s_mp3LowBits = [0, 8, 16, 24, 32, 40, 48, 56, 64, 80, 96, 112, 128, 144, 160];
        private static readonly int[] s_aacRates = [96000, 88200, 64000, 48000, 44100, 32000, 24000, 22050, 16000, 12000, 11025, 8000, 7350];

        private byte[] _bytes = new byte[32 * 1024];
        private int _start;
        private int _end;

        /// <summary>What a frame says of its sound.</summary>
        /// <param name="Setup">What an AAC decoder is told before the first frame (AudioSpecificConfig); empty for MP3.</param>
        public readonly record struct Format(int SampleRate, int Channels, int Setup);

        /// <summary>The format of the frame taken last.</summary>
        public Format Current { get; private set; }

        public void Add(ReadOnlySpan<byte> bytes)
        {
            if (_end + bytes.Length > _bytes.Length)
            {
                var kept = _end - _start;
                var room = kept + bytes.Length > _bytes.Length ? new byte[Math.Max(_bytes.Length * 2, kept + bytes.Length)] : _bytes;
                _bytes.AsSpan(_start, kept).CopyTo(room);
                (_bytes, _start, _end) = (room, 0, kept);
            }

            bytes.CopyTo(_bytes.AsSpan(_end));
            _end += bytes.Length;
        }

        /// <summary>The next whole frame. It is valid until more is added.</summary>
        /// <returns>False when more bytes are needed.</returns>
        public bool TryTake(out ReadOnlyMemory<byte> frame)
        {
            var header = isAac ? AacHeader : Mp3Header;
            while (_end - _start >= header)
            {
                var length = LengthOf(_bytes.AsSpan(_start, header), isAac, out var format);
                if (length > 0)
                {
                    if (_end - _start < length + header)
                    {
                        break;
                    }

                    // The two bytes of a header turn up in the middle of sound as well: another one has to follow it
                    if (LengthOf(_bytes.AsSpan(_start + length, header), isAac, out _) > 0)
                    {
                        frame = _bytes.AsMemory(_start, length);
                        Current = format;
                        _start += length;
                        return true;
                    }
                }

                var next = _bytes.AsSpan(_start + 1, _end - _start - 1).IndexOf(Sync);
                _start = next < 0 ? _end : _start + 1 + next;
            }

            frame = default;
            return false;
        }

        /// <summary>The length of the frame that begins with this header, or 0 when it is none.</summary>
        internal static int LengthOf(ReadOnlySpan<byte> header, bool isAac, out Format format)
        {
            format = default;
            return header[0] != Sync ? 0 : isAac ? AacLength(header, ref format) : Mp3Length(header, ref format);
        }

        private static int Mp3Length(ReadOnlySpan<byte> header, ref Format format)
        {
            var version = (header[1] >> 3) & 3;
            var isLayer3 = ((header[1] >> 1) & 3) == 1;
            var bits = header[2] >> 4;
            var rate = (header[2] >> 2) & 3;
            if ((header[1] & 0xE0) != 0xE0 || version == 1 || isLayer3 == false || bits is 0 or 15 || rate == 3)
            {
                return 0;
            }

            var isFull = version == 3;
            var sampleRate = s_mp3Rates[rate] / (isFull ? 1 : version == 2 ? 2 : 4);
            format = new Format(sampleRate, header[3] >> 6 == 3 ? 1 : 2, 0);
            return ((isFull ? 144 : 72) * 1000 * (isFull ? s_mp3Bits : s_mp3LowBits)[bits] / sampleRate) + ((header[2] >> 1) & 1);
        }

        private static int AacLength(ReadOnlySpan<byte> header, ref Format format)
        {
            var rate = (header[2] >> 2) & 15;
            var channels = ((header[2] & 1) << 2) | (header[3] >> 6);
            var length = ((header[3] & 3) << 11) | (header[4] << 3) | (header[5] >> 5);
            if ((header[1] & 0xF6) != 0xF0 || rate >= s_aacRates.Length || channels is 0 or 7 || length <= AacHeader)
            {
                return 0;
            }

            var kind = (header[2] >> 6) + 1;
            format = new Format(s_aacRates[rate], channels, (kind << 11) | (rate << 7) | (channels << 3));
            return length;
        }
    }
}
