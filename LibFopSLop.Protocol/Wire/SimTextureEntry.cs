using System.Buffers;
using System.Buffers.Binary;

namespace LibFopSLop.Protocol.Wire
{
    internal sealed class SimTextureEntryException(string code) : Exception(code)
    {
        public string Code { get; } = code;
    }

    /// <summary>One face of the legacy viewer texture-entry blob. Color channels are the viewer's RGBA bytes.</summary>
    internal readonly record struct SimTextureFace(
        Guid TextureId,
        byte Red,
        byte Green,
        byte Blue,
        byte Alpha,
        float ScaleS,
        float ScaleT,
        short OffsetS,
        short OffsetT,
        short Rotation,
        byte BumpShinyFullbright,
        byte MediaFlags,
        byte Glow,
        Guid MaterialId);

    /// <summary>Decodes and re-encodes the viewer's per-face texture-entry block (llprimitive.cpp packTEField/packTEMessage).</summary>
    internal static class SimTextureEntries
    {
        private const int MaximumFaces = 45;
        // LLTEContents::MAX_TE_BUFFER: longer blobs are truncated to one byte less before the terminator is added.
        private const int MaximumTextureEntryBuffer = 4096;
        private const int GuidSize = 16;
        // Face index byte plus UUID, color, scale S/T, offset S/T, rotation, bump, media, glow and material UUID.
        private const int SingleFaceEntrySize = 1 + GuidSize + 4 + (2 * 4) + (3 * 2) + 3 + GuidSize;

        /// <summary>
        /// Decodes the fixed single-face texture entry ObjectImage carries (LLTextureEntry::pack with a face
        /// header): the face index, then that face's full texture-entry fields.
        /// </summary>
        internal static bool TryDecodeSingleFace(ReadOnlySpan<byte> source, out int face, out SimTextureFace value)
        {
            face = 0;
            value = default;
            if (source.Length != SingleFaceEntrySize || source[0] >= MaximumFaces)
            {
                return false;
            }

            var fields = source[1..];
            value = new SimTextureFace(
                ReadGuid(fields),
                fields[16],
                fields[17],
                fields[18],
                fields[19],
                ReadSingle(fields[20..]),
                ReadSingle(fields[24..]),
                ReadInt16(fields[28..]),
                ReadInt16(fields[30..]),
                ReadInt16(fields[32..]),
                fields[34],
                fields[35],
                fields[36],
                ReadGuid(fields[37..]));
            face = source[0];
            return true;
        }

        /// <summary>
        /// Decodes a packed texture entry exactly as LLPrimitive::parseTEMessage/unpackTEMessage do: the blob is
        /// truncated to 4095 bytes and given a terminating zero; each field needs its value plus one following byte;
        /// a field list that runs out of bytes without its terminator simply ends; an absent or short material-id
        /// section leaves every material id zero; trailing bytes are ignored. Only a field that cannot be read at
        /// all throws, matching the viewer dropping the whole message.
        /// </summary>
        internal static SimTextureFace[] Decode(ReadOnlySpan<byte> source, int faceCount)
        {
            if (faceCount <= 0 || faceCount > MaximumFaces)
            {
                throw new SimTextureEntryException("TextureEntryFaceCountUnsupported");
            }

            if (source.IsEmpty)
            {
                throw Malformed();
            }

            var length = Math.Min(source.Length, MaximumTextureEntryBuffer - 1);
            var buffer = ArrayPool<byte>.Shared.Rent(length + 1);
            try
            {
                source[..length].CopyTo(buffer);
                buffer[length] = 0;
                ReadOnlySpan<byte> cursor = buffer.AsSpan(0, length + 1);
                var ids = new Guid[faceCount];
                var colors = new uint[faceCount];
                var scaleS = new float[faceCount];
                var scaleT = new float[faceCount];
                var offsetS = new short[faceCount];
                var offsetT = new short[faceCount];
                var rotation = new short[faceCount];
                var bump = new byte[faceCount];
                var media = new byte[faceCount];
                var glow = new byte[faceCount];
                var materials = new Guid[faceCount];
                if (ReadField(ref cursor, ids, GuidSize, ReadGuid) == false
                    || ReadField(ref cursor, colors, sizeof(uint), ReadColor) == false
                    || ReadField(ref cursor, scaleS, sizeof(float), ReadSingle) == false
                    || ReadField(ref cursor, scaleT, sizeof(float), ReadSingle) == false
                    || ReadField(ref cursor, offsetS, sizeof(short), ReadInt16) == false
                    || ReadField(ref cursor, offsetT, sizeof(short), ReadInt16) == false
                    || ReadField(ref cursor, rotation, sizeof(short), ReadInt16) == false
                    || ReadField(ref cursor, bump, sizeof(byte), ReadByte) == false
                    || ReadField(ref cursor, media, sizeof(byte), ReadByte) == false
                    || ReadField(ref cursor, glow, sizeof(byte), ReadByte) == false)
                {
                    throw Malformed();
                }

                if (cursor.IsEmpty || ReadField(ref cursor, materials, GuidSize, ReadGuid) == false)
                {
                    Array.Clear(materials);
                }

                var faces = new SimTextureFace[faceCount];
                for (var index = 0; index < faceCount; index++)
                {
                    faces[index] = new SimTextureFace(ids[index],
                        (byte)(colors[index] >> 24), (byte)(colors[index] >> 16), (byte)(colors[index] >> 8), (byte)colors[index],
                        scaleS[index], scaleT[index], offsetS[index], offsetT[index], rotation[index],
                        bump[index], media[index], glow[index], materials[index]);
                }

                return faces;
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
        }

        internal static byte[] Encode(IReadOnlyList<SimTextureFace> faces)
        {
            ArgumentNullException.ThrowIfNull(faces);
            if (faces.Count == 0 || faces.Count > MaximumFaces)
            {
                throw new SimTextureEntryException("TextureEntryFaceCountUnsupported");
            }

            var lastFace = faces.Count - 1;
            var ids = new Guid[faces.Count];
            var colors = new uint[faces.Count];
            var scaleS = new float[faces.Count];
            var scaleT = new float[faces.Count];
            var offsetS = new short[faces.Count];
            var offsetT = new short[faces.Count];
            var rotation = new short[faces.Count];
            var bump = new byte[faces.Count];
            var media = new byte[faces.Count];
            var glow = new byte[faces.Count];
            var materials = new Guid[faces.Count];
            for (var index = 0; index < faces.Count; index++)
            {
                var face = faces[index];
                ids[index] = face.TextureId;
                colors[index] = (uint)(face.Red << 24 | face.Green << 16 | face.Blue << 8 | face.Alpha);
                scaleS[index] = face.ScaleS;
                scaleT[index] = face.ScaleT;
                offsetS[index] = face.OffsetS;
                offsetT[index] = face.OffsetT;
                rotation[index] = face.Rotation;
                bump[index] = face.BumpShinyFullbright;
                media[index] = face.MediaFlags;
                glow[index] = face.Glow;
                materials[index] = face.MaterialId;
            }

            var writer = new ArrayBufferWriter<byte>(256);
            WriteField(writer, ids, lastFace, AppendGuid);
            AppendByte(writer, 0);
            WriteField(writer, colors, lastFace, AppendColor);
            AppendByte(writer, 0);
            WriteField(writer, scaleS, lastFace, AppendSingle);
            AppendByte(writer, 0);
            WriteField(writer, scaleT, lastFace, AppendSingle);
            AppendByte(writer, 0);
            WriteField(writer, offsetS, lastFace, AppendInt16);
            AppendByte(writer, 0);
            WriteField(writer, offsetT, lastFace, AppendInt16);
            AppendByte(writer, 0);
            WriteField(writer, rotation, lastFace, AppendInt16);
            AppendByte(writer, 0);
            WriteField(writer, bump, lastFace, AppendByteValue);
            AppendByte(writer, 0);
            WriteField(writer, media, lastFace, AppendByteValue);
            AppendByte(writer, 0);
            WriteField(writer, glow, lastFace, AppendByteValue);
            AppendByte(writer, 0);
            WriteField(writer, materials, lastFace, AppendGuid);
            return writer.WrittenSpan.ToArray();
        }

        /// <summary>unpack_TEField: a default value, then (index bits, value) groups until a zero bit field.</summary>
        private static bool ReadField<T>(ref ReadOnlySpan<byte> source, T[] target, int fieldSize, Func<ReadOnlySpan<byte>, T> read)
        {
            // Every value must be followed by at least one byte (the next group's bits or the terminator).
            if (source.Length < fieldSize + 1)
            {
                source = default;
                return false;
            }

            var value = read(source);
            source = source[fieldSize..];
            Array.Fill(target, value);
            while (source.IsEmpty == false)
            {
                var indexFlags = 0UL;
                byte bits;
                do
                {
                    if (source.IsEmpty)
                    {
                        return false;
                    }

                    bits = source[0];
                    source = source[1..];
                    indexFlags = (indexFlags << 7) | (uint)(bits & 0x7F);
                }
                while ((bits & 0x80) != 0);

                if (indexFlags == 0)
                {
                    break;
                }

                if (source.Length < fieldSize + 1)
                {
                    source = default;
                    return false;
                }

                value = read(source);
                source = source[fieldSize..];
                for (var index = 0; index < target.Length; index++)
                {
                    if ((indexFlags & (1UL << index)) != 0)
                    {
                        target[index] = value;
                    }
                }
            }

            return true;
        }

        private static void WriteField<T>(ArrayBufferWriter<byte> writer, T[] values, int lastFace, Action<ArrayBufferWriter<byte>, T> write)
        {
            var comparer = EqualityComparer<T>.Default;
            write(writer, values[lastFace]);
            for (var face = lastFace - 1; face >= 0; face--)
            {
                var alreadySent = false;
                for (var later = face + 1; later <= lastFace; later++)
                {
                    if (comparer.Equals(values[later], values[face]) == true)
                    {
                        alreadySent = true;
                        break;
                    }
                }
                if (alreadySent == true)
                {
                    continue;
                }

                var exceptionFaces = 0UL;
                for (var lower = face; lower >= 0; lower--)
                {
                    if (comparer.Equals(values[lower], values[face]) == true)
                    {
                        exceptionFaces |= 1UL << lower;
                    }
                }

                var groups = 1;
                for (var remaining = exceptionFaces >> 7; remaining != 0; remaining >>= 7)
                {
                    groups++;
                }

                for (var group = groups - 1; group >= 1; group--)
                {
                    AppendByte(writer, (byte)(((exceptionFaces >> (group * 7)) & 0x7F) | 0x80));
                }

                AppendByte(writer, (byte)(exceptionFaces & 0x7F));
                write(writer, values[face]);
            }
        }

        private static byte ReadByte(ReadOnlySpan<byte> source)
        {
            return source[0];
        }

        private static Guid ReadGuid(ReadOnlySpan<byte> source)
        {
            return new Guid(source[..GuidSize], bigEndian: true);
        }

        private static uint ReadColor(ReadOnlySpan<byte> source)
        {
            // The viewer stores each channel as 255 - value to make white an all-zero run.
            return (uint)((255 - source[0]) << 24 | (255 - source[1]) << 16 | (255 - source[2]) << 8 | (255 - source[3]));
        }

        private static float ReadSingle(ReadOnlySpan<byte> source)
        {
            return BinaryPrimitives.ReadSingleLittleEndian(source);
        }

        private static short ReadInt16(ReadOnlySpan<byte> source)
        {
            return BinaryPrimitives.ReadInt16LittleEndian(source);
        }

        private static void AppendGuid(ArrayBufferWriter<byte> writer, Guid value)
        {
            var span = writer.GetSpan(GuidSize);
            value.TryWriteBytes(span, bigEndian: true, out _);
            writer.Advance(GuidSize);
        }

        private static void AppendColor(ArrayBufferWriter<byte> writer, uint value)
        {
            var span = writer.GetSpan(sizeof(uint));
            span[0] = (byte)(255 - (byte)(value >> 24));
            span[1] = (byte)(255 - (byte)(value >> 16));
            span[2] = (byte)(255 - (byte)(value >> 8));
            span[3] = (byte)(255 - (byte)value);
            writer.Advance(sizeof(uint));
        }

        private static void AppendSingle(ArrayBufferWriter<byte> writer, float value)
        {
            BinaryPrimitives.WriteSingleLittleEndian(writer.GetSpan(sizeof(float)), value);
            writer.Advance(sizeof(float));
        }

        private static void AppendInt16(ArrayBufferWriter<byte> writer, short value)
        {
            BinaryPrimitives.WriteInt16LittleEndian(writer.GetSpan(sizeof(short)), value);
            writer.Advance(sizeof(short));
        }

        private static void AppendByteValue(ArrayBufferWriter<byte> writer, byte value)
        {
            AppendByte(writer, value);
        }

        private static void AppendByte(ArrayBufferWriter<byte> writer, byte value)
        {
            writer.GetSpan(1)[0] = value;
            writer.Advance(1);
        }

        private static SimTextureEntryException Malformed()
        {
            return new SimTextureEntryException("TextureEntryMalformed");
        }
    }
}
