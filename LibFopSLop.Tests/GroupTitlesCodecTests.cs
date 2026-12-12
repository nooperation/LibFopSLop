using System.Buffers.Binary;
using System.Text;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed class GroupTitlesCodecTests
    {
        [Fact]
        public void GroupTitlesReplyParsesTitlesAndRoleIds()
        {
            var agent = Guid.NewGuid();
            var group = Guid.NewGuid();
            var request = Guid.NewGuid();
            var memberRole = Guid.NewGuid();
            var ownerRole = Guid.NewGuid();
            var body = Build(
                agent,
                group,
                request,
                [("Member", memberRole, true), (string.Empty, Guid.NewGuid(), false), ("Owner", ownerRole, false)]);

            Assert.True(SimMessages.TryReadGroupTitles(body, agent, group, request, out var titles));
            Assert.Equal(2, titles.Length);
            Assert.Equal("Member", titles[0].Title);
            Assert.Equal(memberRole, titles[0].RoleId);
            Assert.True(titles[0].Selected);
            Assert.Equal("Owner", titles[1].Title);
            Assert.Equal(ownerRole, titles[1].RoleId);
            Assert.False(titles[1].Selected);
        }

        private static byte[] Build(Guid agent, Guid group, Guid request, IReadOnlyList<(string Title, Guid RoleId, bool Selected)> rows)
        {
            using var stream = new MemoryStream();
            WriteGuid(stream, agent);
            WriteGuid(stream, group);
            WriteGuid(stream, request);
            stream.WriteByte((byte)rows.Count);
            foreach (var (title, roleId, selected) in rows)
            {
                // Variable 1: a one-byte length that includes the NUL terminator.
                var bytes = Encoding.UTF8.GetBytes(title);
                stream.WriteByte((byte)(bytes.Length + 1));
                stream.Write(bytes);
                stream.WriteByte(0);
                WriteGuid(stream, roleId);
                stream.WriteByte(selected ? (byte)1 : (byte)0);
            }

            return stream.ToArray();
        }

        private static void WriteGuid(Stream stream, Guid value)
        {
            Span<byte> buffer = stackalloc byte[16];
            value.TryWriteBytes(buffer, bigEndian: true, out _);
            stream.Write(buffer);
        }
    }
}
