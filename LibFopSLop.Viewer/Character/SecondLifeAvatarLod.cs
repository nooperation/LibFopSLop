namespace LibFopSLop.Avalonia.Character
{
    /// <summary>
    /// System avatar mesh LOD (LLVOAvatar::updateJointLODs, LLAvatarJoint::updateLOD). The avatar's on-screen pixel area,
    /// scaled for render load, picks one bucket; each body part then draws the first of its avatar_lad.xml LOD meshes
    /// whose <c>min_pixel_width</c> squared the bucket reaches. Official also leaves every coarser LOD valid and draws them
    /// under the chosen one; their triangles are chords over the same vertices, so drawing only the chosen LOD shows the
    /// same surface for fewer triangles.
    /// </summary>
    public static class SecondLifeAvatarLod
    {
        /// <summary>The distinct avatar_lad.xml min_pixel_width levels (320, 160, 80, 40, 20, 0) squared, finest first.</summary>
        private static readonly float[] s_bucketAreas = [102400f, 25600f, 6400f, 1600f, 400f, 0f];

        // llvoavatar.cpp updateJointLODs.
        private const float MaximumPixelArea = 100000000f;
        private const float AreaScale = 0.16f;
        private const float LodTweakRange = 0.7f; // AVATAR_LOD_TWEAK_RANGE (llvoavatar.cpp:199)

        /// <summary>RenderAvatarLODFactor default (settings.xml); every graphics tier overrides it.</summary>
        public const float DefaultLodFactor = 0.5f;

        private static float s_renderLodFactor = 1f;

        /// <summary>
        /// RenderAvatarLODFactor as the current graphics tier sets it (<see cref="QualityLodFactor"/>), published by
        /// the viewport when its quality level changes. A plain float read: no allocation.
        /// </summary>
        public static float RenderLodFactor
        {
            get => Volatile.Read(ref s_renderLodFactor);
            set => Volatile.Write(ref s_renderLodFactor, float.IsFinite(value) ? Math.Clamp(value, 0f, 1f) : 1f);
        }

        /// <summary>
        /// featuretable.txt RenderAvatarLODFactor for our quality levels: Low 0, Mid and above 1.0 (Balanced is the
        /// official Mid, High is High, Ultra is Ultra).
        /// </summary>
        public static float QualityLodFactor(int qualityLevel)
        {
            return qualityLevel <= 0 ? 0f : 1f;
        }

        /// <summary>
        /// Area ratio a bucket change must clear. Official switches at the thresholds every frame; a rebuild here costs a
        /// background morph pass and an overlay republish, so a camera hovering at a threshold must not alternate.
        /// </summary>
        public const float Hysteresis = 1.25f;

        public static int BucketCount => s_bucketAreas.Length;

        /// <summary>The minimum adjusted pixel area of a bucket.</summary>
        public static float BucketArea(int bucket)
        {
            return s_bucketAreas[Math.Clamp(bucket, 0, s_bucketAreas.Length - 1)];
        }

        /// <summary>
        /// LLPipeline::calcPixelArea (pipeline.cpp:2209-2231): a circle whose angular radius is the bounding box's half
        /// size over the distance, with distances under 16 m pulled in (d * d / 16).
        /// </summary>
        public static float PixelArea(float distance, float halfExtentLength, float pixelsPerRadian)
        {
            if (float.IsFinite(distance) == false || pixelsPerRadian <= 0f)
            {
                return 0f;
            }

            distance = MathF.Max(distance, 0.001f);
            if (distance < 16f)
            {
                distance = distance * distance / 16f;
            }

            var radius = MathF.Atan(halfExtentLength / distance) * pixelsPerRadian;
            return radius * radius * MathF.PI;
        }

        /// <summary>
        /// LLVOAvatar::updateJointLODs: self uses 0.16 of its area (all detail in mouselook or appearance editing);
        /// others are also scaled by the LOD factor and, past 8 visible avatars, by the crowd size.
        /// </summary>
        public static float AdjustedPixelArea(float pixelArea, bool isSelf, bool fullDetail, int visibleAvatars, float lodFactor = DefaultLodFactor)
        {
            if (fullDetail == true)
            {
                return MaximumPixelArea;
            }

            if (isSelf == true)
            {
                return pixelArea * AreaScale;
            }

            var tweak = (lodFactor * LodTweakRange) + (1f - LodTweakRange);
            var minimumCrowdFactor = ClampRescale(lodFactor, 0f, 1f, 0.25f, 0.6f);
            var crowdFactor = ClampRescale(visibleAvatars, 8f, 25f, 1f, minimumCrowdFactor);
            return pixelArea * AreaScale * tweak * tweak * crowdFactor * crowdFactor;
        }

        /// <summary>The finest bucket the adjusted area reaches.</summary>
        public static int Bucket(float adjustedPixelArea)
        {
            for (var bucket = 0; bucket < s_bucketAreas.Length; bucket++)
            {
                if (adjustedPixelArea >= s_bucketAreas[bucket])
                {
                    return bucket;
                }
            }

            return s_bucketAreas.Length - 1;
        }

        /// <summary>
        /// <see cref="Bucket"/> with <see cref="Hysteresis"/>: a finer bucket needs the area to clear its threshold by the
        /// ratio, a coarser one needs it to fall that far below the current threshold.
        /// </summary>
        public static int Bucket(float adjustedPixelArea, int currentBucket)
        {
            if (currentBucket < 0 || currentBucket >= s_bucketAreas.Length)
            {
                return Bucket(adjustedPixelArea);
            }

            var finer = Bucket(adjustedPixelArea / Hysteresis);
            if (finer < currentBucket)
            {
                return finer;
            }

            var coarser = Bucket(adjustedPixelArea * Hysteresis);
            return coarser > currentBucket ? coarser : currentBucket;
        }

        /// <summary>The LOD mesh a part draws in a bucket: its first (finest) mesh whose minimum area the bucket reaches.</summary>
        public static SecondLifeMeshDefinition? SelectMesh(SecondLifeAvatarDefinition definition, string meshType, int bucket)
        {
            ArgumentNullException.ThrowIfNull(definition);
            var area = BucketArea(bucket);
            SecondLifeMeshDefinition? selected = null;
            foreach (var mesh in definition.Meshes)
            {
                if (string.Equals(mesh.Type, meshType, StringComparison.Ordinal) == false || area < mesh.MinPixelArea)
                {
                    continue;
                }

                if (selected is null || mesh.Lod < selected.Lod)
                {
                    selected = mesh;
                }
            }

            return selected;
        }

        private static float ClampRescale(float value, float fromLow, float fromHigh, float toLow, float toHigh)
        {
            var t = Math.Clamp((value - fromLow) / (fromHigh - fromLow), 0f, 1f);
            return toLow + ((toHigh - toLow) * t);
        }
    }
}
