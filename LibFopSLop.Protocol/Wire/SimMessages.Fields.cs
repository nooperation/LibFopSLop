using System.Buffers.Binary;
using System.Numerics;
using System.Text;

namespace LibFopSLop.Protocol.Wire
{
    public static partial class SimMessages
    {
        private const int BlockCountSize = sizeof(byte);
        private const int VectorSize = 3 * sizeof(float);

        private static int StringPayloadSize(string value, bool terminateEmpty = false)
        {
            return value.Length == 0 && terminateEmpty == false ? 0 : Encoding.UTF8.GetByteCount(value) + 1;
        }

        private ref struct FieldWriter(Span<byte> body)
        {
            private Span<byte> _remaining = body;

            public void Guid(Guid value)
            {
                WriteGuid(_remaining, value);
                _remaining = _remaining[GuidSize..];
            }

            public void UInt8(byte value)
            {
                _remaining[0] = value;
                _remaining = _remaining[sizeof(byte)..];
            }

            public void Bool(bool value)
            {
                UInt8(value ? (byte)1 : (byte)0);
            }

            public void BlockCount(byte count)
            {
                UInt8(count);
            }

            public void UInt32(uint value)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(_remaining, value);
                _remaining = _remaining[sizeof(uint)..];
            }

            public void Int32(int value)
            {
                UInt32(unchecked((uint)value));
            }

            public void UInt64(ulong value)
            {
                BinaryPrimitives.WriteUInt64LittleEndian(_remaining, value);
                _remaining = _remaining[sizeof(ulong)..];
            }

            public void Vector(Vector3 value)
            {
                WriteVector(_remaining, value);
                _remaining = _remaining[VectorSize..];
            }

            public void String8(string value, bool terminateEmpty = false)
            {
                var count = StringPayloadSize(value, terminateEmpty);
                UInt8(checked((byte)count));
                WriteString(value, count);
            }

            public void String16(string value)
            {
                var count = StringPayloadSize(value);
                UInt16(checked((ushort)count));
                WriteString(value, count);
            }

            public void TerminatedUtf8String8(scoped ReadOnlySpan<byte> value)
            {
                UInt8(checked((byte)(value.Length + 1)));
                value.CopyTo(_remaining);
                _remaining[value.Length] = 0;
                _remaining = _remaining[(value.Length + 1)..];
            }

            public void Binary16(scoped ReadOnlySpan<byte> value)
            {
                UInt16(checked((ushort)value.Length));
                value.CopyTo(_remaining);
                _remaining = _remaining[value.Length..];
            }

            private void UInt16(ushort value)
            {
                BinaryPrimitives.WriteUInt16LittleEndian(_remaining, value);
                _remaining = _remaining[sizeof(ushort)..];
            }

            private void WriteString(string value, int count)
            {
                if (count != 0)
                {
                    Encoding.UTF8.GetBytes(value, _remaining[..(count - 1)]);
                    _remaining[count - 1] = 0;
                    _remaining = _remaining[count..];
                }
            }
        }

        private ref struct FieldReader(ReadOnlySpan<byte> body)
        {
            private ReadOnlySpan<byte> _remaining = body;

            public readonly int Remaining => _remaining.Length;
            public readonly bool AtEnd => _remaining.IsEmpty;

            public bool TryGuid(out Guid value)
            {
                var read = TryTake(GuidSize, out var field);
                value = read ? ReadGuid(field) : default;
                return read;
            }

            public bool TryUInt8(out byte value)
            {
                var read = TryTake(sizeof(byte), out var field);
                value = read ? field[0] : default;
                return read;
            }

            public bool TryBool(out bool value)
            {
                var read = TryUInt8(out var field);
                value = field != 0;
                return read;
            }

            public bool TryBlockCount(out byte count)
            {
                return TryUInt8(out count);
            }

            public bool TryUInt32(out uint value)
            {
                var read = TryTake(sizeof(uint), out var field);
                value = read ? BinaryPrimitives.ReadUInt32LittleEndian(field) : default;
                return read;
            }

            public bool TryInt32(out int value)
            {
                var read = TryUInt32(out var field);
                value = unchecked((int)field);
                return read;
            }

            public bool TryUInt64(out ulong value)
            {
                var read = TryTake(sizeof(ulong), out var field);
                value = read ? BinaryPrimitives.ReadUInt64LittleEndian(field) : default;
                return read;
            }

            public bool TryFloat32(out float value)
            {
                var read = TryUInt32(out var bits);
                value = BitConverter.UInt32BitsToSingle(bits);
                return read;
            }

            public bool TryString8(out string value)
            {
                return TryString(sizeof(byte), out value);
            }

            public bool TryString16(out string value)
            {
                return TryString(sizeof(ushort), out value);
            }

            public bool TrySkipString8()
            {
                return TryReadField(ref _remaining, 0, sizeof(byte), out _);
            }

            public bool TryBinary16(out int length)
            {
                var read = TryReadField(ref _remaining, 0, sizeof(ushort), out var field);
                length = field.Length;
                return read;
            }

            public bool TrySkip(int size)
            {
                return TryTake(size, out _);
            }

            private bool TryString(int prefixSize, out string value)
            {
                var read = TryReadField(ref _remaining, 0, prefixSize, out var field);
                value = read ? ReadString(field) : string.Empty;
                return read;
            }

            private bool TryTake(int size, out ReadOnlySpan<byte> field)
            {
                field = default;
                if (_remaining.Length < size)
                {
                    return false;
                }

                field = _remaining[..size];
                _remaining = _remaining[size..];
                return true;
            }
        }
    }
}
