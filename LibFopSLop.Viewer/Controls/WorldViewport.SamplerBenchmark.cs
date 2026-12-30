using System.Diagnostics;
using System.Text;

namespace LibFopSLop.Avalonia.Controls
{
    /// <summary>
    /// Diagnostics micro-benchmark: measures the driver's CPU cost per draw after a texture-binding change as a
    /// function of the number of active samplers in the bound program, plus the uniform-only baseline. ANGLE
    /// re-validates every active sampler binding when any texture changes, so this decides whether trimming the
    /// main program's 16 samplers (texture arrays, program variants) is worth building.
    /// </summary>
    public partial class WorldViewport
    {
        private static readonly int[] SamplerBenchmarkCounts = [1, 4, 8, 14];
        private const int SamplerBenchmarkDraws = 4000;
        private bool _samplerBenchmarkRequested;
        private object? _samplerBenchmarkResult;

        /// <summary>Runs the sampler-count benchmark at the start of the next rendered frame.</summary>
        public void RequestSamplerBenchmark()
        {
            EnsureUiThread();
            _samplerBenchmarkRequested = true;
            _samplerBenchmarkResult = new { pending = true };
            RequestNextFrameRendering();
        }

        private object? SamplerBenchmarkDiagnostics => _samplerBenchmarkResult;

        private void RunPendingSamplerBenchmark(OpenGlApi api)
        {
            if (_samplerBenchmarkRequested == false)
            {
                return;
            }

            _samplerBenchmarkRequested = false;
            try
            {
                _samplerBenchmarkResult = RunSamplerBenchmark(api);
            }
            catch (Exception exception)
            {
                _samplerBenchmarkResult = new { error = exception.Message };
            }
            finally
            {
                InvalidateMaterialTextureBindings();
            }
        }

        private object RunSamplerBenchmark(OpenGlApi api)
        {
            const string vertex = """
                #version 300 es
                void main()
                {
                    // Zero-area triangle: the draw is validated and submitted but rasterizes nothing.
                    gl_Position = vec4(0.0, 0.0, 0.0, 1.0);
                }
                """;
            var textures = new uint[2];
            for (var i = 0; i < textures.Length; i++)
            {
                api.GenTextures(1, out textures[i]);
                api.BindTexture(OpenGlApi.Texture2D, textures[i]);
                var pixels = new byte[4 * 4 * 4];
                Array.Fill(pixels, (byte)(64 + (i * 64)));
                var handle = System.Runtime.InteropServices.GCHandle.Alloc(pixels, System.Runtime.InteropServices.GCHandleType.Pinned);
                try
                {
                    api.TexImage2D(OpenGlApi.Texture2D, 0, OpenGlApi.Rgba, 4, 4, 0, (uint)OpenGlApi.Rgba, OpenGlApi.UnsignedByte, handle.AddrOfPinnedObject());
                }
                finally
                {
                    handle.Free();
                }

                api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureMinFilter, OpenGlApi.Linear);
                api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureMagFilter, OpenGlApi.Linear);
            }

            api.GenVertexArrays(1, out var vertexArray);
            api.BindVertexArray(vertexArray);
            var rows = new List<object>();
            try
            {
                foreach (var samplers in SamplerBenchmarkCounts)
                {
                    var fragment = new StringBuilder("#version 300 es\nprecision highp float;\nprecision highp int;\nuniform float uValue;\nout vec4 outputColor;\n");
                    for (var s = 0; s < samplers; s++)
                    {
                        fragment.Append("uniform sampler2D uSampler").Append(s).Append(";\n");
                    }

                    fragment.Append("void main()\n{\n    vec4 sum = vec4(uValue);\n");
                    for (var s = 0; s < samplers; s++)
                    {
                        fragment.Append("    sum += texture(uSampler").Append(s).Append(", vec2(0.5));\n");
                    }

                    fragment.Append("    outputColor = sum;\n}\n");
                    var program = CreateLinkedProgram(api, vertex, fragment.ToString());
                    try
                    {
                        api.UseProgram(program);
                        for (var s = 0; s < samplers; s++)
                        {
                            api.Uniform1i(api.GetUniformLocation(program, $"uSampler{s}"), s);
                            api.ActiveTexture(OpenGlApi.Texture0 + (uint)s);
                            api.BindTexture(OpenGlApi.Texture2D, textures[0]);
                        }

                        var valueLocation = api.GetUniformLocation(program, "uValue");
                        api.ActiveTexture(OpenGlApi.Texture0);
                        for (var warm = 0; warm < 200; warm++)
                        {
                            api.BindTexture(OpenGlApi.Texture2D, textures[warm & 1]);
                            api.DrawArrays(OpenGlApi.Triangles, 0, 3);
                        }

                        var start = Stopwatch.GetTimestamp();
                        for (var draw = 0; draw < SamplerBenchmarkDraws; draw++)
                        {
                            api.BindTexture(OpenGlApi.Texture2D, textures[draw & 1]);
                            api.DrawArrays(OpenGlApi.Triangles, 0, 3);
                        }

                        var textureChangeMicroseconds = Stopwatch.GetElapsedTime(start).TotalMicroseconds / SamplerBenchmarkDraws;
                        start = Stopwatch.GetTimestamp();
                        for (var draw = 0; draw < SamplerBenchmarkDraws; draw++)
                        {
                            api.Uniform1f(valueLocation, draw & 1);
                            api.DrawArrays(OpenGlApi.Triangles, 0, 3);
                        }

                        var uniformMicroseconds = Stopwatch.GetElapsedTime(start).TotalMicroseconds / SamplerBenchmarkDraws;
                        start = Stopwatch.GetTimestamp();
                        for (var draw = 0; draw < SamplerBenchmarkDraws; draw++)
                        {
                            // Change two units per draw: does the cost scale with changed units or active samplers?
                            api.ActiveTexture(OpenGlApi.Texture0 + (uint)(samplers - 1));
                            api.BindTexture(OpenGlApi.Texture2D, textures[draw & 1]);
                            api.ActiveTexture(OpenGlApi.Texture0);
                            api.BindTexture(OpenGlApi.Texture2D, textures[draw & 1]);
                            api.DrawArrays(OpenGlApi.Triangles, 0, 3);
                        }

                        var twoUnitMicroseconds = Stopwatch.GetElapsedTime(start).TotalMicroseconds / SamplerBenchmarkDraws;

                        // Sparse: only unit 0 holds a texture; the other active samplers point at unbound units.
                        for (var s = 1; s < samplers; s++)
                        {
                            api.ActiveTexture(OpenGlApi.Texture0 + (uint)s);
                            api.BindTexture(OpenGlApi.Texture2D, 0);
                        }

                        api.ActiveTexture(OpenGlApi.Texture0);
                        for (var warm = 0; warm < 200; warm++)
                        {
                            api.BindTexture(OpenGlApi.Texture2D, textures[warm & 1]);
                            api.DrawArrays(OpenGlApi.Triangles, 0, 3);
                        }

                        start = Stopwatch.GetTimestamp();
                        for (var draw = 0; draw < SamplerBenchmarkDraws; draw++)
                        {
                            api.BindTexture(OpenGlApi.Texture2D, textures[draw & 1]);
                            api.DrawArrays(OpenGlApi.Triangles, 0, 3);
                        }

                        var sparseMicroseconds = Stopwatch.GetElapsedTime(start).TotalMicroseconds / SamplerBenchmarkDraws;

                        // Shared: every active sampler reads unit 0 (all sampler uniforms aliased to one unit).
                        for (var s = 0; s < samplers; s++)
                        {
                            api.Uniform1i(api.GetUniformLocation(program, $"uSampler{s}"), 0);
                        }

                        for (var warm = 0; warm < 200; warm++)
                        {
                            api.BindTexture(OpenGlApi.Texture2D, textures[warm & 1]);
                            api.DrawArrays(OpenGlApi.Triangles, 0, 3);
                        }

                        start = Stopwatch.GetTimestamp();
                        for (var draw = 0; draw < SamplerBenchmarkDraws; draw++)
                        {
                            api.BindTexture(OpenGlApi.Texture2D, textures[draw & 1]);
                            api.DrawArrays(OpenGlApi.Triangles, 0, 3);
                        }

                        var aliasedMicroseconds = Stopwatch.GetElapsedTime(start).TotalMicroseconds / SamplerBenchmarkDraws;
                        rows.Add(new
                        {
                            samplers,
                            textureChangeUs = Math.Round(textureChangeMicroseconds, 2),
                            twoUnitChangeUs = Math.Round(twoUnitMicroseconds, 2),
                            uniformOnlyUs = Math.Round(uniformMicroseconds, 2),
                            sparseBindingUs = Math.Round(sparseMicroseconds, 2),
                            aliasedUnitUs = Math.Round(aliasedMicroseconds, 2),
                        });
                    }
                    finally
                    {
                        api.UseProgram(0);
                        api.DeleteProgram(program);
                    }
                }
            }
            finally
            {
                for (var unit = 0; unit < 14; unit++)
                {
                    api.ActiveTexture(OpenGlApi.Texture0 + (uint)unit);
                    api.BindTexture(OpenGlApi.Texture2D, 0);
                }

                api.ActiveTexture(OpenGlApi.Texture0);
                api.BindVertexArray(0);
                api.DeleteVertexArrays(1, ref vertexArray);
                api.DeleteTextures(1, ref textures[0]);
                api.DeleteTextures(1, ref textures[1]);
            }

            return new { draws = SamplerBenchmarkDraws, rows };
        }
    }
}
