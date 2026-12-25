namespace LibFopSLop.Client.Sounds
{
    /// <summary>Packs bits as Vorbis does: the first bit goes into the lowest free place of a byte (Vorbis I, section 2).</summary>
    internal sealed class VorbisBits
    {
        private readonly List<byte> _bytes = [];
        private int _bitsInLast = 8;

        public void Write(uint value, int bits)
        {
            for (var written = 0; written < bits;)
            {
                if (_bitsInLast == 8)
                {
                    _bytes.Add(0);
                    _bitsInLast = 0;
                }

                var now = Math.Min(8 - _bitsInLast, bits - written);
                _bytes[^1] |= (byte)(((value >> written) & ((1u << now) - 1)) << _bitsInLast);
                _bitsInLast += now;
                written += now;
            }
        }

        public void Write(ReadOnlySpan<byte> text)
        {
            foreach (var character in text)
            {
                Write(character, 8);
            }
        }

        public byte[] ToArray() => [.. _bytes];
    }
}
