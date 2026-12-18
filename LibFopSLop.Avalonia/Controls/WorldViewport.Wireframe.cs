using Avalonia;

namespace LibFopSLop.Avalonia.Controls
{
    /// <summary>
    /// Develop &gt; Render Tests &gt; Wireframe (official Ctrl+Shift+R, <c>gUseWireframe</c>). The official clears to 50%
    /// grey (llviewerdisplay.cpp:917-920,971-975,1238-1241), draws the deferred and post-deferred geometry with
    /// <c>glPolygonMode(GL_LINE)</c> (pipeline.cpp:4015,4138,4151,4282) and turns occlusion culling off
    /// (pipeline.cpp:1078). Here the main-view scene batches draw through <see cref="OpenGlApi.WireframeScope"/>'s
    /// mirrored line buffers; HUDs, shadows, probes and post effects are untouched. The sky is skipped so the grey
    /// clear shows (the official's sky dome is drawn as a handful of huge-triangle edges).
    /// </summary>
    public sealed partial class WorldViewport
    {
        public static readonly StyledProperty<bool> WireframeProperty =
            AvaloniaProperty.Register<WorldViewport, bool>(nameof(Wireframe));

        /// <summary>Latched once per frame on the render thread.</summary>
        private bool _wireframeFrame;

        public bool Wireframe
        {
            get => GetValue(WireframeProperty);
            set => SetValue(WireframeProperty, value);
        }

        internal bool WireframeActive => _wireframeFrame;

        internal int WireframeBufferCount { get; private set; }

        internal long WireframeLineBytes { get; private set; }

        private void BeginWireframeFrame(OpenGlApi api)
        {
            api.WireframeEnabled = Wireframe;
            _wireframeFrame = api.WireframeEnabled;
            WireframeBufferCount = api.WireframeBufferCount;
            WireframeLineBytes = _wireframeFrame ? api.WireframeLineBytes : 0;
        }
    }
}
