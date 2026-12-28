namespace LibFopSLop.Avalonia.Controls
{
    public sealed partial class WorldViewport
    {
        /// <summary>
        /// A/B switch for the world shader variants (renderer-todo A1). <c>LIBFOPSLOP_SHADER_VARIANTS=0</c>
        /// starts with them off; the <c>shaderVariants</c> diagnostics action toggles them live.
        /// </summary>
        public static bool ShaderVariantsEnabled { get; set; } =
            Environment.GetEnvironmentVariable("LIBFOPSLOP_SHADER_VARIANTS") != "0";

        private string? _shaderVariantStatus;
        private string? _multiDrawStatus;
        private int _standInProbeVersion = -1;

        /// <summary>
        /// Links the world program. With GL_CHROMIUM_bind_uniform_location every variant can have its uniforms at the same
        /// locations: then it is the quick stand-in of a <see cref="GlProgramVariantGroup"/>, which compiles what is needed while
        /// frames go on. Without it the whole program draws everything, and is waited for.
        /// </summary>
        private uint CreateWorldProgram(OpenGlApi api, string dialect, string vertexSource, string fragmentSource)
        {
            api.VariantGroup = null;
            _multiDrawStatus = api.ConfigureMultiDraw();
            var extensions = api.GetExtensions() ?? string.Empty;
            if (api.BindUniformLocationChromium is null
                || extensions.Contains("GL_CHROMIUM_bind_uniform_location", StringComparison.Ordinal) == false)
            {
                _shaderVariantStatus = "unavailable: no GL_CHROMIUM_bind_uniform_location";
                return CreateLinkedProgram(api, vertexSource, fragmentSource);
            }

            if (dialect.StartsWith("GLSL ES 3", StringComparison.Ordinal) == false)
            {
                _shaderVariantStatus = $"unavailable: dialect {dialect}";
                return CreateLinkedProgram(api, vertexSource, fragmentSource);
            }

            var parallel = extensions.Contains("GL_KHR_parallel_shader_compile", StringComparison.Ordinal);
            var locations = GlProgramVariantGroup.AssignLocations(vertexSource, fragmentSource);
            var program = CreateLinkedProgram(api, vertexSource, GlProgramVariantGroup.CreateStandInFragment(fragmentSource), locations);
            var group = new GlProgramVariantGroup(api, program, vertexSource, fragmentSource, locations, parallel);
            group.Enabled &= ShaderVariantsEnabled;
            api.VariantGroup = group;
            _shaderVariantStatus = parallel ? "installed (parallel compile)" : "installed";
            return program;
        }

        /// <summary>
        /// Reflection probes keep their pictures, and with them the simple shading of the stand-in. They are taken again once
        /// the programs they lacked are there.
        /// </summary>
        private void RecaptureStandInProbes(OpenGlApi api)
        {
            if (_standInProbeVersion < 0
                || api.VariantGroup is not { } group
                || group.ReadyVersion == _standInProbeVersion
                || group.NeedsStandIn())
            {
                return;
            }

            _standInProbeVersion = -1;
            Scene?.MarkProbesStale();
        }

        /// <summary>Diagnostics: turns the shader variants on or off without relinking anything.</summary>
        internal bool SetShaderVariantsEnabled(bool enabled, bool? sticky = null, bool? valueCompare = null)
        {
            ShaderVariantsEnabled = enabled;
            if (_api?.VariantGroup is { } group)
            {
                group.Enabled = enabled;
                if (sticky is { } policy)
                {
                    group.Sticky = policy;
                }

                if (valueCompare is { } compare)
                {
                    group.ValueCompare = compare;
                }

                return true;
            }

            return false;
        }

        /// <summary>Labels the following draws for the per-pass switch counters (GlProgramVariantGroup.PassNames).</summary>
        private static void SetVariantPassTag(OpenGlApi api, int tag)
        {
            if (api.VariantGroup is { } group)
            {
                group.PassTag = tag;
            }
        }

        private object ShaderVariantSnapshot() => new
        {
            status = _shaderVariantStatus,
            requested = ShaderVariantsEnabled,
            group = _api?.VariantGroup?.Snapshot(),
        };
    }
}
