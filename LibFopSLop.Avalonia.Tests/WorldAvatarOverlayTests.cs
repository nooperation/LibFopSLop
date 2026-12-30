using System.Numerics;
using LibFopSLop.Avalonia.Character;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Tests
{
    [Collection(AvatarOverlayStaticsCollection.Name)]
    public sealed class WorldAvatarOverlayTests
    {
        [Fact]
        public void AvatarGeometryStoreDoesNotAdvanceTheSceneRevision()
        {
            var scene = new WorldScene();
            var avatarId = Guid.NewGuid();
            scene.AddOrUpdate(CreateAvatar(avatarId));
            var revision = scene.Capture().Revision;
            var version = scene.AvatarGeometryVersion;

            scene.SetAvatarGeometry(avatarId, CreateGeometry());

            Assert.Equal(revision, scene.Capture().Revision);
            Assert.Equal(version + 1, scene.AvatarGeometryVersion);
            Assert.Same(scene.CaptureAvatarGeometry()[avatarId], scene.CaptureAvatarGeometry()[avatarId]);
        }

        [Fact]
        public void UnloadedAvatarsDrawTheLoadingCloudInsteadOfABody()
        {
            // LLVOAvatar::idleUpdateLoadingEffect: a not-fully-loaded avatar's body and attachments
            // are skipped and a cloud particle source is emitted in its place.
            var scene = new WorldScene();
            var avatarId = new Guid("abababab-abab-abab-abab-abababababab");
            scene.AddOrUpdate(CreateAvatar(avatarId) with { AppearanceLoaded = false });
            scene.SetAvatarGeometry(avatarId, CreateGeometry());

            var overlay = WorldAvatarOverlayBuilder.Build(
                scene.Capture(),
                scene.CaptureAvatarGeometry(),
                Vector3.Zero,
                64,
                maximumRemoteAvatars: 8);

            Assert.DoesNotContain(overlay.Vertices, vertex => vertex.ObjectId == avatarId);
            var emitter = Assert.Single(overlay.ParticleEmitters);
            Assert.Equal(avatarId, emitter.ObjectId);
            Assert.Equal(WorldCloudParticleTexture.Id, emitter.System.TextureId);
            Assert.Equal(0x08, emitter.System.Pattern);
            Assert.Equal(4f, emitter.System.Particle.MaxAge);
            Assert.True(emitter.System.Particle.TargetsPosition);
            Assert.True(emitter.System.Particle.IsEmissive);
        }

        [Fact]
        public void RetiredOverlayBuffersAreReusedWhenTopologyIsUnchanged()
        {
            var scene = new WorldScene();
            var avatarId = new Guid("7c7c7c7c-7c7c-7c7c-7c7c-7c7c7c7c7c7c");
            scene.AddOrUpdate(CreateAvatar(avatarId));
            scene.SetAvatarGeometry(avatarId, CreateGeometry());
            var snapshot = scene.Capture();
            var geometries = scene.CaptureAvatarGeometry();
            var first = WorldAvatarOverlayBuilder.Build(snapshot, geometries, Vector3.Zero, 64, maximumRemoteAvatars: 8);

            var buffers = new WorldAvatarOverlayBuffers
            {
                Vertices = first.Vertices,
                Skinning = first.Skinning,
                Indices = first.Indices,
                Slots = first.SkinLayout!.Slots as WorldSkinSlot[],
                Roots = first.SkinLayout.Roots as Guid[],
                RootFallbacks = first.SkinLayout.RootFallbacks as WorldAvatarRoot[],
            };
            var second = WorldAvatarOverlayBuilder.Build(snapshot, geometries, Vector3.Zero, 64, maximumRemoteAvatars: 8, reuseBuffers: buffers);

            Assert.Same(first.Vertices, second.Vertices);
            Assert.Same(first.Skinning, second.Skinning);
            Assert.Same(first.Indices, second.Indices);
            Assert.Same(first.SkinLayout!.Slots, second.SkinLayout!.Slots);
            Assert.Same(first.SkinLayout.Roots, second.SkinLayout.Roots);
            Assert.Same(first.SkinLayout.RootFallbacks, second.SkinLayout.RootFallbacks);
            Assert.Equal(first.Vertices.AsSpan().ToArray(), second.Vertices.AsSpan().ToArray());
            Assert.Equal(first.Indices, second.Indices);
            Assert.Null(buffers.Vertices);
            Assert.Null(buffers.Indices);

            var tiny = new WorldAvatarOverlayBuffers { Vertices = Array.Empty<WorldVertex>(), Indices = Array.Empty<uint>() };
            var third = WorldAvatarOverlayBuilder.Build(snapshot, geometries, Vector3.Zero, 64, maximumRemoteAvatars: 8, reuseBuffers: tiny);
            Assert.Equal(first.Vertices.Length, third.Vertices.Length);
            Assert.Empty(tiny.Vertices ?? Array.Empty<WorldVertex>());
            Assert.Null(tiny.Vertices);
        }

        [Fact]
        public void OverlayRecordsAvatarLocalBoundsForImpostorFraming()
        {
            var scene = new WorldScene();
            var avatarId = new Guid("9a9a9a9a-9a9a-9a9a-9a9a-9a9a9a9a9a9a");
            scene.AddOrUpdate(CreateAvatar(avatarId));
            scene.SetAvatarGeometry(avatarId, CreateGeometry());

            var overlay = WorldAvatarOverlayBuilder.Build(
                scene.Capture(),
                scene.CaptureAvatarGeometry(),
                Vector3.Zero,
                64,
                maximumRemoteAvatars: 8);

            Assert.NotNull(overlay.AvatarBounds);
            Assert.NotNull(overlay.SkinLayout);
            var rootIndex = -1;
            for (var index = 0; index < overlay.SkinLayout!.Roots.Count; index++)
            {
                if (overlay.SkinLayout.Roots[index] == avatarId)
                {
                    rootIndex = index;
                    break;
                }
            }

            Assert.True(rootIndex > 0);
            Assert.True(overlay.AvatarBounds!.TryGetValue(rootIndex, out var bounds));

            // The recorded bounds must equal the vertical extent of the vertices emitted for this
            // avatar, so the impostor bake and card use exactly the body's own window.
            var min = float.PositiveInfinity;
            var max = float.NegativeInfinity;
            foreach (var batch in overlay.Batches)
            {
                if (batch.SkinRoot != rootIndex)
                {
                    continue;
                }

                for (var index = batch.StartIndex; index < batch.StartIndex + batch.IndexCount; index++)
                {
                    var y = overlay.Vertices[overlay.Indices[index]].Position.Y;
                    min = MathF.Min(min, y);
                    max = MathF.Max(max, y);
                }
            }

            Assert.True(float.IsFinite(min));
            Assert.Equal(min, bounds.MinY, 4);
            Assert.Equal(max, bounds.MaxY, 4);
            Assert.Equal(max - min, bounds.Height, 4);
            Assert.Equal((min + max) * 0.5f, bounds.CenterY, 4);
        }

        [Fact]
        public void AvatarProxyBuilderRendersOnlyAvatarsBeyondTheFullOverlayLimit()
        {
            var scene = new WorldScene();
            var nearId = new Guid("56565656-5656-5656-5656-565656565656");
            var farId = new Guid("78787878-7878-7878-7878-787878787878");
            scene.AddOrUpdate(CreateAvatar(nearId));
            scene.AddOrUpdate(CreateAvatar(farId) with
            {
                LocalId = 43,
                Position = new Vector3(40, 10, 20),
            });

            var proxies = WorldAvatarProxyBuilder.Build(
                scene.Capture(),
                Vector3.Zero,
                64,
                selfAvatarId: Guid.Empty,
                maximumFullRemoteAvatars: 1);

            Assert.NotNull(proxies);
            Assert.NotEmpty(proxies.Vertices);
            Assert.Contains(proxies.Vertices, vertex => vertex.ObjectId == farId);
            Assert.DoesNotContain(proxies.Vertices, vertex => vertex.ObjectId == nearId);

            // Lite mode's doll: the same avatar in the same place at a third of the geometry.
            var coarse = WorldAvatarProxyBuilder.Build(
                scene.Capture(),
                Vector3.Zero,
                64,
                selfAvatarId: Guid.Empty,
                maximumFullRemoteAvatars: 1,
                coarse: true);
            Assert.NotNull(coarse);
            Assert.Equal(882, proxies.Vertices.Length);
            Assert.Equal(1344 * 3, proxies.Indices.Length);
            Assert.Equal(297, coarse.Vertices.Length);
            Assert.Equal(384 * 3, coarse.Indices.Length);
            Assert.All(coarse.Vertices, vertex => Assert.Equal(farId, vertex.ObjectId));
            Assert.Single(coarse.Batches);
            static (Vector3 Low, Vector3 High) Bounds(WorldMesh mesh) => (
                mesh.Vertices.Aggregate(new Vector3(float.MaxValue), (low, vertex) => Vector3.Min(low, vertex.Position)),
                mesh.Vertices.Aggregate(new Vector3(float.MinValue), (high, vertex) => Vector3.Max(high, vertex.Position)));
            var (fullLow, fullHigh) = Bounds(proxies);
            var (coarseLow, coarseHigh) = Bounds(coarse);
            // Same height; the width loses only the hands.
            Assert.InRange(coarseHigh.Y - coarseLow.Y, (fullHigh.Y - fullLow.Y) - 0.05f, (fullHigh.Y - fullLow.Y) + 0.05f);
            Assert.InRange(Vector3.Distance((coarseLow + coarseHigh) / 2f, (fullLow + fullHigh) / 2f), 0f, 0.1f);
        }

        [Fact]
        public void OverlayLimitsFullRemoteAvatarsToTheNearestOnes()
        {
            var scene = new WorldScene();
            var nearId = new Guid("12121212-1212-1212-1212-121212121212");
            var farId = new Guid("34343434-3434-3434-3434-343434343434");
            scene.AddOrUpdate(CreateAvatar(nearId));
            scene.AddOrUpdate(CreateAvatar(farId) with
            {
                LocalId = 43,
                Position = new Vector3(40, 10, 20),
            });
            scene.SetAvatarGeometry(nearId, CreateGeometry());
            scene.SetAvatarGeometry(farId, CreateGeometry());

            var overlay = WorldAvatarOverlayBuilder.Build(
                scene.Capture(),
                scene.CaptureAvatarGeometry(),
                Vector3.Zero,
                64,
                maximumRemoteAvatars: 1);

            Assert.NotEmpty(overlay.Vertices);
            Assert.Contains(overlay.Vertices, vertex => vertex.ObjectId == nearId);
            Assert.DoesNotContain(overlay.Vertices, vertex => vertex.ObjectId == farId);
        }

        [Fact]
        public void StaticMeshCanExcludeAvatarsWhileTheOverlayRendersThem()
        {
            var scene = new WorldScene();
            var avatarId = Guid.NewGuid();
            var avatar = CreateAvatar(avatarId) with
            {
                FaceMaterials = Enumerable.Range(0, 21)
                    .Select(_ => new WorldSurfaceMaterial { TextureId = Guid.NewGuid() })
                    .ToArray(),
            };
            scene.AddOrUpdate(avatar);
            scene.SetAvatarGeometry(avatarId, CreateGeometry());
            var snapshot = scene.Capture();
            Assert.Null(snapshot.WaterHeight);
            Assert.Empty(snapshot.Terrain);
            Assert.Single(snapshot.Objects);
            Assert.Equal(WorldPrimitiveShape.Avatar, snapshot.Objects[0].Shape);
            var emptySnapshot = new WorldScene().Capture();
            Assert.Null(emptySnapshot.WaterHeight);
            Assert.Empty(emptySnapshot.Objects);
            var emptyMesh = WorldMeshBuilder.Build(emptySnapshot, Vector3.Zero, 64, includeAvatars: false);
            Assert.All(emptyMesh.Vertices, vertex => Assert.NotEqual(avatarId, vertex.ObjectId));

            var staticMesh = WorldMeshBuilder.Build(snapshot, Vector3.Zero, 64, includeAvatars: false);
            var overlay = WorldAvatarOverlayBuilder.Build(snapshot, scene.CaptureAvatarGeometry(), Vector3.Zero, 64);

            Assert.DoesNotContain(staticMesh.Vertices, vertex => vertex.ObjectId == avatarId);
            Assert.NotEmpty(overlay.Vertices);
            Assert.Equal(6, overlay.Vertices.Length);
            Assert.Equal(6, overlay.Indices.Length);
            Assert.Equal(2, overlay.Batches.Count);
            Assert.All(overlay.Vertices, vertex => Assert.Equal(avatarId, vertex.ObjectId));
        }

        [Fact]
        public void AttachmentTransformsDoNotAdvanceTheSceneRevision()
        {
            var scene = new WorldScene();
            var avatarId = Guid.NewGuid();
            var attachmentId = Guid.NewGuid();
            scene.AddOrUpdate(CreateAvatar(avatarId));
            scene.AddOrUpdate(CreateAttachment(attachmentId, 2));
            var revision = scene.Capture().Revision;
            var version = scene.AvatarGeometryVersion;
            var transform = Matrix4x4.CreateTranslation(1, 2, 3);

            scene.SetAvatarAttachmentTransforms(new Dictionary<Guid, Matrix4x4> { [attachmentId] = transform });

            var snapshot = scene.Capture();
            Assert.Equal(revision, snapshot.Revision);
            // The renderer reads attachment placement from the skin frame, so a pose change never
            // needs to rebuild or re-upload the overlay.
            Assert.Equal(version, scene.AvatarGeometryVersion);
            Assert.Equal(transform, snapshot.AvatarAttachmentTransforms[attachmentId]);
            Assert.Equal((byte)2, snapshot.Objects.Single(worldObject => worldObject.Id == attachmentId).AttachmentPoint);
        }

        [Fact]
        public void AvatarMotionAndWorldTransformsDoNotAdvanceTheOverlayVersion()
        {
            var scene = new WorldScene();
            var avatarId = Guid.NewGuid();
            var attachmentId = Guid.NewGuid();
            scene.AddOrUpdate(CreateAvatar(avatarId));
            scene.AddOrUpdate(CreateAttachment(attachmentId, 2));
            var local = Matrix4x4.CreateTranslation(0, 0, 1);
            scene.SetAvatarAttachmentTransforms(
                new Dictionary<Guid, Matrix4x4> { [attachmentId] = Matrix4x4.CreateTranslation(1, 2, 3) },
                new Dictionary<Guid, Matrix4x4> { [attachmentId] = local });
            var version = scene.AvatarGeometryVersion;

            // Walking changes the avatar transform and the world-space attachment transform, but
            // the renderer presents those with its per-frame delta and the local overlay copies.
            scene.SetAvatarTransform(avatarId, new Vector3(11, 10, 20), Quaternion.Identity);
            scene.SetAvatarAttachmentTransforms(
                new Dictionary<Guid, Matrix4x4> { [attachmentId] = Matrix4x4.CreateTranslation(2, 2, 3) },
                new Dictionary<Guid, Matrix4x4> { [attachmentId] = local });

            Assert.Equal(version, scene.AvatarGeometryVersion);

            scene.SetAvatarAttachmentTransforms(
                new Dictionary<Guid, Matrix4x4> { [attachmentId] = Matrix4x4.CreateTranslation(2, 2, 3) },
                new Dictionary<Guid, Matrix4x4> { [attachmentId] = Matrix4x4.CreateTranslation(0, 0, 2) });

            // Local mounts are read from the skin frame as well; only geometry/appearance changes
            // advance the overlay version now.
            Assert.Equal(version, scene.AvatarGeometryVersion);
            Assert.Equal(
                Matrix4x4.CreateTranslation(0, 0, 2),
                scene.CaptureAvatarAttachmentLocalTransforms()[attachmentId]);
        }

        [Fact]
        public void StaticMeshSkipsAttachmentsAndOverlayUsesThePosedTransform()
        {
            var scene = new WorldScene();
            var avatarId = Guid.NewGuid();
            var attachmentId = Guid.NewGuid();
            scene.AddOrUpdate(CreateAvatar(avatarId));
            scene.AddOrUpdate(CreateAttachment(attachmentId, 6));
            var transform = Matrix4x4.CreateTranslation(10, 10, 25);
            scene.SetAvatarAttachmentTransforms(new Dictionary<Guid, Matrix4x4> { [attachmentId] = transform });
            var snapshot = scene.Capture();

            var staticMesh = WorldMeshBuilder.Build(snapshot, new Vector3(10, 10, 25), 64, includeAvatars: false);
            var overlay = WorldAvatarOverlayBuilder.Build(snapshot, scene.CaptureAvatarGeometry(), new Vector3(10, 10, 25), 64);

            Assert.DoesNotContain(staticMesh.Vertices, vertex => vertex.ObjectId == attachmentId);
            Assert.NotEmpty(overlay.Vertices);
            Assert.All(overlay.Vertices, vertex => Assert.Equal(attachmentId, vertex.ObjectId));
            var resolved = ResolveOverlay(overlay);
            Assert.NotEmpty(resolved.Batches);
            var center = resolved.Vertices.Aggregate(Vector3.Zero, (sum, vertex) => sum + vertex.Position) / resolved.Vertices.Length;
            Assert.InRange(center.X, 9.5f, 10.5f);
            Assert.InRange(center.Y, 24.5f, 25.5f);
            Assert.InRange(center.Z, -10.5f, -9.5f);
        }

        [Fact]
        public void OverlayRebasesAttachmentTransformsOntoTheCurrentAvatar()
        {
            var scene = new WorldScene();
            var avatarId = Guid.NewGuid();
            var attachmentId = Guid.NewGuid();
            var avatar = CreateAvatar(avatarId);
            scene.AddOrUpdate(avatar);
            scene.AddOrUpdate(CreateAttachment(attachmentId, 6));
            var avatarTransform = SecondLifeCoordinates.ResolveObjectTransform(
                avatar,
                new Dictionary<uint, WorldSceneObject> { [avatar.LocalId] = avatar });
            var local = Matrix4x4.CreateTranslation(0, 0, 1);
            scene.SetAvatarAttachmentTransforms(
                new Dictionary<Guid, Matrix4x4> { [attachmentId] = local * avatarTransform },
                new Dictionary<Guid, Matrix4x4> { [attachmentId] = local });

            var before = WorldAvatarOverlayBuilder.Build(
                scene.Capture(),
                scene.CaptureAvatarGeometry(),
                avatar.Position,
                64);
            Assert.NotEmpty(before.Vertices);
            var beforeResolved = ResolveOverlay(before);
            var beforeCenter = beforeResolved.Vertices.Aggregate(Vector3.Zero, (sum, vertex) => sum + vertex.Position) / beforeResolved.Vertices.Length;

            scene.SetAvatarTransform(avatarId, avatar.Position + new Vector3(0, 5, 0), Quaternion.Identity);
            var after = WorldAvatarOverlayBuilder.Build(
                scene.Capture(),
                scene.CaptureAvatarGeometry(),
                avatar.Position,
                64);
            var afterResolved = ResolveOverlay(after);
            var afterCenter = afterResolved.Vertices.Aggregate(Vector3.Zero, (sum, vertex) => sum + vertex.Position) / afterResolved.Vertices.Length;

            // The stored local transform is rebased on the avatar's current transform, so moving
            // the avatar five metres carries the attachment by five metres.
            Assert.Equal(5f, Vector3.Distance(beforeCenter, afterCenter), 2);
        }

        [Fact]
        public void AttachmentBatchesCarryTheirOwnCullSizeThroughTheFragmentCache()
        {
            // AR5: an attachment batch is culled from the avatar root with a generous radius, but the small-feature
            // pixel cull must use the attachment's own size. Both the direct build and the cached-fragment path
            // (the one live remote avatars take) carry it.
            var scene = new WorldScene();
            var avatarId = Guid.NewGuid();
            var attachmentId = Guid.NewGuid();
            var avatar = CreateAvatar(avatarId);
            scene.AddOrUpdate(avatar);
            scene.AddOrUpdate(CreateAttachment(attachmentId, 6));
            var cache = new WorldAvatarOverlayBuilder.AvatarFragmentCache();
            foreach (var pass in new[] { "build", "reuse" })
            {
                var mesh = WorldAvatarOverlayBuilder.Build(
                    scene.Capture(),
                    scene.CaptureAvatarGeometry(),
                    avatar.Position,
                    64,
                    filter: AvatarOverlayFilter.RemoteOnly,
                    avatarRevisions: scene.CaptureAvatarRevisions(),
                    fragmentCache: cache);
                var attachment = Assert.Single(mesh.Batches, batch => batch.SizeRadius >= 0f);
                Assert.True(attachment.SizeRadius > 0f, pass);
                Assert.True(attachment.SizeRadius < attachment.BoundingRadius, pass);
                Assert.Equal(attachment.SizeRadius, attachment.CullSizeRadius);
            }

            Assert.Equal(1, cache.FragmentsReused);
        }

        [Fact]
        public void BakesOnMeshFacesHideOnlyTheirClassicParts()
        {
            var scene = new WorldScene();
            var avatarId = Guid.NewGuid();
            var bodyId = Guid.NewGuid();
            scene.AddOrUpdate(CreateAvatar(avatarId));
            // LLVOAvatar::updateMeshVisibility: an upper-body Bakes-on-Mesh face hides only the classic
            // upper body, whatever the attachment point.
            scene.AddOrUpdate(CreateAttachment(bodyId, 2) with
            {
                Geometry = CreateSkinnedGeometry(),
                GeometryAssetId = Guid.NewGuid(),
                GeometryType = 5,
                FaceMaterials = [new WorldSurfaceMaterial { TextureId = SecondLifeAvatarTextureIds.BakedUpper }],
            });
            scene.SetAvatarGeometry(avatarId, CreateGeometry());
            scene.SetAvatarAttachmentTransforms(new Dictionary<Guid, Matrix4x4>
            {
                [bodyId] = Matrix4x4.CreateTranslation(10, 10, 20),
            });

            var overlay = WorldAvatarOverlayBuilder.Build(scene.Capture(), scene.CaptureAvatarGeometry(), new Vector3(10, 10, 20), 64);

            var body = BodyVertexHeights(overlay, avatarId);
            Assert.NotEmpty(body);
            Assert.All(body, height => Assert.True(height > 1.6f, "only the head remains"));
            Assert.Equal(3, body.Count);
            Assert.Contains(overlay.Vertices, vertex => vertex.ObjectId == bodyId);

            // A head Bakes-on-Mesh face on another attachment hides the head too: nothing classic is left.
            var headId = Guid.NewGuid();
            scene.AddOrUpdate(CreateAttachment(headId, 2) with
            {
                LocalId = 44,
                FaceMaterials = [new WorldSurfaceMaterial { TextureId = SecondLifeAvatarTextureIds.BakedHead }],
            });
            var both = WorldAvatarOverlayBuilder.Build(scene.Capture(), scene.CaptureAvatarGeometry(), new Vector3(10, 10, 20), 64);
            Assert.Empty(BodyVertexHeights(both, avatarId));
        }

        [Fact]
        public void RiggedMeshAtAvatarCenterWithoutBakesOnMeshKeepsTheClassicBody()
        {
            var scene = new WorldScene();
            var avatarId = Guid.NewGuid();
            var attachmentId = Guid.NewGuid();
            scene.AddOrUpdate(CreateAvatar(avatarId));
            scene.AddOrUpdate(CreateAttachment(attachmentId, 40) with
            {
                Geometry = CreateSkinnedGeometry(),
                GeometryAssetId = Guid.NewGuid(),
                GeometryType = 5,
            });
            scene.SetAvatarGeometry(avatarId, CreateGeometry());
            scene.SetAvatarAttachmentTransforms(new Dictionary<Guid, Matrix4x4>
            {
                [attachmentId] = Matrix4x4.CreateTranslation(10, 10, 20),
            });

            var overlay = WorldAvatarOverlayBuilder.Build(scene.Capture(), scene.CaptureAvatarGeometry(), new Vector3(10, 10, 20), 64);

            // The official hides nothing for a rigged mesh without Bakes-on-Mesh faces; such a body is
            // hidden only through its bake (an alpha layer), which the body geometry already reflects.
            Assert.Equal(6, BodyVertexHeights(overlay, avatarId).Count);
            Assert.Contains(overlay.Vertices, vertex => vertex.ObjectId == attachmentId);
        }

        [Fact]
        public void MeshBodyPieceStillLoadingKeepsItsClassicPartVisible()
        {
            var scene = new WorldScene();
            var avatarId = Guid.NewGuid();
            var loadedId = Guid.NewGuid();
            var pendingId = Guid.NewGuid();
            var upper = new WorldSurfaceMaterial[] { new() { TextureId = SecondLifeAvatarTextureIds.BakedUpper } };
            scene.AddOrUpdate(CreateAvatar(avatarId));
            scene.AddOrUpdate(CreateAttachment(loadedId, 40) with
            {
                Geometry = CreateSkinnedGeometry(),
                GeometryAssetId = Guid.NewGuid(),
                GeometryType = 5,
                FaceMaterials = upper,
            });
            var pending = CreateAttachment(pendingId, 40) with
            {
                LocalId = 44,
                GeometryAssetId = Guid.NewGuid(),
                GeometryType = 5,
                FaceMaterials = upper,
            };
            scene.AddOrUpdate(pending);
            scene.SetAvatarGeometry(avatarId, CreateGeometry());
            scene.SetAvatarAttachmentTransforms(new Dictionary<Guid, Matrix4x4>
            {
                [loadedId] = Matrix4x4.CreateTranslation(10, 10, 20),
                [pendingId] = Matrix4x4.CreateTranslation(10, 10, 20),
            });

            var loading = WorldAvatarOverlayBuilder.Build(
                scene.Capture(),
                scene.CaptureAvatarGeometry(),
                new Vector3(10, 10, 20),
                64);

            // One upper-body piece arrived while another (the hands, say) is still downloading. Hiding
            // the classic upper body now would leave the avatar without hands until the rest arrives.
            Assert.Equal(6, BodyVertexHeights(loading, avatarId).Count);
            Assert.Contains(loading.Vertices, vertex => vertex.ObjectId == loadedId);

            scene.AddOrUpdate(pending with { Geometry = CreateSkinnedGeometry() });
            var complete = WorldAvatarOverlayBuilder.Build(
                scene.Capture(),
                scene.CaptureAvatarGeometry(),
                new Vector3(10, 10, 20),
                64);

            Assert.Equal(3, BodyVertexHeights(complete, avatarId).Count);
            Assert.Contains(complete.Vertices, vertex => vertex.ObjectId == loadedId);
            Assert.Contains(complete.Vertices, vertex => vertex.ObjectId == pendingId);
        }

        [Fact]
        public void BodyAndRiggedBatchesArePickedThroughCollisionVolumes()
        {
            var scene = new WorldScene();
            var avatarId = Guid.NewGuid();
            var riggedId = Guid.NewGuid();
            var rigidId = Guid.NewGuid();
            scene.AddOrUpdate(CreateAvatar(avatarId));
            // Rigged on the skull: a rigged body at Avatar Center would hide the classic body.
            scene.AddOrUpdate(CreateAttachment(riggedId, 2) with
            {
                Geometry = CreateSkinnedGeometry(),
                GeometryAssetId = Guid.NewGuid(),
                GeometryType = 5,
            });
            scene.AddOrUpdate(CreateAttachment(rigidId, 40) with { LocalId = 45 });
            scene.SetAvatarGeometry(avatarId, CreateGeometry());
            scene.SetAvatarAttachmentTransforms(new Dictionary<Guid, Matrix4x4>
            {
                [riggedId] = Matrix4x4.CreateTranslation(10, 10, 20),
                [rigidId] = Matrix4x4.CreateTranslation(10, 10, 21),
            });

            var overlay = WorldAvatarOverlayBuilder.Build(scene.Capture(), scene.CaptureAvatarGeometry(), new Vector3(10, 10, 20), 64);

            // LLToolPie picks with pick_rigged = false and LLVOAvatar::lineSegmentIntersect tests collision volumes,
            // so the classic body and rigged meshes are volume-picked and only rigid attachments are mesh-picked.
            var owners = new Dictionary<Guid, bool>();
            foreach (var batch in overlay.Batches)
            {
                for (var index = batch.StartIndex; index < batch.StartIndex + batch.IndexCount; index++)
                {
                    var objectId = overlay.Vertices[(int)overlay.Indices[index]].ObjectId;
                    Assert.Equal(objectId != rigidId, batch.AvatarVolumePicked);
                    owners[objectId] = batch.AvatarVolumePicked;
                }
            }

            Assert.True(owners[avatarId]);
            Assert.True(owners[riggedId]);
            Assert.False(owners[rigidId]);
        }

        [Fact]
        public void UnloadedSculptDoesNotHoldItsClassicPartOpen()
        {
            var scene = new WorldScene();
            var avatarId = Guid.NewGuid();
            var sculptId = Guid.NewGuid();
            scene.AddOrUpdate(CreateAvatar(avatarId));
            scene.AddOrUpdate(CreateAttachment(sculptId, 40) with
            {
                GeometryAssetId = Guid.NewGuid(),
                // A legacy sculpt (type 1) is not a mesh download; its Bakes-on-Mesh face counts at once.
                GeometryType = 1,
                FaceMaterials = [new WorldSurfaceMaterial { TextureId = SecondLifeAvatarTextureIds.BakedHead }],
            });
            scene.SetAvatarGeometry(avatarId, CreateGeometry());
            scene.SetAvatarAttachmentTransforms(new Dictionary<Guid, Matrix4x4>
            {
                [sculptId] = Matrix4x4.CreateTranslation(10, 10, 20),
            });

            var overlay = WorldAvatarOverlayBuilder.Build(
                scene.Capture(),
                scene.CaptureAvatarGeometry(),
                new Vector3(10, 10, 20),
                64);

            var body = BodyVertexHeights(overlay, avatarId);
            Assert.Equal(3, body.Count);
            Assert.All(body, height => Assert.True(height < 1.6f, "the head is hidden"));
        }

        [Fact]
        public void HudAndHiddenAttachmentFacesStillHideTheirParts()
        {
            var scene = new WorldScene();
            var avatarId = Guid.NewGuid();
            var hudId = Guid.NewGuid();
            scene.AddOrUpdate(CreateAvatar(avatarId));
            // updateMeshVisibility walks every attachment point, HUDs included.
            scene.AddOrUpdate(CreateAttachment(hudId, 33) with
            {
                FaceMaterials = [new WorldSurfaceMaterial { TextureId = SecondLifeAvatarTextureIds.BakedHead }],
            });
            scene.SetAvatarGeometry(avatarId, CreateGeometry());

            var overlay = WorldAvatarOverlayBuilder.Build(scene.Capture(), scene.CaptureAvatarGeometry(), new Vector3(10, 10, 20), 64);

            Assert.Equal(3, BodyVertexHeights(overlay, avatarId).Count);
            Assert.DoesNotContain(overlay.Vertices, vertex => vertex.ObjectId == hudId);
        }

        /// <summary>The bind-pose heights (render Y = SL Z) of the classic body vertices the overlay emitted.</summary>
        private static List<float> BodyVertexHeights(WorldMesh overlay, Guid avatarId)
        {
            return overlay.Vertices
                .Where(vertex => vertex.ObjectId == avatarId)
                .Select(vertex => vertex.Position.Y)
                .ToList();
        }

        [Fact]
        public void RemoteAvatarFragmentsAreReusedUntilTheirOwnRevisionChanges()
        {
            var scene = new WorldScene();
            var firstId = new Guid("7a7a7a7a-7a7a-7a7a-7a7a-7a7a7a7a7a7a");
            var secondId = new Guid("8b8b8b8b-8b8b-8b8b-8b8b-8b8b8b8b8b8b");
            scene.AddOrUpdate(CreateAvatar(firstId));
            scene.AddOrUpdate(CreateAvatar(secondId) with { LocalId = 43 });
            scene.SetAvatarGeometry(firstId, CreateGeometry());
            scene.SetAvatarGeometry(secondId, CreateGeometry());
            var cache = new WorldAvatarOverlayBuilder.AvatarFragmentCache();

            WorldMesh Build()
            {
                return WorldAvatarOverlayBuilder.Build(
                    scene.Capture(),
                    scene.CaptureAvatarGeometry(),
                    Vector3.Zero,
                    64,
                    filter: AvatarOverlayFilter.RemoteOnly,
                    avatarRevisions: scene.CaptureAvatarRevisions(),
                    fragmentCache: cache);
            }

            var snapshot = scene.Capture();
            Assert.Equal(2, snapshot.Objects.Count);
            Assert.Equal(2, scene.CaptureAvatarGeometry().Count);
            Assert.Equal(2, scene.CaptureAvatarRevisions().Revisions.Count);
            var direct = WorldAvatarOverlayBuilder.Build(
                snapshot,
                scene.CaptureAvatarGeometry(),
                Vector3.Zero,
                64,
                filter: AvatarOverlayFilter.RemoteOnly);
            Assert.NotEmpty(direct.Vertices);

            Assert.Equal(0, cache.CachedFragments);
            var firstBuild = Build();
            Assert.NotEmpty(firstBuild.Vertices);
            Assert.Equal(2, cache.FragmentsBuilt);
            Assert.Equal(0, cache.FragmentsReused);
            Assert.Equal(2, cache.IncludedAvatarIds.Count);
            Assert.Contains(firstId, cache.IncludedAvatarIds);
            Assert.Contains(secondId, cache.IncludedAvatarIds);

            // Nothing changed: both avatars reuse their bind-pose fragments.
            var secondBuild = Build();
            Assert.Equal(2, cache.FragmentsBuilt);
            Assert.Equal(2, cache.FragmentsReused);
            Assert.Equal(
                ResolveOverlay(firstBuild).Vertices.Select(vertex => vertex.Position).OrderBy(value => value.X).ThenBy(value => value.Y).ThenBy(value => value.Z),
                ResolveOverlay(secondBuild).Vertices.Select(vertex => vertex.Position).OrderBy(value => value.X).ThenBy(value => value.Y).ThenBy(value => value.Z));

            // Root movement is applied at draw time; it must not invalidate either fragment.
            scene.SetAvatarTransform(firstId, new Vector3(12, 10, 20), Quaternion.Identity);
            var movedBuild = Build();
            Assert.Equal(2, cache.FragmentsBuilt);
            Assert.Equal(4, cache.FragmentsReused);
            var movedPositions = ResolveOverlay(movedBuild).Vertices.Select(vertex => vertex.Position).ToArray();
            Assert.Contains(movedPositions, position => MathF.Abs(position.X - 12f) < 0.5f);

            // One avatar's geometry changes: only that fragment is rebuilt.
            scene.SetAvatarGeometry(firstId, CreateGeometry());
            Build();
            Assert.Equal(3, cache.FragmentsBuilt);
            Assert.Equal(5, cache.FragmentsReused);
        }

        [Fact]
        public void AnimeshPalettesInvalidateOnlyTheWearersFragment()
        {
            var scene = new WorldScene();
            var wearerId = new Guid("1e1e1e1e-1e1e-1e1e-1e1e-1e1e1e1e1e1e");
            var otherId = new Guid("2f2f2f2f-2f2f-2f2f-2f2f-2f2f2f2f2f2f");
            var wornId = Guid.NewGuid();
            var freeStandingId = Guid.NewGuid();
            scene.AddOrUpdate(CreateAvatar(wearerId));
            scene.AddOrUpdate(CreateAvatar(otherId) with { LocalId = 44 });
            scene.AddOrUpdate(CreateAttachment(wornId, 2));
            scene.SetAvatarGeometry(wearerId, CreateGeometry());
            scene.SetAvatarGeometry(otherId, CreateGeometry());
            var cache = new WorldAvatarOverlayBuilder.AvatarFragmentCache();

            WorldMesh Build(params Guid[] animated)
            {
                return WorldAvatarOverlayBuilder.Build(
                    scene.Capture(),
                    scene.CaptureAvatarGeometry(),
                    Vector3.Zero,
                    64,
                    filter: AvatarOverlayFilter.RemoteOnly,
                    avatarRevisions: scene.CaptureAvatarRevisions(),
                    fragmentCache: cache,
                    animeshPalettes: animated.ToDictionary(id => id, _ => new[] { Matrix4x4.Identity }));
            }

            var bind = Build();
            Assert.Contains(bind.Vertices, vertex => vertex.ObjectId == wornId);
            Assert.Equal(2, cache.FragmentsBuilt);

            // A free-standing animesh starting to animate does not touch either avatar's fragment.
            Build(freeStandingId);
            Assert.Equal(2, cache.FragmentsBuilt);
            Assert.Equal(2, cache.FragmentsReused);

            // The worn one rebuilds only its wearer, which stops baking it in bind pose.
            var animated = Build(freeStandingId, wornId);
            Assert.Equal(3, cache.FragmentsBuilt);
            Assert.Equal(3, cache.FragmentsReused);
            Assert.DoesNotContain(ResolveOverlay(animated).Vertices, vertex => vertex.ObjectId == wornId);
        }

        [Fact]
        public void ExcludedAvatarFragmentsAreRetainedForAGracePeriodWithinTheBudget()
        {
            var scene = new WorldScene();
            var firstId = new Guid("5c5c5c5c-5c5c-5c5c-5c5c-5c5c5c5c5c5c");
            var secondId = new Guid("6d6d6d6d-6d6d-6d6d-6d6d-6d6d6d6d6d6d");
            scene.AddOrUpdate(CreateAvatar(firstId));
            scene.AddOrUpdate(CreateAvatar(secondId) with { LocalId = 43 });
            scene.SetAvatarGeometry(firstId, CreateGeometry());
            scene.SetAvatarGeometry(secondId, CreateGeometry());
            var cache = new WorldAvatarOverlayBuilder.AvatarFragmentCache();
            var near = Vector3.Zero;
            var far = new Vector3(5000, 5000, 25);
            var second = System.Diagnostics.Stopwatch.Frequency;

            WorldMesh Build(Vector3 camera)
            {
                return WorldAvatarOverlayBuilder.Build(
                    scene.Capture(),
                    scene.CaptureAvatarGeometry(),
                    camera,
                    64,
                    filter: AvatarOverlayFilter.RemoteOnly,
                    avatarRevisions: scene.CaptureAvatarRevisions(),
                    fragmentCache: cache);
            }

            Assert.NotEmpty(Build(near).Vertices);
            cache.PruneNotIncluded(0);
            Assert.Equal(2, cache.FragmentsBuilt);

            // The camera sweeps away: nothing is drawn, but both fragments survive the prune.
            Assert.Empty(Build(far).Vertices);
            cache.PruneNotIncluded(second);
            Assert.Equal(2, cache.CachedFragments);
            Assert.Equal(2, cache.RetainedExcludedFragments);

            // Back within the grace period: replayed, not re-tessellated.
            Assert.NotEmpty(Build(near).Vertices);
            cache.PruneNotIncluded(2 * second);
            Assert.Equal(2, cache.FragmentsBuilt);
            Assert.Equal(2, cache.FragmentsReused);
            Assert.Equal(0, cache.RetainedExcludedFragments);

            // Excluded past the grace period: dropped.
            Build(far);
            cache.PruneNotIncluded(3 * second);
            Assert.Equal(2, cache.CachedFragments);
            cache.PruneNotIncluded(40 * second);
            Assert.Equal(0, cache.CachedFragments);

            // A zero budget drops excluded fragments immediately.
            Build(near);
            cache.PruneNotIncluded(50 * second);
            Assert.Equal(2, cache.CachedFragments);
            cache.RetentionByteBudget = 0;
            Build(far);
            cache.PruneNotIncluded(51 * second);
            Assert.Equal(0, cache.CachedFragments);
        }

        [Fact]
        public void CloudToggleReusesTheCachedBindPoseAvatarFragment()
        {
            var scene = new WorldScene();
            var avatarId = new Guid("2e2e2e2e-2e2e-2e2e-2e2e-2e2e2e2e2e2e");
            var avatar = CreateAvatar(avatarId);
            scene.AddOrUpdate(avatar);
            scene.SetAvatarGeometry(avatarId, CreateGeometry());
            var cache = new WorldAvatarOverlayBuilder.AvatarFragmentCache();

            WorldMesh Build()
            {
                return WorldAvatarOverlayBuilder.Build(
                    scene.CaptureAvatarOverlay(),
                    scene.CaptureAvatarGeometry(),
                    new Vector3(10, 10, 25),
                    64,
                    filter: AvatarOverlayFilter.RemoteOnly,
                    avatarRevisions: scene.CaptureAvatarRevisions(),
                    fragmentCache: cache);
            }

            var first = Build();
            Assert.NotEmpty(first.Vertices);
            Assert.Equal(1, cache.FragmentsBuilt);

            var cloudChanges = scene.AvatarCloudChanges;
            var revision = scene.CaptureAvatarRevisions().Revisions[avatar.Id];
            scene.AddOrUpdate(avatar with { AppearanceLoaded = false });
            var clouded = Build();
            Assert.Empty(clouded.Vertices);
            Assert.Single(clouded.ParticleEmitters);

            scene.AddOrUpdate(avatar);

            // The renderer rebuilds for an avatar whose revision changed or when this count did
            Assert.Equal(revision, scene.CaptureAvatarRevisions().Revisions[avatar.Id]);
            Assert.Equal(cloudChanges + 2, scene.AvatarCloudChanges);
            var restored = Build();
            Assert.Equal(first.Vertices.Length, restored.Vertices.Length);
            Assert.Equal(1, cache.FragmentsBuilt);
            Assert.Equal(1, cache.FragmentsReused);
        }

        [Fact]
        public void ReplayedFragmentsAssembleTheSameOverlayAsAFreshBuild()
        {
            // Cached fragments are referenced as output parts and copied once into the mesh, not appended to
            // the build lists first; a replay must reproduce the fresh build and keep each avatar's slice.
            var scene = new WorldScene();
            var firstId = new Guid("3a3a3a3a-3a3a-3a3a-3a3a-3a3a3a3a3a3a");
            var secondId = new Guid("3b3b3b3b-3b3b-3b3b-3b3b-3b3b3b3b3b3b");
            scene.AddOrUpdate(CreateAvatar(firstId));
            scene.AddOrUpdate(CreateAvatar(secondId) with { LocalId = 50, Position = new Vector3(14, 10, 20) });
            scene.SetAvatarGeometry(firstId, CreateGeometry());
            scene.SetAvatarGeometry(secondId, CreateGeometry());
            var cache = new WorldAvatarOverlayBuilder.AvatarFragmentCache();

            WorldMesh Build()
            {
                return WorldAvatarOverlayBuilder.Build(
                    scene.Capture(),
                    scene.CaptureAvatarGeometry(),
                    new Vector3(10, 10, 25),
                    64,
                    filter: AvatarOverlayFilter.RemoteOnly,
                    avatarRevisions: scene.CaptureAvatarRevisions(),
                    fragmentCache: cache);
            }

            var built = Build();
            var replayed = Build();
            Assert.Equal(2, cache.FragmentsBuilt);
            Assert.Equal(2, cache.FragmentsReused);
            foreach (var mesh in new[] { built, replayed })
            {
                var segments = mesh.AvatarSegments!;
                Assert.Equal(mesh.Vertices.Length, segments.Sum(segment => segment.VertexCount));
                Assert.Equal(mesh.Vertices.Length, mesh.Skinning!.Length);
                Assert.All(mesh.Indices, index => Assert.True(index < mesh.Vertices.Length));
                foreach (var avatarId in new[] { firstId, secondId })
                {
                    var segment = segments.Single(candidate => candidate.AvatarId == avatarId);
                    Assert.True(segment.VertexCount > 0);
                    Assert.All(
                        mesh.Vertices.Skip(segment.VertexStart).Take(segment.VertexCount),
                        vertex => Assert.Equal(avatarId, vertex.ObjectId));
                    var rootBatches = mesh.Batches.Where(batch => batch.SkinRoot == segment.RootIndex).ToArray();
                    Assert.NotEmpty(rootBatches);
                    foreach (var batch in rootBatches)
                    {
                        for (var index = batch.StartIndex; index < batch.StartIndex + batch.IndexCount; index++)
                        {
                            Assert.InRange((int)mesh.Indices[index], segment.VertexStart, segment.VertexStart + segment.VertexCount - 1);
                        }
                    }
                }
            }

            Assert.Equal(built.Vertices, replayed.Vertices);
            Assert.Equal(built.Skinning, replayed.Skinning);
            Assert.Equal(built.Indices, replayed.Indices);
        }

        [Fact]
        public void DeferredRecyclingOverlayReferencesFragmentsAndMatchesTheMergedBuild()
        {
            var scene = new WorldScene();
            var firstId = new Guid("4a4a4a4a-4a4a-4a4a-4a4a-4a4a4a4a4a4a");
            var secondId = new Guid("4b4b4b4b-4b4b-4b4b-4b4b-4b4b4b4b4b4b");
            scene.AddOrUpdate(CreateAvatar(firstId));
            scene.AddOrUpdate(CreateAvatar(secondId) with { LocalId = 50, Position = new Vector3(14, 10, 20) });
            scene.SetAvatarGeometry(firstId, CreateGeometry());
            scene.SetAvatarGeometry(secondId, CreateGeometry());

            WorldMesh Build(WorldAvatarOverlayBuilder.AvatarFragmentCache cache)
            {
                return WorldAvatarOverlayBuilder.Build(
                    scene.Capture(),
                    scene.CaptureAvatarGeometry(),
                    new Vector3(10, 10, 25),
                    64,
                    filter: AvatarOverlayFilter.RemoteOnly,
                    avatarRevisions: scene.CaptureAvatarRevisions(),
                    fragmentCache: cache);
            }

            var merged = Build(new WorldAvatarOverlayBuilder.AvatarFragmentCache());
            var deferred = new WorldAvatarOverlayBuilder.AvatarFragmentCache { DeferRecycling = true };
            var parted = Build(deferred);
            Assert.Null(merged.VertexParts);
            var parts = Assert.IsType<WorldMeshVertexParts>(parted.VertexParts);
            Assert.Empty(parted.Vertices);
            Assert.Null(parted.Skinning);
            Assert.Equal(merged.Vertices.Length, parted.VertexCount);
            var vertices = new WorldVertex[parts.VertexCount];
            parts.CopyVertices(0, vertices.Length, vertices);
            var skins = new WorldVertexSkin[parts.VertexCount];
            parts.CopySkins(0, skins.Length, skins);
            Assert.Equal(merged.Vertices, vertices);
            Assert.Equal(merged.Skinning, skins);
            Assert.Equal(merged.Indices, parted.Indices);
            Assert.Equal(merged.AvatarSegments, parted.AvatarSegments, (left, right) => left.AvatarId == right.AvatarId
                && left.VertexStart == right.VertexStart
                && left.VertexCount == right.VertexCount);
            Assert.Equal(
                merged.AvatarBounds!.OrderBy(pair => pair.Key),
                parted.AvatarBounds!.OrderBy(pair => pair.Key));

            // The bounds come from ranges cached on each fragment; they equal a walk of every batch's indices.
            var expected = new Dictionary<int, (float Min, float Max)>();
            foreach (var batch in merged.Batches.Where(batch => batch.SkinRoot > 0 && batch.IndexCount > 0))
            {
                var range = expected.TryGetValue(batch.SkinRoot, out var known) ? known : (float.PositiveInfinity, float.NegativeInfinity);
                for (var index = batch.StartIndex; index < batch.StartIndex + batch.IndexCount; index++)
                {
                    var y = merged.Vertices[merged.Indices[index]].Position.Y;
                    range = (MathF.Min(range.Item1, y), MathF.Max(range.Item2, y));
                }

                expected[batch.SkinRoot] = range;
            }

            Assert.NotEmpty(expected);
            Assert.Equal(expected.Count, merged.AvatarBounds!.Count);
            foreach (var (root, range) in expected)
            {
                Assert.Equal(new WorldAvatarLocalBounds(range.Min, range.Max), merged.AvatarBounds[root]);
            }

            Assert.Equal(1, parted.OverlayBuildSerial);
        }

        [Fact]
        public void CompactedFragmentsReplayTheSamePackedVerticesFromPackedBytesOnly()
        {
            var scene = new WorldScene();
            var firstId = new Guid("4c4c4c4c-4c4c-4c4c-4c4c-4c4c4c4c4c4c");
            var secondId = new Guid("4d4d4d4d-4d4d-4d4d-4d4d-4d4d4d4d4d4d");
            scene.AddOrUpdate(CreateAvatar(firstId));
            scene.AddOrUpdate(CreateAvatar(secondId) with { LocalId = 50, Position = new Vector3(14, 10, 20) });
            scene.SetAvatarGeometry(firstId, CreateGeometry());
            scene.SetAvatarGeometry(secondId, CreateGeometry());

            WorldMesh Build(WorldAvatarOverlayBuilder.AvatarFragmentCache cache)
            {
                return WorldAvatarOverlayBuilder.Build(
                    scene.Capture(),
                    scene.CaptureAvatarGeometry(),
                    new Vector3(10, 10, 25),
                    64,
                    filter: AvatarOverlayFilter.RemoteOnly,
                    avatarRevisions: scene.CaptureAvatarRevisions(),
                    fragmentCache: cache);
            }

            var merged = Build(new WorldAvatarOverlayBuilder.AvatarFragmentCache());
            var expected = new byte[merged.Vertices.Length * WorldSkinnedVertexPacking.Stride];
            WorldSkinnedVertexPacking.Pack(merged.Vertices, merged.Skinning, expected);

            var cache = new WorldAvatarOverlayBuilder.AvatarFragmentCache { DeferRecycling = true, CompactAfterSeconds = 0 };
            var first = Build(cache);
            // The last segment is the region-space slice (no avatar, no key).
            var fragments = first.AvatarSegments!
                .Where(segment => segment.AvatarId != Guid.Empty)
                .Select(segment => Assert.IsType<WorldAvatarOverlayBuilder.AvatarFragment>(segment.ContentKey))
                .ToArray();
            Assert.Equal(2, fragments.Length);

            // Not packed yet (no upload): the next build cannot compact them.
            var unpacked = Build(cache);
            Assert.Equal(0, cache.Compacted.Fragments);
            Assert.All(unpacked.VertexParts!.Parts.ToArray(), part => Assert.Null(part.Packed));

            foreach (var fragment in fragments)
            {
                Assert.NotNull(fragment.GetPackedSkinnedVertices());
            }

            var compacted = Build(cache);
            Assert.Equal(2, cache.Compacted.Fragments);
            Assert.True(cache.Compacted.Bytes > 0);
            Assert.All(fragments, fragment =>
            {
                Assert.True(fragment.IsCompact);
                Assert.Empty(fragment.Vertices);
                Assert.Empty(fragment.Skins);
            });

            // Same instances (the arena keys resident avatars by them) and the same bytes.
            Assert.Equal(
                fragments,
                compacted.AvatarSegments!.Where(segment => segment.AvatarId != Guid.Empty).Select(segment => segment.ContentKey),
                ReferenceEqualityComparer.Instance);
            var parts = compacted.VertexParts!;
            Assert.All(parts.Parts.ToArray(), part => Assert.NotNull(part.Packed));
            var actual = new byte[parts.VertexCount * WorldSkinnedVertexPacking.Stride];
            parts.PackSkinned(0, parts.VertexCount, actual);
            Assert.Equal(expected, actual);

            // Unpacked reads repack to the same bytes; positions are exact.
            var vertices = new WorldVertex[parts.VertexCount];
            var skins = new WorldVertexSkin[parts.VertexCount];
            parts.CopyVertices(0, vertices.Length, vertices);
            parts.CopySkins(0, skins.Length, skins);
            var repacked = new byte[actual.Length];
            WorldSkinnedVertexPacking.Pack(vertices, skins, repacked);
            Assert.Equal(expected, repacked);
            Assert.Equal(merged.Vertices.Select(vertex => vertex.Position), vertices.Select(vertex => vertex.Position));
            Assert.Equal(merged.Vertices.Select(vertex => vertex.ObjectId), vertices.Select(vertex => vertex.ObjectId));
            Assert.Equal(merged.Vertices.Select(vertex => vertex.MaterialSlot), vertices.Select(vertex => vertex.MaterialSlot));
            Assert.Equal(merged.Indices, compacted.Indices);
            Assert.Equal(
                merged.AvatarBounds!.OrderBy(pair => pair.Key),
                compacted.AvatarBounds!.OrderBy(pair => pair.Key));

            // A changed avatar rebuilds into fresh arrays (a compact fragment has none to lend).
            var geometry = CreateGeometry();
            scene.SetAvatarGeometry(firstId, geometry with { Positions = geometry.Positions.Select(position => position + new Vector3(0, 0, 0.1f)).ToArray() });
            var rebuilt = Build(cache);
            Assert.Equal(merged.Vertices.Length, rebuilt.VertexCount);
            Assert.Contains(rebuilt.VertexParts!.Parts.ToArray(), part => part.Packed is null);
        }

        [Fact]
        public void RemoteUploadReadsFragmentBytesDirectlyWithoutAStagingCopy()
        {
            var scene = new WorldScene();
            var firstId = new Guid("4e4e4e4e-4e4e-4e4e-4e4e-4e4e4e4e4e4e");
            var secondId = new Guid("4f4f4f4f-4f4f-4f4f-4f4f-4f4f4f4f4f4f");
            scene.AddOrUpdate(CreateAvatar(firstId));
            scene.AddOrUpdate(CreateAvatar(secondId) with { LocalId = 50, Position = new Vector3(14, 10, 20) });
            scene.SetAvatarGeometry(firstId, CreateGeometry());
            scene.SetAvatarGeometry(secondId, CreateGeometry());
            var cache = new WorldAvatarOverlayBuilder.AvatarFragmentCache { DeferRecycling = true };
            var mesh = WorldAvatarOverlayBuilder.Build(
                scene.Capture(),
                scene.CaptureAvatarGeometry(),
                new Vector3(10, 10, 25),
                64,
                filter: AvatarOverlayFilter.RemoteOnly,
                avatarRevisions: scene.CaptureAvatarRevisions(),
                fragmentCache: cache);
            var parts = mesh.VertexParts!;
            var expected = new byte[parts.VertexCount * WorldSkinnedVertexPacking.Stride];
            parts.PackSkinned(0, parts.VertexCount, expected);

            var prepared = LibFopSLop.Avalonia.Controls.WorldViewport.PrepareRemoteAvatarMesh(mesh, hint: null);
            try
            {
                var deferred = prepared.DeferredPacking!;
                Assert.True(deferred.HasDirectSources);
                Assert.Equal(expected.Length, prepared.VertexDataLength);
                // Every avatar slice comes from its fragment, so nothing mesh-sized is staged.
                Assert.Empty(prepared.VertexData);
                Assert.Equal(parts.VertexCount, deferred.CopiedVertices);

                var segments = mesh.AvatarSegments!;
                for (var index = 0; index < segments.Count; index++)
                {
                    var segment = segments[index];
                    if (segment.VertexCount == 0)
                    {
                        continue;
                    }

                    var (array, offset) = LibFopSLop.Avalonia.Controls.WorldViewport.LocateRemoteSegmentVertexBytes(prepared, index, segment);
                    var length = segment.VertexCount * WorldSkinnedVertexPacking.Stride;
                    Assert.Same(segment.ContentKey is WorldAvatarOverlayBuilder.AvatarFragment fragment ? fragment.GetPackedSkinnedVertices() : null, array);
                    Assert.Equal(
                        expected.AsSpan(segment.VertexStart * WorldSkinnedVertexPacking.Stride, length).ToArray(),
                        array.AsSpan((int)offset, length).ToArray());
                }
            }
            finally
            {
                prepared.ReleaseVertexData();
            }
        }

        [Fact]
        public void DeferredRecyclingKeepsAnActiveOverlaysFragmentArraysUntilANewerOverlayIsActive()
        {
            var scene = new WorldScene();
            var avatarId = new Guid("5a5a5a5a-5a5a-5a5a-5a5a-5a5a5a5a5a5a");
            scene.AddOrUpdate(CreateAvatar(avatarId));
            scene.SetAvatarGeometry(avatarId, CreateGeometry());
            var cache = new WorldAvatarOverlayBuilder.AvatarFragmentCache { DeferRecycling = true };

            WorldMesh Build()
            {
                return WorldAvatarOverlayBuilder.Build(
                    scene.Capture(),
                    scene.CaptureAvatarGeometry(),
                    new Vector3(10, 10, 25),
                    64,
                    filter: AvatarOverlayFilter.RemoteOnly,
                    avatarRevisions: scene.CaptureAvatarRevisions(),
                    fragmentCache: cache);
            }

            void Change(float offset)
            {
                var geometry = CreateGeometry();
                scene.SetAvatarGeometry(avatarId, geometry with { Positions = geometry.Positions.Select(position => position + new Vector3(0, 0, offset)).ToArray() });
            }

            WorldVertex[] Snapshot(WorldMesh mesh)
            {
                var vertices = new WorldVertex[mesh.VertexCount];
                mesh.VertexParts!.CopyVertices(0, vertices.Length, vertices);
                return vertices;
            }

            WorldVertex[] Arrays(WorldMesh mesh) => mesh.VertexParts!.Parts[0].Vertices;

            var first = Build();
            cache.MarkActive(first.OverlayBuildSerial);
            var firstVertices = Snapshot(first);

            // The first overlay is still active: its fragment is parked, not recycled, by the next two builds.
            Change(0.1f);
            var second = Build();
            Assert.Equal(1, cache.ParkedFragments);
            Change(0.2f);
            var third = Build();
            Assert.Equal(firstVertices, Snapshot(first));
            Assert.NotSame(Arrays(first), Arrays(second));
            Assert.NotSame(Arrays(first), Arrays(third));
            Assert.NotSame(Arrays(second), Arrays(third));

            // Once the third overlay is active, the second's retired fragment arrays are recycled.
            cache.MarkActive(third.OverlayBuildSerial);
            Change(0.3f);
            var fourth = Build();
            Assert.Same(Arrays(second), Arrays(fourth));
            Assert.NotEqual(Snapshot(third), Snapshot(fourth));
        }

        [Fact]
        public void CachedAvatarFragmentReplaysWornParticleEmittersAtTheCurrentRoot()
        {
            var scene = new WorldScene();
            var avatarId = new Guid("0c0c0c0c-0c0c-0c0c-0c0c-0c0c0c0c0c0c");
            var attachmentId = new Guid("1d1d1d1d-1d1d-1d1d-1d1d-1d1d1d1d1d1d");
            scene.AddOrUpdate(CreateAvatar(avatarId));
            scene.AddOrUpdate(CreateAttachment(attachmentId, 2) with
            {
                LocalId = 44,
                Particles = new WorldParticleSystem
                {
                    BurstPartCount = 1,
                    TextureId = Guid.NewGuid(),
                    Particle = new WorldParticleData { MaxAge = 2f },
                },
            });
            scene.SetAvatarGeometry(avatarId, CreateGeometry());
            var cache = new WorldAvatarOverlayBuilder.AvatarFragmentCache();

            WorldMesh Build()
            {
                return WorldAvatarOverlayBuilder.Build(
                    scene.Capture(),
                    scene.CaptureAvatarGeometry(),
                    new Vector3(10, 10, 25),
                    64,
                    filter: AvatarOverlayFilter.RemoteOnly,
                    avatarRevisions: scene.CaptureAvatarRevisions(),
                    fragmentCache: cache);
            }

            var first = Build();
            var firstEmitter = Assert.Single(first.ParticleEmitters, emitter => emitter.ObjectId == attachmentId);
            Assert.Equal(1, cache.FragmentsBuilt);
            Assert.Contains(attachmentId, first.SkinLayout!.EmitterRoots.Keys);

            scene.SetAvatarTransform(avatarId, new Vector3(15, 10, 25), Quaternion.Identity);
            var second = Build();

            // The heavy bind-pose body is reused; only the emitter is replayed using the new root.
            Assert.Equal(1, cache.FragmentsBuilt);
            Assert.Equal(1, cache.FragmentsReused);
            var secondEmitter = Assert.Single(second.ParticleEmitters, emitter => emitter.ObjectId == attachmentId);
            var moved = secondEmitter.Position - firstEmitter.Position;
            Assert.Equal(5f, moved.X, 3);
            Assert.Equal(0f, moved.Y, 3);
            Assert.Equal(5f, moved.Z, 3);
            Assert.Contains(attachmentId, second.SkinLayout!.EmitterRoots.Keys);
            Assert.Equal(first.ParticleEmitters.Count, second.ParticleEmitters.Count);
        }

        [Fact]
        public void FragmentCacheReportsOnlyAvatarsTheBuildIncluded()
        {
            var scene = new WorldScene();
            var nearId = new Guid("9c9c9c9c-9c9c-9c9c-9c9c-9c9c9c9c9c9c");
            var farId = new Guid("adadadad-adad-adad-adad-adadadadadad");
            scene.AddOrUpdate(CreateAvatar(nearId));
            scene.AddOrUpdate(CreateAvatar(farId) with
            {
                Position = new Vector3(50, 0, 0),
                LocalId = 43,
            });
            scene.SetAvatarGeometry(nearId, CreateGeometry());
            scene.SetAvatarGeometry(farId, CreateGeometry());
            var cache = new WorldAvatarOverlayBuilder.AvatarFragmentCache();

            WorldAvatarOverlayBuilder.Build(
                scene.Capture(),
                scene.CaptureAvatarGeometry(),
                Vector3.Zero,
                64,
                filter: AvatarOverlayFilter.RemoteOnly,
                maximumRemoteAvatars: 1,
                avatarRevisions: scene.CaptureAvatarRevisions(),
                fragmentCache: cache);

            // The cap admits only the nearest peer; the distant one is a proxy, so its changes
            // must not be reported as included overlay content.
            Assert.Single(cache.IncludedAvatarIds);
            Assert.Contains(nearId, cache.IncludedAvatarIds);
            Assert.DoesNotContain(farId, cache.IncludedAvatarIds);
        }

        [Theory]
        // LLVOVolume::calcLOD near ramp, then radius / (distance * PI/3) against 0.03/0.06/0.24/3.0.
        [InlineData(0.5f, 4f)]     // very close: every threshold passes, maximum detail
        [InlineData(1.2f, 2.5f)]   // close inspection: 16 sides
        [InlineData(3.5f, 1.5f)]   // normal viewing distance: 8 sides, like the official viewer
        [InlineData(40f, 1f)]      // far away: 6 sides
        public void SculptLodMatchesTheViewerDetailThresholds(float distance, float expectedDetail)
        {
            var detail = WorldAvatarOverlayBuilder.ComputeSculptDetail(
                Vector3.Zero,
                new Vector3(0, 0, distance),
                new Vector3(0.164f, 0, 0));
            Assert.Equal(expectedDetail, detail);
        }

        [Fact]
        public void SculptLodFallsBackToMaximumDetailForUnknownGeometry()
        {
            Assert.Equal(4f, WorldAvatarOverlayBuilder.ComputeSculptDetail(Vector3.Zero, Vector3.Zero, Vector3.One));
            Assert.Equal(4f, WorldAvatarOverlayBuilder.ComputeSculptDetail(Vector3.Zero, new Vector3(0, 0, 3), Vector3.Zero));
            Assert.Equal(4f, WorldAvatarOverlayBuilder.ComputeSculptDetail(
                new Vector3(float.NaN), new Vector3(0, 0, 3), new Vector3(0.164f, 0, 0)));
        }

        [Fact]
        public void AvatarDebugFilterChangesInvalidateCachedFragments()
        {
            var scene = new WorldScene();
            var avatarId = new Guid("9c9c9c9c-9c9c-9c9c-9c9c-9c9c9c9c9c9c");
            scene.AddOrUpdate(CreateAvatar(avatarId));
            scene.SetAvatarGeometry(avatarId, CreateGeometry());
            var cache = new WorldAvatarOverlayBuilder.AvatarFragmentCache();

            WorldMesh Build()
            {
                return WorldAvatarOverlayBuilder.Build(
                    scene.Capture(),
                    scene.CaptureAvatarGeometry(),
                    Vector3.Zero,
                    64,
                    filter: AvatarOverlayFilter.RemoteOnly,
                    avatarRevisions: scene.CaptureAvatarRevisions(),
                    fragmentCache: cache);
            }

            Build();
            Assert.Equal(1, cache.FragmentsBuilt);
            Assert.Equal(0, cache.FragmentsReused);

            // The avatar's own revision did not change, but the debug filter did: the cached fragment
            // must be discarded so a diagnostic A/B capture reflects the new filter.
            WorldAvatarOverlayBuilder.BumpDebugFilters();
            try
            {
                Build();
                Assert.Equal(2, cache.FragmentsBuilt);
                Assert.Equal(0, cache.FragmentsReused);
            }
            finally
            {
                // Leave the global debug generation ahead of anything a cached fragment remembers.
                WorldAvatarOverlayBuilder.BumpDebugFilters();
            }
        }

        [Fact]
        public void OverlayAppliesAlphaFromLoadedAvatarTextures()
        {
            var scene = new WorldScene();
            var avatarId = Guid.NewGuid();
            var textureId = Guid.NewGuid();
            var avatar = CreateAvatar(avatarId) with
            {
                FaceMaterials = Enumerable.Range(0, 21)
                    .Select(index => new WorldSurfaceMaterial
                    {
                        TextureId = index is 8 or 9 ? textureId : Guid.NewGuid(),
                    })
                    .ToArray(),
            };
            scene.AddOrUpdate(avatar);
            scene.SetAvatarGeometry(avatarId, CreateGeometry());
            scene.ApplyTexture(new WorldTextureAsset(textureId, 1, 1, [255, 255, 255, 128], HasAlpha: true));

            var overlay = WorldAvatarOverlayBuilder.Build(scene.Capture(), scene.CaptureAvatarGeometry(), Vector3.Zero, 64);

            Assert.All(
                overlay.Batches.Where(batch => batch.Material.TextureId == textureId),
                batch => Assert.Equal(WorldAlphaMode.Blend, batch.Material.AlphaMode));
            Assert.DoesNotContain(overlay.Batches, batch => batch.Material.TextureId == textureId && batch.Material.AlphaMode == WorldAlphaMode.Opaque);
        }

        [Fact]
        public void RiggedBlendAttachmentsStayApartInDescendingAttachmentOrder()
        {
            // O2: each worn attachment's rigged alpha is its own batch, emitted highest attachment
            // point first and, within a point, the later (higher local id) attachment first, so the
            // viewport's build-order rigged pass matches LLSpatialGroup::CompareRenderOrder.
            var scene = new WorldScene();
            var avatarId = Guid.NewGuid();
            var blend = new WorldSurfaceMaterial { AlphaMode = WorldAlphaMode.Blend, AutoDetectAlpha = false };
            scene.AddOrUpdate(CreateAvatar(avatarId));
            var first = Guid.NewGuid();
            var upper = Guid.NewGuid();
            var later = Guid.NewGuid();
            foreach (var (id, point, localId) in new[] { (first, (byte)2, 50u), (upper, (byte)5, 51u), (later, (byte)2, 52u) })
            {
                scene.AddOrUpdate(CreateAttachment(id, point) with
                {
                    LocalId = localId,
                    Geometry = CreateSkinnedGeometry(),
                    FaceMaterials = [blend],
                });
            }

            var overlay = WorldAvatarOverlayBuilder.Build(scene.Capture(), scene.CaptureAvatarGeometry(), new Vector3(10, 10, 20), 64);

            // AR2: the three groups share a material and follow each other, so they draw as one batch whose
            // triangles keep that order (one draw of adjacent ranges is the draws back to back).
            var blendBatches = overlay.Batches.Where(batch => batch.Material.AlphaMode == WorldAlphaMode.Blend).ToArray();
            var merged = Assert.Single(blendBatches);
            var order = new List<Guid>();
            for (var index = merged.StartIndex; index < merged.StartIndex + merged.IndexCount; index += 3)
            {
                var objectId = overlay.Vertices[(int)overlay.Indices[index]].ObjectId;
                if (order.Count == 0 || order[^1] != objectId)
                {
                    order.Add(objectId);
                }
            }

            Assert.Equal(new[] { upper, later, first }, order);
            Assert.Equal(
                WorldAvatarOverlayBuilder.AttachmentRenderOrder(5, 51),
                Math.Max(WorldAvatarOverlayBuilder.AttachmentRenderOrder(2, 52), WorldAvatarOverlayBuilder.AttachmentRenderOrder(5, 51)));
        }

        [Fact]
        public void RiggedBlendAttachmentsWithDifferentMaterialsStaySeparateBatches()
        {
            var scene = new WorldScene();
            var avatarId = Guid.NewGuid();
            scene.AddOrUpdate(CreateAvatar(avatarId));
            var ids = new[] { Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid() };
            var tints = new[] { new Vector4(1, 0, 0, 0.5f), new Vector4(0, 1, 0, 0.5f), new Vector4(1, 0, 0, 0.5f) };
            for (var index = 0; index < ids.Length; index++)
            {
                scene.AddOrUpdate(CreateAttachment(ids[index], 2) with
                {
                    LocalId = 60u + (uint)index,
                    Geometry = CreateSkinnedGeometry(),
                    FaceMaterials = [new WorldSurfaceMaterial { AlphaMode = WorldAlphaMode.Blend, AutoDetectAlpha = false, Color = tints[index] }],
                });
            }

            var overlay = WorldAvatarOverlayBuilder.Build(scene.Capture(), scene.CaptureAvatarGeometry(), new Vector3(10, 10, 20), 64);

            // Red, green, red in draw order: no two neighbours share a material, so nothing merges and the
            // two red groups are not pulled together across the green one.
            var blendBatches = overlay.Batches.Where(batch => batch.Material.AlphaMode == WorldAlphaMode.Blend).ToArray();
            Assert.Equal(3, blendBatches.Length);
            Assert.Equal(
                new[] { ids[2], ids[1], ids[0] },
                blendBatches.Select(batch => overlay.Vertices[(int)overlay.Indices[batch.StartIndex]].ObjectId).ToArray());
        }

        [Fact]
        public void HiddenRiggedBlendSectionsMoveLastSoVisibleNeighboursMerge()
        {
            // A mesh body hides sections with alpha-0 faces between its visible ones; those are never drawn, so
            // they go after the drawn groups and the two visible red groups become one draw.
            var scene = new WorldScene();
            var avatarId = Guid.NewGuid();
            scene.AddOrUpdate(CreateAvatar(avatarId));
            var ids = new[] { Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid() };
            var alphas = new[] { 0.5f, 0f, 0.5f };
            for (var index = 0; index < ids.Length; index++)
            {
                scene.AddOrUpdate(CreateAttachment(ids[index], 2) with
                {
                    LocalId = 70u + (uint)index,
                    Geometry = CreateSkinnedGeometry(),
                    FaceMaterials = [new WorldSurfaceMaterial { AlphaMode = WorldAlphaMode.Blend, AutoDetectAlpha = false, Color = new Vector4(1, 0, 0, alphas[index]) }],
                });
            }

            var overlay = WorldAvatarOverlayBuilder.Build(scene.Capture(), scene.CaptureAvatarGeometry(), new Vector3(10, 10, 20), 64);

            var blendBatches = overlay.Batches.Where(batch => batch.Material.AlphaMode == WorldAlphaMode.Blend).ToArray();
            Assert.Equal(2, blendBatches.Length);
            Assert.False(blendBatches[0].Material.IsFullyTransparent);
            Assert.True(blendBatches[1].Material.IsFullyTransparent);
            Assert.True(blendBatches[1].StartIndex > blendBatches[0].StartIndex);
            Assert.Equal(ids[1], overlay.Vertices[(int)overlay.Indices[blendBatches[1].StartIndex]].ObjectId);
            Assert.Equal(2 * blendBatches[1].IndexCount, blendBatches[0].IndexCount);
        }

        [Fact]
        public void SkinnedAttachmentUsesAvatarLocalPaletteAndIgnoresAttachmentTransform()
        {
            var scene = new WorldScene();
            var avatarId = Guid.NewGuid();
            var attachmentId = Guid.NewGuid();
            scene.AddOrUpdate(CreateAvatar(avatarId));
            scene.AddOrUpdate(CreateAttachment(attachmentId, 2) with
            {
                Geometry = CreateSkinnedGeometry(),
                Position = new Vector3(999, 999, 999),
            });
            scene.SetAvatarAttachmentSkins(new Dictionary<Guid, Matrix4x4[]>
            {
                // inverseBind (2 m) * posed joint (3 m), as the view model composes it.
                [attachmentId] = [Matrix4x4.CreateTranslation(5, 0, 0)],
            });

            var overlay = WorldAvatarOverlayBuilder.Build(
                scene.Capture(),
                scene.CaptureAvatarGeometry(),
                new Vector3(10, 10, 20),
                64);

            var resolved = ResolveOverlay(overlay);
            Assert.Equal(3, resolved.Vertices.Length);
            Assert.Equal(new Vector3(16, 20, -10), resolved.Vertices[0].Position);
            Assert.Equal(new Vector3(17, 20, -10), resolved.Vertices[1].Position);
            Assert.Equal(new Vector3(16, 20, -11), resolved.Vertices[2].Position);
            Assert.All(resolved.Vertices, vertex => Assert.Equal(attachmentId, vertex.ObjectId));
        }

        [Fact]
        public void RigidChildPrimsOfAttachmentsFollowTheAvatarSubtree()
        {
            var scene = new WorldScene();
            var avatarId = Guid.NewGuid();
            var rootId = Guid.NewGuid();
            var childId = Guid.NewGuid();
            scene.AddOrUpdate(CreateAvatar(avatarId));
            scene.AddOrUpdate(CreateAttachment(rootId, 2));
            scene.AddOrUpdate(CreateAttachment(childId, 0) with
            {
                LocalId = 44,
                ParentLocalId = 43,
                Position = new Vector3(999, 999, 999),
            });
            scene.SetAvatarAttachmentTransforms(new Dictionary<Guid, Matrix4x4>
            {
                [rootId] = Matrix4x4.CreateTranslation(10, 10, 25),
                [childId] = Matrix4x4.CreateTranslation(11, 10, 25),
            });
            var snapshot = scene.Capture();

            var staticMesh = WorldMeshBuilder.Build(snapshot, new Vector3(10, 10, 25), 64, includeAvatars: false);
            var overlay = WorldAvatarOverlayBuilder.Build(snapshot, scene.CaptureAvatarGeometry(), new Vector3(10, 10, 25), 64);

            Assert.DoesNotContain(staticMesh.Vertices, vertex => vertex.ObjectId == rootId || vertex.ObjectId == childId);
            var resolved = ResolveOverlay(overlay);
            var childVertices = resolved.Vertices.Where(vertex => vertex.ObjectId == childId).ToArray();
            Assert.NotEmpty(childVertices);
            var center = childVertices.Aggregate(Vector3.Zero, (sum, vertex) => sum + vertex.Position) / childVertices.Length;
            Assert.InRange(center.X, 10.5f, 11.5f);
            Assert.InRange(center.Y, 24.5f, 25.5f);
            Assert.InRange(center.Z, -10.5f, -9.5f);
        }

        [Fact]
        public void SkinnedChildPrimsOfAttachmentsUseTheAvatarLocalPalette()
        {
            var scene = new WorldScene();
            var avatarId = Guid.NewGuid();
            var rootId = Guid.NewGuid();
            var childId = Guid.NewGuid();
            scene.AddOrUpdate(CreateAvatar(avatarId));
            scene.AddOrUpdate(CreateAttachment(rootId, 2));
            scene.AddOrUpdate(CreateAttachment(childId, 0) with
            {
                LocalId = 44,
                ParentLocalId = 43,
                Geometry = CreateSkinnedGeometry(),
                Position = new Vector3(999, 999, 999),
            });
            scene.SetAvatarAttachmentSkins(new Dictionary<Guid, Matrix4x4[]>
            {
                [childId] = [Matrix4x4.CreateTranslation(5, 0, 0)],
            });

            var overlay = WorldAvatarOverlayBuilder.Build(
                scene.Capture(),
                scene.CaptureAvatarGeometry(),
                new Vector3(10, 10, 20),
                64);

            var resolved = ResolveOverlay(overlay);
            var childVertices = resolved.Vertices.Where(vertex => vertex.ObjectId == childId).ToArray();
            Assert.Equal(3, childVertices.Length);
            Assert.Equal(new Vector3(16, 20, -10), childVertices[0].Position);
            Assert.Equal(new Vector3(17, 20, -10), childVertices[1].Position);
            Assert.Equal(new Vector3(16, 20, -11), childVertices[2].Position);
        }

        [Fact]
        public void WornMeshBakedTextureSentinelsResolveToTheAvatarBake()
        {
            var scene = new WorldScene();
            var avatarId = Guid.NewGuid();
            var attachmentId = Guid.NewGuid();
            var bakedUpperId = Guid.NewGuid();
            var avatar = CreateAvatar(avatarId) with
            {
                FaceMaterials = Enumerable.Range(0, 21)
                    .Select(index => new WorldSurfaceMaterial
                    {
                        TextureId = index == SecondLifeAvatarGeometryBuilder.UpperBodyMaterialFace
                            ? bakedUpperId
                            : Guid.NewGuid(),
                    })
                    .ToArray(),
            };
            scene.AddOrUpdate(avatar);
            scene.AddOrUpdate(CreateAttachment(attachmentId, 2) with
            {
                FaceMaterials =
                [
                    new WorldSurfaceMaterial { TextureId = SecondLifeAvatarTextureIds.BakedUpper },
                ],
            });
            scene.ApplyTexture(new WorldTextureAsset(bakedUpperId, 1, 1, [255, 255, 255, 255], HasAlpha: false));

            var overlay = WorldAvatarOverlayBuilder.Build(
                scene.Capture(),
                scene.CaptureAvatarGeometry(),
                new Vector3(10, 10, 20),
                64);

            Assert.NotEmpty(overlay.Batches);
            Assert.Contains(overlay.Batches, batch => batch.Material.TextureId == bakedUpperId);
            Assert.DoesNotContain(
                overlay.Batches,
                batch => batch.Material.TextureId == SecondLifeAvatarTextureIds.BakedUpper);
        }

        [Fact]
        public void WornPbrMaterialBakeSentinelsResolvePerTextureSlot()
        {
            var scene = new WorldScene();
            var avatarId = Guid.NewGuid();
            var attachmentId = Guid.NewGuid();
            var bakedHeadId = Guid.NewGuid();
            var bakedUpperId = Guid.NewGuid();
            var bakedLowerId = Guid.NewGuid();
            var avatar = CreateAvatar(avatarId) with
            {
                FaceMaterials = Enumerable.Range(0, 21)
                    .Select(index => new WorldSurfaceMaterial
                    {
                        TextureId = index switch
                        {
                            SecondLifeAvatarGeometryBuilder.HeadMaterialFace => bakedHeadId,
                            SecondLifeAvatarGeometryBuilder.UpperBodyMaterialFace => bakedUpperId,
                            SecondLifeAvatarGeometryBuilder.LowerBodyMaterialFace => bakedLowerId,
                            _ => Guid.NewGuid(),
                        },
                    })
                    .ToArray(),
            };
            scene.AddOrUpdate(avatar);
            var pbrMaterialId = Guid.NewGuid();
            scene.AddOrUpdate(CreateAttachment(attachmentId, 2) with
            {
                FaceMaterials =
                [
                    new WorldSurfaceMaterial
                    {
                        PbrMaterialId = pbrMaterialId,
                        Metallic = 1,
                        Roughness = 0.65f,
                        TextureId = SecondLifeAvatarTextureIds.BakedHead,
                        NormalTextureId = SecondLifeAvatarTextureIds.BakedUpper,
                        PbrMetallicRoughnessTextureId = SecondLifeAvatarTextureIds.BakedLower,
                        PbrEmissiveTextureId = SecondLifeAvatarTextureIds.BakedHead,
                    },
                ],
            });

            var overlay = WorldAvatarOverlayBuilder.Build(
                scene.Capture(),
                scene.CaptureAvatarGeometry(),
                new Vector3(10, 10, 20),
                64);

            var material = Assert.Single(overlay.Batches, batch => batch.Material.PbrMaterialId == pbrMaterialId).Material;
            Assert.Equal(pbrMaterialId, material.PbrMaterialId);
            Assert.Equal(bakedHeadId, material.TextureId);
            Assert.Equal(bakedUpperId, material.NormalTextureId);
            Assert.Equal(bakedLowerId, material.PbrMetallicRoughnessTextureId);
            Assert.Equal(bakedHeadId, material.PbrEmissiveTextureId);
        }

        [Fact]
        public void EmptyAvatarGeometryDoesNotProduceAnOverlayBatch()
        {
            var scene = new WorldScene();
            var avatarId = Guid.NewGuid();
            scene.AddOrUpdate(CreateAvatar(avatarId));
            scene.SetAvatarGeometry(avatarId, WorldAvatarGeometry.Empty);

            var overlay = WorldAvatarOverlayBuilder.Build(scene.Capture(), scene.CaptureAvatarGeometry(), Vector3.Zero, 64);

            Assert.Empty(overlay.Vertices);
            Assert.Empty(overlay.Indices);
            Assert.Empty(overlay.Batches);
        }

        [Fact]
        public void JellyAvatarsHideAttachmentsAndDrawAFlatBody()
        {
            var scene = new WorldScene();
            var avatarId = new Guid("9b9b9b9b-9b9b-9b9b-9b9b-9b9b9b9b9b9b");
            var attachmentId = new Guid("9c9c9c9c-9c9c-9c9c-9c9c-9c9c9c9c9c9c");
            scene.AddOrUpdate(CreateAvatar(avatarId));
            scene.AddOrUpdate(CreateAttachment(attachmentId, 2) with
            {
                Geometry = new WorldObjectMesh(
                    [Vector3.Zero, Vector3.UnitX, Vector3.UnitY],
                    [Vector3.UnitZ, Vector3.UnitZ, Vector3.UnitZ],
                    [Vector2.Zero, Vector2.UnitX, Vector2.UnitY],
                    [0u, 1u, 2u]),
            });
            scene.SetAvatarGeometry(avatarId, CreateGeometry());

            var normal = WorldAvatarOverlayBuilder.Build(
                scene.Capture(),
                scene.CaptureAvatarGeometry(),
                Vector3.Zero,
                64,
                maximumRemoteAvatars: 8);
            // Body (2 triangles) plus the attachment triangle merge into one white batch.
            Assert.Equal(9, normal.Indices.Length);

            var tint = new Vector4(0.28f, 0f, 0f, 1f);
            var jelly = WorldAvatarOverlayBuilder.Build(
                scene.Capture(),
                scene.CaptureAvatarGeometry(),
                Vector3.Zero,
                64,
                maximumRemoteAvatars: 8,
                jellyAvatars: new Dictionary<Guid, Vector4> { [avatarId] = tint },
                jellyRevision: 1);

            // The attachment is gone and the system body is drawn in the muted colour, lit like the
            // official impostor (not fullbright).
            Assert.Equal(6, jelly.Indices.Length);
            var batch = Assert.Single(jelly.Batches);
            Assert.False(batch.Material.Fullbright);
            Assert.Equal(tint.X, batch.Material.Color.X, 4);
            Assert.Equal(tint.Y, batch.Material.Color.Y, 4);
            Assert.Equal(tint.Z, batch.Material.Color.Z, 4);
        }

        [Fact]
        public void HiddenAvatarsProduceNoBodyOrAttachmentsButSelfIsExempt()
        {
            var scene = new WorldScene();
            var remoteId = new Guid("9d9d9d9d-9d9d-9d9d-9d9d-9d9d9d9d9d9d");
            var selfId = new Guid("9e9e9e9e-9e9e-9e9e-9e9e-9e9e9e9e9e9e");
            var attachmentId = new Guid("9f9f9f9f-9f9f-9f9f-9f9f-9f9f9f9f9f9f");
            scene.AddOrUpdate(CreateAvatar(remoteId));
            scene.AddOrUpdate(CreateAvatar(selfId) with
            {
                LocalId = 44,
                Position = new Vector3(12, 10, 20),
            });
            scene.AddOrUpdate(CreateAttachment(attachmentId, 2));
            scene.SetAvatarGeometry(remoteId, CreateGeometry());
            scene.SetAvatarGeometry(selfId, CreateGeometry());

            var normal = WorldAvatarOverlayBuilder.Build(
                scene.Capture(),
                scene.CaptureAvatarGeometry(),
                Vector3.Zero,
                64,
                selfAvatarId: selfId,
                filter: AvatarOverlayFilter.RemoteOnly,
                maximumRemoteAvatars: 8);
            Assert.NotEmpty(normal.Indices);

            var hidden = WorldAvatarOverlayBuilder.Build(
                scene.Capture(),
                scene.CaptureAvatarGeometry(),
                Vector3.Zero,
                64,
                selfAvatarId: selfId,
                filter: AvatarOverlayFilter.RemoteOnly,
                maximumRemoteAvatars: 8,
                hiddenAvatars: new HashSet<Guid> { remoteId });
            // Body and its attachment both disappear (official AOA_INVISIBLE parity).
            Assert.Empty(hidden.Vertices);
            Assert.Empty(hidden.Indices);
            Assert.Empty(hidden.Batches);

            // The self avatar is never blocked out of its own view.
            var self = WorldAvatarOverlayBuilder.Build(
                scene.Capture(),
                scene.CaptureAvatarGeometry(),
                Vector3.Zero,
                64,
                selfAvatarId: selfId,
                filter: AvatarOverlayFilter.SelfOnly,
                hiddenAvatars: new HashSet<Guid> { selfId });
            Assert.NotEmpty(self.Indices);
        }

        [Fact]
        public void HiddenAvatarsDoNotConsumeFullOverlaySlotsOrGetProxies()
        {
            var scene = new WorldScene();
            var hiddenId = new Guid("a1a1a1a1-a1a1-a1a1-a1a1-a1a1a1a1a1a1");
            var nearId = new Guid("a2a2a2a2-a2a2-a2a2-a2a2-a2a2a2a2a2a2");
            var farId = new Guid("a3a3a3a3-a3a3-a3a3-a3a3-a3a3a3a3a3a3");
            scene.AddOrUpdate(CreateAvatar(hiddenId));
            scene.AddOrUpdate(CreateAvatar(nearId) with
            {
                LocalId = 43,
                Position = new Vector3(20, 10, 20),
            });
            scene.AddOrUpdate(CreateAvatar(farId) with
            {
                LocalId = 44,
                Position = new Vector3(40, 10, 20),
            });
            scene.SetAvatarGeometry(hiddenId, CreateGeometry());
            scene.SetAvatarGeometry(nearId, CreateGeometry());
            scene.SetAvatarGeometry(farId, CreateGeometry());
            var hidden = new HashSet<Guid> { hiddenId };

            var selection = WorldAvatarLodSelector.Select(
                scene.Capture(),
                Vector3.Zero,
                64,
                selfAvatarId: Guid.Empty,
                maximumFullRemoteAvatars: 1,
                hiddenAvatars: hidden);
            Assert.DoesNotContain(hiddenId, selection.FullAvatars);
            Assert.DoesNotContain(hiddenId, selection.ProxyAvatars);
            Assert.Contains(nearId, selection.FullAvatars);
            Assert.Contains(farId, selection.ProxyAvatars);

            var proxies = WorldAvatarProxyBuilder.Build(
                scene.Capture(),
                Vector3.Zero,
                64,
                selfAvatarId: Guid.Empty,
                maximumFullRemoteAvatars: 1,
                hiddenAvatars: hidden);
            Assert.NotNull(proxies);
            Assert.Contains(proxies.Vertices, vertex => vertex.ObjectId == farId);
            Assert.DoesNotContain(proxies.Vertices, vertex => vertex.ObjectId == hiddenId);
            Assert.DoesNotContain(proxies.Vertices, vertex => vertex.ObjectId == nearId);
        }

        /// <summary>
        /// Applies the overlay's build-time palette (avatar root plus fallback slot matrices) so tests
        /// can assert on world positions. The runtime skips this CPU pass and skins in the vertex
        /// shader from the per-tick palette instead.
        /// </summary>
        private static WorldMesh ResolveOverlay(WorldMesh overlay)
        {
            return overlay.SkinLayout is { } layout
                ? WorldSkinPalette.Resolve(overlay, WorldSkinPalette.CreateFallbackPalette(layout))
                : overlay;
        }

        private static WorldSceneObject CreateAttachment(Guid attachmentId, byte attachmentPoint)
        {
            return new WorldSceneObject(
                attachmentId,
                43,
                42,
                Vector3.Zero,
                Quaternion.Identity,
                new Vector3(0.5f),
                WorldPrimitiveShape.Box,
                Vector4.One)
            {
                AttachmentPoint = attachmentPoint,
            };
        }

        [Fact]
        public void AnimatedAttachmentDistanceUsesTheAvatarRootPosition()
        {
            var scene = new WorldScene();
            var avatarId = Guid.NewGuid();
            var attachmentId = Guid.NewGuid();
            var rigidId = Guid.NewGuid();
            scene.AddOrUpdate(CreateAvatar(avatarId));
            scene.AddOrUpdate(new WorldSceneObject(
                attachmentId,
                43,
                42,
                new Vector3(10, 10, 20),
                Quaternion.Identity,
                Vector3.One,
                WorldPrimitiveShape.Box,
                Vector4.One)
            {
                AttachmentPoint = 1,
                Parameters = new WorldPrimitiveParameters
                {
                    PathCurve = 0x80,
                    ProfileCurve = 0,
                    PathScaleX = 100,
                    PathScaleY = 100,
                },
            });
            scene.AddOrUpdate(CreateAttachment(rigidId, 2) with { LocalId = 44 });
            scene.SetAvatarGeometry(avatarId, CreateGeometry());
            scene.SetAvatarAttachmentTransforms(
                new Dictionary<Guid, Matrix4x4>
                {
                    [attachmentId] = Matrix4x4.CreateTranslation(10, 10, 21),
                    [rigidId] = Matrix4x4.CreateTranslation(10, 10, 22),
                },
                new Dictionary<Guid, Matrix4x4>
                {
                    [attachmentId] = Matrix4x4.CreateTranslation(0, 0, 1),
                    [rigidId] = Matrix4x4.CreateTranslation(0, 0, 2),
                });
            var camera = new Vector3(10, 10, 40);

            Assert.True(scene.HasAnimatedWornObjects);
            var dynamicMesh = WorldMeshBuilder.Build(
                scene.Capture(),
                camera,
                64,
                includeAvatars: false,
                geometryFilter: WorldGeometryFilter.Flexible);

            // The flexible attachment animates in the dynamic mesh, in avatar-local space, with the
            // avatar root as its per-frame model transform. Its distance is measured from that root.
            Assert.True(dynamicMesh.HasAnimatedObjects);
            Assert.Equal(20f, dynamicMesh.NearestAnimatedDistance, 3);
            Assert.Contains(dynamicMesh.Vertices, vertex =>
                vertex.ObjectId == attachmentId && vertex.ModelObjectId == avatarId);
            Assert.All(dynamicMesh.Batches, batch => Assert.Equal(avatarId, batch.ModelObjectId));
            Assert.DoesNotContain(dynamicMesh.Vertices, vertex => vertex.ObjectId == rigidId);

            // The bind-pose overlay no longer carries the animated attachment (so animation cannot
            // rebuild every body and garment), but it still carries the rigid attachment and the body.
            var overlay = WorldAvatarOverlayBuilder.Build(
                scene.Capture(),
                scene.CaptureAvatarGeometry(),
                camera,
                64);

            Assert.DoesNotContain(overlay.Vertices, vertex => vertex.ObjectId == attachmentId);
            Assert.Contains(overlay.Vertices, vertex => vertex.ObjectId == rigidId);
            Assert.Contains(overlay.Vertices, vertex => vertex.ObjectId == avatarId);
        }

        [Fact]
        public void ScriptAnimatedWornPrimMovesToTheDynamicMeshAndStopsRebuildingTheOverlay()
        {
            var scene = new WorldScene();
            var avatarId = Guid.NewGuid();
            var animatedId = Guid.NewGuid();
            var hudId = Guid.NewGuid();
            var rigidId = Guid.NewGuid();
            scene.AddOrUpdate(CreateAvatar(avatarId));
            var animated = CreateAttachment(animatedId, 2);
            var hud = CreateAttachment(hudId, 33) with { LocalId = 45 };
            scene.AddOrUpdate(animated);
            scene.AddOrUpdate(hud);
            scene.AddOrUpdate(CreateAttachment(rigidId, 5) with { LocalId = 44 });
            scene.SetAvatarGeometry(avatarId, CreateGeometry());
            Assert.False(scene.HasAnimatedWornObjects);

            // Three scripted colour changes rebuild the owner's overlay like any edit; the fourth inside 10 s marks
            // the prim volatile (one last rebuild drops it from the overlay). HUD prims are never moved.
            for (var step = 1; step <= 4; step++)
            {
                scene.AddOrUpdate(animated with { Color = new Vector4(1, 1, 1, 1f - (step * 0.1f)) });
                scene.AddOrUpdate(hud with { Color = new Vector4(1, 1, 1, 1f - (step * 0.1f)) });
            }

            Assert.True(scene.TryGetObject(animatedId, out var marked) && marked!.VolatileAttachment);
            Assert.True(scene.TryGetObject(hudId, out var hudStored) && hudStored!.VolatileAttachment == false);
            Assert.True(scene.HasAnimatedWornObjects);
            Assert.Equal(1, scene.CaptureUpdateDiagnostics().VolatileAttachmentsMarked);

            // A fresh wire update (no scene flag) keeps it volatile and no longer touches the owner's revision.
            Assert.True(scene.TryGetAvatarRevision(avatarId, out _, out var revisionBefore));
            var sceneRevision = scene.CaptureVersion().Revision;
            scene.AddOrUpdate(animated with { Color = new Vector4(0.2f, 0.4f, 0.6f, 1) });
            Assert.True(scene.TryGetAvatarRevision(avatarId, out _, out var revisionAfter));
            Assert.Equal(revisionBefore, revisionAfter);
            Assert.True(scene.CaptureVersion().Revision > sceneRevision);
            Assert.True(scene.TryGetObject(animatedId, out var kept) && kept!.VolatileAttachment);

            var camera = new Vector3(10, 10, 40);
            var overlay = WorldAvatarOverlayBuilder.Build(scene.Capture(), scene.CaptureAvatarGeometry(), camera, 64);
            Assert.DoesNotContain(overlay.Vertices, vertex => vertex.ObjectId == animatedId);
            Assert.Contains(overlay.Vertices, vertex => vertex.ObjectId == rigidId);
            var dynamicMesh = WorldMeshBuilder.Build(
                scene.Capture(),
                camera,
                64,
                includeAvatars: false,
                geometryFilter: WorldGeometryFilter.Flexible);
            Assert.Contains(dynamicMesh.Vertices, vertex => vertex.ObjectId == animatedId && vertex.ModelObjectId == avatarId);

            scene.Remove(animatedId);
            Assert.False(scene.HasAnimatedWornObjects);
        }

        [Fact]
        public void HideSelfHeadDropsTheSelfHeadPartsAndHeadAttachments()
        {
            var scene = new WorldScene();
            var avatarId = Guid.NewGuid();
            var skullId = Guid.NewGuid();
            var chestId = Guid.NewGuid();
            scene.AddOrUpdate(CreateAvatar(avatarId));
            scene.AddOrUpdate(CreateAttachment(skullId, 2));
            scene.AddOrUpdate(CreateAttachment(chestId, 1) with { LocalId = 44 });
            scene.SetAvatarGeometry(avatarId, CreateGeometry());
            scene.SetAvatarAttachmentTransforms(new Dictionary<Guid, Matrix4x4>
            {
                [skullId] = Matrix4x4.CreateTranslation(10, 10, 21.8f),
                [chestId] = Matrix4x4.CreateTranslation(10, 10, 21.3f),
            });

            WorldMesh Build(bool hideSelfHead)
            {
                return WorldAvatarOverlayBuilder.Build(
                    scene.Capture(),
                    scene.CaptureAvatarGeometry(),
                    new Vector3(10, 10, 20),
                    64,
                    selfAvatarId: avatarId,
                    filter: AvatarOverlayFilter.SelfOnly,
                    hideSelfHead: hideSelfHead);
            }

            var shown = Build(false);
            Assert.Equal(6, BodyVertexHeights(shown, avatarId).Count);
            Assert.Contains(shown.Vertices, vertex => vertex.ObjectId == skullId);

            var hidden = Build(true);
            // Only the upper-body triangle of the classic body is left, and the chest attachment.
            Assert.Equal(3, BodyVertexHeights(hidden, avatarId).Count);
            Assert.DoesNotContain(hidden.Vertices, vertex => vertex.ObjectId == skullId);
            Assert.Contains(hidden.Vertices, vertex => vertex.ObjectId == chestId);
        }

        [Fact]
        public void HeadAttachmentsAreTheHeadGroupPointsThroughTheLinkset()
        {
            var avatar = CreateAvatar(Guid.NewGuid());
            var skull = CreateAttachment(Guid.NewGuid(), 2);
            var child = CreateAttachment(Guid.NewGuid(), 0) with { LocalId = 50, ParentLocalId = 43 };
            var chest = CreateAttachment(Guid.NewGuid(), 1) with { LocalId = 44 };
            var byLocalId = new Dictionary<uint, WorldSceneObject>
            {
                [42] = avatar,
                [43] = skull,
                [44] = chest,
                [50] = child,
            };

            Assert.True(WorldAttachmentHierarchy.IsHeadAttachment(skull, byLocalId));
            Assert.True(WorldAttachmentHierarchy.IsHeadAttachment(child, byLocalId));
            Assert.False(WorldAttachmentHierarchy.IsHeadAttachment(chest, byLocalId));
        }

        private static WorldSceneObject CreateAvatar(Guid avatarId)
        {
            return new WorldSceneObject(
                avatarId,
                42,
                0,
                new Vector3(10, 10, 20),
                Quaternion.Identity,
                Vector3.One,
                WorldPrimitiveShape.Avatar,
                Vector4.One);
        }

        [Fact]
        public void RemoteOverlayLeavesOutNeverDrawnFaces()
        {
            // One rigged mesh with three faces, the middle one hidden (alpha 0), and one whole attachment textured
            // with the built-in transparent texture: the remote overlay carries neither, and the kept triangles
            // still point at their own vertices and skins.
            var scene = new WorldScene();
            var avatarId = Guid.NewGuid();
            scene.AddOrUpdate(CreateAvatar(avatarId));
            var bodyId = Guid.NewGuid();
            var hiddenId = Guid.NewGuid();
            var positions = Enumerable.Range(0, 9).Select(index => new Vector3(index, index % 3, 0)).ToArray();
            var body = new WorldObjectMesh(
                positions,
                positions.Select(_ => Vector3.UnitZ).ToArray(),
                positions.Select(position => new Vector2(position.X, position.Y)).ToArray(),
                [0, 1, 2, 3, 4, 5, 6, 7, 8])
            {
                MaterialSlots = [0, 0, 0, 1, 1, 1, 2, 2, 2],
                Skin = new WorldMeshSkin(["mPelvis"], [Matrix4x4.Identity], Matrix4x4.Identity),
                SkinWeights = new WorldMeshSkinWeights(new byte[36], Enumerable.Repeat(new Vector4(1, 0, 0, 0), 9).ToArray()),
            };
            WorldSurfaceMaterial Tinted(float red, float alpha) => new()
            {
                AlphaMode = alpha < 1f ? WorldAlphaMode.Blend : WorldAlphaMode.Opaque,
                AutoDetectAlpha = false,
                Color = new Vector4(red, 0, 0, alpha),
            };
            scene.AddOrUpdate(CreateAttachment(bodyId, 2) with
            {
                LocalId = 80,
                Geometry = body,
                FaceMaterials = [Tinted(1f, 1f), Tinted(0.5f, 0f), Tinted(0.25f, 1f)],
            });
            scene.AddOrUpdate(CreateAttachment(hiddenId, 2) with
            {
                LocalId = 81,
                Geometry = CreateSkinnedGeometry(),
                FaceMaterials = [new WorldSurfaceMaterial { TextureId = WorldSurfaceMaterial.TransparentTextureId, AlphaMode = WorldAlphaMode.Blend, AutoDetectAlpha = false, Color = Vector4.One }],
            });

            var snapshot = scene.Capture();
            var geometries = scene.CaptureAvatarGeometry();
            var everything = WorldAvatarOverlayBuilder.Build(snapshot, geometries, new Vector3(10, 10, 20), 64);
            var remote = WorldAvatarOverlayBuilder.Build(snapshot, geometries, new Vector3(10, 10, 20), 64, filter: AvatarOverlayFilter.RemoteOnly);

            Assert.Contains(everything.Batches, batch => batch.Material.IsNeverDrawn);
            Assert.Equal(2, everything.Batches.Count(batch => batch.Material.IsNeverDrawn));
            Assert.DoesNotContain(remote.Batches, batch => batch.Material.IsNeverDrawn);
            Assert.DoesNotContain(remote.Vertices, vertex => vertex.ObjectId == hiddenId);
            var bodyVertices = remote.Vertices.Where(vertex => vertex.ObjectId == bodyId).ToArray();
            Assert.Equal(6, bodyVertices.Length);
            Assert.Equal(new[] { 0, 0, 0, 2, 2, 2 }, bodyVertices.Select(vertex => vertex.MaterialSlot).ToArray());
            Assert.Equal(everything.VertexCount - 6, remote.VertexCount);
            Assert.Equal(remote.VertexCount, remote.Skinning!.Length);
            Assert.All(remote.Indices, index => Assert.True(index < remote.VertexCount));
            // Every kept face still draws its own three vertices.
            foreach (var batch in remote.Batches.Where(batch => remote.Vertices[(int)remote.Indices[batch.StartIndex]].ObjectId == bodyId))
            {
                var slots = Enumerable.Range(batch.StartIndex, batch.IndexCount)
                    .Select(index => remote.Vertices[(int)remote.Indices[index]].MaterialSlot)
                    .Distinct()
                    .ToArray();
                Assert.Single(slots);
                Assert.Equal(batch.Material.Color.X, slots[0] == 0 ? 1f : 0.25f);
            }
        }

        [Fact]
        public void TransparentTextureFacesAreNeverDrawnUnlessTheyCanShow()
        {
            var transparent = new WorldSurfaceMaterial { TextureId = WorldSurfaceMaterial.TransparentTextureId, Color = Vector4.One, AutoDetectAlpha = false };
            Assert.True((transparent with { AlphaMode = WorldAlphaMode.Blend }).IsNeverDrawn);
            Assert.True((transparent with { AlphaMode = WorldAlphaMode.Mask, AlphaCutoff = 0.5f }).IsNeverDrawn);
            // Auto-detected alpha resolves to blend or mask once the texture is known.
            Assert.True((transparent with { AlphaMode = WorldAlphaMode.Opaque, AutoDetectAlpha = true }).IsNeverDrawn);
            // Alpha mode none shows the colour; glow shows in the glow pass; a zero cutoff discards nothing.
            Assert.False((transparent with { AlphaMode = WorldAlphaMode.Opaque }).IsNeverDrawn);
            Assert.False((transparent with { AlphaMode = WorldAlphaMode.Blend, Glow = 0.1f }).IsNeverDrawn);
            Assert.False((transparent with { AlphaMode = WorldAlphaMode.Mask, AlphaCutoff = 0f }).IsNeverDrawn);
            Assert.False(new WorldSurfaceMaterial { AlphaMode = WorldAlphaMode.Blend, Color = new Vector4(1, 1, 1, 0.5f) }.IsNeverDrawn);
            Assert.True(new WorldSurfaceMaterial { AlphaMode = WorldAlphaMode.Blend, Color = new Vector4(1, 1, 1, 0f) }.IsNeverDrawn);
        }

        private static WorldObjectMesh CreateSkinnedGeometry()
        {
            return new WorldObjectMesh(
                [Vector3.Zero, Vector3.UnitX, Vector3.UnitY],
                [Vector3.UnitZ, Vector3.UnitZ, Vector3.UnitZ],
                [Vector2.Zero, Vector2.UnitX, Vector2.UnitY],
                [0, 1, 2])
            {
                Skin = new WorldMeshSkin(
                    ["mPelvis"],
                    [Matrix4x4.CreateTranslation(2, 0, 0)],
                    Matrix4x4.CreateTranslation(1, 0, 0)),
                SkinWeights = new WorldMeshSkinWeights(
                    [0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0],
                    [new Vector4(1, 0, 0, 0), new Vector4(1, 0, 0, 0), new Vector4(1, 0, 0, 0)]),
            };
        }

        private static WorldAvatarGeometry CreateGeometry()
        {
            // Two triangles: one head face and one upper-body face.
            var positions = new[]
            {
                new Vector3(-0.1f, 0, 1.7f),
                new Vector3(0.1f, 0, 1.7f),
                new Vector3(0, 0, 1.9f),
                new Vector3(-0.1f, 0, 1.2f),
                new Vector3(0.1f, 0, 1.2f),
                new Vector3(0, 0, 1.4f),
            };
            var normals = positions.Select(_ => Vector3.UnitZ).ToArray();
            var uvs = Enumerable.Repeat(Vector2.Zero, positions.Length).ToArray();
            var indices = new uint[] { 0, 1, 2, 3, 4, 5 };
            var slots = new[] { 8, 8, 8, 9, 9, 9 };
            return new WorldAvatarGeometry(positions, normals, uvs, indices, slots);
        }
    }
}
