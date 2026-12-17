using System.Numerics;
using LibFopSLop.Avalonia.Character;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Tests
{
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

            scene.AddOrUpdate(avatar with { AppearanceLoaded = false });
            var clouded = Build();
            Assert.Empty(clouded.Vertices);
            Assert.Single(clouded.ParticleEmitters);

            scene.AddOrUpdate(avatar);
            var restored = Build();
            Assert.Equal(first.Vertices.Length, restored.Vertices.Length);
            Assert.Equal(1, cache.FragmentsBuilt);
            Assert.Equal(1, cache.FragmentsReused);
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

            var order = overlay.Batches
                .Where(batch => batch.Material.AlphaMode == WorldAlphaMode.Blend)
                .Select(batch => overlay.Vertices[(int)overlay.Indices[batch.StartIndex]].ObjectId)
                .ToArray();
            Assert.Equal(new[] { upper, later, first }, order);
            Assert.Equal(
                WorldAvatarOverlayBuilder.AttachmentRenderOrder(5, 51),
                Math.Max(WorldAvatarOverlayBuilder.AttachmentRenderOrder(2, 52), WorldAvatarOverlayBuilder.AttachmentRenderOrder(5, 51)));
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
