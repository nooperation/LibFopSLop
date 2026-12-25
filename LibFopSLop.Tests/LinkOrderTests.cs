using LibFopSLop.Client;

namespace LibFopSLop.Tests
{
    public sealed class LinkOrderTests
    {
        private static readonly Guid[] s_id = [.. Enumerable.Range(1, 10).Select(static number => new Guid(number, 0, 0, new byte[8]))];

        [Fact]
        public void PartsOfAnObjectNotLinkedHereStayInTheOrderOfTheirLocalIds()
        {
            Assert.Equal([s_id[3], s_id[1]], new LinkOrder().Sort(s_id[0], [s_id[3], s_id[1]]));
        }

        [Fact]
        public void LaterPartsComeFirstEachWithItsOwnParts()
        {
            var order = new LinkOrder();
            order.Linked([s_id[0], s_id[2], s_id[1]], [[], [], []]);
            order.Linked([s_id[5], s_id[7], s_id[6]], [[], [], []]);
            var first = order.Sort(s_id[0], [s_id[1], s_id[2]]);
            Assert.Equal([s_id[2], s_id[1]], first);

            order.Linked([s_id[0], s_id[8], s_id[5]], [first, [], order.Sort(s_id[5], [s_id[6], s_id[7]])]);
            Assert.Equal(
                [s_id[8], s_id[5], s_id[7], s_id[6], s_id[2], s_id[1]],
                order.Sort(s_id[0], [s_id[1], s_id[2], s_id[5], s_id[6], s_id[7], s_id[8]]));
        }

        [Fact]
        public void PartsThatLeftAreForgottenAndUnknownOnesComeFirst()
        {
            var order = new LinkOrder();
            order.Linked([s_id[0], s_id[3], s_id[2], s_id[1]], [[], [], [], []]);
            Assert.Equal([s_id[9], s_id[3], s_id[1]], order.Sort(s_id[0], [s_id[1], s_id[3], s_id[9]]));
        }

        [Fact]
        public void TheNextPartIsTheRootWhenTheRootLeaves()
        {
            var order = new LinkOrder();
            order.Linked([s_id[0], s_id[3], s_id[2], s_id[1]], [[], [], [], []]);
            order.RootUnlinked(s_id[0], order.Sort(s_id[0], [s_id[1], s_id[2], s_id[3]]));
            Assert.Equal([s_id[2], s_id[1]], order.Sort(s_id[3], [s_id[1], s_id[2]]));
        }
    }
}
