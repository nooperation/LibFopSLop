namespace LibFopSLop.WebRtc
{
    /// <summary>
    /// CRC-32 (ISO-HDLC, reflected polynomial 0xEDB88320) for STUN FINGERPRINT and CRC-32C (Castagnoli, 0x82F63B78) for
    /// SCTP checksums. Table driven; kept in-tree instead of adding the System.IO.Hashing package.
    /// </summary>
    internal static class Crc32
    {
        private static readonly uint[] IsoTable = BuildTable(0xEDB88320);
        private static readonly uint[] CastagnoliTable = BuildTable(0x82F63B78);

        private static uint[] BuildTable(uint polynomial)
        {
            var table = new uint[256];
            for (uint index = 0; index < 256; index++)
            {
                var value = index;
                for (var bit = 0; bit < 8; bit++)
                {
                    value = (value & 1) != 0 ? (value >> 1) ^ polynomial : value >> 1;
                }

                table[index] = value;
            }

            return table;
        }

        public static uint HashToUInt32(ReadOnlySpan<byte> data) => Compute(IsoTable, data);

        public static uint Castagnoli(ReadOnlySpan<byte> data) => Compute(CastagnoliTable, data);

        private static uint Compute(uint[] table, ReadOnlySpan<byte> data)
        {
            var crc = 0xFFFFFFFFu;
            foreach (var value in data)
            {
                crc = table[(crc ^ value) & 0xFF] ^ (crc >> 8);
            }

            return ~crc;
        }
    }
}
