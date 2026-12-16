using System.Buffers.Binary;
using System.Numerics;

namespace LibFopSLop.Protocol.Wire
{
    /// <summary>Extra parameter identifiers from LLNetworkData in llprimitive.h.</summary>
    public enum SimExtraParamType : ushort
    {
        Flexible = 0x10,
        Light = 0x20,
        Sculpt = 0x30,
        LightImage = 0x40,
        Mesh = 0x60,
        ExtendedMesh = 0x70,
        RenderMaterial = 0x80,
        ReflectionProbe = 0x90,
    }

    /// <summary>Light parameters as the viewer packs them: linear colour with intensity in alpha.</summary>
    public sealed record SimLightParams(byte Red, byte Green, byte Blue, byte Alpha, float Radius, float Cutoff, float Falloff);

    /// <summary>Flexible-path parameters. Tension, drag, gravity and wind are quantised to tenths on the wire.</summary>
    public sealed record SimFlexibleParams(int SimulateLod, float Tension, float AirFriction, float Gravity, float WindSensitivity, Vector3 UserForce);

    public sealed record SimSculptParams(Guid TextureId, byte SculptType);

    public sealed record SimLightImageParams(Guid TextureId, Vector3 Direction);

    public sealed record SimRenderMaterialEntry(byte Face, Guid MaterialId);

    public sealed record SimRenderMaterialParams(IReadOnlyList<SimRenderMaterialEntry> Entries);

    /// <summary>ExtendedMesh flags (LLExtendedMeshParams::ANIMATED_MESH_ENABLED_FLAG).</summary>
    public sealed record SimExtendedMeshParams(uint Flags)
    {
        public const uint AnimatedMeshEnabled = 0x1;
    }

    /// <summary>ReflectionProbe parameters; flags are box volume 0x1, dynamic 0x2 and mirror 0x4.</summary>
    public sealed record SimReflectionProbeParams(float Ambiance, float ClipDistance, byte Flags)
    {
        public const byte BoxVolume = 0x01;
        public const byte Dynamic = 0x02;
        public const byte Mirror = 0x04;
    }

    /// <summary>
    /// One ObjectExtraParams row: a single parameter type for one object, with <paramref name="InUse"/> false
    /// meaning the simulator cleared it. <paramref name="Params"/> holds only the decoded value for
    /// <paramref name="Type"/>; an unknown or undecodable payload leaves it empty.
    /// </summary>
    public sealed record SimObjectExtraParamUpdate(uint LocalId, SimExtraParamType Type, bool InUse, SimExtraParams Params);

    /// <summary>The extra parameters a full object update reported as in use. Absent entries are not in use.</summary>
    public sealed record SimExtraParams
    {
        public SimLightParams? Light { get; init; }
        public SimFlexibleParams? Flexible { get; init; }
        public SimSculptParams? Sculpt { get; init; }
        public SimLightImageParams? LightImage { get; init; }
        public SimExtendedMeshParams? ExtendedMesh { get; init; }
        public SimReflectionProbeParams? ReflectionProbe { get; init; }
        public SimRenderMaterialParams? RenderMaterial { get; init; }

        public bool IsEmpty => Light is null && Flexible is null && Sculpt is null && LightImage is null
            && ExtendedMesh is null && ReflectionProbe is null && RenderMaterial is null;

        public override string ToString()
        {
            return nameof(SimExtraParams);
        }
    }

    public static partial class SimMessages
    {
        private const int LightSize = 16;
        private const int FlexibleSize = 16;
        private const int SculptSize = 17;
        private const int LightImageSize = 28;
        private const int ExtendedMeshSize = 4;
        private const int ReflectionProbeSize = 9;
        private const int ExtraParamRowHeaderSize = sizeof(ushort) + sizeof(int);

        internal static byte[] ObjectExtraParams(Guid agent, Guid session, uint localId, SimExtraParamType type, bool inUse, ReadOnlySpan<byte> data)
        {
            const int PayloadOffset = BlockCountSize + sizeof(uint) + sizeof(ushort) + sizeof(byte) + sizeof(uint) + sizeof(byte);
            var body = AgentBody(agent, session, PayloadOffset + data.Length);
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.BlockCount(1); // ObjectData
            writer.UInt32(localId);
            writer.UInt16((ushort)type);
            writer.UInt8(inUse == true ? (byte)1 : (byte)0);
            writer.UInt32(checked((uint)data.Length));
            writer.UInt8(checked((byte)data.Length)); // ParamData Variable 1 byte length
            data.CopyTo(body.AsSpan(AgentDataSize + PayloadOffset));
            return body;
        }

        internal static byte[] EncodeLight(SimLightParams light)
        {
            var data = new byte[LightSize];
            data[0] = light.Red;
            data[1] = light.Green;
            data[2] = light.Blue;
            data[3] = light.Alpha;
            BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(4), light.Radius);
            BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(8), light.Cutoff);
            BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(12), light.Falloff);
            return data;
        }

        internal static byte[] EncodeFlexible(SimFlexibleParams flexible)
        {
            var data = new byte[FlexibleSize];
            var tension = QuantizeFlexible(flexible.Tension, 0, 10, "tension");
            var drag = QuantizeFlexible(flexible.AirFriction, 0, 10, "drag");
            var gravity = QuantizeFlexible(flexible.Gravity + 10, 0, 20, "gravity");
            var wind = QuantizeFlexible(flexible.WindSensitivity, 0, 10, "wind");
            var lodLowBit = (flexible.SimulateLod & 2) << 6;
            var lodHighBit = (flexible.SimulateLod & 1) << 7;
            data[0] = (byte)(tension | lodLowBit);
            data[1] = (byte)(drag | lodHighBit);
            data[2] = gravity;
            data[3] = wind;
            BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(4), flexible.UserForce.X);
            BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(8), flexible.UserForce.Y);
            BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(12), flexible.UserForce.Z);
            return data;
        }

        internal static byte[] EncodeSculpt(SimSculptParams sculpt)
        {
            var data = new byte[SculptSize];
            sculpt.TextureId.TryWriteBytes(data.AsSpan(0, 16), bigEndian: true, out _);
            data[16] = sculpt.SculptType;
            return data;
        }

        internal static byte[] EncodeLightImage(SimLightImageParams lightImage)
        {
            var data = new byte[LightImageSize];
            lightImage.TextureId.TryWriteBytes(data.AsSpan(0, 16), bigEndian: true, out _);
            BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(16), lightImage.Direction.X);
            BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(20), lightImage.Direction.Y);
            BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(24), lightImage.Direction.Z);
            return data;
        }

        internal static byte[] EncodeExtendedMesh(SimExtendedMeshParams extendedMesh)
        {
            var data = new byte[ExtendedMeshSize];
            BinaryPrimitives.WriteUInt32LittleEndian(data, extendedMesh.Flags);
            return data;
        }

        internal static byte[] EncodeReflectionProbe(SimReflectionProbeParams probe)
        {
            var data = new byte[ReflectionProbeSize];
            BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(0), probe.Ambiance);
            BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(4), probe.ClipDistance);
            data[8] = probe.Flags;
            return data;
        }

        private static byte QuantizeFlexible(float value, float minimum, float maximum, string name)
        {
            if (float.IsFinite(value) == false || value < minimum || value > maximum)
            {
                throw new ArgumentOutOfRangeException(name, value, "Flexible parameter is outside the viewer's range.");
            }

            return unchecked((byte)(value * 10.01f));
        }

        /// <summary>
        /// Reads the standalone ObjectExtraParams message: AgentData, a block count, then rows of
        /// (local id, param type, in-use flag, byte size, Variable-1 payload). Each payload is packed exactly like
        /// one entry of the full-update ExtraParams blob, so the same decoder handles it.
        /// </summary>
        internal static bool TryReadObjectExtraParams(ReadOnlySpan<byte> body, out SimObjectExtraParamUpdate[] updates)
        {
            updates = Array.Empty<SimObjectExtraParamUpdate>();
            if (body.Length < AgentDataSize + BlockCountSize)
            {
                return false;
            }

            var reader = new FieldReader(body[AgentDataSize..]);
            if (reader.TryBlockCount(out var count) == false)
            {
                return false;
            }

            var rows = new SimObjectExtraParamUpdate[count];
            for (var index = 0; index < count; index++)
            {
                if (reader.TryUInt32(out var localId) == false
                    || reader.TryUInt16(out var typeValue) == false
                    || reader.TryBool(out var inUse) == false
                    || reader.TryUInt32(out var size) == false
                    || reader.TryBinary8(out var data) == false
                    || size != (uint)data.Length)
                {
                    return false;
                }

                var type = (SimExtraParamType)typeValue;
                var parameters = TryReadExtraParams(SingleParamBlob(type, data), out var decoded) == true
                    ? decoded
                    : new SimExtraParams();
                rows[index] = new SimObjectExtraParamUpdate(localId, type, inUse, parameters);
            }

            updates = rows;
            return true;
        }

        private static byte[] SingleParamBlob(SimExtraParamType type, ReadOnlySpan<byte> data)
        {
            var blob = new byte[1 + ExtraParamRowHeaderSize + data.Length];
            blob[0] = 1;
            BinaryPrimitives.WriteUInt16LittleEndian(blob.AsSpan(1), (ushort)type);
            BinaryPrimitives.WriteInt32LittleEndian(blob.AsSpan(3), data.Length);
            data.CopyTo(blob.AsSpan(1 + ExtraParamRowHeaderSize));
            return blob;
        }

        internal static bool TryReadExtraParams(ReadOnlySpan<byte> data, out SimExtraParams extraParams)
        {
            extraParams = new SimExtraParams();
            if (data.IsEmpty == true)
            {
                return true;
            }

            var count = data[0];
            var tail = data[1..];
            SimLightParams? light = null;
            SimFlexibleParams? flexible = null;
            SimSculptParams? sculpt = null;
            SimLightImageParams? lightImage = null;
            SimExtendedMeshParams? extendedMesh = null;
            SimReflectionProbeParams? reflectionProbe = null;
            SimRenderMaterialParams? renderMaterial = null;
            for (var index = 0; index < count; index++)
            {
                if (tail.Length < ExtraParamRowHeaderSize)
                {
                    return false;
                }

                var type = (SimExtraParamType)BinaryPrimitives.ReadUInt16LittleEndian(tail);
                var length = BinaryPrimitives.ReadInt32LittleEndian(tail[2..]);
                tail = tail[ExtraParamRowHeaderSize..];
                if (length < 0 || length > tail.Length)
                {
                    return false;
                }

                var payload = tail[..length];
                tail = tail[length..];
                switch (type)
                {
                    case SimExtraParamType.Light when length == LightSize:
                        light = ReadLight(payload);
                        break;
                    case SimExtraParamType.Flexible when length == FlexibleSize:
                        flexible = ReadFlexible(payload);
                        break;
                    case SimExtraParamType.Sculpt when length == SculptSize:
                    case SimExtraParamType.Mesh when length == SculptSize:
                        sculpt = new SimSculptParams(new Guid(payload[..16], bigEndian: true), payload[16]);
                        break;
                    case SimExtraParamType.LightImage when length == LightImageSize:
                        lightImage = new SimLightImageParams(new Guid(payload[..16], bigEndian: true),
                            new Vector3(BinaryPrimitives.ReadSingleLittleEndian(payload[16..]),
                                BinaryPrimitives.ReadSingleLittleEndian(payload[20..]),
                                BinaryPrimitives.ReadSingleLittleEndian(payload[24..])));
                        break;
                    case SimExtraParamType.ExtendedMesh when length == ExtendedMeshSize:
                        extendedMesh = new SimExtendedMeshParams(BinaryPrimitives.ReadUInt32LittleEndian(payload));
                        break;
                    case SimExtraParamType.ReflectionProbe when length == ReflectionProbeSize:
                        reflectionProbe = new SimReflectionProbeParams(BinaryPrimitives.ReadSingleLittleEndian(payload), BinaryPrimitives.ReadSingleLittleEndian(payload[4..]), payload[8]);
                        break;
                    case SimExtraParamType.RenderMaterial:
                        if (length < 1 || length != 1 + payload[0] * 17)
                        {
                            // A malformed entry list only drops this parameter; the row's other parameters and the
                            // rest of the update still apply (the viewer unpacks each parameter on its own buffer).
                            break;
                        }
                        var entries = new SimRenderMaterialEntry[payload[0]];
                        for (var entry = 0; entry < entries.Length; entry++)
                        {
                            var offset = 1 + entry * 17;
                            entries[entry] = new SimRenderMaterialEntry(payload[offset], new Guid(payload.Slice(offset + 1, 16), bigEndian: true));
                        }
                        renderMaterial = new SimRenderMaterialParams(Array.AsReadOnly(entries));
                        break;
                }
            }

            extraParams = extraParams with
            {
                Light = light,
                Flexible = flexible,
                Sculpt = sculpt,
                LightImage = lightImage,
                ExtendedMesh = extendedMesh,
                ReflectionProbe = reflectionProbe,
                RenderMaterial = renderMaterial,
            };
            return true;
        }

        private static SimLightParams ReadLight(ReadOnlySpan<byte> payload)
        {
            return new SimLightParams(payload[0], payload[1], payload[2], payload[3],
                BinaryPrimitives.ReadSingleLittleEndian(payload[4..]),
                BinaryPrimitives.ReadSingleLittleEndian(payload[8..]),
                BinaryPrimitives.ReadSingleLittleEndian(payload[12..]));
        }

        private static SimFlexibleParams ReadFlexible(ReadOnlySpan<byte> payload)
        {
            var tension = payload[0] & 0x7f;
            var drag = payload[1] & 0x7f;
            var lodBits = ((payload[0] >> 6) & 2) | ((payload[1] >> 7) & 1);
            var gravity = payload[2];
            var wind = payload[3];
            var force = new Vector3(BinaryPrimitives.ReadSingleLittleEndian(payload[4..]),
                BinaryPrimitives.ReadSingleLittleEndian(payload[8..]),
                BinaryPrimitives.ReadSingleLittleEndian(payload[12..]));
            return new SimFlexibleParams(lodBits, tension / 10f, drag / 10f, (gravity / 10f) - 10f, wind / 10f, force);
        }
    }
}
