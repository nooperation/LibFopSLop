using LibFopSLop.Avalonia.World;
using LibFopSLop.Protocol;
using Xunit;

namespace LibFopSLop.Avalonia.Tests
{
    public sealed class SkyDensityEditorTests
    {
        private static LlsdXml.Map Layer(params (string Key, double Value)[] terms) =>
            new(terms.ToDictionary(term => term.Key, term => (LlsdXml.Value)new LlsdXml.Scalar<double>(term.Value), StringComparer.Ordinal));

        [Fact]
        public void MissingProfilesReadTheOfficialDefaults()
        {
            var frame = new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>());
            Assert.Equal(-1f / 8000f, WorldPersonalSky.Get(frame, "rayleigh_config/exp_scale"), 7);
            Assert.Equal(0.8f, WorldPersonalSky.Get(frame, "mie_config/anisotropy"), 6);
            Assert.Equal(-2f / 3f, WorldPersonalSky.Get(frame, "absorption_config/constant_term"), 6);
        }

        [Fact]
        public void EditingOneTermRewritesTheProfileAsOneClampedLayer()
        {
            var absorption = new LlsdXml.Array([
                Layer(("width", 25000), ("exp_term", 0), ("exp_scale", 0), ("linear_term", -1.0 / 25000), ("constant_term", -2.0 / 3)),
                Layer(("width", 0), ("exp_term", 0), ("exp_scale", 0), ("linear_term", -1.0 / 15000), ("constant_term", 8.0 / 3)),
            ]);
            var frame = new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>(StringComparer.Ordinal)
            {
                ["absorption_config"] = absorption,
                ["rayleigh_config"] = new LlsdXml.Array([Layer(("width", 0), ("exp_term", 1), ("exp_scale", -1.0 / 8000), ("linear_term", 0), ("constant_term", 0))]),
                ["gamma"] = new LlsdXml.Scalar<double>(1),
            });

            var edited = WorldPersonalSky.Set(frame, "absorption_config/exp_term", 0.25f);
            var layers = Assert.IsType<LlsdXml.Array>(edited.Entries["absorption_config"]);
            var layer = Assert.IsType<LlsdXml.Map>(Assert.Single(layers.Items));
            Assert.Equal(0.25, ((LlsdXml.Scalar<double>)layer.Entries["exp_term"]).Data, 6);
            // Negative linear/constant terms clamp to the 0..1 sliders, as the official read-back does.
            Assert.Equal(0.0, ((LlsdXml.Scalar<double>)layer.Entries["linear_term"]).Data, 6);
            Assert.Equal(0.0, ((LlsdXml.Scalar<double>)layer.Entries["constant_term"]).Data, 6);
            Assert.False(layer.Entries.ContainsKey("anisotropy"));
            Assert.Same(frame.Entries["gamma"], edited.Entries["gamma"]);

            var rayleigh = WorldPersonalSky.Set(frame, "rayleigh_config/linear_term", 0.000005f);
            var rayleighLayer = (LlsdXml.Map)((LlsdXml.Array)rayleigh.Entries["rayleigh_config"]).Items[0];
            Assert.Equal(1000.0, ((LlsdXml.Scalar<double>)rayleighLayer.Entries["width"]).Data);
            Assert.Equal(0.000005f, WorldPersonalSky.Get(rayleigh, "rayleigh_config/linear_term"), 9);
        }

        [Fact]
        public void MieAnisotropyIsKeptInTheMieLayer()
        {
            var frame = new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>());
            var edited = WorldPersonalSky.Set(frame, "mie_config/anisotropy", 1.2f);
            Assert.Equal(1.2f, WorldPersonalSky.Get(edited, "mie_config/anisotropy"), 6);
            Assert.Equal(-1f / 1200f, WorldPersonalSky.Get(edited, "mie_config/exp_scale"), 7);
        }
    }
}
