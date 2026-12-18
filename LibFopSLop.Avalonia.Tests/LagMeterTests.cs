using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Tests
{
    public sealed class LagMeterTests
    {
        private static LagMeterInputs Inputs(
            bool focus = true, double? frameMs = 16, float drawDistance = 64, int textures = 0,
            double loss = 0, double? ping = 80, Dictionary<uint, float>? sim = null)
        {
            return new LagMeterInputs(focus, frameMs, drawDistance, textures, loss, ping, sim ?? new Dictionary<uint, float> { [4] = 10f });
        }

        [Fact]
        public void HealthyInputsAreAllNormal()
        {
            var reading = LagMeter.Evaluate(Inputs());
            Assert.All(new[] { reading.Client, reading.Network, reading.Server }, row => Assert.Equal(LagLevel.Normal, row.Level));
        }

        [Fact]
        public void ClientThresholdsAndCausesFollowTheFloater()
        {
            Assert.Equal("Normal, window in background", LagMeter.Evaluate(Inputs(focus: false, frameMs: 500)).Client.Text);
            var warning = LagMeter.Evaluate(Inputs(frameMs: 80, drawDistance: 256)).Client;
            Assert.Equal((LagLevel.Warning, "Client frame rate between 10 and 15", "Possible cause: Draw distance set too high"), (warning.Level, warning.Text, warning.Cause));
            var critical = LagMeter.Evaluate(Inputs(frameMs: 120, textures: 5)).Client;
            Assert.Equal((LagLevel.Critical, "Possible cause: Images loading"), (critical.Level, critical.Cause));
            Assert.Equal("Possible cause: Too many complex objects in scene", LagMeter.Evaluate(Inputs(frameMs: 120)).Client.Cause);
        }

        [Fact]
        public void NetworkPrefersLossThenPing()
        {
            Assert.Equal("Connection is dropping over 10% of packets", LagMeter.Evaluate(Inputs(loss: 12, ping: 900)).Network.Text);
            Assert.Equal("Connection ping time is over 600 ms", LagMeter.Evaluate(Inputs(ping: 700)).Network.Text);
            Assert.Equal("Connection is dropping 5%-10% of packets", LagMeter.Evaluate(Inputs(loss: 6, ping: 400)).Network.Text);
            Assert.Equal("Connection ping time is 300-600 ms", LagMeter.Evaluate(Inputs(ping: 400)).Network.Text);
            // A slow client frame makes ping unreliable: the light changes but no blame is given.
            var slow = LagMeter.Evaluate(Inputs(ping: 400, frameMs: 350)).Network;
            Assert.Equal((LagLevel.Warning, string.Empty), (slow.Level, slow.Text));
        }

        [Fact]
        public void ServerCauseNamesTheFirstSlowProcess()
        {
            var sim = new Dictionary<uint, float> { [4] = 60f, [7] = 5f, [10] = 25f };
            var row = LagMeter.Evaluate(Inputs(sim: sim)).Server;
            Assert.Equal((LagLevel.Critical, "Simulator framerate below 20", "Possible Cause: Too many scripted objects"), (row.Level, row.Text, row.Cause));
            var warning = LagMeter.Evaluate(Inputs(sim: new Dictionary<uint, float> { [4] = 40f })).Server;
            Assert.Equal((LagLevel.Warning, "Possible Cause: Simulator load too heavy"), (warning.Level, warning.Cause));
        }
    }
}
