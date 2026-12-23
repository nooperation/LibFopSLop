using System.Diagnostics;
using System.Numerics;

namespace LibFopSLop.Avalonia.Controls
{
    /// <summary>
    /// Diagnostics (<c>opaqueStaticExperiment</c> modes 6 to 8): the depth-rejected redraw of the opaque arena
    /// batches (see <see cref="DrawStaticOpaqueExperimentRedraw"/>) with purpose-built programs that differ only in
    /// what the vertex stage reads and hands to the rasteriser. Nothing is shaded, so the time of the redraw is the
    /// cost of the geometry stages for that vertex layout, and the three bound what a leaner world vertex shader
    /// could reach:
    /// <list type="bullet">
    /// <item>6: position, normal, texture coordinate and colour in, four outputs (two vec4, two vec3).</item>
    /// <item>7: position, texture coordinate and colour in, two vec4 outputs.</item>
    /// <item>8: every world attribute in and the world shader's nine outputs: should cost what mode 4 costs.</item>
    /// </list>
    /// </summary>
    public sealed partial class WorldViewport
    {
        private readonly uint[] _vertexProbePrograms = new uint[3];
        private readonly int[] _vertexProbeViewProjectionLocations = [-1, -1, -1];
        private readonly bool[] _vertexProbeFailed = new bool[3];

        /// <summary>Binds probe program <paramref name="mode"/> - 6 with the frame's view projection; false when it could not be built.</summary>
        private bool UseVertexStageProbe(OpenGlApi api, int mode, Matrix4x4 viewProjection)
        {
            var index = mode - 6;
            if (index < 0 || index >= _vertexProbePrograms.Length || _vertexProbeFailed[index] == true)
            {
                return false;
            }

            if (_vertexProbePrograms[index] == 0)
            {
                var (vertex, fragment) = VertexStageProbeSource(index);
                try
                {
                    _vertexProbePrograms[index] = CreateLinkedProgram(
                        api,
                        "#version 300 es\nprecision highp float;\n" + vertex,
                        "#version 300 es\nprecision highp float;\n" + fragment);
                }
                catch (NotSupportedException exception)
                {
                    _vertexProbeFailed[index] = true;
                    Trace.TraceWarning($"Vertex stage probe {mode} unavailable: {exception.Message}");
                    return false;
                }

                var program = _vertexProbePrograms[index];
                _vertexProbeViewProjectionLocations[index] = api.GetUniformLocation(program, "uViewProjection");
                api.UseProgram(program);
                api.UniformMatrix4fv(api.GetUniformLocation(program, "uModel"), 1, false, MatrixToOpenGlColumnMajor(Matrix4x4.Identity));
            }

            api.UseProgram(_vertexProbePrograms[index]);
            api.UniformMatrix4fv(_vertexProbeViewProjectionLocations[index], 1, false, MatrixToOpenGlColumnMajor(viewProjection));
            return true;
        }

        private static (string Vertex, string Fragment) VertexStageProbeSource(int index)
        {
            const string Head = """
                in vec3 aPosition;
                uniform mat4 uViewProjection;
                uniform mat4 uModel;
                invariant gl_Position;
                """;
            return index switch
            {
                0 => (Head + """
                    in vec4 aNormal;
                    in vec2 aTextureCoordinate;
                    in vec4 aColor;
                    out vec4 vCoordinate;
                    out vec4 vColor;
                    out vec3 vNormal;
                    out vec3 vPosition;
                    void main()
                    {
                        vec4 worldPosition = uModel * vec4(aPosition, 1.0);
                        gl_Position = uViewProjection * worldPosition;
                        vCoordinate = vec4(aTextureCoordinate, aNormal.w, worldPosition.y);
                        vColor = aColor;
                        vNormal = (uModel * vec4(aNormal.xyz, 0.0)).xyz;
                        vPosition = worldPosition.xyz;
                    }
                    """, """
                    in vec4 vCoordinate;
                    in vec4 vColor;
                    in vec3 vNormal;
                    in vec3 vPosition;
                    out vec4 outputColor;
                    void main()
                    {
                        outputColor = vCoordinate + vColor + vec4(vNormal + vPosition, 0.0);
                    }
                    """),
                1 => (Head + """
                    in vec2 aTextureCoordinate;
                    in vec4 aColor;
                    out vec4 vCoordinate;
                    out vec4 vColor;
                    void main()
                    {
                        vec4 worldPosition = uModel * vec4(aPosition, 1.0);
                        gl_Position = uViewProjection * worldPosition;
                        vCoordinate = vec4(aTextureCoordinate, 0.0, worldPosition.y);
                        vColor = aColor;
                    }
                    """, """
                    in vec4 vCoordinate;
                    in vec4 vColor;
                    out vec4 outputColor;
                    void main()
                    {
                        outputColor = vCoordinate + vColor;
                    }
                    """),
                _ => (Head + """
                    in vec4 aNormal;
                    in vec2 aTextureCoordinate;
                    in vec2 aTextureCoordinate1;
                    in vec2 aTextureCoordinate2;
                    in vec2 aTextureCoordinate3;
                    in vec4 aColor;
                    out vec3 vNormal;
                    out vec3 vPosition;
                    out vec2 vTextureCoordinate;
                    out vec2 vTextureCoordinate1;
                    out vec2 vTextureCoordinate2;
                    out vec2 vTextureCoordinate3;
                    out vec4 vColor;
                    out float vHeight;
                    flat out float vMergeLayer;
                    void main()
                    {
                        vec4 worldPosition = uModel * vec4(aPosition, 1.0);
                        gl_Position = uViewProjection * worldPosition;
                        vNormal = (uModel * vec4(aNormal.xyz, 0.0)).xyz;
                        vPosition = worldPosition.xyz;
                        vTextureCoordinate = aTextureCoordinate;
                        vTextureCoordinate1 = aTextureCoordinate1;
                        vTextureCoordinate2 = aTextureCoordinate2;
                        vTextureCoordinate3 = aTextureCoordinate3;
                        vColor = aColor;
                        vHeight = worldPosition.y;
                        vMergeLayer = aNormal.w;
                    }
                    """, """
                    in vec3 vNormal;
                    in vec3 vPosition;
                    in vec2 vTextureCoordinate;
                    in vec2 vTextureCoordinate1;
                    in vec2 vTextureCoordinate2;
                    in vec2 vTextureCoordinate3;
                    in vec4 vColor;
                    in float vHeight;
                    flat in float vMergeLayer;
                    out vec4 outputColor;
                    void main()
                    {
                        outputColor = vColor + vec4(vNormal + vPosition, vHeight + vMergeLayer)
                            + vec4(vTextureCoordinate + vTextureCoordinate1, vTextureCoordinate2 + vTextureCoordinate3);
                    }
                    """),
            };
        }

        private void DeleteVertexStageProbes(OpenGlApi api)
        {
            for (var index = 0; index < _vertexProbePrograms.Length; index++)
            {
                if (_vertexProbePrograms[index] != 0)
                {
                    api.DeleteProgram(_vertexProbePrograms[index]);
                    _vertexProbePrograms[index] = 0;
                }
            }
        }
    }
}
