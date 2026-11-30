using LibFopSLop.Client;
using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Fact]
        public async Task GenericMessageDispatchesExperienceUrlFloaterAndClassifiedClicks()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var experiences = client.Subscribe<ExperienceLogReceivedEvent>();
            using var floaters = client.Subscribe<UrlFloaterRequestedEvent>();
            using var clicks = client.Subscribe<ClassifiedClickThroughEvent>();
            var classified = Guid.Parse("aaaa0000-0000-0000-0000-000000000040");
            try
            {
                await grid.ConnectAsync(client, token);
                await using var experienceReader = experiences.ReadAllAsync(token).GetAsyncEnumerator(token);
                await using var floaterReader = floaters.ReadAllAsync(token).GetAsyncEnumerator(token);
                await using var clickReader = clicks.ReadAllAsync(token).GetAsyncEnumerator(token);

                var experienceInvoice = Guid.NewGuid();
                grid.Simulator.Send(MessageId.GenericMessage, 104,
                    SimMessages.GenericMessage(GridFixture.Agent, GridFixture.Session, "ExperienceEvent",
                        ["<llsd><map><key>Permission</key><integer>1</integer></map></llsd>", "Experience object", "Experience parcel"],
                        experienceInvoice), PacketFlags.Reliable);
                var experience = await ExpectEventAsync<ExperienceLogReceivedEvent>(experienceReader, item => item.PublicId == experienceInvoice);
                Assert.Equal(("Experience object", "Experience parcel"), (experience.ObjectName, experience.ParcelName));
                var entry = Assert.IsType<LlsdXml.Map>(experience.Entry);
                Assert.Equal(1, Assert.IsType<LlsdXml.Scalar<int>>(entry.Entries["Permission"]).Data);

                grid.Simulator.Send(MessageId.GenericMessage, 105,
                    SimMessages.GenericMessage(GridFixture.Agent, GridFixture.Session, "URLFloater",
                        ["<llsd><map><key>floater_title</key><string>Web</string><key>floater_url</key><string>https://example.invalid/page</string></map></llsd>"]),
                    PacketFlags.Reliable);
                var floater = await ExpectEventAsync<UrlFloaterRequestedEvent>(floaterReader, item => item.Floater == "Web");
                Assert.Equal("https://example.invalid/page", floater.Url);

                grid.Simulator.Send(MessageId.GenericMessage, 106,
                    SimMessages.GenericMessage(GridFixture.Agent, GridFixture.Session, "classifiedclickthrough",
                        [classified.ToString("D"), "3", "4", "5"]), PacketFlags.Reliable);
                var click = await ExpectEventAsync<ClassifiedClickThroughEvent>(clickReader, item => item.ClassifiedId == classified);
                Assert.Equal((3, 4, 5), (click.TeleportClicks, click.MapClicks, click.ProfileClicks));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }
    }
}
