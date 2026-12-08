using System.Buffers.Binary;
using System.Text;

namespace LibFopSLop.Protocol
{
    public static partial class LlsdBinaryExtensions
    {
    }

    public static partial class LlsdBinary
    {
        private static readonly byte[] s_header = Encoding.ASCII.GetBytes("<? LLSD/Binary ?>\n");

        /// <summary>
        /// Writes the LLSD binary form the viewer's zip_llsd reads back. The header line is included by default because
        /// the viewer writes it for every binary asset body.
        /// </summary>
        public static byte[] Write(LlsdXml.Value value, bool includeHeader = true)
        {
            ArgumentNullException.ThrowIfNull(value);
            var buffer = new MemoryStream();
            if (includeHeader == true)
            {
                buffer.Write(s_header);
            }

            WriteValue(buffer, value, 0);
            return buffer.ToArray();
        }

        private static void WriteValue(MemoryStream output, LlsdXml.Value value, int depth)
        {
            if (depth > MaxDepth)
            {
                throw new ArgumentException("LLSD values nested too deeply.", nameof(value));
            }

            switch (value)
            {
                case LlsdXml.Undefined:
                    output.WriteByte((byte)'!');
                    return;
                case LlsdXml.Map map:
                    output.WriteByte((byte)'{');
                    WriteUInt32(output, (uint)map.Entries.Count);
                    foreach (var entry in map.Entries)
                    {
                        output.WriteByte((byte)'k');
                        WriteString(output, entry.Key);
                        WriteValue(output, entry.Value, depth + 1);
                    }

                    output.WriteByte((byte)'}');
                    return;
                case LlsdXml.Array array:
                    output.WriteByte((byte)'[');
                    WriteUInt32(output, (uint)array.Items.Count);
                    foreach (var item in array.Items)
                    {
                        WriteValue(output, item, depth + 1);
                    }

                    output.WriteByte((byte)']');
                    return;
                case LlsdXml.Scalar<bool> boolean:
                    output.WriteByte(boolean.Data == true ? (byte)'1' : (byte)'0');
                    return;
                case LlsdXml.Scalar<int> integer:
                    output.WriteByte((byte)'i');
                    WriteUInt32(output, unchecked((uint)integer.Data));
                    return;
                case LlsdXml.Scalar<uint> unsigned:
                    output.WriteByte((byte)'i');
                    WriteUInt32(output, unsigned.Data);
                    return;
                case LlsdXml.Scalar<double> real:
                    output.WriteByte((byte)'r');
                    WriteDouble(output, real.Data);
                    return;
                case LlsdXml.Scalar<DateTimeOffset> date:
                    output.WriteByte((byte)'d');
                    Span<byte> dateBytes = stackalloc byte[8];
                    BinaryPrimitives.WriteDoubleLittleEndian(dateBytes, (date.Data - DateTimeOffset.UnixEpoch).TotalSeconds);
                    output.Write(dateBytes);
                    return;
                case LlsdXml.Scalar<Guid> uuid:
                    output.WriteByte((byte)'u');
                    Span<byte> guidBytes = stackalloc byte[16];
                    uuid.Data.TryWriteBytes(guidBytes, bigEndian: true, out _);
                    output.Write(guidBytes);
                    return;
                case LlsdXml.Scalar<string> text:
                    output.WriteByte((byte)'s');
                    WriteString(output, text.Data);
                    return;
                case LlsdXml.Scalar<Uri> uri:
                    output.WriteByte((byte)'l');
                    WriteString(output, uri.Data.ToString());
                    return;
                case LlsdXml.Scalar<ReadOnlyMemory<byte>> binary:
                    output.WriteByte((byte)'b');
                    WriteUInt32(output, (uint)binary.Data.Length);
                    output.Write(binary.Data.Span);
                    return;
                default:
                    throw new ArgumentException($"Unsupported LLSD value type {value.GetType().Name}.", nameof(value));
            }
        }

        private static void WriteString(MemoryStream output, string text)
        {
            var bytes = Encoding.UTF8.GetBytes(text);
            WriteUInt32(output, (uint)bytes.Length);
            output.Write(bytes);
        }

        private static void WriteUInt32(MemoryStream output, uint value)
        {
            Span<byte> bytes = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
            output.Write(bytes);
        }

        private static void WriteDouble(MemoryStream output, double value)
        {
            Span<byte> bytes = stackalloc byte[8];
            BinaryPrimitives.WriteDoubleBigEndian(bytes, value);
            output.Write(bytes);
        }
    }
}
