using System.IO.Compression;

namespace LibFopSLop.Protocol
{
    /// <summary>
    /// The viewer's zip_llsd/unzip_llsd pair (llsdserialize.cpp:2305-2503): a zlib stream wrapping binary LLSD.
    /// The RenderMaterials capability sends binary LLSD through this format in the "Zipped" field.
    /// </summary>
    public static class LlsdZip
    {
        private const int MaximumUncompressedBytes = 16 * 1024 * 1024;

        public static byte[] Pack(LlsdXml.Value value)
        {
            ArgumentNullException.ThrowIfNull(value);
            var binary = LlsdBinary.Write(value);
            using var output = new MemoryStream();
            using (var zlib = new ZLibStream(output, CompressionLevel.SmallestSize, leaveOpen: true))
            {
                zlib.Write(binary);
            }

            return output.ToArray();
        }

        public static LlsdXml.Value Unpack(ReadOnlySpan<byte> compressed)
        {
            using var input = new MemoryStream(compressed.ToArray());
            using var zlib = new ZLibStream(input, CompressionMode.Decompress);
            using var output = new MemoryStream();
            var buffer = new byte[81920];
            int read;
            while ((read = zlib.Read(buffer, 0, buffer.Length)) > 0)
            {
                if (output.Length + read > MaximumUncompressedBytes)
                {
                    throw new LlsdBinary.ParseException("ZippedLlsdTooLarge");
                }

                output.Write(buffer, 0, read);
            }

            return LlsdBinary.Read(output.ToArray());
        }
    }
}
