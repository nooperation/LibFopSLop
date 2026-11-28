using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Fact]
        public async Task SimulatorNoticesPublishTypedEvents()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                using var urls = client.Subscribe<LoadUrlRequestedEvent>();
                await using var urlReader = urls.ReadAllAsync(token).GetAsyncEnumerator(token);
                using var downloads = client.Subscribe<FileDownloadRequestedEvent>();
                await using var downloadReader = downloads.ReadAllAsync(token).GetAsyncEnumerator(token);
                using var missing = client.Subscribe<ImageNotFoundEvent>();
                await using var missingReader = missing.ReadAllAsync(token).GetAsyncEnumerator(token);

                var owner = new Guid("11111111-2222-3333-4444-555555555555");
                var objectId = new Guid("66666666-7777-8888-9999-aaaaaaaaaaaa");
                var body = new List<byte>();
                AddString8(body, "Fixture object");
                body.AddRange(objectId.ToByteArray(bigEndian: true));
                body.AddRange(owner.ToByteArray(bigEndian: true));
                body.Add(0);
                AddString8(body, "Visit us");
                AddString8(body, "https://example.invalid/visit");
                grid.Simulator.Send(MessageId.LoadURL, 150, body.ToArray(), PacketFlags.None);
                Assert.True(await urlReader.MoveNextAsync());
                var url = urlReader.Current;
                Assert.Equal(("Fixture object", objectId, owner, false, "Visit us", "https://example.invalid/visit"),
                    (url.ObjectName, url.ObjectId, url.OwnerId, url.OwnerIsGroup, url.Message, url.Url));

                var downloadBody = new List<byte>();
                downloadBody.AddRange(GridFixture.Agent.ToByteArray(bigEndian: true));
                AddString8(downloadBody, "sim-file.dat");
                AddString8(downloadBody, "local.dat");
                grid.Simulator.Send(MessageId.InitiateDownload, 151, downloadBody.ToArray(), PacketFlags.None);
                Assert.True(await downloadReader.MoveNextAsync());
                Assert.Equal(("sim-file.dat", "local.dat"),
                    (downloadReader.Current.SimFilename, downloadReader.Current.ViewerFilename));

                // A download addressed to another agent must be ignored.
                var foreignBody = new List<byte>();
                foreignBody.AddRange(owner.ToByteArray(bigEndian: true));
                AddString8(foreignBody, "other.dat");
                AddString8(foreignBody, "other-local.dat");
                grid.Simulator.Send(MessageId.InitiateDownload, 152, foreignBody.ToArray(), PacketFlags.None);

                var imageId = new Guid("bbbbbbbb-cccc-dddd-eeee-ffffffffffff");
                grid.Simulator.Send(MessageId.ImageNotInDatabase, 153, imageId.ToByteArray(bigEndian: true), PacketFlags.None);
                Assert.True(await missingReader.MoveNextAsync());
                Assert.Equal(imageId, missingReader.Current.ImageId);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }
    }
}