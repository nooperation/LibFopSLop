using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using Avalonia.OpenGL;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Controls
{
    /// <summary>
    /// What the world layer and the frames in between look surfaces up with. A picture with depth is shown to a camera that has moved on: for every pixel
    /// the place in the picture is searched whose surface is seen there now. A search that starts at the horizon misses a thin thing close by,
    /// a lamp post or a railing, once it has moved by more than its own width. So there is a small map of the nearest depth around each
    /// place, and a second and a third search start from there. docs/viewer.md, "Ultra-lite mode".
    /// </summary>
    public sealed partial class WorldViewport
    {
        /// <summary>
        /// Pixels along the side of a tile of the map, which has the nearest depth of the tiles so many around it. A tile reads 16 of its 256 pixels:
        /// reading them all cost more than twice as much and showed no better picture.
        /// </summary>
        private const int NearDepthTile = 16;
        private const int NearDepthReach = 2;

        /// <summary>A camera that only turned needs no second search: nothing moves against anything else.</summary>
        private const float NearDepthLeastMetres = 0.004f;

        private uint _nearDepthProgram;
        private int _nearDepthSourceLocation;
        private int _nearDepthReachLocation;
        private int _nearDepthGapsLocation;

        // The gaps of one picture on their way to the processor
        private uint _gapsBuffer;
        private int _gapsBufferLength;
        private int _gapsCount;
        private int _gapsFrames;
        private IntPtr _gapsFence;
        private float _worldLayerMetres = WorldLayerMath.UsualMetres;
        private bool _nearDepthUnavailable;
        private NearDepthMap? _betweenNearDepth;
        private bool _betweenNearDepthCurrent;

        private sealed class NearDepthMap
        {
            public int Width;
            public int Height;
            public uint Framebuffer;
            public uint Tiles;
            public uint TileGaps;
            public uint Texture;
            public uint Gaps;
            public int TextureWidth;
            public int TextureHeight;
        }

        /// <summary>Off for a comparison.</summary>
        public bool NearDepthSearch { get; set; } = true;

        /// <summary>
        /// Off for a comparison. Taking a place between four pixels as their mean softens the picture. The world layer goes through that once
        /// and a frame in between twice, so that leaves were sharp and soft in turn, which flickers.
        /// </summary>
        public bool SharpWarp { get; set; } = true;

        /// <summary>The search of both shaders. They declare uDepth, and give it their matrices and what a step in the window is in the picture.</summary>
        private const string NearDepthSearchSource = """
            uniform highp sampler2D uNear;
            uniform int uNearSearch;
            uniform highp vec2 uPixels;
            uniform int uSharp;

            highp vec2 stepTo(highp mat4 warp, highp vec2 place, highp float depth, highp vec2 wanted, highp vec2 scale)
            {
                highp vec4 seen = warp * vec4(place, depth * 2.0 - 1.0, 1.0);
                return (wanted - seen.xy / max(seen.w, 0.05)) * scale;
            }

            highp float depthAt(highp vec2 place)
            {
                return textureLod(uDepth, clamp(place * 0.5 + 0.5, 0.0, 1.0), 0.0).r;
            }

            // Whether more than one thing was in reach, which the colour has to know
            bool isEdge = false;

            highp float pixelsApart(highp vec2 left, highp vec2 right)
            {
                return length((left - right) * uPixels) * 0.5;
            }

            // The place, its depth, and by how many pixels that is seen beside where it should be
            highp vec4 settle(highp mat4 warp, highp vec2 place, highp vec2 wanted, highp vec2 scale, int passes)
            {
                highp float depth = depthAt(place);
                highp vec2 off = stepTo(warp, place, depth, wanted, scale);
                for (int pass = 0; pass < passes; pass++)
                {
                    // More passes do not move a place that is right
                    if (dot(off * uPixels, off * uPixels) < 0.25)
                    {
                        break;
                    }

                    place += off;
                    depth = depthAt(place);
                    off = stepTo(warp, place, depth, wanted, scale);
                }

                return vec4(place, depth, length(off * uPixels) * 0.5);
            }

            // A Catmull-Rom filter in five reads: it keeps the detail that the mean of four pixels loses
            vec3 sharpAt(highp vec2 place)
            {
                highp vec2 size = vec2(textureSize(uColour, 0));
                highp vec2 texel = place * size;
                highp vec2 middle = floor(texel - 0.5) + 0.5;
                highp vec2 f = texel - middle;
                highp vec2 before = f * (-0.5 + f * (1.0 - 0.5 * f));
                highp vec2 first = 1.0 + f * f * (-2.5 + 1.5 * f);
                highp vec2 second = f * (0.5 + f * (2.0 - 1.5 * f));
                highp vec2 after = f * f * (-0.5 + 0.5 * f);
                highp vec2 both = first + second;
                highp vec2 at = (middle + second / both) / size;
                highp vec2 atBefore = (middle - 1.0) / size;
                highp vec2 atAfter = (middle + 2.0) / size;
                highp vec4 sum = vec4(textureLod(uColour, at, 0.0).rgb, 1.0) * (both.x * both.y);
                sum += vec4(textureLod(uColour, vec2(atBefore.x, at.y), 0.0).rgb, 1.0) * (before.x * both.y);
                sum += vec4(textureLod(uColour, vec2(atAfter.x, at.y), 0.0).rgb, 1.0) * (after.x * both.y);
                sum += vec4(textureLod(uColour, vec2(at.x, atBefore.y), 0.0).rgb, 1.0) * (both.x * before.y);
                sum += vec4(textureLod(uColour, vec2(at.x, atAfter.y), 0.0).rgb, 1.0) * (both.x * after.y);
                return max(sum.rgb / sum.a, vec3(0.0));
            }

            // The colour of a place from those of the four pixels around it that are as far away as what was found: without this a thin thing leaves
            // a dotted line where it stood
            vec3 colourAt(highp vec3 found)
            {
                highp vec2 place = clamp(found.xy * 0.5 + 0.5, 0.0, 1.0);
                if (isEdge == false)
                {
                    return uSharp == 0 ? textureLod(uColour, place, 0.0).rgb : sharpAt(place);
                }

                ivec2 last = textureSize(uDepth, 0) - 1;
                highp vec2 texel = place * vec2(last + 1) - 0.5;
                ivec2 first = ivec2(floor(texel));
                highp vec2 part = texel - floor(texel);
                if (uSharp != 0)
                {
                    // Where things at several distances meet, mostly the nearest pixel, as in a picture drawn without smoothing
                    part = clamp((part - 0.5) * 3.0 + 0.5, 0.0, 1.0);
                }

                highp float reach = (1.0 - found.z) * 0.06 + 1e-7;
                highp vec4 sum = vec4(0.0);
                for (int corner = 0; corner < 4; corner++)
                {
                    ivec2 offset = ivec2(corner & 1, corner >> 1);
                    ivec2 at = clamp(first + offset, ivec2(0), last);
                    highp vec2 weight = mix(1.0 - part, part, vec2(offset));
                    if (abs(texelFetch(uDepth, at, 0).r - found.z) <= reach)
                    {
                        sum += vec4(texelFetch(uColour, at, 0).rgb, 1.0) * (weight.x * weight.y);
                    }
                }

                return sum.a > 0.001 ? sum.rgb / sum.a : textureLod(uColour, place, 0.0).rgb;
            }

            highp vec3 search(highp mat4 warp, highp mat4 back, highp vec2 wanted, highp vec2 scale)
            {
                highp vec4 start = back * vec4(wanted, 1.0, 1.0);
                highp vec2 farPlace = start.xy / start.w;
                highp vec4 best = settle(warp, farPlace, wanted, scale, 3);
                if (uNearSearch == 0)
                {
                    return best.xyz;
                }

                highp float nearest = textureLod(uNear, clamp(farPlace * 0.5 + 0.5, 0.0, 1.0), 0.0).r;
                highp vec2 nearPlace = farPlace + stepTo(warp, farPlace, nearest, wanted, scale);
                nearPlace += stepTo(warp, nearPlace, nearest, wanted, scale);
                nearPlace += stepTo(warp, nearPlace, nearest, wanted, scale);
                if (best.w < 1.0 && pixelsApart(nearPlace, best.xy) < 1.5)
                {
                    return best.xyz;
                }

                // Open ground, a wall: both searches end at the same place
                highp vec4 found = settle(warp, nearPlace, wanted, scale, 3);
                if (found.w < 1.0 && best.w < 1.0 && pixelsApart(found.xy, best.xy) < 1.5)
                {
                    return best.xyz;
                }

                // Of the places that fit, the nearest hides the others
                isEdge = true;
                if (found.w < 1.5 && (best.w >= 1.5 || found.z < best.z))
                {
                    best = found;
                }

                // Things at a middle distance, once a picture is some frames old
                for (int other = 1; other < uNearSearch; other++)
                {
                    found = settle(warp, mix(nearPlace, farPlace, float(other) * 0.3), wanted, scale, 3);
                    if (found.w < 1.5 && (best.w >= 1.5 || found.z < best.z))
                    {
                        best = found;
                    }
                }

                if (best.w < 1.5)
                {
                    return best.xyz;
                }

                // Something close by stood in front of what is seen now. What is beside it stands in, from where the close thing would have to be to
                // hide this place still: it is not there, or it would have been found. The first pixel beside it, looked for in steps, repeated whatever
                // stood there once for each step
                return vec3(nearPlace, depthAt(nearPlace));
            }
            """;

        internal static IReadOnlyList<(string Name, string VertexShader, string FragmentShader)> GetNearDepthShaderSources(GlProfileType profileType)
        {
            return BuildDofVariants(profileType, """
                uniform highp sampler2D uDepth;
                uniform int uReach;
                uniform sampler2D uGaps;
                in vec2 vUv;
                out vec4 outputColor;
                void main()
                {
                    ivec2 last = textureSize(uDepth, 0) - 1;
                    ivec2 tile = ivec2(gl_FragCoord.xy);
                    highp float nearest = 1.0;
                    if (uReach > 0)
                    {
                        for (int y = -uReach; y <= uReach; y++)
                        {
                            for (int x = -uReach; x <= uReach; x++)
                            {
                                nearest = min(nearest, texelFetch(uDepth, clamp(tile + ivec2(x, y), ivec2(0), last), 0).r);
                            }
                        }

                        gl_FragDepth = nearest;
                        outputColor = texelFetch(uGaps, tile, 0);
                        return;
                    }

                    // One pixel in each row and each column of the tile: a bar one pixel wide across it is met
                    highp float gap = 0.0;
                    highp vec4 before = vec4(0.0);
                    for (int row = 0; row < 4; row++)
                    {
                        highp vec4 depths;
                        for (int column = 0; column < 4; column++)
                        {
                            depths[column] = texelFetch(uDepth, clamp(tile * 16 + ivec2(column * 4 + row, row * 4 + column), ivec2(0), last), 0).r;
                        }

                        nearest = min(nearest, min(min(depths.x, depths.y), min(depths.z, depths.w)));
                        highp vec3 along = abs(depths.xyz - depths.yzw);
                        gap = max(gap, max(along.x, max(along.y, along.z)));
                        if (row > 0)
                        {
                            highp vec4 across = abs(depths - before);
                            gap = max(gap, max(max(across.x, across.y), max(across.z, across.w)));
                        }

                        before = depths;
                    }

                    gl_FragDepth = nearest;
                    // The jump in 1 / metres among neighbours, for the near plane of 0.1 m: how far they come apart when the camera moves
                    outputColor = vec4(clamp(gap * 20.0, 0.0, 1.0));
                }
                """);
        }

        /// <summary>Makes the map of a finished picture. Null when this driver cannot: then there is the one search from the horizon.</summary>
        private NearDepthMap? BuildNearDepth(OpenGlApi api, NearDepthMap? map, uint depth, int width, int height, bool readsGaps = false)
        {
            if (NearDepthSearch == false || _nearDepthUnavailable || EnsureNearDepthProgram(api) == false)
            {
                return map;
            }

            if (map is null || map.Width != width || map.Height != height)
            {
                if (map is not null)
                {
                    DeleteNearDepth(api, map);
                }

                map = CreateNearDepth(api, width, height);
                if (map is null)
                {
                    _nearDepthUnavailable = true;
                    DiagnosticsHub.Record("renderer", "The map of near things cannot be made on this graphics driver.");
                    return null;
                }
            }

            api.BindFramebuffer(OpenGlApi.Framebuffer, map.Framebuffer);
            api.UseProgram(_nearDepthProgram);
            api.BindVertexArray(_skyVertexArray);
            api.Enable(OpenGlApi.DepthTest);
            api.DepthFunc(OpenGlApi.Always);
            api.DepthMask(true);
            api.Disable(OpenGlApi.Blend);
            SetCullFace(api, false);
            api.ActiveTexture(OpenGlApi.Texture0);
            api.Uniform1i(_nearDepthSourceLocation, 0);
            api.Uniform1i(_nearDepthGapsLocation, 1);
            api.Viewport(0, 0, map.TextureWidth, map.TextureHeight);
            Reduce(depth, map.Gaps, map.Tiles, map.TileGaps, 0);
            Reduce(map.Tiles, map.TileGaps, map.Texture, map.Gaps, NearDepthReach);
            if (readsGaps)
            {
                ReadGaps(api, map);
            }

            api.UseProgram(_program);
            SetCullFace(api, true);
            api.DepthFunc(OpenGlApi.LessOrEqual);
            InvalidateMaterialTextureBindings();
            InvalidateBlendStateCache();
            return map;

            void Reduce(uint source, uint sourceGaps, uint target, uint targetGaps, int reach)
            {
                api.FramebufferTexture2D!(OpenGlApi.Framebuffer, OpenGlApi.ColorAttachment0, OpenGlApi.Texture2D, targetGaps, 0);
                api.FramebufferTexture2D(OpenGlApi.Framebuffer, OpenGlApi.DepthAttachment, OpenGlApi.Texture2D, target, 0);
                api.ActiveTexture(OpenGlApi.Texture0 + 1);
                api.BindTexture(OpenGlApi.Texture2D, sourceGaps);
                api.ActiveTexture(OpenGlApi.Texture0);
                api.BindTexture(OpenGlApi.Texture2D, source);
                api.Uniform1i(_nearDepthReachLocation, reach);
                api.DrawArrays(OpenGlApi.Triangles, 0, 3);
            }
        }

        /// <summary>Sends the small picture of gaps to the processor. Nobody waits for it: while one is under way there is no other.</summary>
        private void ReadGaps(OpenGlApi api, NearDepthMap map)
        {
            if (_gapsCount != 0 || api.ReadPixels is null || api.MapBufferRange is null || api.UnmapBuffer is null)
            {
                return;
            }

            var length = map.TextureWidth * map.TextureHeight * 4;
            if (_gapsBuffer == 0)
            {
                api.GenBuffers(1, out _gapsBuffer);
            }

            api.BindBuffer(OpenGlApi.PixelPackBuffer, _gapsBuffer);
            if (_gapsBufferLength != length)
            {
                api.BufferData(OpenGlApi.PixelPackBuffer, new IntPtr(length), IntPtr.Zero, OpenGlApi.StreamRead);
                _gapsBufferLength = length;
            }

            api.PixelStorei?.Invoke(OpenGlApi.PackAlignment, 1);
            api.ReadPixels(0, 0, map.TextureWidth, map.TextureHeight, OpenGlApi.Rgba, OpenGlApi.UnsignedByte, IntPtr.Zero);
            api.BindBuffer(OpenGlApi.PixelPackBuffer, 0);
            _gapsCount = map.TextureWidth * map.TextureHeight;
            _gapsFrames = 0;
            _gapsFence = api.FenceSync?.Invoke(OpenGlApi.SyncGpuCommandsComplete, 0) ?? IntPtr.Zero;
        }

        /// <summary>Once a frame: takes the gaps when they have arrived, and with them how far the camera may go on one picture.</summary>
        private void TakeGaps(OpenGlApi api)
        {
            if (_gapsCount == 0 || ++_gapsFrames < MinimumHintReadbackFrames)
            {
                return;
            }

            if (_gapsFence != IntPtr.Zero && api.ClientWaitSync is { } wait)
            {
                var status = wait(_gapsFence, 0, 0);
                if (status != OpenGlApi.AlreadySignaled && status != OpenGlApi.ConditionSatisfied && _gapsFrames < 30)
                {
                    return;
                }
            }
            else if (_gapsFrames < HintReadbackFramesWithoutFence)
            {
                return;
            }

            if (_gapsFence != IntPtr.Zero)
            {
                api.DeleteSync?.Invoke(_gapsFence);
                _gapsFence = IntPtr.Zero;
            }

            var count = _gapsCount;
            _gapsCount = 0;
            api.BindBuffer(OpenGlApi.PixelPackBuffer, _gapsBuffer);
            var mapped = api.MapBufferRange!(OpenGlApi.PixelPackBuffer, IntPtr.Zero, new IntPtr(count * 4), OpenGlApi.MapReadBit);
            if (mapped != IntPtr.Zero)
            {
                Span<int> tilesByGap = stackalloc int[256];
                tilesByGap.Clear();
                for (var index = 0; index < count; index++)
                {
                    tilesByGap[Marshal.ReadByte(mapped, index * 4)]++;
                }

                api.UnmapBuffer!(OpenGlApi.PixelPackBuffer);
                _worldLayerMetres = WorldLayerMath.MetresFor(tilesByGap, count);
            }

            api.BindBuffer(OpenGlApi.PixelPackBuffer, 0);
        }

        private static int DivideUp(int value, int divisor) => (value + divisor - 1) / divisor;

        private NearDepthMap? CreateNearDepth(OpenGlApi api, int width, int height)
        {
            var map = new NearDepthMap
            {
                Width = width,
                Height = height,
                TextureWidth = DivideUp(width, NearDepthTile),
                TextureHeight = DivideUp(height, NearDepthTile),
            };
            map.Texture = CreateStillWorldTexture(
                api, (int)OpenGlApi.DepthComponent24, OpenGlApi.DepthComponent, OpenGlApi.UnsignedInt, map.TextureWidth, map.TextureHeight);
            map.Tiles = CreateStillWorldTexture(
                api, (int)OpenGlApi.DepthComponent24, OpenGlApi.DepthComponent, OpenGlApi.UnsignedInt, map.TextureWidth, map.TextureHeight);
            map.TileGaps = CreateStillWorldTexture(api, OpenGlApi.Rgba, OpenGlApi.Rgba, OpenGlApi.UnsignedByte, map.TextureWidth, map.TextureHeight);
            map.Gaps = CreateStillWorldTexture(api, OpenGlApi.Rgba, OpenGlApi.Rgba, OpenGlApi.UnsignedByte, map.TextureWidth, map.TextureHeight);
            InvalidateMaterialTextureBindings();
            api.GenFramebuffers!(1, out map.Framebuffer);
            api.BindFramebuffer(OpenGlApi.Framebuffer, map.Framebuffer);
            api.FramebufferTexture2D!(OpenGlApi.Framebuffer, OpenGlApi.ColorAttachment0, OpenGlApi.Texture2D, map.Gaps, 0);
            api.FramebufferTexture2D(OpenGlApi.Framebuffer, OpenGlApi.DepthAttachment, OpenGlApi.Texture2D, map.Texture, 0);
            if (api.CheckFramebufferStatus!(OpenGlApi.Framebuffer) == OpenGlApi.FramebufferComplete)
            {
                return map;
            }

            DeleteNearDepth(api, map);
            return null;
        }

        /// <summary>Sets the uniforms of <see cref="NearDepthSearchSource"/>; the map goes to texture unit <paramref name="unit"/>.</summary>
        private void SetNearDepthSearch(
            OpenGlApi api, NearDepthLocations locations, NearDepthMap? map, uint fallback, int unit, int width, int height, float movedMetres, int searches)
        {
            // Always bound: a sampler without a texture is an error on some drivers
            api.ActiveTexture(OpenGlApi.Texture0 + (uint)unit);
            api.BindTexture(OpenGlApi.Texture2D, map?.Texture ?? fallback);
            api.Uniform1i(locations.Near, unit);
            api.Uniform1i(locations.Search, map is not null && NearDepthSearch && movedMetres > NearDepthLeastMetres ? searches : 0);
            api.Uniform2f(locations.Pixels, width, height);
            api.Uniform1i(locations.Sharp, SharpWarp ? 1 : 0);
        }

        private readonly record struct NearDepthLocations(int Near, int Search, int Pixels, int Sharp)
        {
            public static NearDepthLocations Get(OpenGlApi api, uint program) => new(
                api.GetUniformLocation(program, "uNear"), api.GetUniformLocation(program, "uNearSearch"), api.GetUniformLocation(program, "uPixels"),
                api.GetUniformLocation(program, "uSharp"));
        }

        private bool EnsureNearDepthProgram(OpenGlApi api)
        {
            if (_nearDepthProgram != 0)
            {
                return true;
            }

            foreach (var sources in GetNearDepthShaderSources(_glProfileType))
            {
                try
                {
                    _nearDepthProgram = CreateLinkedProgram(api, sources.VertexShader, sources.FragmentShader);
                    _nearDepthSourceLocation = api.GetUniformLocation(_nearDepthProgram, "uDepth");
                    _nearDepthGapsLocation = api.GetUniformLocation(_nearDepthProgram, "uGaps");
                    _nearDepthReachLocation = api.GetUniformLocation(_nearDepthProgram, "uReach");
                    return true;
                }
                catch (NotSupportedException exception)
                {
                    Trace.TraceWarning($"Near depth shader unavailable ({sources.Name}): {exception.Message}");
                }
            }

            _nearDepthUnavailable = true;
            return false;
        }

        private static void DeleteNearDepth(OpenGlApi api, NearDepthMap map)
        {
            if (map.Framebuffer != 0)
            {
                api.DeleteFramebuffers?.Invoke(1, ref map.Framebuffer);
            }

            if (map.Texture != 0)
            {
                api.DeleteTextures(1, ref map.Texture);
            }

            if (map.Tiles != 0)
            {
                api.DeleteTextures(1, ref map.Tiles);
            }

            if (map.TileGaps != 0)
            {
                api.DeleteTextures(1, ref map.TileGaps);
            }

            if (map.Gaps != 0)
            {
                api.DeleteTextures(1, ref map.Gaps);
            }
        }

        private void DeleteNearDepthResources(OpenGlApi api)
        {
            if (_betweenNearDepth is { } map)
            {
                DeleteNearDepth(api, map);
            }

            if (_nearDepthProgram != 0)
            {
                api.DeleteProgram(_nearDepthProgram);
            }

            if (_gapsFence != IntPtr.Zero)
            {
                api.DeleteSync?.Invoke(_gapsFence);
            }

            if (_gapsBuffer != 0)
            {
                api.DeleteBuffers(1, ref _gapsBuffer);
            }

            ForgetNearDepthResources();
        }

        /// <summary>After the graphics context was lost, and everything in it.</summary>
        private void ForgetNearDepthResources()
        {
            _betweenNearDepth = null;
            _betweenNearDepthCurrent = false;
            _nearDepthProgram = 0;
            _gapsBuffer = 0;
            _gapsBufferLength = 0;
            _gapsCount = 0;
            _gapsFence = IntPtr.Zero;
            _worldLayerMetres = WorldLayerMath.UsualMetres;
            _nearDepthUnavailable = false;
        }
    }
}
