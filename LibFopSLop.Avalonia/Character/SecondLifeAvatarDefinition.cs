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
    /// The appearance-editor attributes of an avatar_lad param (LLVisualParamInfo::parseXml): the owning wearable type
    /// name, the edit group the panel lists it under (llpaneleditwearable.cpp:268-314 subpart groups), its order there,
    /// the slider label with its end labels, and the hint thumbnail camera (LLViewerVisualParamInfo::parseXml,
    /// llviewervisualparam.cpp:88-96): distance (default 0.5 m), angle in degrees with the official +180 already added,
    /// and elevation, all around the subpart's target joint.
    /// </summary>
    public sealed record SecondLifeVisualParamEditorInfo(
        string Wearable,
        string EditGroup,
        float EditGroupOrder,
        string Label,
        string LabelMin,
        string LabelMax,
        float CameraDistance,
        float CameraAngle = 180f,
        float CameraElevation = 0f);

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
            bool isClothingMorph,
            SecondLifeVisualParamEditorInfo? editor = null)
        {
            Editor = editor;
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

        /// <summary>Editor metadata, null for params without a wearable (internal and driven-only entries).</summary>
        public SecondLifeVisualParamEditorInfo? Editor { get; }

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

    /// <summary>Texture indices shared by the avatar texture entry and wearable asset texture maps.</summary>
    public static class SecondLifeAvatarTextureIndices
    {
        public const int HeadBodyPaint = 0;
        public const int UpperShirt = 1;
        public const int LowerPants = 2;
        public const int EyesIris = 3;
        public const int Hair = 4;
        public const int UpperBodyPaint = 5;
        public const int LowerBodyPaint = 6;
        public const int LowerShoes = 7;
        public const int HeadBaked = 8;
        public const int UpperBaked = 9;
        public const int LowerBaked = 10;
        public const int EyesBaked = 11;
        public const int LowerSocks = 12;
        public const int UpperJacket = 13;
        public const int LowerJacket = 14;
        public const int UpperGloves = 15;
        public const int UpperUndershirt = 16;
        public const int LowerUnderpants = 17;
        public const int Skirt = 18;
        public const int SkirtBaked = 19;
        public const int HairBaked = 20;
        public const int LowerAlpha = 21;
        public const int UpperAlpha = 22;
        public const int HeadAlpha = 23;
        public const int EyesAlpha = 24;
        public const int HairAlpha = 25;
        public const int HeadTattoo = 26;
        public const int UpperTattoo = 27;
        public const int LowerTattoo = 28;
        public const int HeadUniversalTattoo = 29;
        public const int UpperUniversalTattoo = 30;
        public const int LowerUniversalTattoo = 31;
        public const int SkirtTattoo = 32;
        public const int HairTattoo = 33;
        public const int EyesTattoo = 34;

        private static readonly Dictionary<string, int> s_byName = new(StringComparer.Ordinal)
        {
            ["head_bodypaint"] = HeadBodyPaint,
            ["upper_shirt"] = UpperShirt,
            ["lower_pants"] = LowerPants,
            ["eyes_iris"] = EyesIris,
            ["hair_grain"] = Hair,
            ["upper_bodypaint"] = UpperBodyPaint,
            ["lower_bodypaint"] = LowerBodyPaint,
            ["lower_shoes"] = LowerShoes,
            ["head-baked"] = HeadBaked,
            ["upper-baked"] = UpperBaked,
            ["lower-baked"] = LowerBaked,
            ["eyes-baked"] = EyesBaked,
            ["lower_socks"] = LowerSocks,
            ["upper_jacket"] = UpperJacket,
            ["lower_jacket"] = LowerJacket,
            ["upper_gloves"] = UpperGloves,
            ["upper_undershirt"] = UpperUndershirt,
            ["lower_underpants"] = LowerUnderpants,
            ["skirt"] = Skirt,
            ["skirt-baked"] = SkirtBaked,
            ["hair-baked"] = HairBaked,
            ["lower_alpha"] = LowerAlpha,
            ["upper_alpha"] = UpperAlpha,
            ["head_alpha"] = HeadAlpha,
            ["eyes_alpha"] = EyesAlpha,
            ["hair_alpha"] = HairAlpha,
            ["head_tattoo"] = HeadTattoo,
            ["upper_tattoo"] = UpperTattoo,
            ["lower_tattoo"] = LowerTattoo,
            ["head_universal_tattoo"] = HeadUniversalTattoo,
            ["upper_universal_tattoo"] = UpperUniversalTattoo,
            ["lower_universal_tattoo"] = LowerUniversalTattoo,
            ["skirt_tattoo"] = SkirtTattoo,
            ["hair_tattoo"] = HairTattoo,
            ["eyes_tattoo"] = EyesTattoo,
        };

        public static int FromName(string name)
        {
            return s_byName.TryGetValue(name, out var index) ? index : -1;
        }
    }

    public enum SecondLifeLayerColorOperation
    {
        Add,
        Multiply,
        Blend,
    }

    public sealed record SecondLifeLayerParamColorDefinition(
        int Id,
        SecondLifeLayerColorOperation Operation,
        IReadOnlyList<Vector4> Colors,
        float MinWeight,
        float MaxWeight,
        float DefaultWeight,
        SecondLifeVisualParamSex Sex);

    public sealed record SecondLifeLayerParamAlphaDefinition(
        int Id,
        string StaticImageFileName,
        float Domain,
        bool MultiplyBlend,
        bool SkipIfZero,
        float MinWeight,
        float MaxWeight,
        float DefaultWeight,
        SecondLifeVisualParamSex Sex);

    public sealed record SecondLifeLayerDefinition(
        string Name,
        int LocalTextureIndex,
        string LocalTextureName,
        string GlobalColor,
        Vector4 FixedColor,
        bool WriteAllChannels,
        bool IsVisibilityMask,
        bool IsBump,
        bool UseLocalTextureAlphaOnly,
        string StaticImageFileName,
        bool StaticImageIsMask,
        IReadOnlyList<SecondLifeLayerParamColorDefinition> ColorParams,
        IReadOnlyList<SecondLifeLayerParamAlphaDefinition> AlphaParams);

    public sealed record SecondLifeLayerSetDefinition(
        string BodyRegion,
        int Width,
        int Height,
        bool ClearAlpha,
        string StaticAlphaFileName,
        IReadOnlyList<SecondLifeLayerDefinition> Layers);

    public sealed record SecondLifeGlobalColorDefinition(
        string Name,
        IReadOnlyList<SecondLifeLayerParamColorDefinition> ColorParams);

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
        private readonly SecondLifeVisualParamDefinition[] _orderedDrivers;
        private readonly SecondLifeVisualParamDefinition[] _orderedBoneDeltaParameters;

        internal Dictionary<int, SecondLifeVisualParamDefinition> ParametersByIdInternal => _paramsById;

        internal SecondLifeVisualParamDefinition[] OrderedDriversInternal => _orderedDrivers;

        internal SecondLifeVisualParamDefinition[] OrderedBoneDeltaParametersInternal => _orderedBoneDeltaParameters;

        private SecondLifeAvatarDefinition(
            SecondLifeSkeleton skeleton,
            IReadOnlyList<SecondLifeMeshDefinition> meshes,
            IReadOnlyDictionary<int, SecondLifeVisualParamDefinition> paramsById,
            IReadOnlyList<SecondLifeVisualParamDefinition> transmittedParameters,
            IReadOnlyList<SecondLifeAttachmentPointDefinition> attachmentPoints,
            IReadOnlyDictionary<string, SecondLifeLayerSetDefinition> layerSets,
            IReadOnlyDictionary<string, SecondLifeGlobalColorDefinition> globalColors)
        {
            Skeleton = skeleton;
            Meshes = meshes;
            _paramsById = new Dictionary<int, SecondLifeVisualParamDefinition>(paramsById);
            // Pose evaluation runs per avatar per animation tick; sort once here instead of allocating
            // LINQ ordering enumerators on every driver/bone-delta pass.
            _orderedDrivers = _paramsById.Values.Where(parameter => parameter.IsDriver == true).OrderBy(parameter => parameter.Id).ToArray();
            _orderedBoneDeltaParameters = _paramsById.Values.Where(parameter => parameter.BoneDeltas.Count > 0).OrderBy(parameter => parameter.Id).ToArray();
            OrderedDrivers = _orderedDrivers;
            OrderedBoneDeltaParameters = _orderedBoneDeltaParameters;
            TransmittedParameters = transmittedParameters;
            AttachmentPoints = attachmentPoints;
            _attachmentPointsById = attachmentPoints.ToDictionary(point => point.Id);
            LayerSets = layerSets;
            GlobalColors = globalColors;
        }

        public SecondLifeSkeleton Skeleton { get; }

        public IReadOnlyList<SecondLifeMeshDefinition> Meshes { get; }

        public IReadOnlyList<SecondLifeAttachmentPointDefinition> AttachmentPoints { get; }

        /// <summary>Texture layer sets keyed by body region: head, upper_body, lower_body, eyes, hair, skirt.</summary>
        public IReadOnlyDictionary<string, SecondLifeLayerSetDefinition> LayerSets { get; }

        public IReadOnlyDictionary<string, SecondLifeGlobalColorDefinition> GlobalColors { get; }

        public IReadOnlyDictionary<int, SecondLifeVisualParamDefinition> ParametersById => _paramsById;

        private HashSet<int>? _skeletonParameters;
        private HashSet<int>? _morphParameters;

        /// <summary>
        /// True when the param moves or scales skeleton joints, through its own bone deltas or a driven param's. Such a
        /// param shows on any body, mesh bodies included, through the skin palette alone.
        /// </summary>
        public bool AffectsSkeleton(int id)
        {
            return Classified(ref _skeletonParameters, static parameter => parameter.BoneDeltas.Count > 0).Contains(id);
        }

        /// <summary>True when the param morphs the classic body mesh, itself or through a driven param.</summary>
        public bool AffectsMorph(int id)
        {
            return Classified(ref _morphParameters, static parameter => parameter.IsMorph).Contains(id);
        }

        private HashSet<int> Classified(ref HashSet<int>? cache, Func<SecondLifeVisualParamDefinition, bool> direct)
        {
            var set = Volatile.Read(ref cache);
            if (set is null)
            {
                set = [];
                foreach (var parameter in _paramsById.Values)
                {
                    if (Reaches(parameter, direct, 0))
                    {
                        set.Add(parameter.Id);
                    }
                }

                Volatile.Write(ref cache, set);
            }

            return set;
        }

        private bool Reaches(SecondLifeVisualParamDefinition parameter, Func<SecondLifeVisualParamDefinition, bool> direct, int depth)
        {
            if (direct(parameter))
            {
                return true;
            }

            if (depth > 4)
            {
                return false;
            }

            foreach (var driven in parameter.DrivenParameters)
            {
                if (_paramsById.TryGetValue(driven.DrivenId, out var target) && Reaches(target, direct, depth + 1))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>The unique parameters in groups 0 and 3, sorted by id, in AvatarAppearance wire order.</summary>
        public IReadOnlyList<SecondLifeVisualParamDefinition> TransmittedParameters { get; }

        /// <summary>Driver parameters in ascending id order (LLDriverParam application order).</summary>
        public IReadOnlyList<SecondLifeVisualParamDefinition> OrderedDrivers { get; }

        /// <summary>Parameters with skeletal bone deltas in ascending id order.</summary>
        public IReadOnlyList<SecondLifeVisualParamDefinition> OrderedBoneDeltaParameters { get; }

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

            var globalColors = new Dictionary<string, SecondLifeGlobalColorDefinition>(StringComparer.Ordinal);
            foreach (var element in root.Elements("global_color"))
            {
                var color = ParseGlobalColor(element);
                if (color is not null)
                {
                    globalColors[color.Name] = color;
                }
            }

            var layerSets = new Dictionary<string, SecondLifeLayerSetDefinition>(StringComparer.Ordinal);
            foreach (var element in root.Elements("layer_set"))
            {
                var layerSet = ParseLayerSet(element);
                if (layerSet is not null)
                {
                    layerSets[layerSet.BodyRegion] = layerSet;
                }
            }

            return new SecondLifeAvatarDefinition(
                skeleton,
                meshes.AsReadOnly(),
                paramsById,
                Array.AsReadOnly(transmitted),
                attachmentPoints.AsReadOnly(),
                layerSets,
                globalColors);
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

        private static SecondLifeGlobalColorDefinition? ParseGlobalColor(XElement element)
        {
            var name = SecondLifeSkeleton.ParseStringAttribute(element, "name");
            if (name.Length == 0)
            {
                return null;
            }

            var colors = new List<SecondLifeLayerParamColorDefinition>();
            foreach (var parameter in element.Elements("param"))
            {
                var color = ParseLayerParamColor(parameter);
                if (color is not null)
                {
                    colors.Add(color);
                }
            }

            return new SecondLifeGlobalColorDefinition(name, colors.AsReadOnly());
        }

        private static SecondLifeLayerSetDefinition? ParseLayerSet(XElement element)
        {
            var bodyRegion = SecondLifeSkeleton.ParseStringAttribute(element, "body_region");
            if (bodyRegion.Length == 0)
            {
                return null;
            }

            var layers = new List<SecondLifeLayerDefinition>();
            foreach (var layerElement in element.Elements("layer"))
            {
                var layer = ParseLayer(layerElement);
                if (layer is not null)
                {
                    layers.Add(layer);
                }
            }

            return new SecondLifeLayerSetDefinition(
                bodyRegion,
                Math.Max(1, SecondLifeSkeleton.ParseIntAttribute(element, "width", 512)),
                Math.Max(1, SecondLifeSkeleton.ParseIntAttribute(element, "height", 512)),
                SecondLifeSkeleton.ParseBoolAttribute(element, "clear_alpha", false),
                SecondLifeSkeleton.ParseStringAttribute(element, "alpha_tga_file"),
                layers.AsReadOnly());
        }

        private static SecondLifeLayerDefinition? ParseLayer(XElement element)
        {
            var name = SecondLifeSkeleton.ParseStringAttribute(element, "name");
            if (name.Length == 0)
            {
                return null;
            }

            var texture = element.Elements("texture").FirstOrDefault();
            var localTextureName = texture is null
                ? string.Empty
                : SecondLifeSkeleton.ParseStringAttribute(texture, "local_texture");
            var staticImage = texture is null
                ? string.Empty
                : SecondLifeSkeleton.ParseStringAttribute(texture, "tga_file");
            var colorParams = new List<SecondLifeLayerParamColorDefinition>();
            var alphaParams = new List<SecondLifeLayerParamAlphaDefinition>();
            foreach (var parameter in element.Elements("param"))
            {
                var color = ParseLayerParamColor(parameter);
                if (color is not null)
                {
                    colorParams.Add(color);
                }

                var alpha = ParseLayerParamAlpha(parameter);
                if (alpha is not null)
                {
                    alphaParams.Add(alpha);
                }
            }

            return new SecondLifeLayerDefinition(
                name,
                SecondLifeAvatarTextureIndices.FromName(localTextureName),
                localTextureName,
                SecondLifeSkeleton.ParseStringAttribute(element, "global_color"),
                ParseColor(SecondLifeSkeleton.ParseStringAttribute(element, "fixed_color")),
                SecondLifeSkeleton.ParseBoolAttribute(element, "write_all_channels", false),
                SecondLifeSkeleton.ParseBoolAttribute(element, "visibility_mask", false),
                string.Equals(
                    SecondLifeSkeleton.ParseStringAttribute(element, "render_pass"),
                    "bump",
                    StringComparison.Ordinal),
                texture is not null && SecondLifeSkeleton.ParseBoolAttribute(texture, "local_texture_alpha_only", false),
                staticImage,
                texture is not null && SecondLifeSkeleton.ParseBoolAttribute(texture, "file_is_mask", false),
                colorParams.AsReadOnly(),
                alphaParams.AsReadOnly());
        }

        private static SecondLifeLayerParamColorDefinition? ParseLayerParamColor(XElement parameter)
        {
            var colorElement = parameter.Element("param_color");
            if (colorElement is null)
            {
                return null;
            }

            var (id, minWeight, maxWeight, defaultWeight, sex) = ParseParamHeader(parameter);
            if (id < 0)
            {
                return null;
            }

            var operation = SecondLifeSkeleton.ParseStringAttribute(colorElement, "operation", "add") switch
            {
                "multiply" => SecondLifeLayerColorOperation.Multiply,
                "blend" => SecondLifeLayerColorOperation.Blend,
                _ => SecondLifeLayerColorOperation.Add,
            };
            var colors = colorElement.Elements("value")
                .Select(value => ParseColor(SecondLifeSkeleton.ParseStringAttribute(value, "color")))
                .ToArray();
            if (colors.Length == 0)
            {
                return null;
            }

            return new SecondLifeLayerParamColorDefinition(
                id,
                operation,
                colors,
                minWeight,
                maxWeight,
                defaultWeight,
                sex);
        }

        private static SecondLifeLayerParamAlphaDefinition? ParseLayerParamAlpha(XElement parameter)
        {
            var alphaElement = parameter.Element("param_alpha");
            if (alphaElement is null)
            {
                return null;
            }

            var (id, minWeight, maxWeight, defaultWeight, sex) = ParseParamHeader(parameter);
            if (id < 0)
            {
                return null;
            }

            return new SecondLifeLayerParamAlphaDefinition(
                id,
                SecondLifeSkeleton.ParseStringAttribute(alphaElement, "tga_file"),
                SecondLifeSkeleton.ParseFloatAttribute(alphaElement, "domain", 0),
                SecondLifeSkeleton.ParseBoolAttribute(alphaElement, "multiply_blend", false),
                SecondLifeSkeleton.ParseBoolAttribute(alphaElement, "skip_if_zero", false),
                minWeight,
                maxWeight,
                defaultWeight,
                sex);
        }

        private static (int Id, float MinWeight, float MaxWeight, float DefaultWeight, SecondLifeVisualParamSex Sex) ParseParamHeader(XElement parameter)
        {
            var id = SecondLifeSkeleton.ParseIntAttribute(parameter, "id", -1);
            var minWeight = SecondLifeSkeleton.ParseFloatAttribute(parameter, "value_min", 0);
            var maxWeight = SecondLifeSkeleton.ParseFloatAttribute(parameter, "value_max", 1);
            if (maxWeight < minWeight)
            {
                (minWeight, maxWeight) = (maxWeight, minWeight);
            }

            var defaultWeight = Math.Clamp(SecondLifeSkeleton.ParseFloatAttribute(parameter, "value_default", 0), minWeight, maxWeight);
            var sex = SecondLifeSkeleton.ParseStringAttribute(parameter, "sex", "both").ToLowerInvariant() switch
            {
                "male" => SecondLifeVisualParamSex.Male,
                "female" => SecondLifeVisualParamSex.Female,
                _ => SecondLifeVisualParamSex.Both,
            };
            return (id, minWeight, maxWeight, defaultWeight, sex);
        }

        private static Vector4 ParseColor(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                // No fixed_color attribute means the layer has no fixed colour; alpha-only layers
                // must not fall back to an opaque white fill.
                return Vector4.Zero;
            }

            var parts = value.Split(',', StringSplitOptions.TrimEntries);
            var components = new float[4];
            for (var index = 0; index < components.Length; index++)
            {
                components[index] = index < parts.Length
                    && float.TryParse(parts[index], NumberStyles.Float, CultureInfo.InvariantCulture, out var component)
                    ? Math.Clamp(component / 255f, 0, 1)
                    : 1f;
            }

            return new Vector4(components[0], components[1], components[2], components[3]);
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
            var wearable = SecondLifeSkeleton.ParseStringAttribute(element, "wearable");
            var editor = wearable.Length == 0
                ? null
                : new SecondLifeVisualParamEditorInfo(
                    wearable,
                    SecondLifeSkeleton.ParseStringAttribute(element, "edit_group"),
                    SecondLifeSkeleton.ParseFloatAttribute(element, "edit_group_order", 0),
                    SecondLifeSkeleton.ParseStringAttribute(element, "label", name),
                    SecondLifeSkeleton.ParseStringAttribute(element, "label_min"),
                    SecondLifeSkeleton.ParseStringAttribute(element, "label_max"),
                    SecondLifeSkeleton.ParseFloatAttribute(element, "camera_distance", 0.5f),
                    SecondLifeSkeleton.ParseFloatAttribute(element, "camera_angle", 0f) + 180f,
                    SecondLifeSkeleton.ParseFloatAttribute(element, "camera_elevation", 0f));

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
                isClothingMorph,
                editor);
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
