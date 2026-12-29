using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client;
using LibFopSLop.Client.Models;
using LibFopSLop.Protocol;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>One material to make in the inventory.</summary>
    internal sealed record SurfaceUpload(ImportedSurface Surface, string Name, bool DoubleSided, IReadOnlyList<SurfaceTexture> Textures);

    /// <summary>
    /// Uploads the textures of glTF materials and makes the materials (LLMaterialEditor::saveIfNeeded). It remembers what has been
    /// paid for, so a texture that several materials share, or that was sent before something failed, is not paid for twice.
    /// </summary>
    internal sealed class SurfaceUploader(MainViewModel owner, Action<string> report)
    {
        private const int LongestItemName = 63;
        private const int LongestDescription = 127;
        private const int MaterialType = 57;

        private readonly Dictionary<string, Guid> _textures = new(StringComparer.Ordinal);

        // Made items whose content may not be stored yet: another try fills them instead of making a second
        private readonly Dictionary<ImportedSurface, Guid> _items = new(ReferenceEqualityComparer.Instance);

        private readonly HashSet<ImportedSurface> _stored = new(ReferenceEqualityComparer.Instance);

        /// <summary>Whether the material is in the inventory with its content.</summary>
        public bool IsStored(ImportedSurface surface) => _stored.Contains(surface);

        /// <summary>The keys of the textures that need no more payment.</summary>
        public IReadOnlyCollection<string> Uploaded => _textures.Keys;

        /// <summary>L$ spent by this uploader.</summary>
        public int Paid { get; private set; }

        /// <summary>Without folders, everything goes where its type belongs.</summary>
        /// <param name="stop">Stops after the texture being sent, as that one is paid for.</param>
        public async Task UploadAsync(SecondLifeClient client, SurfaceUpload material, Guid? materialFolder, Guid? textureFolder, CancellationToken stop)
        {
            if (client.Inventory.CanSaveMaterials == false)
            {
                throw new InvalidOperationException("This region cannot store materials. Nothing was paid for this one.");
            }

            // Everything made here takes the "Uploads" defaults, the material as well (saveIfNeeded, llmaterialeditor.cpp:1532).
            var defaults = owner.GetPermissionDefaults(PermissionDefaultsCategory.Uploads);
            var name = Cut(material.Name.Trim(), LongestItemName);
            foreach (var texture in material.Textures)
            {
                if (_textures.ContainsKey(texture.Key))
                {
                    continue;
                }

                report($"Uploading {texture.Name}…");
                var data = await Task.Run(() => SurfaceTexturePreparation.Encode(texture), stop).ConfigureAwait(true);
                stop.ThrowIfCancellationRequested();
                var result = await client.Uploads.UploadTextureAsync(data, Cut(BulkUploadPlanner.SanitizeAssetName($"{name}: {texture.Name}"), LongestItemName),
                    folderId: textureFolder, cancellationToken: owner.SessionToken, permissions: defaults.ToUploadPermissions()).ConfigureAwait(true);
                _textures[texture.Key] = result.AssetId;
                Paid += result.UploadPrice;
                DiagnosticsHub.Record("material-file", "Texture uploaded.", new { texture.Name, texture.Width, texture.Height, bytes = data.Length, result.AssetId, result.UploadPrice });
                stop.ThrowIfCancellationRequested();
            }

            report($"Storing {name}…");
            if (_items.TryGetValue(material.Surface, out var itemId) == false)
            {
                var folder = materialFolder ?? MaterialFolder(client);
                var description = material.Textures.Count == 0 ? string.Empty : "Textures present this material: " + string.Join(", ", material.Textures.Select(static texture => texture.Name));
                var made = await client.Inventory.CreateMaterialAsync(folder, name, Cut(BulkUploadPlanner.SanitizeAssetName(description), LongestDescription),
                    owner.SessionToken, defaults.NextOwnerMask).ConfigureAwait(true);
                itemId = _items[material.Surface] = made.Id;
                await owner.ApplyCreatedItemDefaultsAsync(client, made, PermissionDefaultsCategory.Uploads).ConfigureAwait(true);
            }

            var json = PbrMaterialOverrideCodec.EncodeAsset(Describe(material.Surface, material.DoubleSided, map =>
                material.Textures.FirstOrDefault(texture => texture.Map == map) is { } texture ? _textures[texture.Key] : null));
            var asset = await client.Inventory.SaveMaterialAsync(itemId, new MaterialAsset(MaterialAsset.CurrentVersion, json), owner.SessionToken).ConfigureAwait(true);
            _stored.Add(material.Surface);
            DiagnosticsHub.Record("material-file", "Material stored.", new { name, itemId, asset, paid = Paid, json });
        }

        /// <summary>"file (material)" as setFromGltfMetaData names it; one of several without a name gets its number.</summary>
        internal static string ItemName(string file, string? material, string? scene, int index, int count)
        {
            var inner = material ?? (count > 1 ? $"Material {index + 1}" : scene);
            var name = BulkUploadPlanner.SanitizeAssetName(string.IsNullOrWhiteSpace(inner) ? file : $"{file} ({inner})");
            return name.Length == 0 ? "New Material" : Cut(name, LongestItemName);
        }

        internal static PbrMaterialOverride Describe(ImportedSurface surface, bool doubleSided, Func<SurfaceMap, Guid?> texture)
        {
            return new PbrMaterialOverride(
                Slot(SurfaceMap.BaseColor),
                Slot(SurfaceMap.Normal),
                Slot(SurfaceMap.MetallicRoughness),
                Slot(SurfaceMap.Emissive),
                surface.BaseColor,
                Math.Clamp(surface.Metallic, 0, 1),
                Math.Clamp(surface.Roughness, 0, 1),
                surface.Emissive,
                surface.AlphaMode,
                Math.Clamp(surface.AlphaCutoff, 0, 1),
                doubleSided);

            PbrTextureBinding Slot(SurfaceMap map) => texture(map) is { } id ? new PbrTextureBinding(PbrTextureState.Texture, id) : PbrTextureBinding.Inherit;
        }

        private static Guid MaterialFolder(SecondLifeClient client)
        {
            var skeleton = client.Inventory.GetSkeleton() ?? throw new InvalidOperationException("The inventory has not been loaded yet.");
            return skeleton.Folders.FirstOrDefault(folder => folder.ParentId == skeleton.RootId && folder.PreferredType == MaterialType)?.Id ?? skeleton.RootId;
        }

        private static string Cut(string text, int length) => text.Length <= length ? text : text[..length].TrimEnd();
    }
}
