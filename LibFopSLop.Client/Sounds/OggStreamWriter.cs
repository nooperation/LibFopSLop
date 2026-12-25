using System.Buffers.Binary;

namespace LibFopSLop.Client.Sounds
{
    /// <summary>Puts packets into Ogg pages (RFC 3533).</summary>
    internal sealed class OggStreamWriter(uint serial)
    {
        private const int MostSegments = 255;
        private const int EnoughForAPage = 4096;
        private static readonly uint[] s_crc = MakeCrcTable();

        private readonly MemoryStream _output = new();
        private readonly List<byte> _lacing = [];
        private readonly List<byte> _body = [];
        private uint _page;
        private long _granule = -1;
        private bool _continues;

        /// <summary><paramref name="granule"/> is the number of samples known once this packet is decoded.</summary>
        public void Add(byte[] packet, long granule, bool endsPage = false, bool endsStream = false)
        {
            var offset = 0;
            while (true)
            {
                if (_lacing.Count == MostSegments)
                {
                    Flush(endsStream: false);
                    _continues = offset > 0;
                }

                var length = Math.Min(255, packet.Length - offset);
                _lacing.Add((byte)length);
                _body.AddRange(packet.AsSpan(offset, length));
                offset += length;
                if (length < 255)
                {
                    break;
                }
            }

            _granule = granule;
            if (endsPage || endsStream || _body.Count >= EnoughForAPage)
            {
                Flush(endsStream);
            }
        }

        public byte[] ToArray() => _output.ToArray();

        private void Flush(bool endsStream)
        {
            var page = new byte[27 + _lacing.Count + _body.Count];
            "OggS"u8.CopyTo(page);
            page[5] = (byte)((_continues ? 1 : 0) | (_page == 0 ? 2 : 0) | (endsStream ? 4 : 0));
            BinaryPrimitives.WriteInt64LittleEndian(page.AsSpan(6), _granule);
            BinaryPrimitives.WriteUInt32LittleEndian(page.AsSpan(14), serial);
            BinaryPrimitives.WriteUInt32LittleEndian(page.AsSpan(18), _page++);
            page[26] = (byte)_lacing.Count;
            _lacing.CopyTo(page, 27);
            _body.CopyTo(page, 27 + _lacing.Count);
            var crc = 0u;
            foreach (var value in page)
            {
                crc = (crc << 8) ^ s_crc[(crc >> 24) ^ value];
            }

            BinaryPrimitives.WriteUInt32LittleEndian(page.AsSpan(22), crc);
            _output.Write(page);
            _lacing.Clear();
            _body.Clear();
            // Stays -1 on a page where no packet ends
            _granule = -1;
            _continues = false;
        }

        private static uint[] MakeCrcTable()
        {
            var table = new uint[256];
            for (var index = 0u; index < 256; index++)
            {
                var value = index << 24;
                for (var bit = 0; bit < 8; bit++)
                {
                    value = (value & 0x8000_0000) != 0 ? (value << 1) ^ 0x04C1_1DB7 : value << 1;
                }

                table[index] = value;
            }

            return table;
        }
    }
}
