namespace LibFopSLop.Avalonia.Controls
{
    public partial class WorldViewport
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
        /// Links the world program. With GL_CHROMIUM_bind_uniform_location or GLES 3.1 every variant can have its uniforms at the
        /// same locations: then it is the quick stand-in of a <see cref="GlProgramVariantGroup"/>, which compiles what is needed while
        /// frames go on. Without it the whole program draws everything, and is waited for.
        /// </summary>
        private uint CreateWorldProgram(OpenGlApi api, string dialect, string vertexSource, string fragmentSource)
        {
            api.VariantGroup = null;
            _multiDrawStatus = api.ConfigureMultiDraw();
            var extensions = api.GetExtensions() ?? string.Empty;
            var version = api.GetVersion() ?? string.Empty;
            var numbersInSource = api.BindUniformLocationChromium is null
                || extensions.Contains("GL_CHROMIUM_bind_uniform_location", StringComparison.Ordinal) == false;
            if (numbersInSource && HasUniformLocationsInSource(version) == false)
            {
                _shaderVariantStatus = $"unavailable: no GL_CHROMIUM_bind_uniform_location, {version}";
                return CreateLinkedProgram(api, vertexSource, fragmentSource);
            }

            if (dialect.StartsWith("GLSL ES 3", StringComparison.Ordinal) == false)
            {
                _shaderVariantStatus = $"unavailable: dialect {dialect}";
                return CreateLinkedProgram(api, vertexSource, fragmentSource);
            }

            var parallel = extensions.Contains("GL_KHR_parallel_shader_compile", StringComparison.Ordinal);
            var locations = GlProgramVariantGroup.AssignLocations(vertexSource, fragmentSource);
            var standInFragment = GlProgramVariantGroup.CreateStandInFragment(fragmentSource);
            uint program;
            if (numbersInSource)
            {
                try
                {
                    program = CreateLinkedProgram(
                        api, GlProgramVariantGroup.NumberUniforms(vertexSource, locations), GlProgramVariantGroup.NumberUniforms(standInFragment, locations));
                }
                catch (NotSupportedException exception)
                {
                    _shaderVariantStatus = $"unavailable: {exception.Message}";
                    return CreateLinkedProgram(api, vertexSource, fragmentSource);
                }
            }
            else
            {
                program = CreateLinkedProgram(api, vertexSource, standInFragment, locations);
            }

            var builder = parallel ? null : GlProgramBuilder.TryStart(SurfaceContext);
            var group = new GlProgramVariantGroup(api, program, vertexSource, fragmentSource, locations, parallel, numbersInSource, builder);
            group.Enabled &= ShaderVariantsEnabled;
            api.VariantGroup = group;
            _shaderVariantStatus = (parallel ? "installed (parallel compile)" : "installed") + (numbersInSource ? $", numbered in the source, {version}" : string.Empty);
            return program;
        }

        /// <summary>GLSL ES 3.10 and later take <c>layout(location = n) uniform</c>.</summary>
        /// <param name="version">GL_VERSION, "OpenGL ES 3.2 ..." on phones.</param>
        internal static bool HasUniformLocationsInSource(string version)
        {
            const string Prefix = "OpenGL ES ";
            var number = version.StartsWith(Prefix, StringComparison.Ordinal) ? version[Prefix.Length..].Split(' ')[0] : string.Empty;
            return Version.TryParse(number, out var parsed) && parsed >= new Version(3, 1);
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
