using System.Text;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed class ObjectBatchPackingTests
    {
        private static readonly Guid GroupId = new("11111111-2222-3333-4444-555555555555");

        [Fact]
        public void BatchEditMessagesPackOneRowPerRoot()
        {
            uint[] localIds = [43, 44, 45];
            AssertRows(SimMessages.ObjectGroup(GridFixture.Agent, GridFixture.Session, GroupId, localIds), localIds, headerSize: 16);

            var owner = SimMessages.ObjectOwner(GridFixture.Agent, GridFixture.Session, localIds, Guid.Empty, GroupId, bypassPermissions: true);
            using (var reader = new BinaryReader(new MemoryStream(owner), Encoding.UTF8))
            {
                reader.BaseStream.Position = 32;
                Assert.True(reader.ReadBoolean());
                Assert.Equal(Guid.Empty, new Guid(reader.ReadBytes(16), bigEndian: true));
                Assert.Equal(GroupId, new Guid(reader.ReadBytes(16), bigEndian: true));
                Assert.Equal(3, reader.ReadByte());
                Assert.Equal(localIds, Enumerable.Range(0, 3).Select(_ => reader.ReadUInt32()));
                Assert.Equal(owner.Length, reader.BaseStream.Position);
            }

            (uint, byte, bool, uint)[] changes = [(43, 8, true, 0x8000), (44, 8, true, 0x8000), (45, 16, false, 0x2000)];
            using (var reader = new BinaryReader(new MemoryStream(SimMessages.ObjectPermissions(GridFixture.Agent, GridFixture.Session, changes,
                overridePermissions: true)), Encoding.UTF8))
            {
                reader.BaseStream.Position = 32;
                Assert.True(reader.ReadBoolean());
                Assert.Equal(3, reader.ReadByte());
                foreach (var change in changes)
                {
                    Assert.Equal(change.Item1, reader.ReadUInt32());
                    Assert.Equal(change.Item2, reader.ReadByte());
                    Assert.Equal(change.Item3, reader.ReadBoolean());
                    Assert.Equal(change.Item4, reader.ReadUInt32());
                }

                Assert.Equal(32 + 1 + 1 + 3 * 10, reader.BaseStream.Position);
            }

            (uint, byte, int)[] sales = [(43, 2, 10), (44, 0, 0), (45, 1, 100)];
            using (var reader = new BinaryReader(new MemoryStream(SimMessages.ObjectSaleInfo(GridFixture.Agent, GridFixture.Session, sales)), Encoding.UTF8))
            {
                reader.BaseStream.Position = 32;
                Assert.Equal(3, reader.ReadByte());
                foreach (var sale in sales)
                {
                    Assert.Equal(sale.Item1, reader.ReadUInt32());
                    Assert.Equal(sale.Item2, reader.ReadByte());
                    Assert.Equal(sale.Item3, reader.ReadInt32());
                }

                Assert.Equal(32 + 1 + 3 * 9, reader.BaseStream.Position);
            }

            (uint, byte)[] clicks = [(43, 0), (44, 1), (45, 4)];
            using (var reader = new BinaryReader(new MemoryStream(SimMessages.ObjectClickAction(GridFixture.Agent, GridFixture.Session, clicks)), Encoding.UTF8))
            {
                reader.BaseStream.Position = 32;
                Assert.Equal(3, reader.ReadByte());
                foreach (var click in clicks)
                {
                    Assert.Equal(click.Item1, reader.ReadUInt32());
                    Assert.Equal(click.Item2, reader.ReadByte());
                }

                Assert.Equal(32 + 1 + 3 * 5, reader.BaseStream.Position);
            }

            (uint, bool)[] flags = [(43, true), (44, false), (45, true)];
            using (var reader = new BinaryReader(new MemoryStream(SimMessages.ObjectIncludeInSearch(GridFixture.Agent, GridFixture.Session, flags)), Encoding.UTF8))
            {
                reader.BaseStream.Position = 32;
                Assert.Equal(3, reader.ReadByte());
                foreach (var flag in flags)
                {
                    Assert.Equal(flag.Item1, reader.ReadUInt32());
                    Assert.Equal(flag.Item2, reader.ReadBoolean());
                }

                Assert.Equal(32 + 1 + 3 * 5, reader.BaseStream.Position);
            }
        }

        [Fact]
        public void BatchEditMessagesRejectEmptyAndOversizedRows()
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => SimMessages.ObjectGroup(GridFixture.Agent, GridFixture.Session, GroupId, []));
            Assert.Throws<ArgumentOutOfRangeException>(() => SimMessages.ObjectIncludeInSearch(GridFixture.Agent, GridFixture.Session,
                new (uint, bool)[256]));
            Assert.Throws<ArgumentOutOfRangeException>(() => SimMessages.ObjectSaleInfo(GridFixture.Agent, GridFixture.Session, new (uint, byte, int)[256]));
        }

        private static void AssertRows(byte[] body, uint[] localIds, int headerSize)
        {
            using var reader = new BinaryReader(new MemoryStream(body), Encoding.UTF8);
            reader.BaseStream.Position = 32 + headerSize;
            Assert.Equal(localIds.Length, reader.ReadByte());
            Assert.Equal(localIds, Enumerable.Range(0, localIds.Length).Select(_ => reader.ReadUInt32()));
            Assert.Equal(body.Length, reader.BaseStream.Position);
        }
    }
}
