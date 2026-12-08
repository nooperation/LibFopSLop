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

        public static bool IsRenderable(Guid textureId)
        {
            return textureId != Guid.Empty && textureId != Invisible && textureId != DefaultAvatar;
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
        private static readonly Lazy<SecondLifeAvatarDefinition> s_defaultDefinition = new(SecondLifeAvatarDefinition.LoadDefault);

        public static SecondLifeSkeleton Skeleton => s_defaultDefinition.Value.Skeleton;

        public static SecondLifeAvatarDefinition Definition => s_defaultDefinition.Value;

        /// <summary>
        /// Builds the same distorted skeleton pose used for a skinned body, without building geometry. Worn
        /// attachments use it to follow their attachment-point joint during animations.
        /// </summary>
        public static SecondLifeSkeletonPose BuildPoseDefault(
            ReadOnlySpan<byte> visualParameters,
            SecondLifeAnimationSample? animationSample,
            IReadOnlyDictionary<int, float>? weightOverrides = null,
            IReadOnlyDictionary<int, float>? baseWeightOverrides = null,
            SecondLifeJointOverrides? jointOverrides = null)
        {
            var definition = s_defaultDefinition.Value;
            var weights = DecodeVisualParameterWeights(definition, visualParameters, baseWeightOverrides);
            var sex = ResolveSex(definition, weights);
            ApplyDrivers(definition, weights);
            ApplyWeightOverrides(definition, weights, weightOverrides);
            var (positionOffsets, scaleOffsets) = BuildSkeletonOffsets(definition, weights, sex);
            return definition.Skeleton.CreatePose(positionOffsets, scaleOffsets, animationSample, jointOverrides: jointOverrides);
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
            var weights = DecodeVisualParameterWeights(definition, visualParameters, baseWeightOverrides);
            ApplyDrivers(definition, weights);
            return weights;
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

            var positions = new List<Vector3>();
            var normals = new List<Vector3>();
            var textureCoordinates = new List<Vector2>();
            var materialSlots = new List<int>();
            var indexes = new List<uint>();

            if (options.IncludeHead == true)
            {
                AddPart(definition, pose, weights, sex, "headMesh", HeadMaterialFace, parentJointName: null, positions, normals, textureCoordinates, materialSlots, indexes);
            }
            if (options.IncludeUpperBody == true)
            {
                AddPart(definition, pose, weights, sex, "upperBodyMesh", UpperBodyMaterialFace, parentJointName: null, positions, normals, textureCoordinates, materialSlots, indexes);
            }
            if (options.IncludeLowerBody == true)
            {
                AddPart(definition, pose, weights, sex, "lowerBodyMesh", LowerBodyMaterialFace, parentJointName: null, positions, normals, textureCoordinates, materialSlots, indexes);
            }
            if (options.IncludeSkirt == true)
            {
                AddPart(definition, pose, weights, sex, "skirtMesh", SkirtMaterialFace, parentJointName: null, positions, normals, textureCoordinates, materialSlots, indexes);
            }
            if (options.IncludeHair == true)
            {
                AddPart(definition, pose, weights, sex, "hairMesh", HairMaterialFace, parentJointName: null, positions, normals, textureCoordinates, materialSlots, indexes);
            }
            if (options.IncludeEyes == true)
            {
                AddPart(definition, pose, weights, sex, "eyeBallLeftMesh", EyesMaterialFace, "mEyeLeft", positions, normals, textureCoordinates, materialSlots, indexes);
                AddPart(definition, pose, weights, sex, "eyeBallRightMesh", EyesMaterialFace, "mEyeRight", positions, normals, textureCoordinates, materialSlots, indexes);
            }
            if (options.IncludeEyelashes == true)
            {
                AddPart(definition, pose, weights, sex, "eyelashMesh", HeadMaterialFace, parentJointName: null, positions, normals, textureCoordinates, materialSlots, indexes);
            }

            return new WorldAvatarGeometry(
                positions.ToArray(),
                normals.ToArray(),
                textureCoordinates.ToArray(),
                indexes.ToArray(),
                materialSlots.ToArray());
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
            foreach (var parameter in definition.ParametersById.Values)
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
            return weights;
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
            foreach (var driver in definition.ParametersById.Values.Where(parameter => parameter.IsDriver == true).OrderBy(parameter => parameter.Id))
            {
                if (weights.TryGetValue(driver.Id, out var driverWeight) == false)
                {
                    continue;
                }

                driverWeight = Math.Clamp(driverWeight, driver.MinWeight, driver.MaxWeight);
                foreach (var drivenInfo in driver.DrivenParameters)
                {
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

        private static (Vector3[] PositionOffsets, Vector3[] ScaleOffsets) BuildSkeletonOffsets(
            SecondLifeAvatarDefinition definition,
            IReadOnlyDictionary<int, float> weights,
            SecondLifeVisualParamSex sex)
        {
            var positionOffsets = new Vector3[definition.Skeleton.Bones.Count];
            var scaleOffsets = new Vector3[definition.Skeleton.Bones.Count];
            foreach (var parameter in definition.ParametersById.Values
                .Where(parameter => parameter.BoneDeltas.Count > 0)
                .OrderBy(parameter => parameter.Id))
            {
                if (weights.TryGetValue(parameter.Id, out var weight) == false)
                {
                    continue;
                }

                var effectiveWeight = parameter.EffectiveWeight(weight, sex);
                if (effectiveWeight == 0)
                {
                    continue;
                }

                foreach (var delta in parameter.BoneDeltas)
                {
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
            string meshType,
            int materialFace,
            string? parentJointName,
            List<Vector3> positions,
            List<Vector3> normals,
            List<Vector2> textureCoordinates,
            List<int> materialSlots,
            List<uint> indexes)
        {
            var meshDefinition = definition.GetBaseMesh(meshType);
            if (meshDefinition is null)
            {
                return;
            }

            var mesh = LoadMesh(meshDefinition.FileName);
            if (mesh.VertexCount == 0 || mesh.Indices.Length == 0)
            {
                return;
            }

            var partPositions = (Vector3[])mesh.BasePositions.Clone();
            var partNormals = (Vector3[])mesh.BaseNormals.Clone();
            var scaledNormals = (Vector3[])mesh.BaseNormals.Clone();
            var partTextureCoordinates = (Vector2[])mesh.TextureCoordinates.Clone();

            ApplyMorphs(definition, mesh, meshDefinition, weights, sex, partPositions, partNormals, scaledNormals, partTextureCoordinates);
            ApplySkinning(definition, pose, mesh, partPositions, partNormals, parentJointName);

            var firstVertex = checked((uint)positions.Count);
            for (var index = 0; index < partPositions.Length; index++)
            {
                var normal = partNormals[index];
                if (normal.LengthSquared() < 0.000001f)
                {
                    normal = Vector3.UnitZ;
                }

                positions.Add(partPositions[index]);
                normals.Add(Vector3.Normalize(normal));
                textureCoordinates.Add(partTextureCoordinates[index]);
                materialSlots.Add(materialFace);
            }

            foreach (var index in mesh.Indices)
            {
                indexes.Add(firstVertex + index);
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
