using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using Avalonia.OpenGL;
using LibFopSLop.Avalonia.Character;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Controls
{
    public sealed partial class WorldViewport
    {
        /// <summary>
        /// The hint background, standing in for avatar_thumb_bkgrnd.png (LLVisualParamHint::render draws it before the
        /// avatar); opaque so blended hair and skirts composite as they do in the official thumbnail. Linear, like the
        /// world program's output: about #9BA0AA once encoded.
        /// </summary>
        private static readonly Vector4 AppearanceHintBackground = new(0.33f, 0.35f, 0.40f, 1f);

        /// <summary>
        /// The bake target holds the world program's linear colour (the main view tone-maps its HDR target later); a
        /// thumbnail shown as a UI image needs the sRGB transfer, applied per byte on the read-back pixels.
        /// </summary>
        private static readonly byte[] s_linearToSrgb = BuildLinearToSrgb();

        private static byte[] BuildLinearToSrgb()
        {
            var table = new byte[256];
            for (var index = 0; index < table.Length; index++)
            {
                var linear = index / 255.0;
                var encoded = linear <= 0.0031308 ? linear * 12.92 : 1.055 * Math.Pow(linear, 1.0 / 2.4) - 0.055;
                table[index] = (byte)Math.Clamp((int)Math.Round(encoded * 255.0), 0, 255);
            }

            return table;
        }

        /// <summary>The self overlay's palette with an appearance hint's skeleton; drawn only into the hint target.</summary>
        private readonly SkinPaletteBinding _hintSkin = new();

        private int _appearanceHintsRendered;
        private float _lastAppearanceHintMilliseconds;
        private float _lastAppearanceHintMapMilliseconds;

        /// <summary>The pixel-pack buffer the hint read-back lands in, and the job whose pixels it holds.</summary>
        private uint _hintPackBuffer;
        private WorldAppearanceHintJob? _hintReadback;
        private IntPtr _hintReadbackFence;
        private int _hintReadbackFrames;
        private int _lastHintReadbackFrames;
        private int _hintMaps;
        private int _hintSlowMaps;
        private float _hintMaxMapMilliseconds;

        /// <summary>Read-back maps this session, those over 2 ms, and the slowest (diagnostics).</summary>
        public (int Maps, int Slow, float MaxMilliseconds) AppearanceHintMapStats => (_hintMaps, _hintSlowMaps, _hintMaxMapMilliseconds);

        /// <summary>Frames the last read-back waited for its fence (diagnostics).</summary>
        public int LastAppearanceHintReadbackFrames => _lastHintReadbackFrames;

        /// <summary>Without sync objects the map waits this many frames after the read, which a GPU-bound frame usually covers.</summary>
        private const int HintReadbackFramesWithoutFence = 3;

        /// <summary>
        /// Frames to wait even with a signalled fence. Live on ANGLE (Ahern, 54 hints each): mapping after one frame blocked
        /// 2-19 ms 23 times, after two frames twice (12 ms), after three frames never (slowest 0.21 ms).
        /// </summary>
        private const int MinimumHintReadbackFrames = 3;

        /// <summary>Hint thumbnails drawn this session, the last draw's cost and the last read-back map's cost (diagnostics).</summary>
        public (int Rendered, float LastMilliseconds, float LastMapMilliseconds) AppearanceHintStats =>
            (Volatile.Read(ref _appearanceHintsRendered), _lastAppearanceHintMilliseconds, _lastAppearanceHintMapMilliseconds);

        /// <summary>
        /// Draws the posed appearance hint, if one is waiting: the self overlay with the hint's palette, from the param's
        /// hint camera (LLVisualParamHint::render, lltoolmorph.cpp:254-288), into the shared bake target. At most one per
        /// frame. The pixels go to a pixel-pack buffer and are mapped on the next frame, so the render thread never waits
        /// for the GPU (a synchronous glReadPixels here cost 3-13 ms live; now ~0.3 ms to draw and ~0.1 ms to map); without glMapBufferRange it reads directly.
        /// The scene framebuffer and viewport are restored for the main pass.
        /// </summary>
        private void CompleteAppearanceHint(OpenGlApi api, int restoreFramebuffer, int restoreWidth, int restoreHeight)
        {
            if (FinishAppearanceHintReadback(api) == false
                || Scene is not { } scene
                || scene.AppearanceHints.TakePosed() is not { } job)
            {
                return;
            }

            var pending = true;
            var started = Stopwatch.GetTimestamp();
            try
            {
                if (DrawAppearanceHint(api, job))
                {
                    api.PixelStorei?.Invoke(OpenGlApi.PackAlignment, 1);
                    if (api.MapBufferRange is not null && api.UnmapBuffer is not null)
                    {
                        if (_hintPackBuffer == 0)
                        {
                            api.GenBuffers(1, out _hintPackBuffer);
                            api.BindBuffer(OpenGlApi.PixelPackBuffer, _hintPackBuffer);
                            api.BufferData(OpenGlApi.PixelPackBuffer, new IntPtr(ImpostorBakeSize * ImpostorBakeSize * 4), IntPtr.Zero, OpenGlApi.StreamRead);
                        }
                        else
                        {
                            api.BindBuffer(OpenGlApi.PixelPackBuffer, _hintPackBuffer);
                        }

                        api.ReadPixels!(0, 0, ImpostorBakeSize, ImpostorBakeSize, OpenGlApi.Rgba, OpenGlApi.UnsignedByte, IntPtr.Zero);
                        api.BindBuffer(OpenGlApi.PixelPackBuffer, 0);
                        _hintReadback = job;
                        _hintReadbackFrames = 0;
                        _hintReadbackFence = api.FenceSync?.Invoke(OpenGlApi.SyncGpuCommandsComplete, 0) ?? IntPtr.Zero;
                    }
                    else
                    {
                        var pixels = new byte[ImpostorBakeSize * ImpostorBakeSize * 4];
                        var handle = GCHandle.Alloc(pixels, GCHandleType.Pinned);
                        try
                        {
                            api.ReadPixels!(0, 0, ImpostorBakeSize, ImpostorBakeSize, OpenGlApi.Rgba, OpenGlApi.UnsignedByte, handle.AddrOfPinnedObject());
                        }
                        finally
                        {
                            handle.Free();
                        }

                        CompleteHintImage(job, pixels);
                    }

                    pending = false;
                    Interlocked.Increment(ref _appearanceHintsRendered);
                    _lastAppearanceHintMilliseconds = (float)Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                }
            }
            catch (Exception exception) when (exception is InvalidOperationException or ArgumentException or NotSupportedException)
            {
                Trace.TraceWarning($"Appearance hint {job.ParameterId} could not be drawn: {exception.Message}");
            }
            finally
            {
                api.DepthMask(true);
                api.Disable(OpenGlApi.Blend);
                api.Enable(OpenGlApi.DepthTest);
                SetCullFace(api, true);
                api.BindFramebuffer(OpenGlApi.Framebuffer, checked((uint)restoreFramebuffer));
                api.Viewport(0, 0, restoreWidth, restoreHeight);
                if (pending)
                {
                    job.Completion.TrySetResult(null);
                }
            }
        }

        /// <summary>
        /// Maps a finished hint read-back out of the pack buffer and completes that job. Until its fence signals (polled with
        /// a zero timeout) the job keeps waiting and no new hint is drawn, so mapping never stalls the frame.
        /// </summary>
        /// <returns>False while the read-back is still in flight.</returns>
        private bool FinishAppearanceHintReadback(OpenGlApi api)
        {
            if (_hintReadback is not { } job)
            {
                return true;
            }

            _hintReadbackFrames++;
            if (_hintReadbackFrames < MinimumHintReadbackFrames)
            {
                return false;
            }

            if (_hintReadbackFence != IntPtr.Zero && api.ClientWaitSync is { } wait)
            {
                var status = wait(_hintReadbackFence, 0, 0);
                if (status != OpenGlApi.AlreadySignaled && status != OpenGlApi.ConditionSatisfied && _hintReadbackFrames < 30)
                {
                    return false;
                }
            }
            else if (_hintReadbackFrames < HintReadbackFramesWithoutFence)
            {
                return false;
            }

            _lastHintReadbackFrames = _hintReadbackFrames;
            DeleteHintFence(api);
            _hintReadback = null;
            var started = Stopwatch.GetTimestamp();
            byte[]? pixels = null;
            api.BindBuffer(OpenGlApi.PixelPackBuffer, _hintPackBuffer);
            var length = ImpostorBakeSize * ImpostorBakeSize * 4;
            var mapped = api.MapBufferRange!(OpenGlApi.PixelPackBuffer, IntPtr.Zero, new IntPtr(length), OpenGlApi.MapReadBit);
            if (mapped != IntPtr.Zero)
            {
                pixels = new byte[length];
                Marshal.Copy(mapped, pixels, 0, length);
                api.UnmapBuffer!(OpenGlApi.PixelPackBuffer);
            }

            api.BindBuffer(OpenGlApi.PixelPackBuffer, 0);
            _lastAppearanceHintMapMilliseconds = (float)Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            _hintMaps++;
            _hintSlowMaps += _lastAppearanceHintMapMilliseconds > 2f ? 1 : 0;
            _hintMaxMapMilliseconds = MathF.Max(_hintMaxMapMilliseconds, _lastAppearanceHintMapMilliseconds);
            if (pixels is null)
            {
                job.Completion.TrySetResult(null);
                return true;
            }

            CompleteHintImage(job, pixels);
            return true;
        }

        private void DeleteHintFence(OpenGlApi api)
        {
            if (_hintReadbackFence != IntPtr.Zero)
            {
                api.DeleteSync?.Invoke(_hintReadbackFence);
                _hintReadbackFence = IntPtr.Zero;
            }
        }

        /// <summary>Flips the bottom-up read-back to top-down, applies the sRGB transfer and completes the job.</summary>
        private static void CompleteHintImage(WorldAppearanceHintJob job, byte[] pixels)
        {
            var rowBytes = ImpostorBakeSize * 4;
            var topDown = new byte[pixels.Length];
            for (var row = 0; row < ImpostorBakeSize; row++)
            {
                Buffer.BlockCopy(pixels, (ImpostorBakeSize - 1 - row) * rowBytes, topDown, row * rowBytes, rowBytes);
            }

            var encode = s_linearToSrgb;
            for (var index = 0; index < topDown.Length; index += 4)
            {
                topDown[index] = encode[topDown[index]];
                topDown[index + 1] = encode[topDown[index + 1]];
                topDown[index + 2] = encode[topDown[index + 2]];
                topDown[index + 3] = 255;
            }

            job.Completion.TrySetResult(new WorldAppearanceHintImage(ImpostorBakeSize, ImpostorBakeSize, topDown));
        }

        /// <summary>Context teardown: the pack buffer goes, and a hint still waiting for its pixels gets none.</summary>
        private void DeleteAppearanceHintResources(OpenGlApi api)
        {
            if (_hintPackBuffer != 0)
            {
                api.DeleteBuffers(1, ref _hintPackBuffer);
            }

            if (_hintVertexBuffer != 0)
            {
                api.DeleteBuffers(1, ref _hintVertexBuffer);
            }

            if (_hintVertexArray != 0)
            {
                api.DeleteVertexArrays(1, ref _hintVertexArray);
            }

            foreach (var texture in _hintTexturePool)
            {
                var name = texture;
                api.DeleteTextures(1, ref name);
            }

            _hintTexturePool.Clear();
            _hintTextureSizes.Clear();
            _hintTextureOverrides.Clear();
            _hintPackBuffer = 0;
            _hintVertexBuffer = 0;
            _hintVertexArray = 0;
            _hintVertexBufferBytes = 0;
            _hintCopiedMesh = null;
            DeleteHintFence(api);
            _hintReadback?.Completion.TrySetResult(null);
            _hintReadback = null;
        }

        /// <summary>
        /// Morph hints draw from a hint-only copy of the self overlay's vertex buffer, with the morphed body written over
        /// the body's range; the live buffer is never touched. The copy is GPU-side (glCopyBufferSubData) per morph hint,
        /// and the previous hint draw has finished by then (the read-back waits three frames).
        /// </summary>
        private uint _hintVertexArray;
        private uint _hintVertexBuffer;
        private int _hintVertexBufferBytes;
        private int _hintMorphsApplied;
        private WorldMesh? _hintCopiedMesh;
        private int _hintBufferCopies;

        /// <summary>Full copies of the self overlay into the hint buffer (diagnostics; one per overlay rebuild at most).</summary>
        public int AppearanceHintBufferCopies => _hintBufferCopies;

        /// <summary>Morph hints whose morphed body was swapped into the hint draw (diagnostics).</summary>
        public int AppearanceHintMorphsApplied => _hintMorphsApplied;

        private int _lastHintBodyVertices;
        private ulong _lastHintBodySlots;

        /// <summary>The last morph hint's overlay body range: vertices and the material slots present (diagnostics).</summary>
        public (int Vertices, ulong Slots) LastAppearanceHintBody => (_lastHintBodyVertices, _lastHintBodySlots);

        /// <summary>
        /// Binds the VAO a hint draws from: the live self overlay, or for a morph hint the hint copy with the morphed body.
        /// Falls back to the live overlay (and leaves <see cref="WorldAppearanceHintJob.MorphApplied"/> false) when the
        /// morphed body does not line up with the overlay's body range.
        /// </summary>
        private uint PrepareHintVertexArray(OpenGlApi api, WorldAppearanceHintJob job, WorldMesh avatarMesh)
        {
            if (job.MorphedBody is not { IsBindPose: true } body
                || api.CopyBufferSubData is not { } copy
                || avatarMesh.Skinning is not { } skins
                || skins.Length != avatarMesh.Vertices.Length
                || FindHintBodyRange(avatarMesh, job.AvatarId, body) is not { } range)
            {
                return _avatarVertexArray;
            }

            var bytes = checked(avatarMesh.Vertices.Length * SkinnedVertexStride);
            if (_hintVertexArray == 0)
            {
                api.GenVertexArrays(1, out _hintVertexArray);
                api.GenBuffers(1, out _hintVertexBuffer);
            }

            api.BindVertexArray(_hintVertexArray);
            api.BindBuffer(OpenGlApi.ArrayBuffer, _hintVertexBuffer);
            if (_hintVertexBufferBytes < bytes)
            {
                api.BufferData(OpenGlApi.ArrayBuffer, new IntPtr(bytes), IntPtr.Zero, OpenGlApi.DynamicDraw);
                _hintVertexBufferBytes = bytes;
                _hintCopiedMesh = null;
            }

            // The live buffer is only ever rewritten whole with a new mesh (UploadAvatarMesh), and every morph hint rewrites
            // the body range, so the rest of the copy stays valid until the overlay is replaced.
            if (ReferenceEquals(_hintCopiedMesh, avatarMesh) == false)
            {
                api.BindBuffer(OpenGlApi.CopyReadBuffer, _avatarVertexBuffer);
                copy(OpenGlApi.CopyReadBuffer, OpenGlApi.ArrayBuffer, IntPtr.Zero, IntPtr.Zero, new IntPtr(bytes));
                api.BindBuffer(OpenGlApi.CopyReadBuffer, 0);
                _hintCopiedMesh = avatarMesh;
                _hintBufferCopies++;
            }

            var length = range.Count * SkinnedVertexStride;
            var data = System.Buffers.ArrayPool<byte>.Shared.Rent(length);
            try
            {
                var destination = data.AsSpan(0, length);
                var vertices = avatarMesh.Vertices;
                for (var index = 0; index < range.Count; index++)
                {
                    var source = range.Map[index];
                    var normal = body.Normals[source];
                    if (normal.LengthSquared() < 0.000001f)
                    {
                        normal = Vector3.UnitZ;
                    }

                    var target = range.Start + index;
                    var vertex = vertices[target] with
                    {
                        Position = SecondLifeCoordinates.ToRenderPosition(body.Positions[source]),
                        Normal = Vector3.Normalize(SecondLifeCoordinates.ToRenderDirection(normal)),
                    };
                    var offset = index * SkinnedVertexStride;
                    WorldVertexPacker.Write(destination, offset, in vertex);
                    var packedSkin = WorldSkinPalette.Pack(skins[target]);
                    MemoryMarshal.Write(destination.Slice(offset + SkinWeightByteOffset, 16), in packedSkin);
                }

                var handle = GCHandle.Alloc(data, GCHandleType.Pinned);
                try
                {
                    api.BufferSubData(OpenGlApi.ArrayBuffer, new IntPtr(range.Start * SkinnedVertexStride), new IntPtr(length), handle.AddrOfPinnedObject());
                }
                finally
                {
                    handle.Free();
                }
            }
            finally
            {
                System.Buffers.ArrayPool<byte>.Shared.Return(data);
                System.Buffers.ArrayPool<int>.Shared.Return(range.Map);
            }

            api.BindBuffer(OpenGlApi.ElementArrayBuffer, _avatarIndexBuffer);
            ConfigureSkinnedVertexAttributes(api, skinned: true);
            job.MorphApplied = true;
            _hintMorphsApplied++;
            _lastHintBodyVertices = range.Count;
            _lastHintBodySlots = 0;
            for (var index = range.Start; index < range.Start + range.Count; index++)
            {
                _lastHintBodySlots |= 1UL << avatarMesh.Vertices[index].MaterialSlot;
            }

            return _hintVertexArray;
        }

        /// <summary>
        /// The self body's vertex range in the overlay and, per overlay vertex, its index in the morphed body. Body
        /// vertices are contiguous and carry the avatar's id; parts hidden by Bakes-on-Mesh are left out of the overlay,
        /// so the morphed body's vertices are kept only for the material slots the range contains, in order, and the kept
        /// count must equal the range's. The map is rented; the caller returns it.
        /// </summary>
        internal static (int Start, int Count, int[] Map)? FindHintBodyRange(WorldMesh mesh, Guid avatarId, WorldAvatarGeometry body)
        {
            var vertices = mesh.Vertices;
            var start = 0;
            while (start < vertices.Length && vertices[start].ObjectId != avatarId)
            {
                start++;
            }

            var end = start;
            Span<bool> present = stackalloc bool[64];
            while (end < vertices.Length && vertices[end].ObjectId == avatarId)
            {
                var slot = vertices[end].MaterialSlot;
                if ((uint)slot >= (uint)present.Length)
                {
                    return null;
                }

                present[slot] = true;
                end++;
            }

            var count = end - start;
            if (count == 0 || count > body.VertexCount)
            {
                return null;
            }

            var map = System.Buffers.ArrayPool<int>.Shared.Rent(count);
            var kept = 0;
            for (var index = 0; index < body.VertexCount; index++)
            {
                var slot = body.MaterialSlots[index];
                if ((uint)slot < (uint)present.Length && present[slot])
                {
                    if (kept == count || vertices[start + kept].MaterialSlot != slot)
                    {
                        kept = -1;
                        break;
                    }

                    map[kept++] = index;
                }
            }

            if (kept != count)
            {
                System.Buffers.ArrayPool<int>.Shared.Return(map);
                return null;
            }

            return (start, count, map);
        }

        /// <summary>
        /// Texture ids drawn with a hint composite instead, during one hint draw only (empty otherwise, so the
        /// <see cref="BindTexture"/> check costs one count test). The GL textures are a small reused pool.
        /// </summary>
        private readonly Dictionary<Guid, uint> _hintTextureOverrides = new();
        private readonly List<uint> _hintTexturePool = new();
        private readonly List<(int Width, int Height)> _hintTextureSizes = new();
        private int _hintTexturesUploaded;

        /// <summary>Hint composites uploaded this session (diagnostics).</summary>
        public int AppearanceHintTexturesUploaded => _hintTexturesUploaded;

        internal bool TryGetHintTextureOverride(Guid textureId, out uint handle)
        {
            handle = 0;
            if (_hintTextureOverrides.Count == 0 || _hintTextureOverrides.TryGetValue(textureId, out handle) == false)
            {
                return false;
            }

            _hintTextureBinds++;
            return true;
        }

        private int _hintTextureBinds;
        private int _lastHintOverrideBatches;

        /// <summary>The last texture hint's overlay batches that draw a replaced texture id (diagnostics).</summary>
        public int LastAppearanceHintOverrideBatches => _lastHintOverrideBatches;

        /// <summary>Draws that bound a hint composite in place of the avatar's texture (diagnostics).</summary>
        public int AppearanceHintTextureBinds => _hintTextureBinds;

        /// <summary>Uploads a texture hint's recomposed regions (256² at most) and maps the ids they replace.</summary>
        private void PrepareHintTextures(OpenGlApi api, WorldAppearanceHintJob job)
        {
            if (job.Textures is not { Count: > 0 } textures)
            {
                return;
            }

            for (var index = 0; index < textures.Count; index++)
            {
                var texture = textures[index];
                if (texture.Rgba.Length < texture.Width * texture.Height * 4)
                {
                    continue;
                }

                if (index == _hintTexturePool.Count)
                {
                    api.GenTextures(1, out var created);
                    _hintTexturePool.Add(created);
                    _hintTextureSizes.Add((0, 0));
                }

                var handle = _hintTexturePool[index];
                var reuse = _hintTextureSizes[index] == (texture.Width, texture.Height);
                api.ActiveTexture(OpenGlApi.Texture0);
                _activeMaterialTextureUnit = 0;
                api.BindTexture(OpenGlApi.Texture2D, handle);
                _boundMaterialTextureHandles[0] = handle;
                api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureMinFilter, OpenGlApi.Linear);
                api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureMagFilter, OpenGlApi.Linear);
                api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureWrapS, (int)OpenGlApi.Repeat);
                api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureWrapT, (int)OpenGlApi.Repeat);
                api.PixelStorei?.Invoke(OpenGlApi.UnpackAlignment, 1);
                var pixels = GCHandle.Alloc(texture.Rgba, GCHandleType.Pinned);
                try
                {
                    // Same-size regions rewrite the existing storage instead of reallocating it per hint.
                    if (reuse)
                    {
                        api.TexSubImage2D(OpenGlApi.Texture2D, 0, 0, 0, texture.Width, texture.Height, OpenGlApi.Rgba, OpenGlApi.UnsignedByte, pixels.AddrOfPinnedObject());
                    }
                    else
                    {
                        api.TexImage2D(OpenGlApi.Texture2D, 0, OpenGlApi.Rgba, texture.Width, texture.Height, 0, OpenGlApi.Rgba, OpenGlApi.UnsignedByte, pixels.AddrOfPinnedObject());
                        _hintTextureSizes[index] = (texture.Width, texture.Height);
                    }
                }
                finally
                {
                    pixels.Free();
                }

                _hintTextureOverrides[texture.TextureId] = handle;
                _hintTexturesUploaded++;
            }
        }

        /// <summary>Renders the hint into the bake target; false when the self avatar cannot be drawn.</summary>
        private bool DrawAppearanceHint(OpenGlApi api, WorldAppearanceHintJob job)
        {
            if (api.ReadPixels is null
                || job.Pose is not { } pose
                || _activeAvatarMesh is not { Batches.Count: > 0 } avatarMesh
                || _avatarVertexArray == 0
                || _selfSkin.State.Layout is null
                || _selfSkin.State.TryGetRootMatrix(job.AvatarId, out var root) == false)
            {
                return false;
            }

            var skeleton = SecondLifeAvatarGeometryBuilder.Skeleton;
            var joint = skeleton.IndexOf(job.TargetJoint);
            if (joint < 0)
            {
                joint = skeleton.IndexOf("mHead");
            }

            if (joint < 0 || joint >= pose.WorldMatrices.Length)
            {
                return false;
            }

            var frame = new WorldAvatarSkinFrame(
                s_noHintRoots,
                job.BodyPalette is { } body ? new Dictionary<Guid, Matrix4x4[]> { [job.AvatarId] = body } : s_noHintBodies,
                job.AttachmentTransforms ?? s_noHintTransforms,
                s_noHintBodies,
                0)
            {
                Poses = new Dictionary<Guid, SecondLifeSkeletonPose> { [job.AvatarId] = pose },
            };
            _hintSkin.State.PresentVariant(_selfSkin.State, frame);
            UploadSkinPalette(api, _hintSkin);

            // Camera: target joint plus the elevation, eye at the param's distance and angle around it, both turned by the
            // avatar root's rotation, region Z up.
            var rotation = Matrix4x4.Decompose(root, out _, out var rootRotation, out _)
                ? Quaternion.Normalize(rootRotation)
                : Quaternion.Identity;
            var jointWorld = Vector3.Transform(pose.WorldMatrices[joint].Translation, root);
            var angle = job.CameraAngle * MathF.PI / 180f;
            var target = jointWorld + Vector3.Transform(new Vector3(0f, 0f, job.CameraElevation), rotation);
            var eye = jointWorld + Vector3.Transform(
                new Vector3(job.CameraDistance * MathF.Cos(angle), job.CameraDistance * MathF.Sin(angle), job.CameraElevation),
                rotation);

            var vertexArray = PrepareHintVertexArray(api, job, avatarMesh);
            PrepareHintTextures(api, job);
            if (_hintTextureOverrides.Count != 0)
            {
                var batchHits = 0;
                foreach (var batch in avatarMesh.Batches)
                {
                    batchHits += _hintTextureOverrides.ContainsKey(batch.Material.TextureId) ? 1 : 0;
                }

                _lastHintOverrideBatches = batchHits;
            }
            try
            {
                EnsureImpostorBakeResources(api);
                AttachImpostorColorTexture(api, _impostorColorTexture);
                RenderAvatarBake(
                    api,
                    avatarMesh,
                    vertexArray,
                    _hintSkin,
                    null,
                    SecondLifeCoordinates.ToRenderPosition(eye),
                    SecondLifeCoordinates.ToRenderPosition(target),
                    ImpostorHalfHeight,
                    WorldCamera.DefaultFieldOfView,
                    AppearanceHintBackground);
            }
            finally
            {
                _hintTextureOverrides.Clear();
            }

            return true;
        }

        private static readonly IReadOnlyDictionary<Guid, WorldAvatarRoot> s_noHintRoots = new Dictionary<Guid, WorldAvatarRoot>();
        private static readonly IReadOnlyDictionary<Guid, Matrix4x4[]> s_noHintBodies = new Dictionary<Guid, Matrix4x4[]>();
        private static readonly IReadOnlyDictionary<Guid, Matrix4x4> s_noHintTransforms = new Dictionary<Guid, Matrix4x4>();
    }
}
