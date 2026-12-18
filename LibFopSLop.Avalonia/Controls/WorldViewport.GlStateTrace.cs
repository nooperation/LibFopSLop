namespace LibFopSLop.Avalonia.Controls
{
    public sealed partial class WorldViewport
    {
        // Diagnostics GL state trace (off by default; the glStateTrace action). At a few checkpoints of the main scene
        // pass the real GL state is read back (glGetIntegerv is client-side state in ANGLE, no GPU sync) and each
        // distinct state string is counted, with the frames it was last seen on. It exists to find state that a
        // secondary pass (probe faces, mirror, shadows, bakes) leaves behind while the renderer's caches believe
        // otherwise.
        private const int GlStateCheckpoints = 3;
        private static readonly string[] s_glStateCheckpointNames = ["sceneStart", "alphaPreWater", "alphaPostWater"];
        private static readonly (string Name, uint Pname)[] s_glStateScalars =
        [
            ("blend", 0x0BE2),
            ("srcRgb", 0x80C9),
            ("dstRgb", 0x80C8),
            ("srcA", 0x80CB),
            ("dstA", 0x80CA),
            ("eqRgb", 0x8009),
            ("eqA", 0x883D),
            ("depthTest", 0x0B71),
            ("depthFunc", 0x0B74),
            ("depthMask", 0x0B72),
            ("cull", 0x0B44),
            ("cullMode", 0x0B45),
            ("frontFace", 0x0B46),
            ("stencil", 0x0B90),
            ("scissor", 0x0C11),
            ("polyOffset", 0x8037),
            ("alphaToCoverage", 0x809E),
            ("rasterizerDiscard", 0x8C89),
            ("drawFbo", 0x8CA6),
            ("program", 0x8B8D),
            ("vao", 0x85B5),
        ];

        private bool _glStateTraceEnabled;
        private readonly int[] _glStateScratch = new int[4];
        private readonly System.Text.StringBuilder _glStateBuilder = new();
        private readonly Dictionary<string, GlStateRecord> _glStates = new(StringComparer.Ordinal);
        private readonly long[] _glStateLastFrames = new long[GlStateCheckpoints];

        private sealed class GlStateRecord
        {
            public required int Checkpoint { get; init; }
            public long Count { get; set; }
            public long FirstFrame { get; init; }
            public long LastFrame { get; set; }
            public long[] RecentFrames { get; } = new long[8];
            public int RecentNext { get; set; }
        }

        /// <summary>Diagnostics: starts (clearing earlier results) or stops the GL state trace.</summary>
        public void SetGlStateTrace(bool enabled)
        {
            EnsureUiThread();
            _glStateTraceEnabled = enabled;
            if (enabled)
            {
                _glStates.Clear();
            }
        }

        private void TraceGlState(OpenGlApi api, int checkpoint)
        {
            if (_glStateTraceEnabled == false || api.GetIntegerv is not { } get)
            {
                return;
            }

            var builder = _glStateBuilder;
            builder.Clear();
            builder.Append(s_glStateCheckpointNames[checkpoint]);
            foreach (var (name, pname) in s_glStateScalars)
            {
                get(pname, out var value);
                builder.Append(' ').Append(name).Append('=').Append(value.ToString("x"));
            }

            if (api.GetIntegervArray is { } getArray)
            {
                Array.Clear(_glStateScratch);
                getArray(0x0C23, _glStateScratch);
                builder.Append(" colorMask=").Append(_glStateScratch[0]).Append(_glStateScratch[1]).Append(_glStateScratch[2]).Append(_glStateScratch[3]);
                getArray(0x0BA2, _glStateScratch);
                builder.Append(" viewport=").Append(_glStateScratch[2]).Append('x').Append(_glStateScratch[3]);
            }

            // The logical world program is served by variants; report which kind of program is current.
            builder.Append(" world=").Append(api.VariantGroup is { Bound: true } ? "variant" : "other");
            var key = builder.ToString();
            var frame = Interlocked.Read(ref _renderedFrames);
            if (_glStates.TryGetValue(key, out var record) == false)
            {
                if (_glStates.Count >= 256)
                {
                    return;
                }

                record = new GlStateRecord { Checkpoint = checkpoint, FirstFrame = frame };
                _glStates[key] = record;
            }

            record.Count++;
            record.LastFrame = frame;
            record.RecentFrames[record.RecentNext] = frame;
            record.RecentNext = (record.RecentNext + 1) % record.RecentFrames.Length;
            _glStateLastFrames[checkpoint] = frame;
        }

        internal object GlStateTraceSnapshot() => new
        {
            enabled = _glStateTraceEnabled,
            states = _glStates
                .OrderBy(pair => pair.Value.Checkpoint)
                .ThenByDescending(pair => pair.Value.Count)
                .Select(pair => new
                {
                    state = pair.Key,
                    count = pair.Value.Count,
                    firstFrame = pair.Value.FirstFrame,
                    lastFrame = pair.Value.LastFrame,
                    recentFrames = pair.Value.RecentFrames.Where(frame => frame > 0).OrderBy(frame => frame).ToArray(),
                })
                .ToArray(),
        };
    }
}
