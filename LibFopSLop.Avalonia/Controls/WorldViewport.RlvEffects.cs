using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.OpenGL;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.World;
using LibFopSLop.Rlv;

namespace LibFopSLop.Avalonia.Controls
{
    /// <summary>
    /// What RLV scripts draw over the finished world image: <c>@setsphere</c> (effects by distance, computed from the
    /// scene depth) and <c>@setoverlay</c> (a stretched picture), both under the HUD. Also the single world texture of
    /// <c>@setcam_textures</c>.
    /// </summary>
    public sealed partial class WorldViewport
    {
        public static readonly StyledProperty<RlvVisualEffects?> RlvEffectsProperty =
            AvaloniaProperty.Register<WorldViewport, RlvVisualEffects?>(nameof(RlvEffects));

        public static readonly StyledProperty<WorldEffectImage?> RlvOverlayImageProperty =
            AvaloniaProperty.Register<WorldViewport, WorldEffectImage?>(nameof(RlvOverlayImage));

        public static readonly StyledProperty<WorldEffectImage?> WorldTextureOverrideProperty =
            AvaloniaProperty.Register<WorldViewport, WorldEffectImage?>(nameof(WorldTextureOverride));

        private readonly EffectTexture _rlvOverlayTexture = new();
        private readonly EffectTexture _worldOverrideTexture = new();
        private uint _worldOverrideHandle;
        private bool _bindingWorldSurface;
        private uint _rlvOverlayProgram;
        private int _rlvOverlayImageLocation = -1;
        private int _rlvOverlayColorLocation = -1;
        private uint _rlvSphereProgram;
        private bool _rlvEffectProgramsFailed;
        private RlvSphereLocations _rlvSphereLocations;
        private uint _rlvSphereTextureA;
        private uint _rlvSphereFramebufferA;
        private uint _rlvSphereTextureB;
        private uint _rlvSphereFramebufferB;
        private int _rlvSphereWidth;
        private int _rlvSphereHeight;
        private int _rlvSpherePasses;
        private bool _rlvOverlayDrawn;

        /// <summary>The effects to draw, or null for none. Read every frame.</summary>
        public RlvVisualEffects? RlvEffects
        {
            get => GetValue(RlvEffectsProperty);
            set => SetValue(RlvEffectsProperty, value);
        }

        /// <summary>The picture of the active overlay, once it is loaded.</summary>
        public WorldEffectImage? RlvOverlayImage
        {
            get => GetValue(RlvOverlayImageProperty);
            set => SetValue(RlvOverlayImageProperty, value);
        }

        /// <summary>Drawn in place of the base texture of every world surface that is not an avatar's.</summary>
        public WorldEffectImage? WorldTextureOverride
        {
            get => GetValue(WorldTextureOverrideProperty);
            set => SetValue(WorldTextureOverrideProperty, value);
        }

        internal object RlvEffectDiagnostics()
        {
            return new
            {
                spherePasses = _rlvSpherePasses,
                overlayDrawn = _rlvOverlayDrawn,
                overlayImage = RlvOverlayImage is { } image ? new { image.Id, image.Width, image.Height } : null,
                worldTextureOverride = _worldOverrideHandle != 0,
                programsFailed = _rlvEffectProgramsFailed,
            };
        }

        private RlvEffectSnapshot CurrentRlvEffects => RlvEffects?.Current ?? RlvEffectSnapshot.Empty;

        /// <summary>The overlay stops a pointer action on the world at this point (<c>@setoverlay_touch</c>).</summary>
        private bool RlvOverlayBlocks(Point position)
        {
            return CurrentRlvEffects.Overlay is { BlocksTouch: true, Texture: { } texture }
                && RlvOverlayImage is { } image
                && image.Id == texture
                && Bounds.Width > 0
                && Bounds.Height > 0
                && image.IsSolidAt(position.X / Bounds.Width, position.Y / Bounds.Height);
        }

        /// <summary>Uploads the world texture of <c>@setcam_textures</c>; called before the world draws.</summary>
        private void PrepareWorldTextureOverride(OpenGlApi api)
        {
            _worldOverrideHandle = _worldOverrideTexture.Prepare(api, WorldTextureOverride, repeat: true);
        }

        /// <summary>
        /// Where the post pass should write: the sphere pass's own target while spheres are active, else the window.
        /// </summary>
        private int BeginRlvSpheres(OpenGlApi api, int framebuffer, int width, int height)
        {
            _rlvSpherePasses = 0;
            if (CurrentRlvEffects.Spheres.IsEmpty
                || _sceneDepthTexture == 0
                || EnsureRlvEffectPrograms(api) == false
                || EnsureRlvSphereTargets(api, width, height) == false)
            {
                return framebuffer;
            }

            return checked((int)_rlvSphereFramebufferA);
        }

        private void DrawRlvSpheres(OpenGlApi api, int framebuffer, int width, int height, int renderWidth, int renderHeight)
        {
            var effects = RlvEffects;
            var spheres = CurrentRlvEffects.Spheres;
            var now = effects?.Now ?? 0;
            var passes = new List<(RlvSphere Sphere, Vector2 Direction)>();
            foreach (var sphere in spheres)
            {
                if (sphere.Mode is RlvSphereMode.Blur or RlvSphereMode.BlurVariable)
                {
                    passes.Add((sphere, new Vector2(1f / width, 0f)));
                    passes.Add((sphere, new Vector2(0f, 1f / height)));
                }
                else
                {
                    passes.Add((sphere, new Vector2(1f / width, 1f / height)));
                }
            }

            if (passes.Count == 0)
            {
                // The last sphere went between the two calls: the image still has to reach the window
                passes.Add((new RlvSphere(Guid.Empty) { ValueMin = default, ValueMax = default }, Vector2.Zero));
            }

            var aspect = renderWidth / (float)Math.Max(1, renderHeight);
            var projection = Matrix4x4.CreatePerspectiveFieldOfView(_currentFieldOfView, aspect, 0.1f, WorldSkyline.FarPlane(_lastDrawDistance));
            Matrix4x4.Invert(projection, out var inverseProjection);
            var avatar = Vector3.Zero;
            if (_renderedViewProjection is { } viewProjection && Camera?.Capture().Position is { } position)
            {
                var clip = Vector4.Transform(new Vector4(SecondLifeCoordinates.ToRenderPosition(position), 1f), viewProjection);
                var view = Vector4.Transform(clip, inverseProjection);
                avatar = new Vector3(view.X, view.Y, view.Z);
            }

            api.UseProgram(_rlvSphereProgram);
            api.BindVertexArray(_skyVertexArray);
            api.Disable(OpenGlApi.DepthTest);
            api.Disable(OpenGlApi.Blend);
            api.DepthMask(false);
            SetCullFace(api, false);
            InvalidateMaterialTextureBindings();
            api.Viewport(0, 0, width, height);
            ref readonly var locations = ref _rlvSphereLocations;
            api.Uniform1i(locations.Image, 0);
            api.Uniform1i(locations.Depth, 1);
            api.UniformMatrix4fv(locations.InverseProjection, 1, false, MatrixToOpenGlColumnMajor(inverseProjection));
            api.Uniform2f(locations.Size, width, height);
            api.ActiveTexture(OpenGlApi.Texture0 + 1);
            api.BindTexture(OpenGlApi.Texture2D, _sceneDepthTexture);
            var fromA = true;
            for (var index = 0; index < passes.Count; index++)
            {
                var (sphere, direction) = passes[index];
                var target = index == passes.Count - 1
                    ? checked((uint)framebuffer)
                    : fromA ? _rlvSphereFramebufferB : _rlvSphereFramebufferA;
                api.BindFramebuffer(OpenGlApi.Framebuffer, target);
                api.ActiveTexture(OpenGlApi.Texture0);
                api.BindTexture(OpenGlApi.Texture2D, fromA ? _rlvSphereTextureA : _rlvSphereTextureB);
                var origin = sphere.Origin == RlvSphereOrigin.Camera ? Vector3.Zero : avatar;
                var parameters = sphere.Parameters.At(now);
                api.Uniform1i(locations.Mode, (int)sphere.Mode);
                api.Uniform4f(locations.Origin, origin.X, origin.Y, origin.Z, 0f);
                api.Uniform4f(locations.Parameters, parameters.X, parameters.Y, parameters.Z, parameters.W);
                api.Uniform4f(
                    locations.Range,
                    sphere.DistanceMin.At(now).X,
                    sphere.DistanceMax.At(now).X,
                    sphere.ValueMin.At(now).X,
                    sphere.ValueMax.At(now).X);
                api.Uniform2f(
                    locations.Extend,
                    sphere.Extend.HasFlag(RlvSphereExtend.InsideMinimum) ? 1f : 0f,
                    sphere.Extend.HasFlag(RlvSphereExtend.BeyondMaximum) ? 1f : 0f);
                api.Uniform2f(locations.Direction, direction.X, direction.Y);
                api.DrawArrays(OpenGlApi.Triangles, 0, 3);
                fromA = fromA == false;
            }

            _rlvSpherePasses = passes.Count;
            RestoreAfterRlvEffect(api);
        }

        private void DrawRlvOverlay(OpenGlApi api, int framebuffer, int width, int height)
        {
            _rlvOverlayDrawn = false;
            var overlay = CurrentRlvEffects.Overlay;
            var image = RlvOverlayImage;
            if (overlay?.Texture is not { } texture || image is null || image.Id != texture)
            {
                _rlvOverlayTexture.Release(api);
                return;
            }

            var now = RlvEffects?.Now ?? 0;
            var alpha = Math.Clamp(overlay.Alpha.At(now).X, 0f, 1f);
            if (alpha <= 0f || EnsureRlvEffectPrograms(api) == false)
            {
                return;
            }

            var handle = _rlvOverlayTexture.Prepare(api, image, repeat: false);
            var tint = overlay.Tint.At(now);
            api.BindFramebuffer(OpenGlApi.Framebuffer, checked((uint)framebuffer));
            api.Viewport(0, 0, width, height);
            api.UseProgram(_rlvOverlayProgram);
            api.BindVertexArray(_skyVertexArray);
            api.Disable(OpenGlApi.DepthTest);
            api.DepthMask(false);
            api.Enable(OpenGlApi.Blend);
            api.BlendFunc(OpenGlApi.SourceAlpha, OpenGlApi.OneMinusSourceAlpha);
            SetCullFace(api, false);
            InvalidateMaterialTextureBindings();
            api.ActiveTexture(OpenGlApi.Texture0);
            api.BindTexture(OpenGlApi.Texture2D, handle);
            api.Uniform1i(_rlvOverlayImageLocation, 0);
            api.Uniform4f(_rlvOverlayColorLocation, tint.X, tint.Y, tint.Z, alpha);
            api.DrawArrays(OpenGlApi.Triangles, 0, 3);
            api.Disable(OpenGlApi.Blend);
            _rlvOverlayDrawn = true;
            RestoreAfterRlvEffect(api);
        }

        private void RestoreAfterRlvEffect(OpenGlApi api)
        {
            api.ActiveTexture(OpenGlApi.Texture0);
            api.DepthMask(true);
            api.Enable(OpenGlApi.DepthTest);
            SetCullFace(api, true);
        }

        private bool EnsureRlvSphereTargets(OpenGlApi api, int width, int height)
        {
            if (_rlvSphereFramebufferA != 0 && _rlvSphereWidth == width && _rlvSphereHeight == height)
            {
                return true;
            }

            DeleteRlvSphereTargets(api);
            if (CreateDofTarget(api, width, height, out _rlvSphereTextureA, out _rlvSphereFramebufferA) == false
                || CreateDofTarget(api, width, height, out _rlvSphereTextureB, out _rlvSphereFramebufferB) == false)
            {
                DeleteRlvSphereTargets(api);
                return false;
            }

            _rlvSphereWidth = width;
            _rlvSphereHeight = height;
            return true;
        }

        private bool EnsureRlvEffectPrograms(OpenGlApi api)
        {
            if (_rlvSphereProgram != 0)
            {
                return true;
            }

            if (_rlvEffectProgramsFailed || _skyVertexArray == 0)
            {
                return false;
            }

            foreach (var (name, vertex, sphere, overlay) in GetRlvEffectShaderSources(_glProfileType))
            {
                var sphereProgram = 0u;
                try
                {
                    sphereProgram = CreateLinkedProgram(api, vertex, sphere);
                    _rlvOverlayProgram = CreateLinkedProgram(api, vertex, overlay);
                }
                catch (NotSupportedException exception)
                {
                    if (sphereProgram != 0)
                    {
                        api.DeleteProgram(sphereProgram);
                    }

                    DiagnosticsHub.Record("renderer", "RLV effect shader unavailable.", new { profile = name, error = exception.Message });
                    continue;
                }

                _rlvSphereProgram = sphereProgram;
                _rlvSphereLocations = new RlvSphereLocations(
                    api.GetUniformLocation(sphereProgram, "uImage"),
                    api.GetUniformLocation(sphereProgram, "uDepth"),
                    api.GetUniformLocation(sphereProgram, "uInverseProjection"),
                    api.GetUniformLocation(sphereProgram, "uSize"),
                    api.GetUniformLocation(sphereProgram, "uMode"),
                    api.GetUniformLocation(sphereProgram, "uOrigin"),
                    api.GetUniformLocation(sphereProgram, "uParameters"),
                    api.GetUniformLocation(sphereProgram, "uRange"),
                    api.GetUniformLocation(sphereProgram, "uExtend"),
                    api.GetUniformLocation(sphereProgram, "uDirection"));
                _rlvOverlayImageLocation = api.GetUniformLocation(_rlvOverlayProgram, "uImage");
                _rlvOverlayColorLocation = api.GetUniformLocation(_rlvOverlayProgram, "uColor");
                return true;
            }

            _rlvEffectProgramsFailed = true;
            return false;
        }

        internal static IReadOnlyList<(string Name, string Vertex, string Sphere, string Overlay)> GetRlvEffectShaderSources(GlProfileType profileType)
        {
            const string vertex = """
                in vec2 aPosition;
                out vec2 vUv;
                void main()
                {
                    vUv = aPosition * 0.5 + 0.5;
                    gl_Position = vec4(aPosition, 0.0, 1.0);
                }
                """;
            const string sphere = """
                precision highp float;
                uniform sampler2D uImage;
                uniform highp sampler2D uDepth;
                uniform mat4 uInverseProjection;
                uniform vec2 uSize;
                uniform int uMode;
                uniform vec4 uOrigin;      // view space
                uniform vec4 uParameters;
                uniform vec4 uRange;       // distance min, max, value min, max
                uniform vec2 uExtend;      // inside the minimum, beyond the maximum
                uniform vec2 uDirection;   // one pixel along the blur axis
                in vec2 vUv;
                out vec4 outputColor;

                float strengthAt(vec2 uv)
                {
                    vec4 ndc = vec4(uv * 2.0 - 1.0, texture(uDepth, uv).r * 2.0 - 1.0, 1.0);
                    vec4 view = uInverseProjection * ndc;
                    float range = distance(view.xyz / view.w, uOrigin.xyz);
                    if (range < uRange.x)
                    {
                        return uRange.z * uExtend.x;
                    }
                    if (range > uRange.y)
                    {
                        return uRange.w * uExtend.y;
                    }
                    return mix(uRange.z, uRange.w, (range - uRange.x) / max(uRange.y - uRange.x, 0.0001));
                }

                vec3 blur(float sigma, int radius)
                {
                    vec3 sum = texture(uImage, vUv).rgb;
                    float total = 1.0;
                    for (int i = 1; i <= radius; i++)
                    {
                        float weight = exp(-float(i * i) / (2.0 * sigma * sigma));
                        vec2 offset = uDirection * float(i);
                        sum += (texture(uImage, vUv + offset).rgb + texture(uImage, vUv - offset).rgb) * weight;
                        total += 2.0 * weight;
                    }
                    return sum / total;
                }

                void main()
                {
                    vec3 color = texture(uImage, vUv).rgb;
                    float strength = strengthAt(vUv);
                    if (strength > 0.0)
                    {
                        if (uMode == 0)
                        {
                            color = mix(color, uParameters.rgb, min(strength, 1.0));
                        }
                        else if (uMode == 1)
                        {
                            color = blur(max(strength * 2.0, 0.1), int(min(ceil(strength * 5.0), 32.0)));
                        }
                        else if (uMode == 2)
                        {
                            color = blur(max(strength, 0.1), int(clamp(uParameters.x, 1.0, 32.0)));
                        }
                        else if (uMode == 3)
                        {
                            vec3 shifted = vec3(
                                texture(uImage, vUv + uParameters.xy / uSize).r,
                                color.g,
                                texture(uImage, vUv + uParameters.zw / uSize).b);
                            color = mix(color, shifted, min(strength, 1.0));
                        }
                        else
                        {
                            vec2 cell = max(uParameters.xy, vec2(1.0)) / uSize;
                            color = texture(uImage, min((floor(vUv / cell) + 0.5) * cell, vec2(1.0))).rgb;
                        }
                    }
                    outputColor = vec4(color, 1.0);
                }
                """;
            // SL pictures are uploaded top row first
            const string overlay = """
                uniform sampler2D uImage;
                uniform vec4 uColor;
                in vec2 vUv;
                out vec4 outputColor;
                void main()
                {
                    outputColor = texture(uImage, vec2(vUv.x, 1.0 - vUv.y)) * uColor;
                }
                """;
            var spheres = BuildPostShaderVariants(profileType, vertex, sphere, string.Empty, string.Empty);
            var overlays = BuildPostShaderVariants(profileType, vertex, overlay, string.Empty, string.Empty);
            return spheres
                .Zip(overlays, (first, second) => (first.Name, first.VertexShader, first.FragmentShader, second.FragmentShader))
                .Where(variant => variant.Name is "GLSL ES 3.00" or "GLSL 1.50")
                .ToList();
        }

        private void DeleteRlvSphereTargets(OpenGlApi api)
        {
            if (_rlvSphereFramebufferA != 0)
            {
                api.DeleteFramebuffers?.Invoke(1, ref _rlvSphereFramebufferA);
            }

            if (_rlvSphereFramebufferB != 0)
            {
                api.DeleteFramebuffers?.Invoke(1, ref _rlvSphereFramebufferB);
            }

            if (_rlvSphereTextureA != 0)
            {
                api.DeleteTextures(1, ref _rlvSphereTextureA);
            }

            if (_rlvSphereTextureB != 0)
            {
                api.DeleteTextures(1, ref _rlvSphereTextureB);
            }

            ForgetRlvSphereTargets();
        }

        private void ForgetRlvSphereTargets()
        {
            _rlvSphereFramebufferA = 0;
            _rlvSphereFramebufferB = 0;
            _rlvSphereTextureA = 0;
            _rlvSphereTextureB = 0;
            _rlvSphereWidth = 0;
            _rlvSphereHeight = 0;
        }

        private void DeleteRlvEffectResources(OpenGlApi api)
        {
            DeleteRlvSphereTargets(api);
            _rlvOverlayTexture.Release(api);
            _worldOverrideTexture.Release(api);
            if (_rlvSphereProgram != 0)
            {
                api.DeleteProgram(_rlvSphereProgram);
                api.DeleteProgram(_rlvOverlayProgram);
            }

            ForgetRlvEffectResources();
        }

        /// <summary>The GL context is gone, and its objects with it.</summary>
        private void ForgetRlvEffectResources()
        {
            ForgetRlvSphereTargets();
            _rlvOverlayTexture.Forget();
            _worldOverrideTexture.Forget();
            _worldOverrideHandle = 0;
            _rlvSphereProgram = 0;
            _rlvOverlayProgram = 0;
            _rlvEffectProgramsFailed = false;
        }

        private readonly record struct RlvSphereLocations(
            int Image,
            int Depth,
            int InverseProjection,
            int Size,
            int Mode,
            int Origin,
            int Parameters,
            int Range,
            int Extend,
            int Direction);

        /// <summary>One texture that follows a <see cref="WorldEffectImage"/>.</summary>
        private sealed class EffectTexture
        {
            private uint _handle;
            private WorldEffectImage? _uploaded;

            public uint Prepare(OpenGlApi api, WorldEffectImage? image, bool repeat)
            {
                if (ReferenceEquals(image, _uploaded))
                {
                    return _handle;
                }

                Release(api);
                if (image is null || image.Width <= 0 || image.Height <= 0 || image.Rgba.Length < image.Width * image.Height * 4)
                {
                    return 0;
                }

                var pixels = GCHandle.Alloc(image.Rgba, GCHandleType.Pinned);
                try
                {
                    var wrap = (int)(repeat ? OpenGlApi.Repeat : OpenGlApi.ClampToEdge);
                    var mipmaps = api.GenerateMipmap is not null;
                    api.ActiveTexture(OpenGlApi.Texture0);
                    api.GenTextures(1, out _handle);
                    api.BindTexture(OpenGlApi.Texture2D, _handle);
                    api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureMinFilter, mipmaps ? OpenGlApi.LinearMipmapLinear : OpenGlApi.Linear);
                    api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureMagFilter, OpenGlApi.Linear);
                    api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureWrapS, wrap);
                    api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureWrapT, wrap);
                    api.TexImage2D(
                        OpenGlApi.Texture2D,
                        0,
                        OpenGlApi.Rgba,
                        image.Width,
                        image.Height,
                        0,
                        OpenGlApi.Rgba,
                        OpenGlApi.UnsignedByte,
                        pixels.AddrOfPinnedObject());
                    api.GenerateMipmap?.Invoke(OpenGlApi.Texture2D);
                }
                finally
                {
                    pixels.Free();
                }

                _uploaded = image;
                return _handle;
            }

            public void Release(OpenGlApi api)
            {
                if (_handle != 0)
                {
                    api.DeleteTextures(1, ref _handle);
                }

                Forget();
            }

            public void Forget()
            {
                _handle = 0;
                _uploaded = null;
            }
        }
    }
}
