using System.Buffers.Binary;
using System.Text;

namespace LibFopSLop.Protocol
{
    /// <summary>
    /// Reads the LLSD binary serialization the viewer's zip_llsd produces: an optional `&lt;? LLSD/Binary ?&gt;` header
    /// followed by type-tagged values (llsdserialize.cpp:1688-1813). Booleans are '1'/'0'; integers and lengths are
    /// big-endian u32; reals are big-endian f64, but viewer dates are native little-endian f64.
    /// </summary>
    public static partial class LlsdBinary
    {
        private const int MaxDepth = 32;
        private const int LongestKnownKey = 32;

        private static readonly UTF8Encoding s_strictUtf8 = new(false, true);

        // The same few dozen names come with every mesh header, block and material. One slot per hash, so what a
        // sender makes up can only push another name out; an entry never changes once it is there.
        private static readonly KnownKey?[] s_knownKeys = new KnownKey?[256];

        private sealed record KnownKey(byte[] Bytes, string Text);

        public sealed class ParseException : FormatException
        {
            internal ParseException(string code) : base($"Invalid LLSD binary: {code}.")
            {
            }
        }

        /// <summary>True when the payload starts with a binary LLSD header such as `&lt;?llsd/binary?&gt;`.</summary>
        public static bool IsBinary(ReadOnlySpan<byte> payload)
        {
            if (payload.Length == 0 || payload[0] != (byte)'<')
            {
                return payload.Length > 0 && payload[0] is (byte)'{' or (byte)'[' or (byte)'!' or (byte)'i' or (byte)'r' or (byte)'s' or (byte)'u';
            }

            var limit = Math.Min(payload.Length, 32);
            var line = payload[..limit];
            var newline = line.IndexOf((byte)'\n');
            if (newline < 0)
            {
                return false;
            }

            var header = Encoding.ASCII.GetString(line[..newline]);
            return header.Contains("binary", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Parses one binary LLSD value, skipping the optional header line when present.</summary>
        public static LlsdXml.Value Read(ReadOnlySpan<byte> payload)
        {
            var value = ReadPrefix(payload, out var bytesRead);
            if (bytesRead != payload.Length)
            {
                throw new ParseException("TrailingBytes");
            }

            return value;
        }

        /// <summary>
        /// As <see cref="Read(ReadOnlySpan{byte})"/>, but every binary value in the result is a slice of
        /// <paramref name="payload"/> instead of a copy. The caller keeps the payload's memory alive and unchanged
        /// for as long as it reads those values: a decoder that parses a rented buffer, reads the binaries and
        /// then returns the buffer copies nothing.
        /// </summary>
        public static LlsdXml.Value ReadShared(ReadOnlyMemory<byte> payload)
        {
            var value = ReadPrefix(payload.Span, out var bytesRead, payload);
            if (bytesRead != payload.Length)
            {
                throw new ParseException("TrailingBytes");
            }

            return value;
        }

        /// <summary>Parses the first binary LLSD value and reports its byte length for container formats with trailing blocks.</summary>
        public static LlsdXml.Value ReadPrefix(ReadOnlySpan<byte> payload, out int bytesRead)
        {
            return ReadPrefix(payload, out bytesRead, default);
        }

        // With a non-empty shared memory (the same bytes as payload), binary values are slices of it.
        private static LlsdXml.Value ReadPrefix(ReadOnlySpan<byte> payload, out int bytesRead, ReadOnlyMemory<byte> shared)
        {
            var offset = 0;
            if (payload.Length > 0 && payload[0] == (byte)'<')
            {
                var newline = payload.IndexOf((byte)'\n');
                if (newline < 0)
                {
                    throw new ParseException("MissingHeaderNewline");
                }

                var header = Encoding.ASCII.GetString(payload[..newline]);
                if (header.Contains("binary", StringComparison.OrdinalIgnoreCase) == false)
                {
                    throw new ParseException("NotBinaryHeader");
                }

                offset = newline + 1;
            }

            var value = ReadValue(payload, ref offset, 0, shared);
            bytesRead = offset;
            return value;
        }

        private static LlsdXml.Value ReadValue(ReadOnlySpan<byte> payload, ref int offset, int depth, ReadOnlyMemory<byte> shared)
        {
            if (depth > MaxDepth)
            {
                throw new ParseException("TooDeep");
            }

            var tag = Take(payload, ref offset, 1)[0];
            return tag switch
            {
                (byte)'{' => ReadMap(payload, ref offset, depth, shared),
                (byte)'[' => ReadArray(payload, ref offset, depth, shared),
                (byte)'!' => new LlsdXml.Undefined(),
                (byte)'1' => new LlsdXml.Scalar<bool>(true),
                (byte)'0' => new LlsdXml.Scalar<bool>(false),
                (byte)'i' => new LlsdXml.Scalar<int>(unchecked((int)BinaryPrimitives.ReadUInt32BigEndian(Take(payload, ref offset, 4)))),
                (byte)'r' => new LlsdXml.Scalar<double>(BinaryPrimitives.ReadDoubleBigEndian(Take(payload, ref offset, 8))),
                (byte)'d' => ReadDate(payload, ref offset),
                (byte)'u' => new LlsdXml.Scalar<Guid>(new Guid(Take(payload, ref offset, 16), bigEndian: true)),
                (byte)'s' => new LlsdXml.Scalar<string>(ReadString(payload, ref offset)),
                (byte)'l' => new LlsdXml.Scalar<Uri>(new Uri(ReadString(payload, ref offset), UriKind.RelativeOrAbsolute)),
                (byte)'b' => ReadBinary(payload, ref offset, shared),
                _ => throw new ParseException("UnknownTag"),
            };
        }

        private static LlsdXml.Scalar<ReadOnlyMemory<byte>> ReadBinary(ReadOnlySpan<byte> payload, ref int offset, ReadOnlyMemory<byte> shared)
        {
            var length = (int)BinaryPrimitives.ReadUInt32BigEndian(Take(payload, ref offset, 4));
            var start = offset;
            var bytes = Take(payload, ref offset, length);
            return new LlsdXml.Scalar<ReadOnlyMemory<byte>>(shared.IsEmpty == true ? bytes.ToArray() : shared.Slice(start, length));
        }

        private static LlsdXml.Scalar<DateTimeOffset> ReadDate(ReadOnlySpan<byte> payload, ref int offset)
        {
            var seconds = BinaryPrimitives.ReadDoubleLittleEndian(Take(payload, ref offset, 8));
            if (!double.IsFinite(seconds)
                || seconds < (DateTimeOffset.MinValue - DateTimeOffset.UnixEpoch).TotalSeconds
                || seconds >= (DateTimeOffset.MaxValue - DateTimeOffset.UnixEpoch).TotalSeconds)
            {
                throw new ParseException("InvalidDate");
            }

            return new LlsdXml.Scalar<DateTimeOffset>(DateTimeOffset.UnixEpoch.AddSeconds(seconds));
        }

        private static LlsdXml.Map ReadMap(ReadOnlySpan<byte> payload, ref int offset, int depth, ReadOnlyMemory<byte> shared)
        {
            var count = BinaryPrimitives.ReadUInt32BigEndian(Take(payload, ref offset, 4));
            if (count > 1_000_000)
            {
                throw new ParseException("MapTooLarge");
            }

            var entries = new Dictionary<string, LlsdXml.Value>((int)count, StringComparer.Ordinal);
            for (var index = 0; index < count; index++)
            {
                if (Take(payload, ref offset, 1)[0] != (byte)'k')
                {
                    throw new ParseException("MissingMapKey");
                }

                var key = ReadKey(payload, ref offset);
                entries[key] = ReadValue(payload, ref offset, depth + 1, shared);
            }

            if (Take(payload, ref offset, 1)[0] != (byte)'}')
            {
                throw new ParseException("MissingMapTerminator");
            }

            return new LlsdXml.Map(entries);
        }

        private static LlsdXml.Array ReadArray(ReadOnlySpan<byte> payload, ref int offset, int depth, ReadOnlyMemory<byte> shared)
        {
            var count = BinaryPrimitives.ReadUInt32BigEndian(Take(payload, ref offset, 4));
            if (count > 1_000_000)
            {
                throw new ParseException("ArrayTooLarge");
            }

            var items = new List<LlsdXml.Value>((int)count);
            for (var index = 0; index < count; index++)
            {
                items.Add(ReadValue(payload, ref offset, depth + 1, shared));
            }

            if (Take(payload, ref offset, 1)[0] != (byte)']')
            {
                throw new ParseException("MissingArrayTerminator");
            }

            return new LlsdXml.Array(items);
        }

        private static string ReadString(ReadOnlySpan<byte> payload, ref int offset)
        {
            var length = BinaryPrimitives.ReadUInt32BigEndian(Take(payload, ref offset, 4));
            var bytes = Take(payload, ref offset, (int)length);
            return s_strictUtf8.GetString(bytes);
        }

        private static string ReadKey(ReadOnlySpan<byte> payload, ref int offset)
        {
            var length = BinaryPrimitives.ReadUInt32BigEndian(Take(payload, ref offset, 4));
            var bytes = Take(payload, ref offset, (int)length);
            if (bytes.Length > LongestKnownKey)
            {
                return s_strictUtf8.GetString(bytes);
            }

            var hash = 2166136261u;
            foreach (var value in bytes)
            {
                hash = (hash ^ value) * 16777619u;
            }

            ref var slot = ref s_knownKeys[(hash ^ (hash >> 16)) & 0xFF];
            if (Volatile.Read(ref slot) is { } known && bytes.SequenceEqual(known.Bytes))
            {
                return known.Text;
            }

            var text = s_strictUtf8.GetString(bytes);
            Volatile.Write(ref slot, new KnownKey(bytes.ToArray(), text));
            return text;
        }

        private static ReadOnlySpan<byte> Take(ReadOnlySpan<byte> payload, ref int offset, int count)
        {
            if (count < 0 || offset + count > payload.Length)
            {
                throw new ParseException("Truncated");
            }

            var slice = payload.Slice(offset, count);
            offset += count;
            return slice;
        }
    }
}
