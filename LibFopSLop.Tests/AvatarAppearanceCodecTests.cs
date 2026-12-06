using System.Buffers.Binary;
using System.Numerics;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed class AvatarAppearanceCodecTests
    {
        private static readonly Guid s_agent = Guid.Parse("11111111-2222-3333-4444-555555555555");
        private static readonly Guid s_attachment = Guid.Parse("66666666-7777-8888-9999-AAAAAAAAAAAA");

        [Fact]
        public void SelfAppearanceExposesVersionFlagsHoverHeightAndAttachments()
        {
            var body = Appearance(new Vector3(0, 0, 0.75f), (s_attachment, (byte)5));

            Assert.True(SimMessages.TryReadSelfAppearance(body, s_agent, out var appearance));
            Assert.Equal(1, appearance.AppearanceVersion);
            Assert.Equal(77, appearance.CofVersion);
            Assert.Equal(0x0000_002Au, appearance.Flags);
            Assert.Equal(new Vector3(0, 0, 0.75f), appearance.HoverHeight);
            Assert.Equal(new byte[] { 0x7F }, appearance.TextureEntry.ToArray());
            Assert.Equal(new byte[] { 1, 2 }, appearance.VisualParameters.ToArray());
            var attachment = Assert.Single(appearance.Attachments);
            Assert.Equal(s_attachment, attachment.ObjectId);
            Assert.Equal(5, attachment.AttachmentPoint);
        }

        [Fact]
        public void SelfAppearanceWithoutOptionalBlocksStillParses()
        {
            var body = Appearance(null, null);

            Assert.True(SimMessages.TryReadSelfAppearance(body, s_agent, out var appearance));
            Assert.Null(appearance.HoverHeight);
            Assert.Empty(appearance.Attachments);
        }

        [Fact]
        public void SelfAppearanceResolvesVersionFromTheFieldOrFallsBackToOne()
        {
            // resolve_appearance_version treats 0 as absent and rejects anything above 1.
            Assert.False(SimMessages.TryReadSelfAppearance(Appearance(null, null, appearanceVersion: 2), s_agent, out _));
            Assert.True(SimMessages.TryReadSelfAppearance(Appearance(null, null, appearanceVersion: 0), s_agent, out var zero));
            Assert.Equal((1, 77), (zero.AppearanceVersion, zero.CofVersion));

            // An older sender that stops after the visual params defaults to version 1 with an unknown COF.
            var body = Appearance(null, null);
            // Sender(17) + TextureEntry ushort length and byte (3) + visual param count and two values (3).
            var withoutData = body.AsSpan(0, 23).ToArray();
            Assert.True(SimMessages.TryReadSelfAppearance(withoutData, s_agent, out var legacy));
            Assert.Equal((1, -1), (legacy.AppearanceVersion, legacy.CofVersion));
            Assert.Null(legacy.HoverHeight);
            Assert.Empty(legacy.Attachments);
        }

        [Fact]
        public void AvatarAppearanceDiscardsNullAttachmentRowsAndReadsOtherAvatars()
        {
            var body = Appearance(null, (Guid.Empty, (byte)5));
            Assert.True(SimMessages.TryReadAvatarAppearance(body, out var sender, out var peer));
            Assert.Equal(s_agent, sender);
            Assert.Empty(peer.Attachments);
            Assert.False(SimMessages.TryReadSelfAppearance(body, Guid.NewGuid(), out _));
        }

        [Fact]
        public void SelfAppearanceRequiresMoreThanOneVisualParameter()
        {
            // llvoavatar.cpp ignores an appearance message with no reliable parameter set.
            Assert.False(SimMessages.TryReadSelfAppearance(Appearance(null, null, parameterCount: 1), s_agent, out _));
        }

        [Fact]
        public void SelfAppearanceRequiresTheRequestedAgentAndWholeBody()
        {
            var body = Appearance(new Vector3(0, 0, 0.5f), (s_attachment, (byte)5));

            Assert.False(SimMessages.TryReadSelfAppearance(body, Guid.NewGuid(), out _));
            Assert.False(SimMessages.TryReadSelfAppearance(body.AsSpan(0, body.Length - 1), s_agent, out _));
            Assert.False(SimMessages.TryReadSelfAppearance(body.AsSpan(0, 20), s_agent, out _));
        }

        private static byte[] Appearance(Vector3? hover, (Guid Item, byte Point)? attachment, byte appearanceVersion = 1, byte parameterCount = 2)
        {
            var body = new List<byte>();
            body.AddRange(s_agent.ToByteArray(bigEndian: true));
            body.Add(0);
            body.Add(1);
            body.Add(0);
            body.Add(0x7F);
            body.Add(parameterCount);
            for (var parameter = 0; parameter < parameterCount; parameter++)
            {
                body.Add((byte)(parameter + 1));
            }

            body.Add(1);
            body.Add(appearanceVersion);
            var cofVersion = new byte[sizeof(int)];
            BinaryPrimitives.WriteInt32LittleEndian(cofVersion, 77);
            body.AddRange(cofVersion);
            var flags = new byte[sizeof(uint)];
            BinaryPrimitives.WriteUInt32LittleEndian(flags, 0x2A);
            body.AddRange(flags);
            if (hover is { } offset)
            {
                body.Add(1);
                foreach (var component in new[] { offset.X, offset.Y, offset.Z })
                {
                    var value = new byte[sizeof(float)];
                    BinaryPrimitives.WriteSingleLittleEndian(value, component);
                    body.AddRange(value);
                }
            }
            else if (attachment is not null)
            {
                // A following variable block requires the empty hover block's zero count.
                body.Add(0);
            }

            if (attachment is { } row)
            {
                body.Add(1);
                body.AddRange(row.Item.ToByteArray(bigEndian: true));
                body.Add(row.Point);
            }

            return body.ToArray();
        }
    }
}
