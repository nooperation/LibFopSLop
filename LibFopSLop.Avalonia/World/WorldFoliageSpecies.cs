namespace LibFopSLop.Avalonia.World
{
    /// <summary>One grass species from the official grass.xml table.</summary>
    public readonly record struct WorldGrassSpecies(Guid TextureId, float BladeSizeX, float BladeSizeY);

    /// <summary>One tree species from the official trees.xml table (the fields the mesh generator uses).</summary>
    public readonly record struct WorldTreeSpecies(
        Guid TextureId,
        float Droop,
        float Twist,
        float Branches,
        int Depth,
        float ScaleStep,
        int TrunkDepth,
        float BranchLength,
        float TrunkLength,
        float LeafScale,
        float TrunkAspect,
        float BranchAspect,
        float Taper,
        float RepeatTrunkZ,
        float NoiseMag,
        float NoiseScale,
        float BillboardScale,
        float BillboardRatio);

    /// <summary>
    /// The official grass and tree species tables (indra/newview/app_settings/grass.xml and trees.xml)
    /// and the foliage face material the renderer assigns instead of the object's texture entry: the
    /// official pools texture grass blades and tree branches/leaves with the species texture
    /// (LLVOGrass::getGeometry, LLVOTree::updateGeometry).
    /// </summary>
    public static class WorldFoliageSpecies
    {
        private static readonly WorldGrassSpecies[] s_grass =
        [
            new(new Guid("6c4727b8-ac79-ba44-3b81-f9aa887b47eb"), 1.35f, 1.35f), // Grass 0
            new(new Guid("79504bf5-c3ec-0763-6563-d843de66d0a1"), 1.0f, 0.66f),  // Grass 1
            new(new Guid("6c4727b8-ac79-ba44-3b81-f9aa887b47eb"), 1.8f, 1.8f),   // Grass 2
            new(new Guid("99bd60a2-3250-efc9-2e39-2fbcadefbecc"), 1.0f, 1.0f),   // Grass 3
            new(new Guid("7a2b3a4a-53c2-53ac-5716-aac7d743c020"), 2.25f, 2.25f), // Grass 4
            new(new Guid("8f458549-173b-23ff-d4ff-bfaa5ea2371b"), 2.0f, 2.0f),   // undergrowth_1
        ];

        private static readonly WorldTreeSpecies[] s_trees =
        [
            new(new Guid("0187babf-6c0d-5891-ebed-4ecab1426683"), 60f, 5f, 5f, 1, 0.7f, 6, 8f, 11.5f, 22f, 0.1f, 0.05f, 0.8f, 3f, 0.5f, 2.5f, 39.5f, 1.1f),   // Pine 1
            new(new Guid("8a515889-eac9-fb55-8eba-d2dc09eb32c8"), 35f, 3f, 4f, 3, 0.7f, 0, 3f, 3.8f, 7f, 0.15f, 0.07f, 0.3f, 4f, 1.2f, 4f, 10.25f, 1f),    // Oak
            new(new Guid("5bc11cd6-2f40-071e-a8da-0903394204f9"), 10f, 0f, 6f, 1, 0.5f, 1, 0.5f, 0.15f, 7.5f, 1f, 0.08f, 0.2f, 1f, 1f, 1f, 5f, 1.25f), // Tropical Bush 1
            new(new Guid("ca4e8c27-473c-eb1c-2f5d-50ee3f07d85c"), 0f, 0f, 3f, 1, 0.5f, 0, 0.7f, 9f, 10f, 0.035f, 0.03f, 0.7f, 10f, 0.2f, 6f, 13.25f, 1f), // Palm 1
            new(new Guid("64367bd1-697e-b3e6-0b65-3f862a577366"), 30f, 0f, 3f, 2, 0.7f, 1, 2.75f, 4f, 5.5f, 0.06f, 0.05f, 0.8f, 3f, 1.5f, 2f, 10f, 1f),  // Dogwood
            new(new Guid("cdd9a9fc-6d0b-f90d-8416-c72b6019bca8"), 10f, 0f, 3f, 1, 0.5f, 1, 0.5f, 0.15f, 6f, 1f, 0.08f, 0.2f, 1f, 1f, 1f, 4.5f, 0.9f),  // Tropical Bush 2
            new(new Guid("2d784476-d0db-9979-0cff-9408745a7cf3"), 0f, 0f, 3f, 1, 0.5f, 0, 0.7f, 10f, 7.5f, 0.035f, 0.03f, 0.6f, 12f, 0.2f, 6f, 13.5f, 1f), // Palm 2
            new(new Guid("fb2ae204-3fd1-df33-594f-c9f882830e66"), 30f, 0f, 3f, 4, 0.5f, 0, 10f, 10f, 70f, 0.05f, 0.03f, 0.5f, 6f, 1.2f, 1f, 22.5f, 1f),   // Cypress 1
            new(new Guid("30047cec-269d-408e-0c30-b2603b887268"), 30f, 0f, 3f, 4, 0.6f, 3, 7.5f, 10f, 35f, 0.05f, 0.04f, 0.5f, 5f, 1.2f, 1f, 25f, 0.8f),  // Cypress 2
            new(new Guid("d691a01c-13b7-578d-57c0-5caef0b4e7e1"), 50f, 7.5f, 4f, 2, 0.7f, 6, 6f, 10f, 15.5f, 0.1f, 0.08f, 0.7f, 3f, 0.5f, 2.5f, 33f, 1.35f),  // Pine 2
            new(new Guid("6de37e4e-7029-61f5-54b8-f5e63f983f58"), 8f, 7f, 3f, 2, 0.6f, 0, 3f, 0.1f, 20f, 0.1f, 0.075f, 0.85f, 2f, 0f, 0f, 10f, 1.35f),   // Plumeria
            new(new Guid("10d2a01a-0818-84b9-4b96-c2eb63256519"), 90f, 2.5f, 6f, 1, 0.66f, 8, 0f, 4f, 6.75f, 0.1f, 0.05f, 0.85f, 2f, 0f, 2.5f, 12.5f, 0.6f), // Winter Pine 1
            new(new Guid("7c0cf89b-44b1-1ce2-dd74-07102a98ac2a"), 85f, 3f, 5f, 1, 0.6f, 8, 3f, 4.5f, 8f, 0.06f, 0.05f, 0.8f, 2f, 0.75f, 2.5f, 12f, 0.675f),    // Winter Aspen
            new(new Guid("67931331-0c02-4876-1255-28770896c6a2"), 140f, 5f, 6f, 1, 0.6f, 7, 0f, 3f, 5f, 0.1f, 0.05f, 0.5f, 2f, 0.75f, 2.5f, 7.5f, 0.5f),     // Winter Pine 2
            new(new Guid("a6162133-724b-54df-a12f-51cd070ad6f3"), 20f, 5f, 3.6f, 4, 0.6f, 0, 12f, 8f, 33f, 0.15f, 0.08f, 0.675f, 3f, 0f, 0f, 24f, 1.3f),// Eucalyptus
            new(new Guid("8872f2b8-31db-42d8-580a-b3e4a91262de"), 12f, 0f, 7f, 1, 0.5f, 0, 0.01f, 0f, 4f, 1f, 0.08f, 0.2f, 1f, 1f, 1f, 3.5f, 0.85f),    // Fern
            new(new Guid("96b4de31-f4fa-337d-ec78-451e3609769e"), 0f, 0f, 5f, 1, 0.5f, 1, 0.5f, 0.15f, 5f, 1f, 0.08f, 0.2f, 1f, 1f, 1f, 3f, 1f),   // Eelgrass
            new(new Guid("5894e2e7-ab8d-edfa-e61c-18cf16854ba3"), 0f, 0f, 6f, 1, 0.7f, 1, 0f, 0f, 2f, 1f, 1f, 0f, 1f, 0.5f, 0f, 2f, 1f),              // Sea Sword
            new(new Guid("2caf1179-7861-6ff3-4b7d-46e17780bdfa"), -15f, 0f, 1f, 1, 1f, 3, 2.5f, 0.75f, 1.85f, 0.04f, 0.05f, 0.8f, 2f, 1f, 2f, 4.9f, 1f), // Kelp 1
            new(new Guid("18fb888b-e8f1-dce7-7da7-321d651ea6b0"), 0f, 0f, 4f, 1, 0.7f, 1, 0f, 0f, 4f, 1f, 1f, 0f, 1f, 0.5f, 0f, 2.5f, 1.2f),             // Beach Grass 1
            new(new Guid("2a4880b6-b7a3-690a-2049-bfbe38eafb9f"), -15f, 0f, 1f, 1, 1f, 3, 2.5f, 1.35f, 2f, 0.025f, 0.05f, 0.8f, 2f, 1f, 2f, 4.9f, 1f),  // Kelp 2
        ];

        /// <summary>
        /// The species byte of a foliage object: grass reads the ObjectUpdate State byte
        /// (LLVOGrass::updateSpecies uses getAttachmentState()), trees read the first byte of the
        /// object's generic data (LLVOTree::processUpdateMessage, mData[0]). Other shapes return 0.
        /// </summary>
        public static byte SpeciesByte(WorldPrimitiveShape shape, byte state, ReadOnlySpan<byte> genericData)
        {
            return shape switch
            {
                WorldPrimitiveShape.Grass => state,
                WorldPrimitiveShape.Tree => genericData.Length > 0 ? genericData[0] : (byte)0,
                _ => 0,
            };
        }

        private static readonly System.Collections.Frozen.FrozenSet<Guid> s_textures = System.Collections.Frozen.FrozenSet.ToFrozenSet(
            [.. Array.ConvertAll(s_grass, grass => grass.TextureId), .. Array.ConvertAll(s_trees, tree => tree.TextureId)]);

        /// <summary>Whether a texture is one the foliage pools draw with.</summary>
        public static bool IsFoliageTexture(Guid textureId)
        {
            return s_textures.Contains(textureId);
        }

        /// <summary>The species for a grass object's attachment-state byte; unknown ids use the first entry, like the viewer.</summary>
        public static WorldGrassSpecies GetGrass(byte species)
        {
            return s_grass[species < s_grass.Length ? species : 0];
        }

        /// <summary>The species for a tree object's attachment-state byte; unknown ids use the first entry, like the viewer.</summary>
        public static WorldTreeSpecies GetTree(byte species)
        {
            return s_trees[species < s_trees.Length ? species : 0];
        }

        /// <summary>
        /// The face material for a foliage object. Grass and tree faces use the species texture with the
        /// official alpha-mask path: the deferred grass pool binds the alpha-mask diffuse shader with a
        /// 0.5 minimum alpha, and the tree shader discards below 0.5 and writes the GBuffer
        /// (lldrawpoolsimple.cpp:135-147, treeF.glsl). Both geometries already duplicate their quads
        /// with opposite windings, so back-face culling stays on like the official pools. Masking also
        /// lets foliage write depth and cast cutout shadows.
        /// </summary>
        public static WorldSurfaceMaterial? FaceMaterial(WorldPrimitiveShape shape, byte species)
        {
            if (shape == WorldPrimitiveShape.Grass)
            {
                return new WorldSurfaceMaterial
                {
                    TextureId = GetGrass(species).TextureId,
                    AlphaMode = WorldAlphaMode.Mask,
                    AlphaCutoff = 0.5f,
                    DoubleSided = false,
                };
            }

            if (shape == WorldPrimitiveShape.Tree)
            {
                return new WorldSurfaceMaterial
                {
                    TextureId = GetTree(species).TextureId,
                    AlphaMode = WorldAlphaMode.Mask,
                    AlphaCutoff = 0.5f,
                    DoubleSided = false,
                };
            }

            return null;
        }
    }
}

