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

        /// <summary>
        /// Installs the variant group for the main world program. It needs GL_CHROMIUM_bind_uniform_location so
        /// every variant keeps the uber program's uniform locations; without it the uber program draws everything.
        /// </summary>
        private void InstallShaderVariants(OpenGlApi api, string dialect, string vertexSource, string fragmentSource)
        {
            api.VariantGroup = null;
            _multiDrawStatus = api.ConfigureMultiDraw();
            var extensions = api.GetExtensions() ?? string.Empty;
            if (api.BindUniformLocationChromium is null
                || extensions.Contains("GL_CHROMIUM_bind_uniform_location", StringComparison.Ordinal) == false)
            {
                _shaderVariantStatus = "unavailable: no GL_CHROMIUM_bind_uniform_location";
                return;
            }

            if (dialect.StartsWith("GLSL ES 3", StringComparison.Ordinal) == false)
            {
                _shaderVariantStatus = $"unavailable: dialect {dialect}";
                return;
            }

            var parallel = extensions.Contains("GL_KHR_parallel_shader_compile", StringComparison.Ordinal);
            var group = new GlProgramVariantGroup(api, _program, vertexSource, fragmentSource, parallel);
            group.Enabled &= ShaderVariantsEnabled;
            api.VariantGroup = group;
            _shaderVariantStatus = parallel ? "installed (parallel compile)" : "installed";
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
