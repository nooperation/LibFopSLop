using System.Collections.Concurrent;
using System.Numerics;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Character
{
    public sealed record SecondLifeAvatarGeometryOptions
    {
        public bool IncludeHead { get; init; } = true;

        public bool IncludeUpperBody { get; init; } = true;

        public bool IncludeLowerBody { get; init; } = true;

        public bool IncludeHair { get; init; } = true;

        public bool IncludeSkirt { get; init; } = true;

        public bool IncludeEyes { get; init; } = true;

        public bool IncludeEyelashes { get; init; }

        /// <summary>
        /// Leave the morphed vertices unposed and return the skin weights and palette recipe instead, so the renderer can
        /// skin the body on the GPU every frame without rebuilding it.
        /// </summary>
        public bool BindPose { get; init; }

        /// <summary>
        /// <see cref="SecondLifeAvatarLod"/> bucket (0 = full detail): each body part draws the first of its avatar_lad.xml
        /// LOD meshes whose minimum pixel area the bucket reaches (LLAvatarJoint::updateLOD).
        /// </summary>
        public int LodBucket { get; init; }

        public static SecondLifeAvatarGeometryOptions Default { get; } = new();
    }

    /// <summary>The viewer's sentinel avatar texture ids that are not ordinary downloadable images.</summary>
    public static class SecondLifeAvatarTextureIds
    {
        public static Guid Invisible { get; } = new("3a367d1c-bef1-6d43-7595-e88c1e3aadb3");

        public static Guid DefaultAvatar { get; } = new("c228d1cf-4b5d-4ba8-84f4-899a0796aa97");

        public static Guid BakedHead { get; } = new("5a9f4a74-30f2-821c-b88d-70499d3e7183");

        public static Guid BakedUpper { get; } = new("ae2de45c-d252-50b8-5c6e-19f39ce79317");

        public static Guid BakedLower { get; } = new("24daea5f-0539-cfcf-047f-fbc40b2786ba");

        public static Guid BakedEyes { get; } = new("52cc6bb6-2ee5-e632-d3ad-50197b1dcb8a");

        public static Guid BakedSkirt { get; } = new("43529ce8-7faa-ad92-165a-bc4078371687");

        public static Guid BakedHair { get; } = new("09aac1fb-6bce-0bee-7d44-caac6dbb6c63");

        /// <summary>IMG_USE_BAKED_LEFTARM (indra_constants.cpp); universal-wearable bake slot.</summary>
        public static Guid BakedLeftArm { get; } = new("ff62763f-d60a-9855-890b-0c96f8f8cd98");

        /// <summary>IMG_USE_BAKED_LEFTLEG; universal-wearable bake slot.</summary>
        public static Guid BakedLeftLeg { get; } = new("8e915e25-31d1-cc95-ae08-d58a47488251");

        /// <summary>IMG_USE_BAKED_AUX1; universal-wearable bake slot.</summary>
        public static Guid BakedAux1 { get; } = new("9742065b-19b5-297c-858a-29711d539043");

        /// <summary>IMG_USE_BAKED_AUX2; universal-wearable bake slot.</summary>
        public static Guid BakedAux2 { get; } = new("03642e83-2bd1-4eb9-34b4-4c47ed586d2d");

        /// <summary>IMG_USE_BAKED_AUX3; universal-wearable bake slot.</summary>
        public static Guid BakedAux3 { get; } = new("edd51b77-fc10-ce7a-4b3d-011dfc349e4f");

        /// <summary>Avatar texture-entry faces of the universal bakes (TEX_LEFT_ARM_BAKED .. TEX_AUX3_BAKED,
        /// llavatarappearancedefines.h). No classic body mesh draws them; only Bakes-on-Mesh faces do.</summary>
        public const int LeftArmBakedFace = 40;
        public const int LeftLegBakedFace = 41;
        public const int Aux1BakedFace = 42;
        public const int Aux2BakedFace = 43;
        public const int Aux3BakedFace = 44;

        /// <summary>IMG_DEFAULT, the placeholder the official viewer shows for a texture it has no id for.</summary>
        public static Guid ImageDefault { get; } = new("d2114404-dd59-4a4d-8e6c-49359e91bbf0");

        public static bool IsRenderable(Guid textureId)
        {
            return textureId != Guid.Empty && textureId != Invisible && textureId != DefaultAvatar;
        }

        /// <summary>
        /// LLVOAvatar::isTextureDefined for a bake slot: any id other than IMG_DEFAULT_AVATAR and IMG_DEFAULT
        /// is defined, so IMG_INVISIBLE (an alpha-hidden body under a mesh body) does not hold the avatar
        /// in the loading cloud. A null id is also defined there: agents that never bake (bots) render
        /// untextured instead of staying a cloud forever.
        /// </summary>
        public static bool IsBakeDefined(Guid textureId)
        {
            return textureId != DefaultAvatar && textureId != ImageDefault;
        }

        /// <summary>
        /// Resolves a Bakes-on-Mesh sentinel to the avatar body face whose bake replaces it
        /// (LLViewerObject::getBakedTextureForMagicId).
        /// </summary>
        public static bool TryGetBakedFaceIndex(Guid textureId, out int face)
        {
            if (textureId == BakedHead)
            {
                face = SecondLifeAvatarGeometryBuilder.HeadMaterialFace;
                return true;
            }
            if (textureId == BakedUpper)
            {
                face = SecondLifeAvatarGeometryBuilder.UpperBodyMaterialFace;
                return true;
            }
            if (textureId == BakedLower)
            {
                face = SecondLifeAvatarGeometryBuilder.LowerBodyMaterialFace;
                return true;
            }
            if (textureId == BakedEyes)
            {
                face = SecondLifeAvatarGeometryBuilder.EyesMaterialFace;
                return true;
            }
            if (textureId == BakedSkirt)
            {
                face = SecondLifeAvatarGeometryBuilder.SkirtMaterialFace;
                return true;
            }
            if (textureId == BakedHair)
            {
                face = SecondLifeAvatarGeometryBuilder.HairMaterialFace;
                return true;
            }
            if (textureId == BakedLeftArm)
            {
                face = LeftArmBakedFace;
                return true;
            }
            if (textureId == BakedLeftLeg)
            {
                face = LeftLegBakedFace;
                return true;
            }
            if (textureId == BakedAux1)
            {
                face = Aux1BakedFace;
                return true;
            }
            if (textureId == BakedAux2)
            {
                face = Aux2BakedFace;
                return true;
            }
            if (textureId == BakedAux3)
            {
                face = Aux3BakedFace;
                return true;
            }

            face = -1;
            return false;
        }
    }

    /// <summary>
    /// Builds the viewer's skinned avatar body from the embedded Linden Binary Meshes. Visual parameters are applied
    /// in the viewer's order: skeletal distortions change the joint pose, morph targets change the base vertices,
    /// and the result is linearly skinned with the viewer's matrix palette and pivot compensation.
    /// </summary>
    public static class SecondLifeAvatarGeometryBuilder
    {
        public const int HeadMaterialFace = 8;
        public const int UpperBodyMaterialFace = 9;
        public const int LowerBodyMaterialFace = 10;
        public const int EyesMaterialFace = 11;
        public const int SkirtMaterialFace = 19;
        public const int HairMaterialFace = 20;

        private const float NormalSoftenFactor = 0.65f;
        private static readonly ConcurrentDictionary<string, Lazy<SecondLifePolyMesh>> s_meshCache = new(StringComparer.Ordinal);
        private static readonly ConcurrentDictionary<string, Lazy<LodTopology>> s_lodTopologies = new(StringComparer.OrdinalIgnoreCase);
        private static readonly Lazy<SecondLifeAvatarDefinition> s_defaultDefinition = new(SecondLifeAvatarDefinition.LoadDefault);

        public static SecondLifeSkeleton Skeleton => s_defaultDefinition.Value.Skeleton;

        public static SecondLifeAvatarDefinition Definition => s_defaultDefinition.Value;

        /// <summary>
        /// Builds the same distorted skeleton pose used for a skinned body, without building geometry. Worn
        /// attachments use it to follow their attachment-point joint during animations.
        /// </summary>
        // BuildPoseDefault only needs the weights dictionary while it derives offsets; the animation tick
        // calls it once per avatar at 30 Hz, and a fresh 1,000-entry dictionary per call was a large part
        // of the tick's allocation churn. The dictionary is cleared and refilled per call on the calling thread.
        [ThreadStatic]
        private static Dictionary<int, float>? t_poseWeights;

        public static SecondLifeSkeletonPose CreateDefaultPose()
        {
            return s_defaultDefinition.Value.Skeleton.CreatePose();
        }

        private static readonly Lazy<SecondLifeSkeletonPose> s_restPose = new(CreateDefaultPose);

        /// <summary>
        /// The shared default-skeleton rest pose. Read-only: rigged meshes of an avatar that has no published
        /// pose yet are skinned through it instead of an identity palette (which would draw them in bind
        /// space at the region origin, metres across).
        /// </summary>
        public static SecondLifeSkeletonPose RestPose => s_restPose.Value;

        public static SecondLifeSkeletonPose BuildPoseDefault(
            ReadOnlySpan<byte> visualParameters,
            SecondLifeAnimationSample? animationSample,
            IReadOnlyDictionary<int, float>? weightOverrides = null,
            IReadOnlyDictionary<int, float>? baseWeightOverrides = null,
            SecondLifeJointOverrides? jointOverrides = null)
        {
            var pose = s_defaultDefinition.Value.Skeleton.CreatePoseBuffer();
            BuildPoseDefaultInto(pose, visualParameters, animationSample, weightOverrides, baseWeightOverrides, jointOverrides);
            return pose;
        }

        /// <summary>
        /// Populates an existing default-skeleton pose object. Used by the animesh palette tick, which
        /// consumes the pose synchronously and reuses one scratch pose per thread instead of allocating
        /// six bone-sized arrays per animated object per tick.
        /// </summary>
        public static void BuildPoseDefaultInto(
            SecondLifeSkeletonPose pose,
            ReadOnlySpan<byte> visualParameters,
            SecondLifeAnimationSample? animationSample,
            IReadOnlyDictionary<int, float>? weightOverrides = null,
            IReadOnlyDictionary<int, float>? baseWeightOverrides = null,
            SecondLifeJointOverrides? jointOverrides = null)
        {
            ArgumentNullException.ThrowIfNull(pose);
            var definition = s_defaultDefinition.Value;
            // Physics writes its weights in place, so only a shape without them can be known again
            var isPlainShape = weightOverrides is null or { Count: 0 };
            if (isPlainShape && pose.Shape is { } known && known.IsOf(visualParameters, baseWeightOverrides))
            {
                definition.Skeleton.PopulatePose(pose, known.PositionOffsets, known.ScaleOffsets, animationSample, jointOverrides: jointOverrides);
                return;
            }

            var weights = t_poseWeights;
            if (weights is null || weights.Capacity < definition.ParametersById.Count)
            {
                weights = new Dictionary<int, float>(definition.ParametersById.Count);
                t_poseWeights = weights;
            }

            FillVisualParameterWeights(definition, visualParameters, baseWeightOverrides, weights);
            var sex = ResolveSex(definition, weights);
            ApplyDrivers(definition, weights);
            ApplyWeightOverrides(definition, weights, weightOverrides);
            var (positionOffsets, scaleOffsets) = BuildSkeletonOffsets(definition, weights, sex);
            pose.Shape = isPlainShape
                ? new SecondLifeSkeletonShape(visualParameters.ToArray(), baseWeightOverrides, [.. positionOffsets], [.. scaleOffsets])
                : null;
            definition.Skeleton.PopulatePose(pose, positionOffsets, scaleOffsets, animationSample, jointOverrides: jointOverrides);
        }

        /// <summary>
        /// Decodes one appearance packet to parameter weights after the avatar_lad driver pass.
        /// <paramref name="baseWeightOverrides"/> carries client-authoritative wearable parameters (LLWearable::writeToAvatar);
        /// they replace the appearance bytes before the driver pass, so driven params see the worn values.
        /// </summary>
        public static Dictionary<int, float> DecodeDefaultWeights(
            ReadOnlySpan<byte> visualParameters,
            IReadOnlyDictionary<int, float>? baseWeightOverrides = null)
        {
            var definition = s_defaultDefinition.Value;
            var weights = new Dictionary<int, float>(definition.ParametersById.Count);
            DecodeDefaultWeightsInto(visualParameters, baseWeightOverrides, weights);
            return weights;
        }

        /// <summary>
        /// Clears and fills an existing dictionary with the default definition's post-driver weights.
        /// Used by the animation tick, which passes it straight to the physics controller and discards it.
        /// </summary>
        public static void DecodeDefaultWeightsInto(
            ReadOnlySpan<byte> visualParameters,
            IReadOnlyDictionary<int, float>? baseWeightOverrides,
            Dictionary<int, float> destination)
        {
            ArgumentNullException.ThrowIfNull(destination);
            var definition = s_defaultDefinition.Value;
            if (destination.Capacity < definition.ParametersById.Count)
            {
                destination.EnsureCapacity(definition.ParametersById.Count);
            }

            FillVisualParameterWeights(definition, visualParameters, baseWeightOverrides, destination);
            ApplyDrivers(definition, destination);
        }

        public static SecondLifeAttachmentPointDefinition? GetAttachmentPoint(byte id)
        {
            return s_defaultDefinition.Value.GetAttachmentPoint(id);
        }

        public static WorldAvatarGeometry BuildDefault(
            ReadOnlySpan<byte> visualParameters,
            SecondLifeAvatarGeometryOptions? options = null,
            SecondLifeAnimation? animation = null,
            float animationTime = 0,
            IReadOnlyDictionary<int, float>? weightOverrides = null,
            IReadOnlyDictionary<int, float>? baseWeightOverrides = null)
        {
            return Build(
                s_defaultDefinition.Value,
                visualParameters,
                options,
                animation,
                animationTime,
                weightOverrides,
                baseWeightOverrides);
        }

        public static WorldAvatarGeometry BuildDefault(
            ReadOnlySpan<byte> visualParameters,
            SecondLifeAvatarGeometryOptions? options,
            SecondLifeAnimationSample? animationSample,
            IReadOnlyDictionary<int, float>? weightOverrides = null,
            IReadOnlyDictionary<int, float>? baseWeightOverrides = null,
            SecondLifeJointOverrides? jointOverrides = null)
        {
            var definition = s_defaultDefinition.Value;
            return BuildCore(definition, visualParameters, options, animationSample, weightOverrides, baseWeightOverrides, jointOverrides);
        }

        public static WorldAvatarGeometry Build(
            SecondLifeAvatarDefinition definition,
            ReadOnlySpan<byte> visualParameters,
            SecondLifeAvatarGeometryOptions? options = null,
            SecondLifeAnimation? animation = null,
            float animationTime = 0,
            IReadOnlyDictionary<int, float>? weightOverrides = null,
            IReadOnlyDictionary<int, float>? baseWeightOverrides = null)
        {
            ArgumentNullException.ThrowIfNull(definition);
            return BuildCore(
                definition,
                visualParameters,
                options,
                animation?.Sample(definition.Skeleton, animationTime),
                weightOverrides,
                baseWeightOverrides);
        }

        private static WorldAvatarGeometry BuildCore(
            SecondLifeAvatarDefinition definition,
            ReadOnlySpan<byte> visualParameters,
            SecondLifeAvatarGeometryOptions? options,
            SecondLifeAnimationSample? animationSample,
            IReadOnlyDictionary<int, float>? weightOverrides = null,
            IReadOnlyDictionary<int, float>? baseWeightOverrides = null,
            SecondLifeJointOverrides? jointOverrides = null)
        {
            ArgumentNullException.ThrowIfNull(definition);
            options ??= SecondLifeAvatarGeometryOptions.Default;

            var weights = DecodeVisualParameterWeights(definition, visualParameters, baseWeightOverrides);
            var sex = ResolveSex(definition, weights);
            ApplyDrivers(definition, weights);
            ApplyWeightOverrides(definition, weights, weightOverrides);

            var (positionOffsets, scaleOffsets) = BuildSkeletonOffsets(definition, weights, sex);
            var pose = definition.Skeleton.CreatePose(positionOffsets, scaleOffsets, animationSample, jointOverrides: jointOverrides);

            var parts = new PartAccumulator(options.BindPose, options.LodBucket);
            if (options.IncludeHead == true)
            {
                AddPart(definition, pose, weights, sex, parts, "headMesh", HeadMaterialFace, parentJointName: null);
            }
            if (options.IncludeUpperBody == true)
            {
                AddPart(definition, pose, weights, sex, parts, "upperBodyMesh", UpperBodyMaterialFace, parentJointName: null);
            }
            if (options.IncludeLowerBody == true)
            {
                AddPart(definition, pose, weights, sex, parts, "lowerBodyMesh", LowerBodyMaterialFace, parentJointName: null);
            }
            if (options.IncludeSkirt == true)
            {
                AddPart(definition, pose, weights, sex, parts, "skirtMesh", SkirtMaterialFace, parentJointName: null);
            }
            if (options.IncludeHair == true)
            {
                AddPart(definition, pose, weights, sex, parts, "hairMesh", HairMaterialFace, parentJointName: null);
            }
            if (options.IncludeEyes == true)
            {
                AddPart(definition, pose, weights, sex, parts, "eyeBallLeftMesh", EyesMaterialFace, "mEyeLeft");
                AddPart(definition, pose, weights, sex, parts, "eyeBallRightMesh", EyesMaterialFace, "mEyeRight");
            }
            if (options.IncludeEyelashes == true)
            {
                AddPart(definition, pose, weights, sex, parts, "eyelashMesh", HeadMaterialFace, parentJointName: null);
            }

            return parts.ToGeometry();
        }

        public static SecondLifePolyMesh LoadMesh(string fileName)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
            return s_meshCache.GetOrAdd(
                fileName,
                name => new Lazy<SecondLifePolyMesh>(
                    () => SecondLifePolyMesh.Load(name, ViewerCharacterAssets.ReadAllBytes(name)),
                    LazyThreadSafetyMode.ExecutionAndPublication)).Value;
        }

        public static Dictionary<int, float> DecodeVisualParameterWeights(
            SecondLifeAvatarDefinition definition,
            ReadOnlySpan<byte> visualParameters,
            IReadOnlyDictionary<int, float>? baseWeightOverrides = null)
        {
            var weights = new Dictionary<int, float>(definition.ParametersById.Count);
            FillVisualParameterWeights(definition, visualParameters, baseWeightOverrides, weights);
            return weights;
        }

        private static void FillVisualParameterWeights(
            SecondLifeAvatarDefinition definition,
            ReadOnlySpan<byte> visualParameters,
            IReadOnlyDictionary<int, float>? baseWeightOverrides,
            Dictionary<int, float> weights)
        {
            weights.Clear();
            foreach (var parameter in definition.ParametersByIdInternal.Values)
            {
                weights[parameter.Id] = parameter.DefaultWeight;
            }

            // The viewer ignores a VisualParam block with one or zero entries; it is the placeholder sent for a
            // missing shape rather than a real parameter list.
            if (visualParameters.Length > 1)
            {
                var count = Math.Min(visualParameters.Length, definition.TransmittedParameters.Count);
                for (var index = 0; index < count; index++)
                {
                    var parameter = definition.TransmittedParameters[index];
                    var weight = SecondLifeAvatarDefinition.DecodeTransmittedWeight(parameter, visualParameters[index]);
                    weights[parameter.Id] = Math.Clamp(weight, parameter.MinWeight, parameter.MaxWeight);
                }
            }

            // For the self avatar the worn wearables are authoritative: LLWearable::writeToAvatar copies each
            // wearable's saved parameters onto the appearance, and drivers recalculate from those values.
            ApplyWeightOverrides(definition, weights, baseWeightOverrides);
        }

        public static SecondLifeVisualParamSex ResolveSex(
            SecondLifeAvatarDefinition definition,
            IReadOnlyDictionary<int, float> weights)
        {
            var maleParameter = definition.GetParameter("male");
            if (maleParameter is not null
                && weights.TryGetValue(maleParameter.Id, out var maleWeight) == true
                && maleWeight > 0.5f)
            {
                return SecondLifeVisualParamSex.Male;
            }

            return SecondLifeVisualParamSex.Female;
        }

        public static void ApplyDrivers(
            SecondLifeAvatarDefinition definition,
            IDictionary<int, float> weights)
        {
            var drivers = definition.OrderedDriversInternal;
            for (var driverIndex = 0; driverIndex < drivers.Length; driverIndex++)
            {
                var driver = drivers[driverIndex];
                if (weights.TryGetValue(driver.Id, out var driverWeight) == false)
                {
                    continue;
                }

                driverWeight = Math.Clamp(driverWeight, driver.MinWeight, driver.MaxWeight);
                var drivenParameters = driver.DrivenParameters;
                for (var infoIndex = 0; infoIndex < drivenParameters.Count; infoIndex++)
                {
                    var drivenInfo = drivenParameters[infoIndex];
                    var driven = definition.GetParameter(drivenInfo.DrivenId);
                    if (driven is null)
                    {
                        continue;
                    }

                    var drivenWeight = GetDrivenWeight(driver, driven, drivenInfo, driverWeight);
                    weights[driven.Id] = Math.Clamp(drivenWeight, driven.MinWeight, driven.MaxWeight);
                }
            }
        }

        /// <summary>Runtime parameter values, such as physics-driven morphs, replace the driver pass results.</summary>
        private static void ApplyWeightOverrides(
            SecondLifeAvatarDefinition definition,
            IDictionary<int, float> weights,
            IReadOnlyDictionary<int, float>? overrides)
        {
            if (overrides is null)
            {
                return;
            }

            foreach (var pair in overrides)
            {
                var parameter = definition.GetParameter(pair.Key);
                weights[pair.Key] = parameter is null
                    ? pair.Value
                    : Math.Clamp(pair.Value, parameter.MinWeight, parameter.MaxWeight);
            }
        }

        /// <summary>The viewer's LLDriverParam::getDrivenWeight piecewise curve.</summary>
        private static float GetDrivenWeight(
            SecondLifeVisualParamDefinition driver,
            SecondLifeVisualParamDefinition driven,
            SecondLifeDrivenParameterInfo info,
            float inputWeight)
        {
            var drivenMin = driven.MinWeight;
            var drivenMax = driven.MaxWeight;
            if (inputWeight <= info.Min1)
            {
                return info.Min1 == info.Max1 && info.Min1 <= driver.MinWeight ? drivenMax : drivenMin;
            }

            if (inputWeight <= info.Max1)
            {
                var t = (inputWeight - info.Min1) / (info.Max1 - info.Min1);
                return drivenMin + t * (drivenMax - drivenMin);
            }

            if (inputWeight <= info.Max2)
            {
                return drivenMax;
            }

            if (inputWeight <= info.Min2)
            {
                var t = (inputWeight - info.Max2) / (info.Min2 - info.Max2);
                return drivenMax + t * (drivenMin - drivenMax);
            }

            return info.Max2 >= driver.MaxWeight ? drivenMax : drivenMin;
        }

        [ThreadStatic]
        private static Vector3[]? t_positionOffsets;

        [ThreadStatic]
        private static Vector3[]? t_scaleOffsets;

        private static (Vector3[] PositionOffsets, Vector3[] ScaleOffsets) BuildSkeletonOffsets(
            SecondLifeAvatarDefinition definition,
            IReadOnlyDictionary<int, float> weights,
            SecondLifeVisualParamSex sex)
        {
            // Both callers pass the offsets straight into CreatePose and discard them; reusing
            // per-thread scratch arrays avoids two bone-sized allocations per avatar per tick.
            var boneCount = definition.Skeleton.Bones.Count;
            var positionOffsets = t_positionOffsets;
            if (positionOffsets is null || positionOffsets.Length != boneCount)
            {
                positionOffsets = new Vector3[boneCount];
                t_positionOffsets = positionOffsets;
            }

            var scaleOffsets = t_scaleOffsets;
            if (scaleOffsets is null || scaleOffsets.Length != boneCount)
            {
                scaleOffsets = new Vector3[boneCount];
                t_scaleOffsets = scaleOffsets;
            }

            Array.Clear(positionOffsets);
            Array.Clear(scaleOffsets);
            var boneDeltaParameters = definition.OrderedBoneDeltaParametersInternal;
            for (var parameterIndex = 0; parameterIndex < boneDeltaParameters.Length; parameterIndex++)
            {
                var parameter = boneDeltaParameters[parameterIndex];
                if (weights.TryGetValue(parameter.Id, out var weight) == false)
                {
                    continue;
                }

                var effectiveWeight = parameter.EffectiveWeight(weight, sex);
                if (effectiveWeight == 0)
                {
                    continue;
                }

                var boneDeltas = parameter.BoneDeltas;
                for (var deltaIndex = 0; deltaIndex < boneDeltas.Count; deltaIndex++)
                {
                    var delta = boneDeltas[deltaIndex];
                    var boneIndex = definition.Skeleton.IndexOf(delta.BoneName);
                    if (boneIndex < 0)
                    {
                        continue;
                    }

                    scaleOffsets[boneIndex] += delta.Scale * effectiveWeight;
                    if (delta.HasOffset == true)
                    {
                        positionOffsets[boneIndex] += delta.Offset * effectiveWeight;
                    }
                }
            }

            return (positionOffsets, scaleOffsets);
        }

        private static void AddPart(
            SecondLifeAvatarDefinition definition,
            SecondLifeSkeletonPose pose,
            IReadOnlyDictionary<int, float> weights,
            SecondLifeVisualParamSex sex,
            PartAccumulator parts,
            string meshType,
            int materialFace,
            string? parentJointName)
        {
            var selected = parts.LodBucket <= 0
                ? definition.GetBaseMesh(meshType)
                : SecondLifeAvatarLod.SelectMesh(definition, meshType, parts.LodBucket);
            if (selected is null)
            {
                // No LOD of this part reaches the bucket (eyes below 80 px, eyelashes below 320 px): official enables
                // none of its meshes, so the part is not drawn.
                return;
            }

            // A LOD with a reference mesh is a triangle list over the reference's morphed vertices
            // (llpolymesh.cpp:768-777): morph the reference and emit only the vertices the list uses. A LOD without
            // one (the 80 px eyes) is a complete mesh with its own morphs.
            var meshDefinition = selected.ReferenceFileName is null
                ? selected
                : FindReferenceMesh(definition, selected) ?? selected;
            var mesh = LoadMesh(meshDefinition.FileName);
            if (mesh.VertexCount == 0 || mesh.Indices.Length == 0)
            {
                return;
            }

            var topology = ReferenceEquals(meshDefinition, selected)
                ? new LodTopology(mesh.Indices, null)
                : GetLodTopology(selected, mesh);

            var partPositions = (Vector3[])mesh.BasePositions.Clone();
            var partNormals = (Vector3[])mesh.BaseNormals.Clone();
            var scaledNormals = (Vector3[])mesh.BaseNormals.Clone();
            var partTextureCoordinates = (Vector2[])mesh.TextureCoordinates.Clone();

            ApplyMorphs(definition, mesh, meshDefinition, weights, sex, partPositions, partNormals, scaledNormals, partTextureCoordinates);
            if (parts.BindPose == true)
            {
                AddBindPoseSkin(definition, mesh, parentJointName, parts, topology.UsedVertices);
            }
            else
            {
                ApplySkinning(definition, pose, mesh, partPositions, partNormals, parentJointName);
            }

            var firstVertex = checked((uint)parts.Positions.Count);
            var usedVertices = topology.UsedVertices;
            var emittedCount = usedVertices?.Length ?? partPositions.Length;
            for (var emitted = 0; emitted < emittedCount; emitted++)
            {
                var index = usedVertices is null ? emitted : usedVertices[emitted];
                var normal = partNormals[index];
                if (normal.LengthSquared() < 0.000001f)
                {
                    normal = Vector3.UnitZ;
                }

                parts.Positions.Add(partPositions[index]);
                parts.Normals.Add(Vector3.Normalize(normal));
                parts.TextureCoordinates.Add(partTextureCoordinates[index]);
                parts.MaterialSlots.Add(materialFace);
            }

            foreach (var index in topology.Indices)
            {
                parts.Indexes.Add(firstVertex + index);
            }
        }

        /// <summary>
        /// The triangle list a part draws at an LOD bucket and, below full detail, the base vertices it references (the
        /// indices are remapped onto that compacted list). Cached per mesh type and bucket: the LOD files never change.
        /// </summary>
        private static SecondLifeMeshDefinition? FindReferenceMesh(SecondLifeAvatarDefinition definition, SecondLifeMeshDefinition lod)
        {
            foreach (var mesh in definition.Meshes)
            {
                if (mesh.ReferenceFileName is null
                    && string.Equals(mesh.Type, lod.Type, StringComparison.Ordinal) == true
                    && string.Equals(mesh.FileName, lod.ReferenceFileName, StringComparison.OrdinalIgnoreCase) == true)
                {
                    return mesh;
                }
            }

            return null;
        }

        private static LodTopology GetLodTopology(SecondLifeMeshDefinition lodDefinition, SecondLifePolyMesh baseMesh)
        {
            return s_lodTopologies.GetOrAdd(
                lodDefinition.FileName,
                _ => new Lazy<LodTopology>(
                    () => BuildLodTopology(lodDefinition, baseMesh),
                    LazyThreadSafetyMode.ExecutionAndPublication)).Value;
        }

        private static LodTopology BuildLodTopology(SecondLifeMeshDefinition lodDefinition, SecondLifePolyMesh baseMesh)
        {
            var lodMesh = SecondLifePolyMesh.Load(lodDefinition.FileName, ViewerCharacterAssets.ReadAllBytes(lodDefinition.FileName), baseMesh);
            var remap = new int[baseMesh.VertexCount];
            Array.Fill(remap, -1);
            var used = new List<int>(baseMesh.VertexCount);
            var indices = new uint[lodMesh.Indices.Length];
            for (var index = 0; index < indices.Length; index++)
            {
                var vertex = (int)lodMesh.Indices[index];
                if ((uint)vertex >= (uint)remap.Length)
                {
                    // A malformed LOD that indexes past the reference mesh falls back to full detail.
                    return new LodTopology(baseMesh.Indices, null);
                }

                if (remap[vertex] < 0)
                {
                    remap[vertex] = used.Count;
                    used.Add(vertex);
                }

                indices[index] = (uint)remap[vertex];
            }

            return new LodTopology(indices, used.ToArray());
        }

        private readonly record struct LodTopology(uint[] Indices, int[]? UsedVertices);

        /// <summary>
        /// Records the palette entries one body part needs and each vertex's two palette influences, matching the blend
        /// <see cref="ApplySkinning"/> performs on the CPU (floor(weight) and the next entry, lerped by the fraction).
        /// </summary>
        private static void AddBindPoseSkin(
            SecondLifeAvatarDefinition definition,
            SecondLifePolyMesh mesh,
            string? parentJointName,
            PartAccumulator parts,
            int[]? usedVertices)
        {
            var emittedCount = usedVertices?.Length ?? mesh.VertexCount;
            var paletteStart = parts.Palette.Count;
            if (mesh.HasWeights == true && mesh.Weights.Length == mesh.VertexCount && mesh.JointNames.Count > 0)
            {
                var entries = BuildSkinPaletteRecipe(definition, mesh.JointNames);
                if (entries.Count > 0)
                {
                    parts.Palette.AddRange(entries);
                    for (var emitted = 0; emitted < emittedCount; emitted++)
                    {
                        var weight = mesh.Weights[usedVertices is null ? emitted : usedVertices[emitted]];
                        if (float.IsFinite(weight) == false)
                        {
                            weight = 0;
                        }

                        var paletteIndex = Math.Clamp((int)MathF.Floor(weight), 0, entries.Count - 1);
                        var fraction = Math.Clamp(weight - paletteIndex, 0, 1);
                        var nextIndex = Math.Min(paletteIndex + 1, entries.Count - 1);
                        parts.SkinJoints.Add(new Vector4(paletteStart + paletteIndex, paletteStart + nextIndex, 0, 0));
                        parts.SkinWeights.Add(new Vector4(1 - fraction, fraction, 0, 0));
                    }

                    return;
                }
            }

            var parentJointIndex = parentJointName is null ? -1 : definition.Skeleton.IndexOf(parentJointName);
            if (parentJointIndex >= 0)
            {
                var meshLocal = Matrix4x4.CreateScale(mesh.Scale)
                    * SecondLifeSkeleton.CreateRotation(mesh.RotationDegrees)
                    * Matrix4x4.CreateTranslation(mesh.Position);
                parts.Palette.Add(new WorldAvatarPaletteEntry(parentJointIndex, meshLocal));
            }
            else
            {
                parts.Palette.Add(new WorldAvatarPaletteEntry(-1, null));
            }

            for (var emitted = 0; emitted < emittedCount; emitted++)
            {
                parts.SkinJoints.Add(new Vector4(paletteStart, 0, 0, 0));
                parts.SkinWeights.Add(new Vector4(1, 0, 0, 0));
            }
        }

        /// <summary>Evaluates a bind-pose palette recipe for one skeleton pose (avatar-local Second Life space).</summary>
        public static Matrix4x4[] EvaluatePalette(IReadOnlyList<WorldAvatarPaletteEntry> recipe, SecondLifeSkeletonPose pose)
        {
            ArgumentNullException.ThrowIfNull(recipe);
            ArgumentNullException.ThrowIfNull(pose);

            var definition = s_defaultDefinition.Value;
            var palette = new Matrix4x4[recipe.Count];
            for (var index = 0; index < palette.Length; index++)
            {
                var entry = recipe[index];
                if (entry.BoneIndex < 0 || entry.BoneIndex >= pose.WorldMatrices.Length)
                {
                    palette[index] = entry.Local ?? Matrix4x4.Identity;
                }
                else if (entry.Local is { } local)
                {
                    palette[index] = local * pose.WorldMatrices[entry.BoneIndex];
                }
                else
                {
                    palette[index] = CreatePaletteEntry(definition, pose, entry.BoneIndex, isJoint: true).Matrix;
                }
            }

            return palette;
        }

        /// <summary>The pose-independent form of <see cref="BuildSkinPalette"/>: which bone each palette entry comes from.</summary>
        private static List<WorldAvatarPaletteEntry> BuildSkinPaletteRecipe(SecondLifeAvatarDefinition definition, IReadOnlyList<string> jointNames)
        {
            var requested = new HashSet<string>(jointNames, StringComparer.Ordinal);
            var entries = new List<(int BoneIndex, bool IsJoint)>();
            foreach (var bone in definition.Skeleton.Bones)
            {
                if (requested.Contains(bone.Name) == false)
                {
                    continue;
                }

                var ancestorIndex = definition.Skeleton.GetBaseSkeletonAncestor(bone.Index);
                var ancestorAlreadyPresent = entries.Count > 0 && entries[^1].IsJoint == true && entries[^1].BoneIndex == ancestorIndex;
                if (ancestorAlreadyPresent == false)
                {
                    entries.Add((ancestorIndex, false));
                }

                entries.Add((bone.Index, true));
            }

            return entries.Take(15).Select(entry => new WorldAvatarPaletteEntry(entry.BoneIndex, null)).ToList();
        }

        private sealed class PartAccumulator(bool bindPose, int lodBucket)
        {
            public bool BindPose { get; } = bindPose;

            public int LodBucket { get; } = lodBucket;

            public List<Vector3> Positions { get; } = [];

            public List<Vector3> Normals { get; } = [];

            public List<Vector2> TextureCoordinates { get; } = [];

            public List<int> MaterialSlots { get; } = [];

            public List<uint> Indexes { get; } = [];

            public List<Vector4> SkinJoints { get; } = [];

            public List<Vector4> SkinWeights { get; } = [];

            public List<WorldAvatarPaletteEntry> Palette { get; } = [];

            public WorldAvatarGeometry ToGeometry()
            {
                var geometry = new WorldAvatarGeometry(
                    Positions.ToArray(),
                    Normals.ToArray(),
                    TextureCoordinates.ToArray(),
                    Indexes.ToArray(),
                    MaterialSlots.ToArray());
                if (BindPose == false)
                {
                    return geometry;
                }

                return geometry with
                {
                    SkinJoints = SkinJoints.ToArray(),
                    SkinWeights = SkinWeights.ToArray(),
                    Palette = Palette.ToArray(),
                };
            }
        }

        private static void ApplyMorphs(
            SecondLifeAvatarDefinition definition,
            SecondLifePolyMesh mesh,
            SecondLifeMeshDefinition meshDefinition,
            IReadOnlyDictionary<int, float> weights,
            SecondLifeVisualParamSex sex,
            Vector3[] positions,
            Vector3[] normals,
            Vector3[] scaledNormals,
            Vector2[] textureCoordinates)
        {
            foreach (var morphParameter in meshDefinition.MorphParameters.OrderBy(parameter => parameter.Id))
            {
                var parameter = definition.GetParameter(morphParameter.Id);
                if (parameter is null || weights.TryGetValue(parameter.Id, out var weight) == false)
                {
                    continue;
                }

                var effectiveWeight = parameter.EffectiveWeight(weight, sex);
                if (effectiveWeight == 0)
                {
                    continue;
                }

                var morph = FindMorph(mesh, morphParameter.Name);
                if (morph is null)
                {
                    continue;
                }

                for (var index = 0; index < morph.VertexIndexes.Length; index++)
                {
                    var vertexIndex = morph.VertexIndexes[index];
                    if ((uint)vertexIndex >= (uint)positions.Length)
                    {
                        continue;
                    }

                    positions[vertexIndex] += morph.PositionDeltas[index] * effectiveWeight;
                    scaledNormals[vertexIndex] += morph.NormalDeltas[index] * (effectiveWeight * NormalSoftenFactor);
                    normals[vertexIndex] = NormalizeSafe(scaledNormals[vertexIndex]);
                    textureCoordinates[vertexIndex] += morph.TextureCoordinateDeltas[index] * effectiveWeight;
                }
            }
        }

        private static SecondLifeMorphTarget? FindMorph(SecondLifePolyMesh mesh, string name)
        {
            if (mesh.Morphs.TryGetValue(name, out var morph) == true)
            {
                return morph;
            }

            var drivenIndex = name.IndexOf("_Driven", StringComparison.Ordinal);
            if (drivenIndex > 0 && mesh.Morphs.TryGetValue(name[..drivenIndex], out morph) == true)
            {
                return morph;
            }

            foreach (var candidate in mesh.Morphs)
            {
                if (string.Equals(candidate.Key, name, StringComparison.OrdinalIgnoreCase) == true)
                {
                    return candidate.Value;
                }
            }

            return null;
        }

        private static void ApplySkinning(
            SecondLifeAvatarDefinition definition,
            SecondLifeSkeletonPose pose,
            SecondLifePolyMesh mesh,
            Vector3[] positions,
            Vector3[] normals,
            string? parentJointName)
        {
            if (mesh.HasWeights == true && mesh.Weights.Length == mesh.VertexCount && mesh.JointNames.Count > 0)
            {
                var palette = BuildSkinPalette(definition, pose, mesh.JointNames);
                if (palette.Length == 0)
                {
                    return;
                }

                for (var index = 0; index < positions.Length; index++)
                {
                    var weight = mesh.Weights[index];
                    if (float.IsFinite(weight) == false)
                    {
                        continue;
                    }

                    var paletteIndex = Math.Clamp((int)MathF.Floor(weight), 0, palette.Length - 1);
                    var fraction = Math.Clamp(weight - paletteIndex, 0, 1);
                    var nextIndex = Math.Min(paletteIndex + 1, palette.Length - 1);
                    var position = positions[index];
                    var normal = normals[index];
                    var firstPosition = Vector3.Transform(position, palette[paletteIndex]);
                    var firstNormal = Vector3.TransformNormal(normal, palette[paletteIndex]);
                    if (fraction > 0 && nextIndex != paletteIndex)
                    {
                        var nextPosition = Vector3.Transform(position, palette[nextIndex]);
                        var nextNormal = Vector3.TransformNormal(normal, palette[nextIndex]);
                        firstPosition = Vector3.Lerp(firstPosition, nextPosition, fraction);
                        firstNormal = Vector3.Lerp(firstNormal, nextNormal, fraction);
                    }

                    positions[index] = firstPosition;
                    normals[index] = NormalizeSafe(firstNormal);
                }

                return;
            }

            if (parentJointName is null)
            {
                return;
            }

            var parentJointIndex = definition.Skeleton.IndexOf(parentJointName);
            if (parentJointIndex < 0)
            {
                return;
            }

            var meshLocal = Matrix4x4.CreateScale(mesh.Scale)
                * SecondLifeSkeleton.CreateRotation(mesh.RotationDegrees)
                * Matrix4x4.CreateTranslation(mesh.Position);
            var combined = meshLocal * pose.WorldMatrices[parentJointIndex];
            if (Matrix4x4.Invert(combined, out var inverse) == false)
            {
                return;
            }

            var normalTransform = Matrix4x4.Transpose(inverse);
            for (var index = 0; index < positions.Length; index++)
            {
                positions[index] = Vector3.Transform(positions[index], combined);
                normals[index] = NormalizeSafe(Vector3.TransformNormal(normals[index], normalTransform));
            }
        }

        /// <summary>
        /// Recreates the viewer's joint render list and matrix palette. Every skin joint contributes its world matrix
        /// with a negative accumulated pivot; a new base-skeleton ancestor is inserted first and receives the parent
        /// pivot, which is what makes the bind pose line up with the raw vertex positions.
        /// </summary>
        private static Matrix4x4[] BuildSkinPalette(
            SecondLifeAvatarDefinition definition,
            SecondLifeSkeletonPose pose,
            IReadOnlyList<string> jointNames)
        {
            var requested = new HashSet<string>(jointNames, StringComparer.Ordinal);
            var entries = new List<SkinPaletteEntry>();
            foreach (var bone in definition.Skeleton.Bones)
            {
                if (requested.Contains(bone.Name) == false)
                {
                    continue;
                }

                var ancestorIndex = definition.Skeleton.GetBaseSkeletonAncestor(bone.Index);
                var ancestorAlreadyPresent = entries.Count > 0
                    && entries[^1].IsJoint == true
                    && entries[^1].JointIndex == ancestorIndex;
                if (ancestorAlreadyPresent == false)
                {
                    entries.Add(CreatePaletteEntry(definition, pose, ancestorIndex, isJoint: false));
                }

                entries.Add(CreatePaletteEntry(definition, pose, bone.Index, isJoint: true));
            }

            if (entries.Count == 0)
            {
                return [];
            }

            var palette = new Matrix4x4[Math.Min(entries.Count, 15)];
            for (var index = 0; index < palette.Length; index++)
            {
                palette[index] = entries[index].Matrix;
            }

            return palette;
        }

        private static SkinPaletteEntry CreatePaletteEntry(
            SecondLifeAvatarDefinition definition,
            SecondLifeSkeletonPose pose,
            int boneIndex,
            bool isJoint)
        {
            if (boneIndex < 0)
            {
                return new SkinPaletteEntry(Matrix4x4.Identity, isJoint, -1);
            }

            var pivot = -definition.Skeleton.TotalSkinOffset(boneIndex);
            var scaledPivot = new Vector3(
                pivot.X * pose.LocalScales[boneIndex].X,
                pivot.Y * pose.LocalScales[boneIndex].Y,
                pivot.Z * pose.LocalScales[boneIndex].Z);
            var rotatedPivot = Vector3.Transform(scaledPivot, pose.WorldRotations[boneIndex]);
            var matrix = pose.WorldMatrices[boneIndex];
            matrix.Translation = pose.WorldPositions[boneIndex] + rotatedPivot;
            return new SkinPaletteEntry(matrix, isJoint, boneIndex);
        }

        private static Vector3 NormalizeSafe(Vector3 value)
        {
            return value.LengthSquared() > 0.000001f ? Vector3.Normalize(value) : Vector3.UnitZ;
        }

        private readonly record struct SkinPaletteEntry(Matrix4x4 Matrix, bool IsJoint, int JointIndex);
    }
}
