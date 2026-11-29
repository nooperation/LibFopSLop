namespace LibFopSLop.Protocol.Http
{
    /// <summary>Typed, read-only subset of the region SimulatorFeatures capability document. Missing values use the viewer defaults.</summary>
    public sealed record SimulatorFeatures
    {
        public bool MeshUploadEnabled { get; init; }
        public bool BakesOnMeshEnabled { get; init; }
        public bool DynamicPathfindingEnabled { get; init; }
        public bool AvatarHoverHeightEnabled { get; init; }
        public bool GroupChatPostLinksEnabled { get; init; }
        public bool GameControlEnabled { get; init; }
        public bool PbrTerrainEnabled { get; init; }
        public bool PbrTerrainTransformsEnabled { get; init; }
        public bool PbrMaterialSwatchEnabled { get; init; }
        public bool GltfEnabled { get; init; }
        public int MaxTextureResolution { get; init; } = 1024;
        public float RenderMaterialsRequestsPerSecond { get; init; } = 1;
        public int MaxMaterialsPerTransaction { get; init; } = 50;
        public string? HostName { get; init; }
        public string? VoiceServerType { get; init; }

        /// <summary>LSLSyntaxId: the syntax file UUID scripts fetch for highlighting.</summary>
        public Guid? LslSyntaxId { get; init; }

        /// <summary>LuaScriptsEnabled: whether the region accepts Lua scripts.</summary>
        public bool LuaScriptsEnabled { get; init; }

        /// <summary>AnimatedObjects.AnimatedObjectMaxTris: the viewer animated-object triangle limit.</summary>
        public int? AnimatedObjectMaxTris { get; init; }
        public IReadOnlyList<string> PhysicsShapeTypes { get; init; } = Array.Empty<string>();
        public bool PhysicsShapeTypesReported { get; init; }

        public bool SupportsPhysicsShapeType(string name)
        {
            return PhysicsShapeTypes.Contains(name, StringComparer.OrdinalIgnoreCase);
        }

        public override string ToString()
        {
            return nameof(SimulatorFeatures);
        }

        internal static SimulatorFeatures Read(LlsdXml.Value value)
        {
            if (value is not LlsdXml.Map map)
            {
                throw new GridException(GridErrorCode.InvalidCapabilityResponse);
            }

            var (shapeTypes, shapesReported) = ReadShapeTypes(map, "PhysicsShapeTypes");
            var animatedObjects = map.Entries.GetValueOrDefault("AnimatedObjects") as LlsdXml.Map;
            var textureResolution = ReadInt(map, "MaxTextureResolution") ?? 1024;
            var materialsRate = ReadReal(map, "RenderMaterialsCapability") ?? 1;
            var materialsPerTransaction = ReadInt(map, "MaxMaterialsPerTransaction") ?? 50;
            return new SimulatorFeatures
            {
                MeshUploadEnabled = ReadBool(map, "MeshUploadEnabled"),
                BakesOnMeshEnabled = ReadBool(map, "BakesOnMeshEnabled"),
                DynamicPathfindingEnabled = ReadBool(map, "DynamicPathfindingEnabled"),
                AvatarHoverHeightEnabled = ReadBool(map, "AvatarHoverHeightEnabled"),
                GroupChatPostLinksEnabled = ReadBool(map, "GroupChatPostLinksEnabled"),
                GameControlEnabled = ReadBool(map, "GameControlEnabled"),
                PbrTerrainEnabled = ReadBool(map, "PBRTerrainEnabled"),
                PbrTerrainTransformsEnabled = ReadBool(map, "PBRTerrainTransformsEnabled"),
                PbrMaterialSwatchEnabled = ReadBool(map, "PBRMaterialSwatchEnabled"),
                GltfEnabled = ReadBool(map, "GLTFEnabled"),
                MaxTextureResolution = textureResolution > 0 ? textureResolution : 1024,
                RenderMaterialsRequestsPerSecond = materialsRate > 0 ? materialsRate : 1,
                MaxMaterialsPerTransaction = materialsPerTransaction > 0 ? materialsPerTransaction : 50,
                HostName = ReadText(map, "HostName"),
                VoiceServerType = ReadText(map, "VoiceServerType"),
                LslSyntaxId = map.Entries.GetValueOrDefault("LSLSyntaxId") is LlsdXml.Scalar<Guid> syntax ? syntax.Data : null,
                LuaScriptsEnabled = ReadBool(map, "LuaScriptsEnabled"),
                AnimatedObjectMaxTris = animatedObjects is null ? null : ReadInt(animatedObjects, "AnimatedObjectMaxTris"),
                PhysicsShapeTypes = shapeTypes,
                PhysicsShapeTypesReported = shapesReported,
            };
        }

        private static bool ReadBool(LlsdXml.Map map, string key)
        {
            return map.Entries.GetValueOrDefault(key) switch
            {
                LlsdXml.Scalar<bool> value => value.Data,
                LlsdXml.Scalar<int> value => value.Data != 0,
                LlsdXml.Scalar<uint> value => value.Data != 0,
                _ => false,
            };
        }

        private static int? ReadInt(LlsdXml.Map map, string key)
        {
            return map.Entries.GetValueOrDefault(key) switch
            {
                LlsdXml.Scalar<int> value => value.Data,
                LlsdXml.Scalar<uint> { Data: <= int.MaxValue } value => (int)value.Data,
                _ => null,
            };
        }

        private static float? ReadReal(LlsdXml.Map map, string key)
        {
            return map.Entries.GetValueOrDefault(key) switch
            {
                LlsdXml.Scalar<double> value => (float)value.Data,
                LlsdXml.Scalar<int> value => value.Data,
                LlsdXml.Scalar<uint> value => value.Data,
                _ => null,
            };
        }

        private static string? ReadText(LlsdXml.Map map, string key)
        {
            return (map.Entries.GetValueOrDefault(key) as LlsdXml.Scalar<string>)?.Data;
        }

        private static (IReadOnlyList<string> Names, bool Reported) ReadShapeTypes(LlsdXml.Map map, string key)
        {
            if (map.Entries.GetValueOrDefault(key) is not { } value)
            {
                return (Array.Empty<string>(), false);
            }

            string[] names = value switch
            {
                LlsdXml.Map shapes => shapes.Entries
                    .Where(entry => entry.Value switch
                    {
                        LlsdXml.Scalar<bool> flag => flag.Data,
                        LlsdXml.Scalar<int> flag => flag.Data != 0,
                        LlsdXml.Scalar<uint> flag => flag.Data != 0,
                        LlsdXml.Undefined => false,
                        _ => true,
                    })
                    .Select(entry => entry.Key)
                    .ToArray(),
                LlsdXml.Array array => array.Items.OfType<LlsdXml.Scalar<string>>().Select(item => item.Data).ToArray(),
                _ => [],
            };
            return (Array.AsReadOnly(names), true);
        }
    }
}
