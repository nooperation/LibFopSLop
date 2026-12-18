using LibFopSLop.Avalonia.Character;

namespace LibFopSLop.Avalonia.World
{
    /// <summary>The eleven avatar bake slots (LLAvatarAppearanceDefines::EBakedTextureIndex) as bits.</summary>
    [Flags]
    public enum AvatarBakeMask : ushort
    {
        None = 0,
        Head = 1 << 0,
        Upper = 1 << 1,
        Lower = 1 << 2,
        Eyes = 1 << 3,
        Skirt = 1 << 4,
        Hair = 1 << 5,
        LeftArm = 1 << 6,
        LeftLeg = 1 << 7,
        Aux1 = 1 << 8,
        Aux2 = 1 << 9,
        Aux3 = 1 << 10,

        /// <summary>The universal-wearable slots; no classic body mesh draws them.</summary>
        Universal = LeftArm | LeftLeg | Aux1 | Aux2 | Aux3,
    }

    /// <summary>
    /// The Bakes-on-Mesh body visibility rule of LLVOAvatar::updateMeshVisibility (llvoavatar.cpp:8979-9076):
    /// every worn attachment root and child whose texture entry uses an IMG_USE_BAKED_* id hides the classic
    /// body part drawn with that bake. HEAD hides the head and eyelashes, EYES both eyeballs, HAIR, UPPER,
    /// LOWER and SKIRT their meshes; LEFT_ARM, LEFT_LEG and AUX1-3 hide nothing. The rule applies only to an
    /// avatar whose overall appearance is normal (not jelly-dolled or blocked).
    /// </summary>
    public static class WorldAvatarBakeVisibility
    {
        // One hash lookup per face instead of eleven Guid compares: the scan runs over every worn face.
        private static readonly Dictionary<Guid, AvatarBakeMask> s_bakesById = new()
        {
            [SecondLifeAvatarTextureIds.BakedHead] = AvatarBakeMask.Head,
            [SecondLifeAvatarTextureIds.BakedUpper] = AvatarBakeMask.Upper,
            [SecondLifeAvatarTextureIds.BakedLower] = AvatarBakeMask.Lower,
            [SecondLifeAvatarTextureIds.BakedEyes] = AvatarBakeMask.Eyes,
            [SecondLifeAvatarTextureIds.BakedSkirt] = AvatarBakeMask.Skirt,
            [SecondLifeAvatarTextureIds.BakedHair] = AvatarBakeMask.Hair,
            [SecondLifeAvatarTextureIds.BakedLeftArm] = AvatarBakeMask.LeftArm,
            [SecondLifeAvatarTextureIds.BakedLeftLeg] = AvatarBakeMask.LeftLeg,
            [SecondLifeAvatarTextureIds.BakedAux1] = AvatarBakeMask.Aux1,
            [SecondLifeAvatarTextureIds.BakedAux2] = AvatarBakeMask.Aux2,
            [SecondLifeAvatarTextureIds.BakedAux3] = AvatarBakeMask.Aux3,
        };

        /// <summary>The bake bit for one texture id, or <see cref="AvatarBakeMask.None"/> for any other id.</summary>
        public static AvatarBakeMask BakeOf(Guid textureId)
        {
            return s_bakesById.TryGetValue(textureId, out var bake) ? bake : AvatarBakeMask.None;
        }

        /// <summary>The bake bit for an avatar texture-entry bake face (8-11, 19, 20, 40-44).</summary>
        public static AvatarBakeMask BakeOfFace(int face)
        {
            return face switch
            {
                SecondLifeAvatarGeometryBuilder.HeadMaterialFace => AvatarBakeMask.Head,
                SecondLifeAvatarGeometryBuilder.UpperBodyMaterialFace => AvatarBakeMask.Upper,
                SecondLifeAvatarGeometryBuilder.LowerBodyMaterialFace => AvatarBakeMask.Lower,
                SecondLifeAvatarGeometryBuilder.EyesMaterialFace => AvatarBakeMask.Eyes,
                SecondLifeAvatarGeometryBuilder.SkirtMaterialFace => AvatarBakeMask.Skirt,
                SecondLifeAvatarGeometryBuilder.HairMaterialFace => AvatarBakeMask.Hair,
                SecondLifeAvatarTextureIds.LeftArmBakedFace => AvatarBakeMask.LeftArm,
                SecondLifeAvatarTextureIds.LeftLegBakedFace => AvatarBakeMask.LeftLeg,
                SecondLifeAvatarTextureIds.Aux1BakedFace => AvatarBakeMask.Aux1,
                SecondLifeAvatarTextureIds.Aux2BakedFace => AvatarBakeMask.Aux2,
                SecondLifeAvatarTextureIds.Aux3BakedFace => AvatarBakeMask.Aux3,
                _ => AvatarBakeMask.None,
            };
        }

        /// <summary>
        /// The bakes one object's texture entries refer to. Like the official scan this reads only the
        /// texture-entry id of each face (LLTextureEntry::getID), not PBR texture slots.
        /// </summary>
        public static AvatarBakeMask CollectUsedBakes(WorldSceneObject worldObject)
        {
            var materials = worldObject.FaceMaterials;
            if (materials.Count == 0)
            {
                return AvatarBakeMask.None;
            }

            // The 4 Hz avatar load-state pass asks this of every worn object; in a crowd that was 14% of the UI
            // thread while streaming (one hash lookup per face). Face lists are immutable and replaced on any
            // material change, so the mask is cached per list instance.
            if (s_usedBakes.TryGetValue(materials, out var cached) == true)
            {
                return cached.Value;
            }

            var used = AvatarBakeMask.None;
            for (var index = 0; index < materials.Count; index++)
            {
                used |= BakeOf(materials[index].TextureId);
            }

            s_usedBakes.AddOrUpdate(materials, new System.Runtime.CompilerServices.StrongBox<AvatarBakeMask>(used));
            return used;
        }

        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<IReadOnlyList<WorldSurfaceMaterial>, System.Runtime.CompilerServices.StrongBox<AvatarBakeMask>> s_usedBakes = new();

        /// <summary>
        /// True while a worn piece is a mesh whose asset has not decoded yet (check_object_for_mesh_loading).
        /// Sculpt prims and decoded meshes are not pending.
        /// </summary>
        public static bool IsMeshGeometryPending(WorldSceneObject worldObject)
        {
            return worldObject.Geometry is null
                && worldObject.GeometryAssetId != Guid.Empty
                && (worldObject.GeometryType & 0x3F) is 5 or 6;
        }

        /// <summary>
        /// The classic body parts hidden by Bakes-on-Mesh faces among an avatar's worn objects (roots and
        /// children). A bake whose Bakes-on-Mesh pieces are still downloading their mesh asset does not hide
        /// its part yet: the texture entry arrives with the object update, long before the mesh, and hiding
        /// on the id alone left mesh-body avatars headless or without hands until every piece decoded.
        /// </summary>
        public static AvatarBakeMask ComputeHiddenParts(IReadOnlyList<WorldSceneObject> worn)
        {
            var used = AvatarBakeMask.None;
            var pending = AvatarBakeMask.None;
            for (var index = 0; index < worn.Count; index++)
            {
                Accumulate(worn[index], ref used, ref pending);
            }

            return HiddenFrom(used, pending);
        }

        /// <summary>Adds one worn object to running used/pending bake masks.</summary>
        public static void Accumulate(WorldSceneObject worldObject, ref AvatarBakeMask used, ref AvatarBakeMask pending)
        {
            var bakes = CollectUsedBakes(worldObject);
            if (bakes == AvatarBakeMask.None)
            {
                return;
            }

            used |= bakes;
            if (IsMeshGeometryPending(worldObject) == true)
            {
                pending |= bakes;
            }
        }

        /// <summary>The classic parts to hide from the used and still-pending bake masks.</summary>
        public static AvatarBakeMask HiddenFrom(AvatarBakeMask used, AvatarBakeMask pending)
        {
            // Universal slots map to no classic mesh.
            return used & ~pending & ~AvatarBakeMask.Universal;
        }

        /// <summary>
        /// True when a classic body vertex of material slot <paramref name="materialSlot"/> belongs to a hidden
        /// part. Eyelashes share the head slot and hide with it (MESH_ID_EYELASH follows BAKED_HEAD).
        /// </summary>
        public static bool IsBodySlotHidden(int materialSlot, AvatarBakeMask hidden)
        {
            return hidden != AvatarBakeMask.None && (BakeOfFace(materialSlot) & hidden) != 0;
        }

        /// <summary>The avatar texture-entry faces that carry bakes, in EBakedTextureIndex order.</summary>
        public static ReadOnlySpan<int> BakeFaces =>
        [
            SecondLifeAvatarGeometryBuilder.HeadMaterialFace,
            SecondLifeAvatarGeometryBuilder.UpperBodyMaterialFace,
            SecondLifeAvatarGeometryBuilder.LowerBodyMaterialFace,
            SecondLifeAvatarGeometryBuilder.EyesMaterialFace,
            SecondLifeAvatarGeometryBuilder.SkirtMaterialFace,
            SecondLifeAvatarGeometryBuilder.HairMaterialFace,
            SecondLifeAvatarTextureIds.LeftArmBakedFace,
            SecondLifeAvatarTextureIds.LeftLegBakedFace,
            SecondLifeAvatarTextureIds.Aux1BakedFace,
            SecondLifeAvatarTextureIds.Aux2BakedFace,
            SecondLifeAvatarTextureIds.Aux3BakedFace,
        ];

        /// <summary>
        /// LLVOAvatar::updateMeshTextures keeps the previous bake on the body until the new one has
        /// arrived (SWITCH_TO_BAKED_DISCARD, llvoavatar.cpp:9190-9220). For every bake face whose new id
        /// is a real texture that is not resident yet while the shown id is resident, the result keeps the
        /// shown texture id (all other face fields follow <paramref name="target"/>). Returns
        /// <paramref name="target"/> itself when nothing is held; <paramref name="pending"/> reports a hold.
        /// </summary>
        public static IReadOnlyList<WorldSurfaceMaterial> HoldPreviousBakes(
            IReadOnlyList<WorldSurfaceMaterial> target,
            IReadOnlyList<WorldSurfaceMaterial>? shown,
            Func<Guid, bool> isResident,
            out bool pending)
        {
            pending = false;
            if (shown is null || shown.Count == 0 || ReferenceEquals(shown, target))
            {
                return target;
            }

            WorldSurfaceMaterial[]? held = null;
            foreach (var face in BakeFaces)
            {
                if (face >= target.Count || face >= shown.Count)
                {
                    continue;
                }

                var next = target[face].TextureId;
                var previous = shown[face].TextureId;
                if (next == previous
                    || SecondLifeAvatarTextureIds.IsRenderable(next) == false
                    || SecondLifeAvatarTextureIds.IsRenderable(previous) == false
                    || isResident(next) == true
                    || isResident(previous) == false)
                {
                    continue;
                }

                held ??= [.. target];
                held[face] = target[face] with { TextureId = previous };
                pending = true;
            }

            return held is null ? target : Array.AsReadOnly(held);
        }

        /// <summary>The classic parts drawn with any bake, i.e. the body parts this mask can hide.</summary>
        public const AvatarBakeMask ClassicParts = AvatarBakeMask.Head
            | AvatarBakeMask.Upper
            | AvatarBakeMask.Lower
            | AvatarBakeMask.Eyes
            | AvatarBakeMask.Skirt
            | AvatarBakeMask.Hair;
    }
}
