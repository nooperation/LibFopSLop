using System.Diagnostics;
using System.Numerics;
using Avalonia.OpenGL;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Controls
{
    /// <summary>
    /// Frames in between (ultra-lite, not official behaviour): while the camera moves only every second frame draws the world. The one
    /// between shows the last finished picture as the camera sees it now, by its depth; the user's own avatar, which moves with the camera, is
    /// moved by its own movement, and what a turning camera uncovers at an edge comes from the world layer, which reaches beyond the
    /// window. Name tags, the HUD and uploads go on in every frame. docs/viewer.md, "Ultra-lite mode".
    /// </summary>
    public sealed partial class WorldViewport
    {
        /// <summary>A camera that went further than this since the picture gets a picture of its own.</summary>
        private const float BetweenMostMetres = 0.35f;
        private const float BetweenMostRadians = 0.06f;

        /// <summary>From here on things at a middle distance, a lamp between a fence and the sky, are looked for too.</summary>
        private const float BetweenAllSearchesMetres = 0.05f;

        /// <summary>The upright cylinder around the own avatar (metres), its lower end just above the ground.</summary>
        private const float BetweenBodyRadius = 0.75f;
        private const float BetweenBodyBelow = 0.95f;
        private const float BetweenBodyAbove = 1.6f;

        private bool? _betweenOverride;
        private bool _betweenUnavailable;
        private uint _betweenProgram;
        private BetweenLocations _betweenLocations;
        private DisplayTransformLocations _betweenDisplayLocations;
        private BetweenPicture? _betweenPicture;
        private bool _betweenThisFrame;
        private float _betweenSkippedSeconds;
        private long _betweenFrames;
        private string _betweenReason = "off";
        private bool _betweenUniformsSet;
        private bool _worldLayerAdvancedBetween;

        private readonly record struct BetweenLocations(
            int Colour, int Depth, int Warp, int Back, int World, int Body, int BodyWarp, int BodyBack, int BodyFoot, int BodySize,
            int Layer, int LayerColour, int LayerDepth, int LayerWarp, int LayerBack, int LayerScale, NearDepthLocations Near);

        /// <summary>What the scene target holds: a whole frame and the cameras it was drawn with.</summary>
        private sealed record BetweenPicture(
            WorldCameraPose Pose, float FieldOfView, float Far, int Width, int Height, bool Underwater, Vector3 AgentPosition, WorldRigidPose? Body);

        /// <summary>Whether every second frame may be made from the one before; on in ultra-lite.</summary>
        public bool BetweenFramesEnabled
        {
            get => _betweenOverride ?? _ultraLite;
            set
            {
                _betweenOverride = value;
                RequestNextFrameRendering();
            }
        }

        /// <summary>
        /// Whether the slices of the world layer are drawn in the frames in between, which cost little else, rather than on top of the
        /// whole ones. Off for a comparison.
        /// </summary>
        public bool BetweenFramesDrawLayer { get; set; } = true;

        /// <summary>Diagnostics: keeps the last picture and makes every frame from it, however far the camera goes.</summary>
        public bool BetweenFramesHeld { get; set; }

        private object DescribeBetweenFrames()
        {
            return new
            {
                enabled = BetweenFramesEnabled,
                unavailable = _betweenUnavailable,
                held = BetweenFramesHeld,
                drawLayer = BetweenFramesDrawLayer,
                frames = _betweenFrames,
                reason = _betweenReason,
            };
        }

        /// <summary>The last whole frame no longer fits, or there is none.</summary>
        private void ForgetBetweenPicture()
        {
            _betweenPicture = null;
        }

        /// <summary>After a whole frame: the scene target can serve the next one.</summary>
        private void KeepBetweenPicture(in WorldCameraPose pose, float far, int framebuffer, int width, int height)
        {
            _betweenSkippedSeconds = 0f;
            _betweenNearDepthCurrent = false;
            _betweenPicture = _snapshotFrame || BetweenFramesEnabled == false || framebuffer == 0 || framebuffer != checked((int)_sceneFramebuffer)
                ? null
                : new BetweenPicture(pose, _currentFieldOfView, far, width, height, _underwater, AgentPosition(), BetweenBody());
        }

        private Vector3 AgentPosition() => Camera?.Capture().Position ?? default;

        private WorldRigidPose? BetweenBody() => SelfAvatarHidden ? null : Scene?.CaptureSelfAvatarPresentation().Pose;

        /// <summary>Why this frame has to draw the world, or null when it can be made from the last one.</summary>
        private string? NeedsWholeFrame(OpenGlApi api, in WorldCameraPose pose, int width, int height, bool hasSceneTarget)
        {
            if (BetweenFramesEnabled == false || _liteMode == false)
            {
                return "off";
            }

            if (_betweenPicture is not { } picture)
            {
                return "no picture";
            }

            if (_snapshotFrame || _film is not null || IsSettling || (_framesRest && BetweenFramesHeld == false))
            {
                return "not now";
            }

            if (BetweenFramesHeld == false && Volatile.Read(ref _pendingCapture) is not null)
            {
                return "captured";
            }

            if (hasSceneTarget == false || _hdrSceneActive || QualityLevel > 0 || _wireframeFrame || _depthOfFieldEnabled
                || _antiAliasingMode != (int)WorldAntiAliasing.None || CurrentRlvEffects.Spheres.IsEmpty == false)
            {
                return "not in this mode";
            }

            if (picture.Width != width || picture.Height != height || picture.Underwater != (WaterHeight is { } water && pose.Eye.Z < water))
            {
                return "another view";
            }

            if (BetweenFramesHeld == false)
            {
                if (_betweenThisFrame)
                {
                    return "its turn";
                }

                if (WorldLayerMath.Drift(picture.Pose, pose, BetweenMostMetres, BetweenMostRadians) > 1f)
                {
                    return "too fast";
                }

                // At a low frame rate one frame is as far as the world layer may go beside what is close here
                if (NearDepthSearch && Vector3.Distance(picture.Pose.Eye, pose.Eye) > _worldLayerMetres)
                {
                    return "things close by";
                }

                var body = BetweenBody();
                if (picture.Body.HasValue != body.HasValue)
                {
                    return "avatar changed";
                }

                // On a vehicle the avatar has no pose of its own, and nothing says what else moves with the camera
                if (body is null && Vector3.DistanceSquared(picture.AgentPosition, AgentPosition()) > 1e-6f)
                {
                    return "carried along";
                }
            }

            return EnsureBetweenProgram(api) ? null : "not supported";
        }

        /// <summary>In a frame in between: the next slice of the world layer, so that the next whole frame need not draw one.</summary>
        private void AdvanceWorldLayerBetween(OpenGlApi api, in WorldCameraPose pose, float aspect, int width, int height)
        {
            if (BetweenFramesDrawLayer == false || BetweenFramesHeld || _worldLayerFront is not { Valid: true })
            {
                return;
            }

            _betweenUniformsSet = false;
            var drawDistance = GetDrawDistance();
            var viewProjection = CreateViewProjection(pose, aspect, WorldSkyline.FarPlane(drawDistance), _currentFieldOfView);
            AdvanceWorldLayer(
                api, pose, aspect, drawDistance, viewProjection, SecondLifeCoordinates.ToRenderPosition(pose.Eye), checked((int)_sceneFramebuffer), width, height);
        }

        /// <summary>A frame in between has set nothing for the world program yet; only one that draws a slice pays for it.</summary>
        private void PrepareWorldLayerBetween(OpenGlApi api, Matrix4x4 viewProjection, Vector3 eye, int width, int height)
        {
            if (_betweenThisFrame == false || _betweenUniformsSet)
            {
                return;
            }

            _betweenUniformsSet = true;
            SetWorldFrameUniforms(api, viewProjection, eye, GetDrawDistance(), width, height, effectsEnabled: false, maximumProbes: 1);
            SetScreenSpaceReflectionUniforms(api, width, height, _renderedCameraFocus - _renderedCameraPosition);
            SetSceneAmbientOcclusionUniforms(api);
        }

        /// <summary>The movement of a rigid body from one pose to another, for render coordinates relative to <paramref name="origin"/>.</summary>
        internal static Matrix4x4 BodyMovement(in WorldRigidPose before, in WorldRigidPose now, Vector3 origin)
        {
            var turn = Quaternion.Normalize(now.Rotation * Quaternion.Conjugate(before.Rotation));
            var movement = Matrix4x4.CreateTranslation(origin - before.Position)
                * Matrix4x4.CreateFromQuaternion(turn)
                * Matrix4x4.CreateTranslation(now.Position - origin);
            return SecondLifeCoordinates.ToRenderSpaceTransform(movement);
        }

        /// <summary>Everything a frame in between shows. The caller has moved the camera and done the uploads.</summary>
        private void DrawBetweenFrame(OpenGlApi api, in WorldCameraPose pose, float aspect, int framebuffer, int outputWidth, int outputHeight)
        {
            var picture = _betweenPicture!;
            var origin = picture.Pose.Eye;
            _renderedViewProjection = CreateViewProjection(pose, aspect, picture.Far, _currentFieldOfView);
            _renderedCameraPosition = SecondLifeCoordinates.ToRenderPosition(pose.Eye);
            _renderedCameraFocus = SecondLifeCoordinates.ToRenderPosition(pose.Focus);
            // Both cameras relative to the picture's own, as for the world layer
            var from = CreateViewProjection(Moved(picture.Pose), aspect, picture.Far, picture.FieldOfView);
            var to = CreateViewProjection(Moved(pose), aspect, picture.Far, _currentFieldOfView);
            Matrix4x4.Invert(from, out var fromInverse);
            Matrix4x4.Invert(to, out var toInverse);

            var moved = Vector3.Distance(picture.Pose.Eye, pose.Eye);
            if (_betweenNearDepthCurrent == false && moved > NearDepthLeastMetres)
            {
                _betweenNearDepth = BuildNearDepth(api, _betweenNearDepth, _sceneDepthTexture, picture.Width, picture.Height);
                _betweenNearDepthCurrent = true;
            }

            api.BindFramebuffer(OpenGlApi.Framebuffer, checked((uint)framebuffer));
            api.Viewport(0, 0, outputWidth, outputHeight);
            api.UseProgram(_betweenProgram);
            SetNearDepthSearch(
                api, _betweenLocations.Near, _betweenNearDepthCurrent ? _betweenNearDepth : null, _sceneDepthTexture, 6, picture.Width, picture.Height, moved, moved > BetweenAllSearchesMetres ? 3 : 1);
            api.BindVertexArray(_skyVertexArray);
            api.Disable(OpenGlApi.DepthTest);
            SetCullFace(api, false);
            api.Disable(OpenGlApi.Blend);
            api.DepthMask(false);
            BindBetweenTexture(api, 0, _betweenLocations.Colour, _sceneColorTexture);
            BindBetweenTexture(api, 1, _betweenLocations.Depth, _sceneDepthTexture);
            api.UniformMatrix4fv(_betweenLocations.Warp, 1, false, MatrixToOpenGlColumnMajor(fromInverse * to));
            api.UniformMatrix4fv(_betweenLocations.Back, 1, false, MatrixToOpenGlColumnMajor(toInverse * from));
            api.UniformMatrix4fv(_betweenLocations.World, 1, false, MatrixToOpenGlColumnMajor(fromInverse));

            var body = BetweenBody();
            var movesBody = picture.Body is { } before && body is { } now
                && (Vector3.DistanceSquared(before.Position, now.Position) > 1e-8f || MathF.Abs(Quaternion.Dot(before.Rotation, now.Rotation)) < 0.9999999f);
            api.Uniform1i(_betweenLocations.Body, movesBody ? 1 : 0);
            if (movesBody)
            {
                var movement = BodyMovement(picture.Body!.Value, body!.Value, origin);
                Matrix4x4.Invert(movement, out var movementBack);
                api.UniformMatrix4fv(_betweenLocations.BodyWarp, 1, false, MatrixToOpenGlColumnMajor(fromInverse * movement * to));
                api.UniformMatrix4fv(_betweenLocations.BodyBack, 1, false, MatrixToOpenGlColumnMajor(toInverse * movementBack * from));
                var foot = SecondLifeCoordinates.ToRenderPosition(picture.Body.Value.Position - new Vector3(0f, 0f, BetweenBodyBelow) - origin);
                api.Uniform3f(_betweenLocations.BodyFoot, foot.X, foot.Y, foot.Z);
                api.Uniform2f(_betweenLocations.BodySize, BetweenBodyRadius, BetweenBodyBelow + BetweenBodyAbove);
            }

            // The layer's textures are always bound: a sampler without one is an error on some drivers
            var layer = _worldLayerFront is { Valid: true } front && _worldLayerHdr == _hdrSceneActive ? front : null;
            BindBetweenTexture(api, 4, _betweenLocations.LayerColour, layer?.Colour ?? _sceneColorTexture);
            BindBetweenTexture(api, 5, _betweenLocations.LayerDepth, layer?.Depth ?? _sceneDepthTexture);
            api.Uniform1i(_betweenLocations.Layer, layer is null ? 0 : 1);
            if (layer is not null)
            {
                var layerFrom = WorldLayerViewProjection(layer, aspect, origin, picture.Width, picture.Height);
                Matrix4x4.Invert(layerFrom, out var layerInverse);
                api.UniformMatrix4fv(_betweenLocations.LayerWarp, 1, false, MatrixToOpenGlColumnMajor(layerInverse * to));
                api.UniformMatrix4fv(_betweenLocations.LayerBack, 1, false, MatrixToOpenGlColumnMajor(toInverse * layerFrom));
                api.Uniform2f(_betweenLocations.LayerScale, picture.Width / (float)_worldLayerWidth, picture.Height / (float)_worldLayerHeight);
            }

            SetDisplayTransformUniforms(api, _betweenDisplayLocations, false, 3);
            api.DrawArrays(OpenGlApi.Triangles, 0, 3);
            api.ActiveTexture(OpenGlApi.Texture0);
            api.DepthMask(true);
            api.Enable(OpenGlApi.DepthTest);
            SetCullFace(api, true);
            InvalidateMaterialTextureBindings();
            InvalidateBlendStateCache();
            DrawRlvOverlay(api, framebuffer, outputWidth, outputHeight);
            _betweenFrames++;

            WorldCameraPose Moved(in WorldCameraPose camera) => camera with { Eye = camera.Eye - origin, Focus = camera.Focus - origin };
        }

        private static void BindBetweenTexture(OpenGlApi api, int unit, int location, uint texture)
        {
            api.ActiveTexture(OpenGlApi.Texture0 + (uint)unit);
            api.BindTexture(OpenGlApi.Texture2D, texture);
            api.Uniform1i(location, unit);
        }

        internal static IReadOnlyList<(string Name, string VertexShader, string FragmentShader)> GetBetweenShaderSources(GlProfileType profileType)
        {
            // The search is the world layer's: where in the picture is the surface that the camera sees here now. A pixel that the avatar covers
            // now, or covered in the picture, is looked up as if all moved like the avatar. In the second case that finds what was
            // just beside it, which stands in for the ground it hid.
            return BuildDofVariants(profileType, """
                uniform sampler2D uColour;
                uniform highp sampler2D uDepth;
                uniform highp mat4 uWarp;
                uniform highp mat4 uBack;
                uniform highp mat4 uWorld;
                uniform int uBody;
                uniform highp mat4 uBodyWarp;
                uniform highp mat4 uBodyBack;
                uniform highp vec3 uBodyFoot;
                uniform highp vec2 uBodySize;
                uniform int uLayer;
                uniform sampler2D uLayerColour;
                uniform highp sampler2D uLayerDepth;
                uniform highp mat4 uLayerWarp;
                uniform highp mat4 uLayerBack;
                uniform highp vec2 uLayerScale;
                in vec2 vUv;
                out vec4 outputColor;
                """ + "\n" + DisplayTransformShaderSource + "\n" + NearDepthSearchSource + "\n" + """
                bool isBody(highp vec3 found)
                {
                    highp vec4 world = uWorld * vec4(found.xy, found.z * 2.0 - 1.0, 1.0);
                    highp vec3 offset = world.xyz / world.w - uBodyFoot;
                    return offset.y > 0.0 && offset.y < uBodySize.y && dot(offset.xz, offset.xz) < uBodySize.x * uBodySize.x;
                }

                void main()
                {
                    highp vec2 wanted = vUv * 2.0 - 1.0;
                    highp vec3 found = search(uWarp, uBack, wanted, vec2(1.0));
                    if (uBody != 0)
                    {
                        highp vec3 moved = search(uBodyWarp, uBodyBack, wanted, vec2(1.0));
                        if (isBody(moved) || isBody(found))
                        {
                            found = moved;
                        }
                    }

                    vec3 colour = colourAt(found);
                    if (uLayer != 0 && max(abs(found.x), abs(found.y)) > 1.0)
                    {
                        highp vec4 start = uLayerBack * vec4(wanted, 1.0, 1.0);
                        highp vec2 place = start.xy / start.w;
                        highp float depth = 1.0;
                        for (int pass = 0; pass < 3; pass++)
                        {
                            depth = textureLod(uLayerDepth, clamp(place * 0.5 + 0.5, 0.0, 1.0), 0.0).r;
                            if (pass < 2)
                            {
                                highp vec4 seen = uLayerWarp * vec4(place, depth * 2.0 - 1.0, 1.0);
                                place += (wanted - seen.xy / max(seen.w, 0.05)) * uLayerScale;
                            }
                        }

                        if (depth < 1.0)
                        {
                            colour = textureLod(uLayerColour, clamp(place * 0.5 + 0.5, 0.0, 1.0), 0.0).rgb;
                        }
                    }

                    outputColor = vec4(clamp(displayEncode(colour), 0.0, 1.0), 1.0);
                }
                """);
        }

        private bool EnsureBetweenProgram(OpenGlApi api)
        {
            if (_betweenProgram != 0)
            {
                return true;
            }

            if (_betweenUnavailable || _skyVertexArray == 0)
            {
                return false;
            }

            foreach (var sources in GetBetweenShaderSources(_glProfileType))
            {
                try
                {
                    var program = CreateLinkedProgram(api, sources.VertexShader, sources.FragmentShader);
                    int Find(string name) => api.GetUniformLocation(program, name);
                    _betweenLocations = new BetweenLocations(
                        Find("uColour"), Find("uDepth"), Find("uWarp"), Find("uBack"), Find("uWorld"), Find("uBody"), Find("uBodyWarp"), Find("uBodyBack"),
                        Find("uBodyFoot"), Find("uBodySize"), Find("uLayer"), Find("uLayerColour"), Find("uLayerDepth"), Find("uLayerWarp"), Find("uLayerBack"),
                        Find("uLayerScale"), NearDepthLocations.Get(api, program));
                    _betweenDisplayLocations = DisplayTransformLocations.Get(api, program);
                    _betweenProgram = program;
                    return true;
                }
                catch (NotSupportedException exception)
                {
                    Trace.TraceWarning($"Shader for frames in between unavailable ({sources.Name}): {exception.Message}");
                }
            }

            _betweenUnavailable = true;
            DiagnosticsHub.Record("renderer", "Frames in between cannot be made on this graphics driver.");
            return false;
        }

        private void DeleteBetweenResources(OpenGlApi api)
        {
            if (_betweenProgram != 0)
            {
                api.DeleteProgram(_betweenProgram);
            }

            ForgetBetweenResources();
        }

        /// <summary>After the graphics context was lost, and everything in it.</summary>
        private void ForgetBetweenResources()
        {
            _betweenProgram = 0;
            _betweenUnavailable = false;
            _betweenPicture = null;
        }
    }
}
