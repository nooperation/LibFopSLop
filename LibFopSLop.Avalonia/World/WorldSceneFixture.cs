using System.Numerics;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.World
{
    public static class WorldSceneFixture
    {
        public const string DensityEnvironmentVariable = "LIBFOPSLOP_WORLD_FIXTURE_DENSITY";
        public const string UniqueTexturesEnvironmentVariable = "LIBFOPSLOP_WORLD_FIXTURE_UNIQUE_TEXTURES";
        /// <summary>
        /// Adds N synthetic remote avatars in an arc in front of the fixture camera (self excluded). They carry
        /// neutral box bodies and geometry, so the remote overlay, proxy and impostor-selection paths can be
        /// exercised offline without a live crowd. 0 disables the crowd.
        /// </summary>
        public const string CrowdEnvironmentVariable = "LIBFOPSLOP_WORLD_FIXTURE_AVATARS";

        /// <summary>
        /// Sustains roughly N live particles from the fixture emitter (clamped to the simulator's 4096 cap),
        /// so particle simulator and geometry-staging costs can be measured offline.
        /// </summary>
        public const string ParticleStressEnvironmentVariable = "LIBFOPSLOP_WORLD_FIXTURE_PARTICLES";

        /// <summary>
        /// Adds one grass object with the official species texture behind the default regression camera,
        /// so the foliage species/blade path can be inspected without changing the six standard views.
        /// </summary>
        public const string FoliageEnvironmentVariable = "LIBFOPSLOP_WORLD_FIXTURE_FOLIAGE";

        /// <summary>
        /// Adds three small prims in front of the spawn camera to exercise the grab tool's cursor modes
        /// offline: a physical movable object (GRAB_ACTIVE_CENTER: hidden/recentered cursor), a
        /// non-physical touchable (GRAB_NONPHYSICAL: hand cursor) and a physical object without move
        /// rights (GRAB_LOCKED: locked cursor after motion). Off by default so render baselines are
        /// unchanged; the launcher's -Grab switch enables it.
        /// </summary>
        public const string GrabEnvironmentVariable = "LIBFOPSLOP_WORLD_FIXTURE_GRAB";

        /// <summary>
        /// Alpha-order test content: a stack of six tinted glass panes with interleaved materials
        /// (red, green, blue, red, green, blue) at (128..129.5, 116, 24), with a soft-alpha and an
        /// additive particle emitter between the panes, plus N×N such stacks across the region for
        /// draw-count measurements (1 = the first stack only). View it with cameraPose eye
        /// (124,116.3,24.3) focus (131,116,24). Off by default so render
        /// baselines are unchanged; the launcher's -Alpha switch sets it.
        /// </summary>
        public const string AlphaEnvironmentVariable = "LIBFOPSLOP_WORLD_FIXTURE_ALPHA";
        /// <summary>The fixture's local avatar; the HUD panel is worn by it and drawn in the screen-space pass.</summary>
        public static readonly Guid SelfAvatarId = new("10101010-2020-3030-4040-505050505050");

        public static WorldScene Create()
        {
            return Create(ReadCrowdCount());
        }

        public static WorldScene Create(int crowdAvatars)
        {
            var scene = new WorldScene();
            var density = ReadDensity();
            var patchMinimum = density > 0 ? 0 : 7;
            var patchMaximum = density > 0 ? 15 : 8;
            for (var patchY = patchMinimum; patchY <= patchMaximum; patchY++)
            {
                for (var patchX = patchMinimum; patchX <= patchMaximum; patchX++)
                {
                    scene.AddOrUpdate(new WorldTerrainPatch(patchX, patchY, 16, CreateHeights(patchX, patchY)));
                }
            }

            AddDensityGrid(scene, density);
            scene.AddOrUpdate(new WorldSceneObject(
                new Guid("11111111-1111-1111-1111-111111111111"),
                100,
                0,
                new Vector3(128, 128, 22),
                Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 4),
                new Vector3(4, 2, 3),
                WorldPrimitiveShape.Box,
                new Vector4(0.75f, 0.35f, 0.18f, 1))
            {
                ReflectionProbe = new WorldReflectionProbeParameters(0.8f, 24, 1),
                Light = new WorldLocalLight(new Vector3(1f, 0.6f, 0.2f) * 0.8f, 10, 0, 0.5f),
                LightImage = new WorldLightImageParameters(s_particleTexture, new Vector3(MathF.PI / 2f, 0, 0.2f)),
                FaceMaterials =
                [
                    new WorldSurfaceMaterial
                    {
                        TextureId = s_pbrBaseTexture,
                        TextureAnimation = new WorldTextureAnimation(
                            WorldTextureAnimation.On | WorldTextureAnimation.Loop,
                            Face: -1,
                            SizeX: 4,
                            SizeY: 4,
                            Start: 0,
                            Length: 0,
                            Rate: 2),
                    },
                ],
            });
            scene.AddOrUpdate(new WorldSceneObject(
                new Guid("22222222-2222-2222-2222-222222222222"),
                101,
                100,
                new Vector3(3, 0, 1),
                Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 6),
                new Vector3(1, 1, 2),
                WorldPrimitiveShape.Cylinder,
                new Vector4(0.2f, 0.55f, 0.85f, 1)));
            scene.AddOrUpdate(new WorldSceneObject(
                new Guid("55555555-5555-5555-5555-555555555555"),
                102,
                101,
                new Vector3(0, 2, 0.5f),
                Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2),
                new Vector3(0.75f),
                WorldPrimitiveShape.Sphere,
                new Vector4(0.65f, 0.25f, 0.75f, 1))
            {
                ReflectionProbe = new WorldReflectionProbeParameters(0.45f, 18, 0),
            });
            var particleObject = new WorldSceneObject(
                new Guid("77777777-7777-7777-7777-777777777777"),
                103,
                0,
                new Vector3(134, 129, 23.5f),
                Quaternion.Identity,
                new Vector3(0.3f),
                WorldPrimitiveShape.Box,
                new Vector4(0.9f, 0.7f, 0.2f, 1))
            {
                Particles = new WorldParticleSystem
                {
                    Crc = 0x5EED,
                    Pattern = 0x02,
                    BurstRate = 0.08f,
                    BurstRadius = 0.35f,
                    BurstSpeedMinimum = 0.4f,
                    BurstSpeedMaximum = 1.6f,
                    BurstPartCount = 10,
                    Particle = new WorldParticleData
                    {
                        Flags = 0x01 | 0x02 | 0x20 | 0x100,
                        MaxAge = 2f,
                        StartColor = new Vector4(1f, 0.9f, 0.35f, 1f),
                        EndColor = new Vector4(0.9f, 0.12f, 0.03f, 0f),
                        StartScale = new Vector2(0.4f, 0.4f),
                        EndScale = new Vector2(0.08f, 0.08f),
                        StartGlow = 0.7f,
                        EndGlow = 0,
                    },
                    TextureId = s_particleTexture,
                },
                Light = new WorldLocalLight(new Vector3(1f, 0.6f, 0.2f) * 0.8f, 8, 0, 0.5f),
                // A stable non-self owner so the particle pick and Block Particle Owner menu entry
                // are testable offline (the cloud and mute filtering read the same field).
                OwnerId = new Guid("7e7e7e7e-7e7e-7e7e-7e7e-7e7e7e7e7e7e"),
            };
            // Particle stress mode: sustain roughly N live particles from the same emitter so the
            // simulator/geometry split can be measured offline. Spawn rate = BurstPartCount /
            // BurstRate, so a 50 ms burst interval needs ceil(N * 0.05 / MaxAge) parts per burst.
            var particleStress = ReadParticleStressCount();
            if (particleStress > 0 && particleObject.Particles is { } particleSystem)
            {
                var maxAge = MathF.Max(particleSystem.Particle.MaxAge, 0.1f);
                particleObject = particleObject with
                {
                    Particles = particleSystem with
                    {
                        BurstRate = 0.05f,
                        BurstPartCount = (byte)Math.Clamp((int)MathF.Ceiling(particleStress * 0.05f / maxAge), 1, 255),
                    },
                };
            }

            scene.AddOrUpdate(particleObject);
            scene.AddOrUpdate(new WorldSceneObject(
                new Guid("99999999-9999-9999-9999-999999999999"),
                104,
                0,
                new Vector3(132, 126, 23),
                Quaternion.Identity,
                new Vector3(0.15f, 1.6f, 3.5f),
                WorldPrimitiveShape.Box,
                new Vector4(0.25f, 0.75f, 0.45f, 1))
            {
                Parameters = new WorldPrimitiveParameters { PathCurve = 0x80 },
                Flexible = new WorldFlexibleParameters(1.5f, 0.5f, 3f, 8f, new Vector3(0.4f, 0, 0.6f), 3),
                Light = new WorldLocalLight(new Vector3(0.3f, 0.5f, 1f) * 0.7f, 9, 0, 0.5f),
                LightImage = new WorldLightImageParameters(Guid.Empty, new Vector3(MathF.PI / 3f, 0, 0.1f)),
            });
            scene.AddOrUpdate(new WorldSceneObject(
                new Guid("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa"),
                105,
                0,
                new Vector3(132, 128, 23),
                Quaternion.CreateFromAxisAngle(Vector3.UnitY, -MathF.PI / 2),
                new Vector3(6, 5, 0.25f),
                WorldPrimitiveShape.Box,
                new Vector4(0.72f, 0.78f, 0.85f, 1))
            {
                FaceMaterials =
                [
                    new WorldSurfaceMaterial
                    {
                        Color = new Vector4(0.72f, 0.78f, 0.85f, 1),
                        Roughness = 0.08f,
                        Metallic = 0.2f,
                        // A glTF (PBR) face: legacy faces without shiny take no probe reflection, as in the
                        // official viewer, so the mirror-probe test surface must be PBR.
                        PbrMaterialId = new Guid("aaaaaaaa-0000-4000-8000-00000000f1a7"),
                        ColorFactorsAreLinear = true,
                    },
                ],
                ReflectionProbe = new WorldReflectionProbeParameters(1f, 24, 0x5),
            });
            scene.AddOrUpdate(new WorldSceneObject(
                new Guid("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb"),
                106,
                0,
                new Vector3(129, 126, 23.5f),
                Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 5),
                new Vector3(1.8f),
                WorldPrimitiveShape.Box,
                Vector4.One)
            {
                FaceMaterials =
                [
                    new WorldSurfaceMaterial
                    {
                        TextureId = s_pbrBaseTexture,
                        NormalTextureId = s_pbrNormalTexture,
                        PbrMetallicRoughnessTextureId = s_pbrMetallicRoughnessTexture,
                        PbrEmissiveTextureId = s_pbrEmissiveTexture,
                        OcclusionTextureId = s_pbrOcclusionTexture,
                        Metallic = 1,
                        Roughness = 1,
                        NormalScale = 1,
                        OcclusionStrength = 0.8f,
                        EmissiveColor = new Vector3(0.9f, 0.7f, 0.2f),
                        FlipTextureV = false,
                        UsesCenteredTextureTransform = false,
                    },
                ],
            });
            // A water-exclusion (invisiprim) panel straddling the waterline over the open water to the
            // left of the fixture's glass panel. Its faces draw no colour and cast no shadows; the main
            // pass writes them into the refraction copy's alpha so the water surface is suppressed over
            // the silhouette. Diagnostics: POST /input {"action":"waterExclusion","enabled":false}
            // restores the water; {"action":"waterExclusionDebug","enabled":true} tints the sampled
            // mask magenta (masked) / cyan (surface), and /status.waterRefraction counts the pass.
            scene.AddOrUpdate(new WorldSceneObject(
                new Guid("d1d1d1d1-d1d1-d1d1-d1d1-d1d1d1d1d1d1"),
                107,
                0,
                new Vector3(134.5f, 132.5f, 21f),
                Quaternion.Identity,
                new Vector3(0.2f, 4.5f, 5f),
                WorldPrimitiveShape.Box,
                Vector4.One)
            {
                FaceMaterials =
                [
                    new WorldSurfaceMaterial
                    {
                        WaterExclusion = true,
                        DoubleSided = true,
                    },
                ],
            });
            // A bright red pylon standing above the water line, left of the fixture camera, so the
            // planar water reflection is unmistakable in A/B captures (the reflection of a vertical
            // object is a long mirrored streak on the water below it).
            scene.AddOrUpdate(new WorldSceneObject(
                new Guid("d2d2d2d2-d2d2-d2d2-d2d2-d2d2d2d2d2d2"),
                108,
                0,
                new Vector3(136, 134, 24),
                Quaternion.Identity,
                new Vector3(1, 1, 6),
                WorldPrimitiveShape.Box,
                new Vector4(0.9f, 0.1f, 0.1f, 1))
            {
                FaceMaterials =
                [
                    new WorldSurfaceMaterial { Color = new Vector4(0.9f, 0.1f, 0.1f, 1), Fullbright = true },
                ],
            });
            // An owned, click-action-Open object behind the regression cameras (none of the six
            // standard views faces it). Clicking it offline exercises final_click_action's Open
            // branch and allowOpen (LLViewerObject::allowOpen: you own it, so the contents window
            // opens); the contents read itself needs a live session. Pose the camera west of the
            // spawn to see it: cameraPose eye (124,128,24) focus (120,128,22.5).
            scene.AddOrUpdate(new WorldSceneObject(
                new Guid("e1e1e1e1-e1e1-e1e1-e1e1-e1e1e1e1e1e1"),
                109,
                0,
                new Vector3(120, 128, 22.5f),
                Quaternion.Identity,
                new Vector3(1.2f),
                WorldPrimitiveShape.Box,
                new Vector4(0.15f, 0.85f, 0.85f, 1))
            {
                Flags = ObjectFlags.OwnedByYou,
                ClickAction = ObjectClickAction.Open,
            });
            if (string.Equals(Environment.GetEnvironmentVariable("LIBFOPSLOP_WORLD_FIXTURE_MOVING"), "1", StringComparison.Ordinal) == true)
            {
                // A transform-updated prim exercises the object-local moving-batch path (model matrix). It sits
                // off the fixture camera's centerline so the motion is visible beside the glass panel.
                var movingId = new Guid("edededed-eded-eded-eded-edededededed");
                var moving = new WorldSceneObject(
                    movingId,
                    900,
                    0,
                    new Vector3(140, 120, 22),
                    Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.2f),
                    new Vector3(3, 3, 6),
                    WorldPrimitiveShape.Box,
                    new Vector4(0.2f, 0.8f, 0.4f, 1))
                {
                    FaceMaterials =
                    [
                        new WorldSurfaceMaterial { Color = new Vector4(0.2f, 0.8f, 0.4f, 1) },
                    ],
                };
                scene.AddOrUpdate(moving);
                scene.AddOrUpdate(moving with { Position = new Vector3(142, 120, 22) });
            }

            if (string.Equals(Environment.GetEnvironmentVariable(GrabEnvironmentVariable), "1", StringComparison.Ordinal) == true)
            {
                // Input-test prims between the spawn eye and the wall. Local ids stay clear of the HUD
                // linkset's 200-range so parent lookups never cross the two fixture groups.
                scene.AddOrUpdate(new WorldSceneObject(
                    new Guid("6a6a6a6a-6a6a-6a6a-6a6a-6a6a6a6a6a6a"),
                    300,
                    0,
                    new Vector3(126.5f, 128.8f, 24.3f),
                    Quaternion.Identity,
                    new Vector3(0.45f),
                    WorldPrimitiveShape.Box,
                    new Vector4(0.2f, 0.9f, 0.3f, 1))
                {
                    Flags = ObjectFlags.Physics | ObjectFlags.CanMove | ObjectFlags.OwnedByYou,
                });
                scene.AddOrUpdate(new WorldSceneObject(
                    new Guid("6b6b6b6b-6b6b-6b6b-6b6b-6b6b6b6b6b6b"),
                    301,
                    0,
                    new Vector3(126.5f, 128.0f, 24.3f),
                    Quaternion.Identity,
                    new Vector3(0.45f),
                    WorldPrimitiveShape.Box,
                    new Vector4(1f, 0.55f, 0.1f, 1))
                {
                    Flags = ObjectFlags.HandlesTouch,
                });
                scene.AddOrUpdate(new WorldSceneObject(
                    new Guid("6c6c6c6c-6c6c-6c6c-6c6c-6c6c6c6c6c6c"),
                    302,
                    0,
                    new Vector3(126.5f, 127.2f, 24.3f),
                    Quaternion.Identity,
                    new Vector3(0.45f),
                    WorldPrimitiveShape.Box,
                    new Vector4(0.9f, 0.15f, 0.15f, 1))
                {
                    Flags = ObjectFlags.Physics,
                });
            }

            // The local avatar wears a HUD panel and a child prim, both using a HUD-only texture. The
            // screen-space HUD pass is the only mesh that references it, so the fixture catches the
            // upload path dropping HUD-only textures (HUDs otherwise render as white rectangles).
            // The panel is deliberately small and anchored top-left: a centre HUD covered half of every
            // fixture capture, hiding the scene under test.
            var hudRootId = new Guid("20202020-3030-4040-5050-606060606060");
            var hudChildId = new Guid("30303030-4040-5050-6060-707070707070");
            scene.AddOrUpdate(new WorldSceneObject(
                SelfAvatarId,
                200,
                0,
                new Vector3(128, 128, 22),
                Quaternion.Identity,
                Vector3.One,
                WorldPrimitiveShape.Avatar,
                Vector4.One));
            scene.AddOrUpdate(new WorldSceneObject(
                hudRootId,
                201,
                200,
                // HUD space x is depth (negative is in front of the orthographic HUD camera); y is
                // horizontal (positive is left) and z vertical (positive is up). The top-left point
                // anchor is (0, +0.5, +0.5), so the negative offsets keep the 0.2-unit panel fully
                // on screen with a small margin.
                new Vector3(-0.5f, -0.12f, -0.12f),
                Quaternion.Identity,
                new Vector3(0.02f, 0.2f, 0.2f),
                WorldPrimitiveShape.Box,
                Vector4.One)
            {
                AttachmentPoint = WorldHudLayout.TopLeft,
                FaceMaterials = [new WorldSurfaceMaterial { TextureId = s_hudTexture }],
            });
            scene.AddOrUpdate(new WorldSceneObject(
                hudChildId,
                202,
                201,
                new Vector3(0.01f, 0.03f, 0.03f),
                Quaternion.Identity,
                new Vector3(0.01f, 0.06f, 0.06f),
                WorldPrimitiveShape.Box,
                Vector4.One)
            {
                FaceMaterials = [new WorldSurfaceMaterial { TextureId = s_hudTexture }],
            });

            // Two face-coloured indicator prims (red = off, green = on) exercise the HUD
            // material-colour path without any texture, like the toggle spheres on scripted HUDs.
            var hudIndicatorOffId = new Guid("40404040-5050-6060-7070-808080808080");
            var hudIndicatorOnId = new Guid("50505050-6060-7070-8080-909090909090");
            scene.AddOrUpdate(new WorldSceneObject(
                hudIndicatorOffId,
                203,
                201,
                new Vector3(0.02f, -0.05f, -0.06f),
                Quaternion.Identity,
                new Vector3(0.01f, 0.03f, 0.03f),
                WorldPrimitiveShape.Sphere,
                new Vector4(0.9f, 0.1f, 0.1f, 1))
            {
                FaceMaterials =
                [
                    new WorldSurfaceMaterial { Color = new Vector4(0.9f, 0.1f, 0.1f, 1), Fullbright = true },
                ],
            });
            scene.AddOrUpdate(new WorldSceneObject(
                hudIndicatorOnId,
                204,
                201,
                new Vector3(0.02f, 0.05f, -0.06f),
                Quaternion.Identity,
                new Vector3(0.01f, 0.03f, 0.03f),
                WorldPrimitiveShape.Sphere,
                new Vector4(0.1f, 0.9f, 0.2f, 1))
            {
                FaceMaterials =
                [
                    new WorldSurfaceMaterial { Color = new Vector4(0.1f, 0.9f, 0.2f, 1), Fullbright = true },
                ],
            });

            AddAvatarCrowd(scene, Math.Clamp(crowdAvatars, 0, 64));

            scene.SetWaterHeight(20);
            var generation = scene.Capture().Generation;
            scene.ApplyTexture(generation, CreateParticleTexture());
            scene.ApplyTexture(generation, CreateHudTexture());
            foreach (var texture in CreatePbrTextures())
            {
                scene.ApplyTexture(generation, texture);
            }

            AddAlphaOrderContent(scene);
            if (Environment.GetEnvironmentVariable(FoliageEnvironmentVariable) == "1")
            {
                var grassMaterial = WorldFoliageSpecies.FaceMaterial(WorldPrimitiveShape.Grass, 0)!;
                scene.ApplyTexture(generation, CreateGrassTexture(grassMaterial.TextureId));
                var grassPosition = new Vector3(122, 120, 22);
                if (scene.TryGetLandHeight(grassPosition.X, grassPosition.Y, out var land) == true)
                {
                    grassPosition.Z = land + 1f;
                }

                scene.AddOrUpdate(new WorldSceneObject(
                    new Guid("44444444-4444-4444-4444-444444444444"),
                    160,
                    0,
                    grassPosition,
                    Quaternion.Identity,
                    new Vector3(3, 3, 2),
                    WorldPrimitiveShape.Grass,
                    Vector4.One)
                {
                    Variant = 0,
                    FaceMaterials = [grassMaterial],
                });

                var treeMaterial = WorldFoliageSpecies.FaceMaterial(WorldPrimitiveShape.Tree, 1)!;
                scene.ApplyTexture(generation, CreateTreeTexture(treeMaterial.TextureId));
                var treePosition = new Vector3(126, 118, 22);
                if (scene.TryGetLandHeight(treePosition.X, treePosition.Y, out var treeLand) == true)
                {
                    treePosition.Z = treeLand;
                }

                scene.AddOrUpdate(new WorldSceneObject(
                    new Guid("45454545-4545-4545-4545-454545454545"),
                    161,
                    0,
                    treePosition,
                    Quaternion.Identity,
                    new Vector3(16, 16, 16),
                    WorldPrimitiveShape.Tree,
                    Vector4.One)
                {
                    Variant = 1, // Oak
                    FaceMaterials = [treeMaterial],
                    // Exercise llSetText rendering without changing the five standard regression
                    // views (the foliage objects only exist with the opt-in switch).
                    HoverText = "Fixture Oak",
                    HoverTextColor = new Vector4(0.45f, 1f, 0.7f, 1f),
                });
            }

            return scene;
        }

        private static readonly Guid s_particleTexture = new("88888888-8888-8888-8888-888888888888");
        private static readonly Guid s_hudTexture = new("4a4a4a4a-4a4a-4a4a-4a4a-4a4a4a4a4a4a");
        private static readonly Guid s_pbrBaseTexture = new("cccccccc-cccc-cccc-cccc-cccccccccccc");
        private static readonly Guid s_pbrNormalTexture = new("dddddddd-dddd-dddd-dddd-dddddddddddd");
        private static readonly Guid s_pbrMetallicRoughnessTexture = new("eeeeeeee-eeee-eeee-eeee-eeeeeeeeeeee");
        private static readonly Guid s_pbrEmissiveTexture = new("ffffffff-ffff-ffff-ffff-ffffffffffff");
        private static readonly Guid s_pbrOcclusionTexture = new("12121212-1212-1212-1212-121212121212");

        private static int ReadDensity()
        {
            var value = Environment.GetEnvironmentVariable(DensityEnvironmentVariable);
            // 128 yields 16,384 linked pairs (~32k objects), enough to exercise the tens-of-thousands
            // draw-distance cap offline; the static mesh still builds only the cells in range.
            return int.TryParse(value, out var density) == true ? Math.Clamp(density, 0, 128) : 0;
        }

        private static int ReadCrowdCount()
        {
            var value = Environment.GetEnvironmentVariable(CrowdEnvironmentVariable);
            return int.TryParse(value, out var count) == true ? Math.Clamp(count, 0, 64) : 0;
        }

        /// <summary>
        /// Interleaved tinted panes and particles for the alpha-order checks (see
        /// <see cref="AlphaEnvironmentVariable"/>). Pane materials differ only by tint, so the static
        /// builder merges same-tint panes of one 8 m bucket into one batch; the correct result needs
        /// per-face ordering (red, green, blue, red, ... far to near).
        /// </summary>
        private static void AddAlphaOrderContent(WorldScene scene)
        {
            var value = Environment.GetEnvironmentVariable(AlphaEnvironmentVariable);
            if (int.TryParse(value, out var grid) == false || grid <= 0)
            {
                return;
            }

            grid = Math.Clamp(grid, 1, 64);
            var localId = 5000u;
            Vector4[] tints =
            [
                new Vector4(0.95f, 0.15f, 0.1f, 0.45f),
                new Vector4(0.15f, 0.9f, 0.2f, 0.45f),
                new Vector4(0.15f, 0.3f, 0.95f, 0.45f),
            ];

            AddStack(new Vector3(128f, 116f, 24f));
            if (grid > 1)
            {
                var spacing = 240f / grid;
                for (var row = 0; row < grid; row++)
                {
                    for (var column = 0; column < grid; column++)
                    {
                        var x = 8f + (column + 0.5f) * spacing;
                        var y = 8f + (row + 0.5f) * spacing;
                        AddStack(new Vector3(x, y, 24f));
                    }
                }
            }

            // A glowing opaque block behind the first stack: the panes in front must dim its glow
            // (glow suppression by blended faces, O11) instead of letting it bloom through.
            var glowId = localId++;
            scene.AddOrUpdate(new WorldSceneObject(
                CreateFixtureId(glowId),
                glowId,
                0,
                new Vector3(131.5f, 116f, 24f),
                Quaternion.Identity,
                new Vector3(0.3f, 0.8f, 2.4f),
                WorldPrimitiveShape.Box,
                new Vector4(1f, 0.85f, 0.3f, 1f))
            {
                FaceMaterials = [new WorldSurfaceMaterial { Color = new Vector4(1f, 0.85f, 0.3f, 1f), Glow = 0.9f }],
            });

            // Two emitters between the spawn stack's panes: soft alpha blend and additive glow, so
            // particle runs of different keys interleave with each other and with the panes.
            scene.AddOrUpdate(CreateEmitter(new Vector3(128.75f, 116.3f, 23.4f), blendDest: 9, new Vector4(0.9f, 0.9f, 0.9f, 0.9f), 0x5EEE));
            scene.AddOrUpdate(CreateEmitter(new Vector3(128.75f, 115.7f, 23.4f), blendDest: 0, new Vector4(1f, 0.55f, 0.15f, 0.9f), 0x5EEF));

            void AddStack(Vector3 origin)
            {
                for (var pane = 0; pane < 6; pane++)
                {
                    var id = localId++;
                    var tint = tints[pane % 3];
                    scene.AddOrUpdate(new WorldSceneObject(
                        CreateFixtureId(id),
                        id,
                        0,
                        origin + new Vector3(pane * 0.3f, 0, 0),
                        Quaternion.Identity,
                        new Vector3(0.04f, 1.6f, 1.6f),
                        WorldPrimitiveShape.Box,
                        tint)
                    {
                        FaceMaterials = [new WorldSurfaceMaterial { Color = tint, AlphaMode = WorldAlphaMode.Blend }],
                    });
                }
            }

            WorldSceneObject CreateEmitter(Vector3 position, byte blendDest, Vector4 color, uint crc)
            {
                var id = localId++;
                return new WorldSceneObject(
                    CreateFixtureId(id),
                    id,
                    0,
                    position,
                    Quaternion.Identity,
                    new Vector3(0.1f),
                    WorldPrimitiveShape.Box,
                    new Vector4(0.2f, 0.2f, 0.2f, 1))
                {
                    Particles = new WorldParticleSystem
                    {
                        Crc = crc,
                        Pattern = 0x02,
                        BurstRate = 0.05f,
                        BurstRadius = 0.05f,
                        BurstSpeedMinimum = 0.3f,
                        BurstSpeedMaximum = 0.6f,
                        BurstPartCount = 4,
                        Particle = new WorldParticleData
                        {
                            Flags = 0x01 | 0x02 | 0x100,
                            MaxAge = 2.5f,
                            StartColor = color,
                            EndColor = color with { W = 0f },
                            StartScale = new Vector2(0.35f, 0.35f),
                            EndScale = new Vector2(0.6f, 0.6f),
                            BlendDest = blendDest,
                        },
                        TextureId = s_particleTexture,
                    },
                };
            }
        }

        private static int ReadParticleStressCount()
        {
            var value = Environment.GetEnvironmentVariable(ParticleStressEnvironmentVariable);
            return int.TryParse(value, out var count) == true ? Math.Clamp(count, 0, 4096) : 0;
        }

        /// <summary>
        /// Adds neutral remote avatars in front of the fixture camera at (128,128,24) looking along +X. Each gets a
        /// simple box body and avatar geometry, which the remote overlay builder consumes; peers beyond the
        /// nearest-avatar cap fall through to the proxy builder. This makes crowd LOD work testable without a login.
        /// </summary>
        private static void AddAvatarCrowd(WorldScene scene, int count)
        {
            if (count <= 0)
            {
                return;
            }

            var geometry = CreateCrowdAvatarGeometry();
            var colors = new[]
            {
                new Vector4(0.75f, 0.35f, 0.25f, 1),
                new Vector4(0.30f, 0.55f, 0.75f, 1),
                new Vector4(0.45f, 0.70f, 0.35f, 1),
                new Vector4(0.70f, 0.60f, 0.30f, 1),
                new Vector4(0.55f, 0.40f, 0.70f, 1),
            };
            for (var index = 0; index < count; index++)
            {
                var row = index / 7;
                var column = (index % 7) - 3;
                var forward = 10f + (row * 7f);
                // Spread in proportion to the distance so the arc stays inside the camera's 60-degree frustum.
                var lateral = column * forward * 0.15f;
                var position = new Vector3(128f + forward, 128f + lateral, 22f);
                var id = CreateCrowdAvatarId(index);
                var color = colors[index % colors.Length];
                scene.AddOrUpdate(new WorldSceneObject(
                    id,
                    (uint)(300 + index),
                    0,
                    position,
                    Quaternion.Identity,
                    Vector3.One,
                    WorldPrimitiveShape.Avatar,
                    color)
                {
                    FaceMaterials =
                    [
                        new WorldSurfaceMaterial { Color = color, DoubleSided = true },
                    ],
                });
                scene.SetAvatarGeometry(id, geometry);

                if (index == 0)
                {
                    // A worn flexible attachment on the nearest crowd avatar: the renderer must
                    // move it from the avatar overlay to the dynamic flexible mesh (presented-root
                    // transforms), so the fixture can verify the worn-flexi path offline.
                    scene.AddOrUpdate(new WorldSceneObject(
                        new Guid("c1c1c1c1-c1c1-c1c1-c1c1-c1c1c1c1c1c1"),
                        950,
                        (uint)(300 + index),
                        new Vector3(0, 0, 0.9f),
                        Quaternion.Identity,
                        new Vector3(0.9f, 0.05f, 0.6f),
                        WorldPrimitiveShape.Box,
                        new Vector4(0.85f, 0.3f, 0.5f, 1))
                    {
                        AttachmentPoint = 5,
                        Parameters = new WorldPrimitiveParameters { PathCurve = 0x80 },
                        Flexible = new WorldFlexibleParameters(1.5f, 0.5f, 3f, 8f, new Vector3(0.4f, 0, 0.6f), 3),
                        FaceMaterials =
                        [
                            new WorldSurfaceMaterial { Color = new Vector4(0.85f, 0.3f, 0.5f, 1), DoubleSided = true },
                        ],
                    });
                }
            }
        }

        /// <summary>
        /// Name tags for the synthetic crowd, so the offline fixture exercises the tag pass (and its
        /// official depth test) without a login. Ids match <see cref="AddAvatarCrowd"/>; the middle
        /// of the nearest row stands behind the fixture wall, which makes occlusion inspectable from
        /// the default camera. Empty when the crowd switch is off.
        /// </summary>
        public static WorldAvatarNameTagDirectory CreateCrowdNameTagDirectory(IReadOnlySet<Guid>? cloudedAvatars = null)
        {
            var count = ReadCrowdCount();
            var entries = new List<WorldAvatarNameTagEntry>(count);
            for (var index = 0; index < count; index++)
            {
                var avatarId = CreateCrowdAvatarId(index);
                entries.Add(new WorldAvatarNameTagEntry(
                    avatarId,
                    DisplayName: $"Fixture Guest {index}",
                    Username: $"fixture.guest{index}",
                    LegacyName: $"Fixture Guest {index}",
                    Loading: cloudedAvatars?.Contains(avatarId) == true));
            }

            return WorldAvatarNameTagDirectory.Create(null, entries);
        }

        private static Guid CreateCrowdAvatarId(int index)
        {
            var bytes = new byte[16];
            bytes[0] = 0x5a;
            bytes[1] = 0x5a;
            bytes[2] = 0x5a;
            bytes[3] = 0x5a;
            bytes[6] = 0x40;
            bytes[15] = (byte)index;
            return new Guid(bytes);
        }

        private static WorldAvatarGeometry CreateCrowdAvatarGeometry()
        {
            // A 0.6 x 0.4 x 1.8 m box with smooth outward normals; one material slot, so the avatar's
            // face material supplies the colour. Double-sided on the object, so winding is not critical.
            var positions = new[]
            {
                new Vector3(-0.3f, -0.2f, 0),
                new Vector3(0.3f, -0.2f, 0),
                new Vector3(0.3f, 0.2f, 0),
                new Vector3(-0.3f, 0.2f, 0),
                new Vector3(-0.3f, -0.2f, 1.8f),
                new Vector3(0.3f, -0.2f, 1.8f),
                new Vector3(0.3f, 0.2f, 1.8f),
                new Vector3(-0.3f, 0.2f, 1.8f),
            };
            var center = new Vector3(0, 0, 0.9f);
            var normals = positions.Select(position => Vector3.Normalize(position - center)).ToArray();
            var uvs = new Vector2[positions.Length];
            var indices = new uint[]
            {
                0, 2, 1, 0, 3, 2,
                4, 5, 6, 4, 6, 7,
                0, 1, 5, 0, 5, 4,
                3, 7, 6, 3, 6, 2,
                0, 4, 7, 0, 7, 3,
                1, 2, 6, 1, 6, 5,
            };
            return new WorldAvatarGeometry(positions, normals, uvs, indices, new int[positions.Length]);
        }

        /// <summary>
        /// Adds a density×density grid of textured prims spread across the region so the offline fixture can stand in for a
        /// busy sim when measuring frame pacing. Each cell holds a linked pair, so the scene exercises parent transforms too.
        /// </summary>
        private static void AddDensityGrid(WorldScene scene, int density)
        {
            if (density <= 0)
            {
                return;
            }

            var shapes = new[] { WorldPrimitiveShape.Box, WorldPrimitiveShape.Cylinder, WorldPrimitiveShape.Sphere };
            var uniqueTextures = Environment.GetEnvironmentVariable(UniqueTexturesEnvironmentVariable) == "1";
            var sharedTexture = uniqueTextures ? CreatePbrTextures().First() : null;
            var generation = scene.CaptureVersion().Generation;
            var spacing = 240f / density;
            var localId = 1000u;
            for (var row = 0; row < density; row++)
            {
                for (var column = 0; column < density; column++)
                {
                    var x = 8f + (column + 0.5f) * spacing;
                    var y = 8f + (row + 0.5f) * spacing;
                    var height = 20f + MathF.Sin(x * 0.08f) * 0.8f + MathF.Cos(y * 0.07f) * 0.6f;
                    var index = row * density + column;
                    var rootId = localId++;
                    var childId = localId++;
                    var rootTexture = s_pbrBaseTexture;
                    var childTexture = s_pbrBaseTexture;
                    if (sharedTexture is not null)
                    {
                        rootTexture = CreateFixtureId(rootId);
                        childTexture = CreateFixtureId(childId);
                        scene.ApplyTexture(generation, sharedTexture with { Id = rootTexture });
                        scene.ApplyTexture(generation, sharedTexture with { Id = childTexture });
                    }

                    var tint = new Vector4(0.3f + 0.6f * ((index * 37) % 11) / 10f, 0.3f + 0.6f * ((index * 53) % 7) / 6f, 0.4f, 1);
                    scene.AddOrUpdate(new WorldSceneObject(
                        CreateFixtureId(rootId),
                        rootId,
                        0,
                        new Vector3(x, y, height + 1.5f),
                        Quaternion.CreateFromAxisAngle(Vector3.UnitZ, index * 0.37f),
                        new Vector3(2.5f, 1.5f, 3f),
                        shapes[index % shapes.Length],
                        tint)
                    {
                        FaceMaterials = [new WorldSurfaceMaterial { TextureId = rootTexture, Color = tint }],
                    });
                    scene.AddOrUpdate(new WorldSceneObject(
                        CreateFixtureId(childId),
                        childId,
                        rootId,
                        new Vector3(0, 0, 2.2f),
                        Quaternion.CreateFromAxisAngle(Vector3.UnitX, index * 0.21f),
                        new Vector3(1.2f),
                        shapes[(index + 1) % shapes.Length],
                        Vector4.One)
                    {
                        FaceMaterials = [new WorldSurfaceMaterial { TextureId = childTexture, NormalTextureId = s_pbrNormalTexture }],
                    });
                }
            }
        }

        private static Guid CreateFixtureId(uint localId)
        {
            Span<byte> bytes = stackalloc byte[16];
            bytes.Fill(0x5A);
            BitConverter.TryWriteBytes(bytes, localId);
            return new Guid(bytes);
        }

        private static IEnumerable<WorldTextureAsset> CreatePbrTextures()
        {
            const int size = 64;
            var basePixels = new byte[size * size * 4];
            var normalPixels = new byte[size * size * 4];
            var metallicRoughnessPixels = new byte[size * size * 4];
            var emissivePixels = new byte[size * size * 4];
            var occlusionPixels = new byte[size * size * 4];
            for (var y = 0; y < size; y++)
            {
                for (var x = 0; x < size; x++)
                {
                    var offset = (y * size + x) * 4;
                    var checker = ((x / 8 + y / 8) & 1) == 0;
                    basePixels[offset] = checker ? (byte)230 : (byte)40;
                    basePixels[offset + 1] = checker ? (byte)120 : (byte)160;
                    basePixels[offset + 2] = checker ? (byte)40 : (byte)220;
                    basePixels[offset + 3] = byte.MaxValue;
                    var wave = (byte)(128 + 60 * MathF.Sin(x * 0.25f) * MathF.Cos(y * 0.3f));
                    normalPixels[offset] = wave;
                    normalPixels[offset + 1] = wave;
                    normalPixels[offset + 2] = byte.MaxValue;
                    normalPixels[offset + 3] = byte.MaxValue;
                    metallicRoughnessPixels[offset] = byte.MaxValue;
                    metallicRoughnessPixels[offset + 1] = checker ? (byte)50 : (byte)220;
                    metallicRoughnessPixels[offset + 2] = checker ? (byte)230 : (byte)30;
                    metallicRoughnessPixels[offset + 3] = byte.MaxValue;
                    var stripe = (x / 6 + y / 6) % 2 == 0;
                    emissivePixels[offset] = stripe ? (byte)255 : (byte)20;
                    emissivePixels[offset + 1] = stripe ? (byte)200 : (byte)10;
                    emissivePixels[offset + 2] = stripe ? (byte)60 : (byte)0;
                    emissivePixels[offset + 3] = byte.MaxValue;
                    occlusionPixels[offset] = (byte)(checker ? 255 : 160);
                    occlusionPixels[offset + 1] = occlusionPixels[offset];
                    occlusionPixels[offset + 2] = occlusionPixels[offset];
                    occlusionPixels[offset + 3] = byte.MaxValue;
                }
            }

            // Attach BC payloads directly so the offline fixture also exercises the compressed upload path
            // (world textures from the asset service are compressed on the decode workers).
            yield return CreateFixtureTexture(s_pbrBaseTexture, size, basePixels, HasAlpha: false);
            yield return CreateFixtureTexture(s_pbrNormalTexture, size, normalPixels, HasAlpha: false);
            yield return CreateFixtureTexture(s_pbrMetallicRoughnessTexture, size, metallicRoughnessPixels, HasAlpha: false);
            yield return CreateFixtureTexture(s_pbrEmissiveTexture, size, emissivePixels, HasAlpha: false);
            yield return CreateFixtureTexture(s_pbrOcclusionTexture, size, occlusionPixels, HasAlpha: false);
        }

        private static WorldTextureAsset CreateFixtureTexture(Guid id, int size, byte[] pixels, bool HasAlpha)
        {
            return new WorldTextureAsset(id, size, size, pixels, HasAlpha)
            {
                Compressed = WorldTextureCompressor.Compress(size, size, pixels, HasAlpha, mipLevels: null),
            };
        }

        /// <summary>
        /// A tapered alpha blade shaped like the official grass species maps (one blade per texture,
        /// transparent outside the silhouette), used by the opt-in fixture foliage object.
        /// </summary>
        /// <summary>
        /// A species-map stand-in for the opt-in fixture tree: bark fills the left texture half the trunk
        /// samples, and the right half (0.52..0.98, 0.52..1) is a green leaf cluster with transparent gaps.
        /// Rows are stored top-down and the upload flips V, so the leaf V range samples the top rows.
        /// </summary>
        private static WorldTextureAsset CreateTreeTexture(Guid id)
        {
            const int size = 64;
            var pixels = new byte[size * size * 4];
            for (var y = 0; y < size; y++)
            {
                for (var x = 0; x < size; x++)
                {
                    var offset = (y * size + x) * 4;
                    if (x < size * 0.5f)
                    {
                        var bark = 0.55f + 0.35f * ((x / 3 + y / 7) % 2);
                        pixels[offset] = (byte)(90 * bark);
                        pixels[offset + 1] = (byte)(62 * bark);
                        pixels[offset + 2] = (byte)(38 * bark);
                        pixels[offset + 3] = byte.MaxValue;
                        continue;
                    }

                    if (x >= size * 0.52f && y <= size * 0.48f && (x * 7 + y * 13) % 11 < 8)
                    {
                        var leaf = 0.6f + 0.4f * (((x * 5 + y) % 7) / 6f);
                        pixels[offset] = (byte)(40 * leaf);
                        pixels[offset + 1] = (byte)(150 * leaf);
                        pixels[offset + 2] = (byte)(50 * leaf);
                        pixels[offset + 3] = byte.MaxValue;
                    }
                }
            }

            return CreateFixtureTexture(id, size, pixels, HasAlpha: true);
        }

        private static WorldTextureAsset CreateGrassTexture(Guid id)
        {
            const int size = 64;
            var pixels = new byte[size * size * 4];
            for (var y = 0; y < size; y++)
            {
                // Rows are stored top-down; the blade widens toward the bottom of the image.
                var down = y / (float)(size - 1);
                var halfWidth = 0.04f + 0.3f * down;
                var center = 0.5f + 0.06f * MathF.Sin(down * MathF.PI * 1.5f);
                for (var x = 0; x < size; x++)
                {
                    var offset = (y * size + x) * 4;
                    var dx = MathF.Abs(x / (float)(size - 1) - center);
                    if (dx > halfWidth)
                    {
                        continue;
                    }

                    var shade = 0.55f + 0.45f * (1 - down);
                    pixels[offset] = (byte)(40 * shade);
                    pixels[offset + 1] = (byte)(150 * shade);
                    pixels[offset + 2] = (byte)(45 * shade);
                    pixels[offset + 3] = byte.MaxValue;
                }
            }

            return CreateFixtureTexture(id, size, pixels, HasAlpha: true);
        }

        private static WorldTextureAsset CreateHudTexture()
        {
            const int size = 64;
            var pixels = new byte[size * size * 4];
            for (var y = 0; y < size; y++)
            {
                for (var x = 0; x < size; x++)
                {
                    var offset = (y * size + x) * 4;
                    var checker = ((x / 8 + y / 8) & 1) == 0;
                    pixels[offset] = checker ? (byte)235 : (byte)30;
                    pixels[offset + 1] = checker ? (byte)40 : (byte)200;
                    pixels[offset + 2] = checker ? (byte)220 : (byte)60;
                    pixels[offset + 3] = byte.MaxValue;
                }
            }

            return CreateFixtureTexture(s_hudTexture, size, pixels, HasAlpha: false);
        }

        private static WorldTextureAsset CreateParticleTexture()
        {
            const int size = 32;
            var pixels = new byte[size * size * 4];
            for (var y = 0; y < size; y++)
            {
                for (var x = 0; x < size; x++)
                {
                    var offsetX = (x + 0.5f) / size * 2 - 1;
                    var offsetY = (y + 0.5f) / size * 2 - 1;
                    var alpha = Math.Clamp(1 - MathF.Sqrt(offsetX * offsetX + offsetY * offsetY), 0, 1);
                    var offset = (y * size + x) * 4;
                    pixels[offset] = byte.MaxValue;
                    pixels[offset + 1] = byte.MaxValue;
                    pixels[offset + 2] = byte.MaxValue;
                    pixels[offset + 3] = (byte)(alpha * alpha * byte.MaxValue);
                }
            }

            return CreateFixtureTexture(s_particleTexture, size, pixels, HasAlpha: true);
        }

        private static float[] CreateHeights(int patchX, int patchY)
        {
            const int size = 16;
            var heights = new float[size * size];
            for (var y = 0; y < size; y++)
            {
                for (var x = 0; x < size; x++)
                {
                    var globalX = patchX * size + x;
                    var globalY = patchY * size + y;
                    heights[y * size + x] = 20f + MathF.Sin(globalX * 0.08f) * 0.8f + MathF.Cos(globalY * 0.07f) * 0.6f;
                }
            }

            return heights;
        }
    }
}
