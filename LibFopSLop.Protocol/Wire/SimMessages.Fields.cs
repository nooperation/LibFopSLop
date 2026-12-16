using System.Buffers.Binary;
using System.Numerics;
using System.Text;

namespace LibFopSLop.Protocol.Wire
{
    public static partial class SimMessages
    {
        private const int BlockCountSize = sizeof(byte);
        private const int VectorSize = 3 * sizeof(float);
        private const int Vector3dSize = 3 * sizeof(double);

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

            public void Float32(float value)
            {
                UInt32(BitConverter.SingleToUInt32Bits(value));
            }

            public void Quaternion(Quaternion value)
            {
                var normalized = System.Numerics.Quaternion.Normalize(value);
                if (normalized.W < 0)
                {
                    normalized = System.Numerics.Quaternion.Negate(normalized);
                }

                Vector(new Vector3(normalized.X, normalized.Y, normalized.Z));
            }

            public void Vector(Vector3 value)
            {
                WriteVector(_remaining, value);
                _remaining = _remaining[VectorSize..];
            }

            public void Double(double value)
            {
                BinaryPrimitives.WriteUInt64LittleEndian(_remaining, BitConverter.DoubleToUInt64Bits(value));
                _remaining = _remaining[sizeof(double)..];
            }

            public void Vector3d(double x, double y, double z)
            {
                Double(x);
                Double(y);
                Double(z);
            }

            public void String8(string value, bool terminateEmpty = false)
            {
                var count = StringPayloadSize(value, terminateEmpty);
                UInt8(checked((byte)count));
                WriteString(value, count);
            }

            public void String16(string value, bool terminateEmpty = false)
            {
                var count = StringPayloadSize(value, terminateEmpty);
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

            public void Binary8(scoped ReadOnlySpan<byte> value)
            {
                UInt8(checked((byte)value.Length));
                value.CopyTo(_remaining);
                _remaining = _remaining[value.Length..];
            }

            public void UInt16(ushort value)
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

            public bool TryVector(out Vector3 value)
            {
                value = default;
                if (TryFloat32(out var x) == false || TryFloat32(out var y) == false || TryFloat32(out var z) == false)
                {
                    return false;
                }

                value = new Vector3(x, y, z);
                return true;
            }

            public bool TryDouble(out double value)
            {
                var read = TryTake(sizeof(double), out var field);
                value = read ? BitConverter.UInt64BitsToDouble(BinaryPrimitives.ReadUInt64LittleEndian(field)) : default;
                return read;
            }

            public bool TryVector3d(out double x, out double y, out double z)
            {
                x = 0;
                y = 0;
                z = 0;
                if (TryDouble(out var readX) == false || TryDouble(out var readY) == false || TryDouble(out var readZ) == false)
                {
                    return false;
                }

                x = readX;
                y = readY;
                z = readZ;
                return true;
            }

            public bool TryPackedQuaternion(out Quaternion value)
            {
                value = default;
                if (TryUInt16(out var x) == false || TryUInt16(out var y) == false || TryUInt16(out var z) == false || TryUInt16(out var w) == false)
                {
                    return false;
                }

                // U16_to_F32(-1, 1) per component, including its zero snap, as the terse branch decodes it.
                var packed = new Quaternion(U16ToFloat(x, -1f, 1f), U16ToFloat(y, -1f, 1f), U16ToFloat(z, -1f, 1f), U16ToFloat(w, -1f, 1f));
                var lengthSquared = packed.LengthSquared();
                if (lengthSquared < 0.5f || lengthSquared > 1.5f)
                {
                    return false;
                }

                value = System.Numerics.Quaternion.Normalize(packed);
                return true;
            }

            public bool TryQuaternion(out Quaternion value)
            {
                value = default;
                if (TryVector(out var vector) == false || ReadObjectRotation(vector) is not { } rotation)
                {
                    return false;
                }

                value = rotation;
                return true;
            }

            public bool TryUInt16(out ushort value)
            {
                var read = TryTake(sizeof(ushort), out var field);
                value = read ? BinaryPrimitives.ReadUInt16LittleEndian(field) : default;
                return read;
            }

            public bool TryInt8(out sbyte value)
            {
                var read = TryUInt8(out var field);
                value = unchecked((sbyte)field);
                return read;
            }

            public bool TryInt16(out short value)
            {
                var read = TryUInt16(out var field);
                value = unchecked((short)field);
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

            public bool TryBytes16(out byte[] value)
            {
                var read = TryReadField(ref _remaining, 0, sizeof(ushort), out var field);
                value = read ? field.ToArray() : Array.Empty<byte>();
                return read;
            }

            public bool TryBinary8(out ReadOnlySpan<byte> value)
            {
                value = default;
                if (TryUInt8(out var length) == false || _remaining.Length < length)
                {
                    return false;
                }

                value = _remaining[..length];
                _remaining = _remaining[length..];
                return true;
            }

            public bool TryBinary16Data(out ReadOnlySpan<byte> value)
            {
                value = default;
                if (TryUInt16(out var length) == false || _remaining.Length < length)
                {
                    return false;
                }

                value = _remaining[..length];
                _remaining = _remaining[length..];
                return true;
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
