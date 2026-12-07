using System.Globalization;
using System.Numerics;
using System.Xml;
using System.Xml.Linq;

namespace LibFopSLop.Avalonia.Character
{
    [Flags]
    public enum SecondLifeVisualParamSex
    {
        Female = 1,
        Male = 2,
        Both = 3,
    }

    /// <summary>One bone deformation contributed by a skeletal visual parameter.</summary>
    public sealed record SecondLifeSkeletalBoneDelta(string BoneName, Vector3 Scale, Vector3 Offset, bool HasOffset);

    /// <summary>The viewer's piecewise driver curve for one driven visual parameter.</summary>
    public sealed record SecondLifeDrivenParameterInfo(int DrivenId, float Min1, float Max1, float Max2, float Min2);

    /// <summary>
    /// Metadata for one entry in avatar_lad.xml. Morph and texture parameters share this shape; only skeleton and
    /// driver parameters carry deformations.
    /// </summary>
    public sealed class SecondLifeVisualParamDefinition
    {
        internal SecondLifeVisualParamDefinition(
            int id,
            string name,
            int group,
            float minWeight,
            float maxWeight,
            float defaultWeight,
            SecondLifeVisualParamSex sex,
            IReadOnlyList<SecondLifeSkeletalBoneDelta> boneDeltas,
            IReadOnlyList<SecondLifeDrivenParameterInfo> drivenParameters,
            bool isMorph,
            bool isClothingMorph)
        {
            Id = id;
            Name = name;
            Group = group;
            MinWeight = minWeight;
            MaxWeight = maxWeight;
            DefaultWeight = defaultWeight;
            Sex = sex;
            BoneDeltas = boneDeltas;
            DrivenParameters = drivenParameters;
            IsMorph = isMorph;
            IsClothingMorph = isClothingMorph;
        }

        public int Id { get; }

        public string Name { get; }

        public int Group { get; }

        public float MinWeight { get; }

        public float MaxWeight { get; }

        public float DefaultWeight { get; }

        public SecondLifeVisualParamSex Sex { get; }

        public IReadOnlyList<SecondLifeSkeletalBoneDelta> BoneDeltas { get; }

        public IReadOnlyList<SecondLifeDrivenParameterInfo> DrivenParameters { get; }

        public bool IsMorph { get; }

        public bool IsClothingMorph { get; }

        /// <summary>True for the two groups the viewer transmits one byte at a time in AvatarAppearance.</summary>
        public bool IsTransmitted => Group is 0 or 3;

        public bool IsDriver => DrivenParameters.Count > 0;

        public float EffectiveWeight(float weight, SecondLifeVisualParamSex avatarSex)
        {
            return (Sex & avatarSex) != 0 ? weight : DefaultWeight;
        }
    }

    /// <summary>One wearable attachment point from avatar_lad.xml: the joint and offset used to place worn objects.</summary>
    public sealed record SecondLifeAttachmentPointDefinition(
        byte Id,
        string Name,
        string Joint,
        string Location,
        Vector3 Position,
        Vector3 RotationDegrees,
        bool IsHud);

    /// <summary>One morph target declaration on a mesh in avatar_lad.xml.</summary>
    public sealed record SecondLifeMeshMorphParameter(int Id, string Name, bool IsShared);

    /// <summary>One `<mesh>` entry in avatar_lad.xml, including its LOD level and morph parameters.</summary>
    public sealed record SecondLifeMeshDefinition(
        string Type,
        int Lod,
        string FileName,
        string? ReferenceFileName,
        float MinPixelArea,
        IReadOnlyList<SecondLifeMeshMorphParameter> MorphParameters);

    /// <summary>
    /// Parsed avatar_lad.xml. Visual parameter order follows the viewer: unique ids in the transmitted groups,
    /// sorted ascending, one byte each in AvatarAppearance.
    /// </summary>
    public sealed class SecondLifeAvatarDefinition
    {
        public const string DefaultFileName = "avatar_lad.xml";

        private readonly Dictionary<int, SecondLifeVisualParamDefinition> _paramsById;
        private readonly Dictionary<byte, SecondLifeAttachmentPointDefinition> _attachmentPointsById;

        private SecondLifeAvatarDefinition(
            SecondLifeSkeleton skeleton,
            IReadOnlyList<SecondLifeMeshDefinition> meshes,
            IReadOnlyDictionary<int, SecondLifeVisualParamDefinition> paramsById,
            IReadOnlyList<SecondLifeVisualParamDefinition> transmittedParameters,
            IReadOnlyList<SecondLifeAttachmentPointDefinition> attachmentPoints)
        {
            Skeleton = skeleton;
            Meshes = meshes;
            _paramsById = new Dictionary<int, SecondLifeVisualParamDefinition>(paramsById);
            TransmittedParameters = transmittedParameters;
            AttachmentPoints = attachmentPoints;
            _attachmentPointsById = attachmentPoints.ToDictionary(point => point.Id);
        }

        public SecondLifeSkeleton Skeleton { get; }

        public IReadOnlyList<SecondLifeMeshDefinition> Meshes { get; }

        public IReadOnlyList<SecondLifeAttachmentPointDefinition> AttachmentPoints { get; }

        public IReadOnlyDictionary<int, SecondLifeVisualParamDefinition> ParametersById => _paramsById;

        /// <summary>The unique parameters in groups 0 and 3, sorted by id, in AvatarAppearance wire order.</summary>
        public IReadOnlyList<SecondLifeVisualParamDefinition> TransmittedParameters { get; }

        public static SecondLifeAvatarDefinition LoadDefault()
        {
            var skeleton = SecondLifeSkeleton.LoadDefault();
            return Load(skeleton, ViewerCharacterAssets.Open(DefaultFileName));
        }

        public static SecondLifeAvatarDefinition Load(SecondLifeSkeleton skeleton, Stream stream)
        {
            ArgumentNullException.ThrowIfNull(skeleton);
            ArgumentNullException.ThrowIfNull(stream);

            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                IgnoreWhitespace = true,
                IgnoreComments = true,
            };
            using var reader = XmlReader.Create(stream, settings);
            var document = XDocument.Load(reader);

            var root = document.Root;
            if (root is null || string.Equals(root.Name.LocalName, "linden_avatar", StringComparison.Ordinal) == false)
            {
                throw new InvalidDataException("The avatar definition has no linden_avatar root.");
            }

            var paramsById = new Dictionary<int, SecondLifeVisualParamDefinition>();
            foreach (var element in root.Descendants())
            {
                if (string.Equals(element.Name.LocalName, "param", StringComparison.Ordinal) == false)
                {
                    continue;
                }

                var parameter = ParseParameter(element);
                if (parameter is not null)
                {
                    paramsById.TryAdd(parameter.Id, parameter);
                }
            }

            var meshes = new List<SecondLifeMeshDefinition>();
            foreach (var element in root.Elements())
            {
                if (string.Equals(element.Name.LocalName, "mesh", StringComparison.Ordinal) == true)
                {
                    meshes.Add(ParseMesh(element));
                }
            }

            var attachmentPoints = new List<SecondLifeAttachmentPointDefinition>();
            foreach (var element in root.Descendants())
            {
                if (string.Equals(element.Name.LocalName, "attachment_point", StringComparison.Ordinal) == true)
                {
                    var point = ParseAttachmentPoint(element);
                    if (point is not null)
                    {
                        attachmentPoints.Add(point);
                    }
                }
            }

            var transmitted = paramsById.Values
                .Where(parameter => parameter.IsTransmitted == true)
                .OrderBy(parameter => parameter.Id)
                .ToArray();

            return new SecondLifeAvatarDefinition(
                skeleton,
                meshes.AsReadOnly(),
                paramsById,
                Array.AsReadOnly(transmitted),
                attachmentPoints.AsReadOnly());
        }

        public SecondLifeVisualParamDefinition? GetParameter(int id)
        {
            return _paramsById.TryGetValue(id, out var parameter) == true ? parameter : null;
        }

        public SecondLifeVisualParamDefinition? GetParameter(string name)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(name);
            foreach (var parameter in _paramsById.Values)
            {
                if (string.Equals(parameter.Name, name, StringComparison.OrdinalIgnoreCase) == true)
                {
                    return parameter;
                }
            }

            return null;
        }

        public SecondLifeMeshDefinition? GetBaseMesh(string type)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(type);
            foreach (var mesh in Meshes)
            {
                if (mesh.Lod == 0 && string.Equals(mesh.Type, type, StringComparison.Ordinal) == true)
                {
                    return mesh;
                }
            }

            return null;
        }

        public SecondLifeAttachmentPointDefinition? GetAttachmentPoint(byte id)
        {
            return _attachmentPointsById.TryGetValue(id, out var point) == true ? point : null;
        }

        private static SecondLifeAttachmentPointDefinition? ParseAttachmentPoint(XElement element)
        {
            var id = SecondLifeSkeleton.ParseIntAttribute(element, "id", -1);
            if (id <= 0 || id > byte.MaxValue)
            {
                return null;
            }

            var joint = SecondLifeSkeleton.ParseStringAttribute(element, "joint");
            if (string.IsNullOrEmpty(joint) == true)
            {
                return null;
            }

            return new SecondLifeAttachmentPointDefinition(
                (byte)id,
                SecondLifeSkeleton.ParseStringAttribute(element, "name"),
                joint,
                SecondLifeSkeleton.ParseStringAttribute(element, "location"),
                SecondLifeSkeleton.ParseVector3Attribute(element, "position"),
                SecondLifeSkeleton.ParseVector3Attribute(element, "rotation"),
                SecondLifeSkeleton.ParseBoolAttribute(element, "hud", false));
        }

        /// <summary>Dequantizes one AvatarAppearance VisualParam byte using that parameter's declared range.</summary>
        public static float DecodeTransmittedWeight(SecondLifeVisualParamDefinition parameter, byte value)
        {
            ArgumentNullException.ThrowIfNull(parameter);
            return parameter.MinWeight + value / (float)byte.MaxValue * (parameter.MaxWeight - parameter.MinWeight);
        }

        private static SecondLifeVisualParamDefinition? ParseParameter(XElement element)
        {
            var idAttribute = element.Attribute("id");
            if (idAttribute is null
                || int.TryParse(idAttribute.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id) == false
                || id < 0)
            {
                return null;
            }

            var name = SecondLifeSkeleton.ParseStringAttribute(element, "name");
            if (name.Length == 0)
            {
                return null;
            }

            var group = Math.Clamp(SecondLifeSkeleton.ParseIntAttribute(element, "group", 0), 0, 3);
            var minWeight = SecondLifeSkeleton.ParseFloatAttribute(element, "value_min", 0);
            var maxWeight = SecondLifeSkeleton.ParseFloatAttribute(element, "value_max", 1);
            if (maxWeight < minWeight)
            {
                (minWeight, maxWeight) = (maxWeight, minWeight);
            }

            var defaultWeight = Math.Clamp(
                SecondLifeSkeleton.ParseFloatAttribute(element, "value_default", 0),
                minWeight,
                maxWeight);
            var sex = SecondLifeSkeleton.ParseStringAttribute(element, "sex", "both").ToLowerInvariant() switch
            {
                "male" => SecondLifeVisualParamSex.Male,
                "female" => SecondLifeVisualParamSex.Female,
                _ => SecondLifeVisualParamSex.Both,
            };

            var boneDeltas = new List<SecondLifeSkeletalBoneDelta>();
            var skeletonElement = element.Element("param_skeleton");
            if (skeletonElement is not null)
            {
                foreach (var bone in skeletonElement.Elements())
                {
                    if (string.Equals(bone.Name.LocalName, "bone", StringComparison.Ordinal) == false)
                    {
                        continue;
                    }

                    var boneName = SecondLifeSkeleton.ParseStringAttribute(bone, "name");
                    if (boneName.Length == 0)
                    {
                        continue;
                    }

                    var offsetAttribute = bone.Attribute("offset");
                    boneDeltas.Add(new SecondLifeSkeletalBoneDelta(
                        boneName,
                        SecondLifeSkeleton.ParseVector3Attribute(bone, "scale"),
                        offsetAttribute is null ? Vector3.Zero : SecondLifeSkeleton.ParseVector3Attribute(bone, "offset"),
                        offsetAttribute is not null));
                }
            }

            var drivenParameters = new List<SecondLifeDrivenParameterInfo>();
            var driverElement = element.Element("param_driver");
            if (driverElement is not null)
            {
                foreach (var driven in driverElement.Elements())
                {
                    if (string.Equals(driven.Name.LocalName, "driven", StringComparison.Ordinal) == false)
                    {
                        continue;
                    }

                    var drivenId = SecondLifeSkeleton.ParseIntAttribute(driven, "id", -1);
                    if (drivenId < 0)
                    {
                        continue;
                    }

                    drivenParameters.Add(new SecondLifeDrivenParameterInfo(
                        drivenId,
                        SecondLifeSkeleton.ParseFloatAttribute(driven, "min1", minWeight),
                        SecondLifeSkeleton.ParseFloatAttribute(driven, "max1", maxWeight),
                        SecondLifeSkeleton.ParseFloatAttribute(driven, "max2", maxWeight),
                        SecondLifeSkeleton.ParseFloatAttribute(driven, "min2", maxWeight)));
                }
            }

            var morphElement = element.Element("param_morph");
            var isMorph = morphElement is not null;
            var isClothingMorph = SecondLifeSkeleton.ParseBoolAttribute(element, "clothing_morph", false);

            return new SecondLifeVisualParamDefinition(
                id,
                name,
                group,
                minWeight,
                maxWeight,
                defaultWeight,
                sex,
                boneDeltas.AsReadOnly(),
                drivenParameters.AsReadOnly(),
                isMorph,
                isClothingMorph);
        }

        private static SecondLifeMeshDefinition ParseMesh(XElement element)
        {
            var type = SecondLifeSkeleton.ParseStringAttribute(element, "type");
            var lod = SecondLifeSkeleton.ParseIntAttribute(element, "lod", 0);
            var fileName = SecondLifeSkeleton.ParseStringAttribute(element, "file_name");
            if (type.Length == 0 || fileName.Length == 0)
            {
                throw new InvalidDataException("An avatar mesh entry has no type or file name.");
            }

            var referenceAttribute = element.Attribute("reference");
            var referenceFileName = referenceAttribute is null || referenceAttribute.Value.Length == 0
                ? null
                : referenceAttribute.Value;

            var minPixelArea = SecondLifeSkeleton.ParseFloatAttribute(element, "min_pixel_area", float.NaN);
            if (float.IsNaN(minPixelArea) == true)
            {
                minPixelArea = SecondLifeSkeleton.ParseFloatAttribute(element, "min_pixel_width", 0.31622776f);
                minPixelArea *= minPixelArea;
            }

            var morphParameters = new List<SecondLifeMeshMorphParameter>();
            foreach (var child in element.Elements())
            {
                if (string.Equals(child.Name.LocalName, "param", StringComparison.Ordinal) == false)
                {
                    continue;
                }

                if (child.Element("param_morph") is null)
                {
                    continue;
                }

                var id = SecondLifeSkeleton.ParseIntAttribute(child, "id", -1);
                var name = SecondLifeSkeleton.ParseStringAttribute(child, "name");
                if (id < 0 || name.Length == 0)
                {
                    continue;
                }

                morphParameters.Add(new SecondLifeMeshMorphParameter(
                    id,
                    name,
                    SecondLifeSkeleton.ParseBoolAttribute(child, "shared", false)));
            }

            return new SecondLifeMeshDefinition(
                type,
                lod,
                fileName,
                referenceFileName,
                minPixelArea,
                morphParameters.AsReadOnly());
        }
    }
}
