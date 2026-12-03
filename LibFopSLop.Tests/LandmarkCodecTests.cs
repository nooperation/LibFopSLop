using System.Numerics;
using System.Text;
using LibFopSLop.Protocol;

namespace LibFopSLop.Tests
{
    public sealed class LandmarkCodecTests
    {
        [Fact]
        public void VersionTwoReadsRegionAndLocalPosition()
        {
            var asset = Encoding.UTF8.GetBytes(
                "Landmark version 2\nregion_id 3c75a4d6-bdf1-265b-fa88-7b35812f3c75\nlocal_pos 128.5 64.25 25\n");

            var landmark = LandmarkCodec.Decode(asset);

            Assert.Equal(Guid.Parse("3c75a4d6-bdf1-265b-fa88-7b35812f3c75"), landmark.RegionId);
            Assert.Equal(new Vector3(128.5f, 64.25f, 25f), landmark.LocalPosition);
            Assert.Null(landmark.GlobalPosition);
            Assert.True(landmark.IsRegionLocal);
        }

        [Fact]
        public void VersionOneReadsGlobalPosition()
        {
            var asset = Encoding.UTF8.GetBytes("Landmark version 1\nposition 256128.5 256064.25 25\n\0");

            var landmark = LandmarkCodec.Decode(asset);

            Assert.Equal(new Vector3(256128.5f, 256064.25f, 25f), landmark.GlobalPosition);
            Assert.Null(landmark.LocalPosition);
            Assert.Equal(Guid.Empty, landmark.RegionId);
        }

        [Theory]
        [InlineData("")]
        [InlineData("Not a landmark")]
        [InlineData("Landmark version 3\n")]
        [InlineData("Landmark version 2\nregion_id not-a-guid\nlocal_pos 1 2 3\n")]
        [InlineData("Landmark version 2\nregion_id 3c75a4d6-bdf1-265b-fa88-7b35812f3c75\n")]
        [InlineData("Landmark version 1\nposition 1 2\n")]
        public void MalformedAssetsAreRejected(string text)
        {
            Assert.Throws<FormatException>(() => LandmarkCodec.Decode(Encoding.UTF8.GetBytes(text)));
        }
    }
}
