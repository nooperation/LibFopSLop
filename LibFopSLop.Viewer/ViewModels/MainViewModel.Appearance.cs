using System.Diagnostics;
using LibFopSLop.Avalonia.Character;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>
    /// Appearance editor host: live preview of unsaved wearable edits on the self avatar and saving them back. Preview work is
    /// coalesced: while one recomposition runs, newer slider values only mark what changed, and the next pass uses the latest
    /// edits. Colour/alpha params recompose body textures on the thread pool; morph and bone params only rebuild geometry.
    /// </summary>
    public sealed partial class MainViewModel : IAppearanceEditorHost
    {
        private static readonly IReadOnlyDictionary<Guid, SecondLifeWearable> s_noAppearanceEdits = new Dictionary<Guid, SecondLifeWearable>();
        private IReadOnlyDictionary<Guid, SecondLifeWearable> _appearanceEdits = s_noAppearanceEdits;
        private bool _appearancePreviewGeometry;
        private bool _appearancePreviewTextures;
        private bool _appearancePreviewRunning;
        private readonly HashSet<int> _appearancePreviewParams = [];
        private readonly HashSet<int> _appearancePreviewSlots = [];
        private bool _appearancePreviewAllRegions;

        /// <summary>Last preview pass timings (diagnostics).</summary>
        public AppearancePreviewTiming LastAppearancePreview { get; private set; }

        /// <summary>Appearance-editing compose cache counters (diagnostics): region composes reused, seeded, fully rendered.</summary>
        public (long Hits, long Seeds, long Full) AppearanceComposeCacheCounters
            => (_selfWearables.ComposeCache.Hits, _selfWearables.ComposeCache.Seeds, _selfWearables.ComposeCache.FullComposes);

        /// <summary>The regions the last preview pass composed (diagnostics `dump`); dropped when editing ends.</summary>
        public IReadOnlyList<SecondLifeComposedTexture> LastAppearanceComposition { get; private set; } = [];

        public IReadOnlyList<SecondLifeWornWearable> WornWearables => _selfWearables.WornWearables;

        public SecondLifeVisualParamSex SelfSex
        {
            get
            {
                lock (_avatarStateLock)
                {
                    if (ResolveSelfAppearanceKey() is not { } avatarId)
                    {
                        return SecondLifeVisualParamSex.Female;
                    }

                    var definition = SecondLifeAvatarGeometryBuilder.Definition;
                    var weights = SecondLifeAvatarGeometryBuilder.DecodeVisualParameterWeights(
                        definition,
                        _avatarAppearanceParameters[avatarId],
                        GetAvatarWearableWeights(avatarId));
                    return SecondLifeAvatarGeometryBuilder.ResolveSex(definition, weights);
                }
            }
        }

        public void PreviewWearables(
            IReadOnlyDictionary<Guid, SecondLifeWearable> edits,
            bool geometry,
            bool textures,
            IReadOnlyCollection<int>? changedParams = null,
            IReadOnlyCollection<int>? changedSlots = null)
        {
            ArgumentNullException.ThrowIfNull(edits);
            _appearanceEdits = edits.Count == 0 ? s_noAppearanceEdits : edits;
            ScheduleAppearancePreview(geometry, textures, changedParams, changedSlots);
        }

        public bool IsLocalTexture(Guid textureId) => LocalTextureRegistry.Shared.IsLocal(textureId);

        public async Task SaveWearableAsync(SecondLifeWornWearable worn, SecondLifeWearable edited, string name)
        {
            ArgumentNullException.ThrowIfNull(worn);
            ArgumentNullException.ThrowIfNull(edited);
            var client = _session.Client ?? throw new InvalidOperationException("Not connected.");
            var asset = (edited with { Name = name }).Write(SecondLifeAvatarGeometryBuilder.Definition);
            var assetId = await client.Inventory.SaveWearableAsync(worn.ItemId, asset, name);
            DiagnosticsHub.Record("appearance-editor", "Saved wearable.", new
            {
                itemId = worn.ItemId,
                assetId,
                type = worn.Type,
                name,
                bytes = asset.Length,
            });
            await RecomposeSelfFromOutfitAsync();
        }

        /// <summary>
        /// Save As stores a copy in the original's folder and wears it in place of the original, as saveWearableAs does with
        /// CALL_WEARITEM (llagentwearables.cpp:372-430). Replacing the outfit link also requests a bake here, where the
        /// official defers the bake to customize end.
        /// </summary>
        public async Task SaveWearableAsAsync(SecondLifeWornWearable worn, SecondLifeWearable edited, string name)
        {
            ArgumentNullException.ThrowIfNull(worn);
            ArgumentNullException.ThrowIfNull(edited);
            var client = _session.Client ?? throw new InvalidOperationException("Not connected.");
            var asset = (edited with { Name = name }).Write(SecondLifeAvatarGeometryBuilder.Definition);
            var item = await client.Inventory.SaveWearableAsAsync(
                worn.ItemId,
                worn.Item.ParentId,
                name,
                worn.Item.Description,
                worn.Type,
                asset);
            var outfit = await client.Appearance.ReplaceItemAsync(worn.LinkId, item.Id);
            DiagnosticsHub.Record("appearance-editor", "Saved wearable copy.", new
            {
                sourceItemId = worn.ItemId,
                itemId = item.Id,
                assetId = item.AssetId,
                type = worn.Type,
                name,
                outfitVersion = outfit.CurrentOutfit.Folder.Version,
                bake = outfit.BakeStage?.ToString(),
            });
            await RecomposeSelfFromOutfitAsync();
        }

        public async Task<Guid> CreateWearableAsync(int type)
        {
            var client = _session.Client ?? throw new InvalidOperationException("Not connected.");
            var wearable = SecondLifeWearable.CreateNew(type, client.Avatar.Id);
            var asset = wearable.Write(SecondLifeAvatarGeometryBuilder.Definition);
            var defaults = GetPermissionDefaults(LibFopSLop.Client.PermissionDefaultsCategory.Wearables);
            var item = await client.Inventory.CreateWearableAsync(Guid.Empty, wearable.Name, wearable.Description, type, asset, defaults.NextOwnerMask);
            await ApplyCreatedItemDefaultsAsync(client, item, LibFopSLop.Client.PermissionDefaultsCategory.Wearables);
            var outfit = await client.Appearance.AddItemAsync(item.Id, replace: SecondLifeWearableTypes.IsBodyPart(type));
            DiagnosticsHub.Record("appearance-editor", "Created and wore a new wearable.", new
            {
                itemId = item.Id,
                assetId = item.AssetId,
                folderId = item.ParentId,
                type,
                name = wearable.Name,
                bytes = asset.Length,
                outfitVersion = outfit.CurrentOutfit.Folder.Version,
                bake = outfit.BakeStage?.ToString(),
            });
            await RecomposeSelfFromOutfitAsync();
            return item.Id;
        }

        /// <summary>
        /// The inventory New Clothes / New Body Parts entries: LLAgentWearables::createWearable(type, wear=false, parent)
        /// makes a default wearable in the folder without wearing it.
        /// </summary>
        public async Task<LibFopSLop.Client.InventoryItem> CreateUnwornWearableAsync(int type, Guid folderId, string name)
        {
            var client = _session.Client ?? throw new InvalidOperationException("Not connected.");
            var wearable = SecondLifeWearable.CreateNew(type, client.Avatar.Id);
            var asset = wearable.Write(SecondLifeAvatarGeometryBuilder.Definition);
            var defaults = GetPermissionDefaults(LibFopSLop.Client.PermissionDefaultsCategory.Wearables);
            var item = await client.Inventory.CreateWearableAsync(folderId, name, wearable.Description, type, asset, defaults.NextOwnerMask);
            await ApplyCreatedItemDefaultsAsync(client, item, LibFopSLop.Client.PermissionDefaultsCategory.Wearables);
            return item;
        }

        public async Task TakeOffWearableAsync(SecondLifeWornWearable worn)
        {
            ArgumentNullException.ThrowIfNull(worn);
            var client = _session.Client ?? throw new InvalidOperationException("Not connected.");
            var outfit = await client.Appearance.RemoveItemAsync(worn.LinkId);
            DiagnosticsHub.Record("appearance-editor", "Took off a wearable.", new
            {
                itemId = worn.ItemId,
                linkId = worn.LinkId,
                type = worn.Type,
                outfitVersion = outfit.CurrentOutfit.Folder.Version,
                bake = outfit.BakeStage?.ToString(),
            });
            await RecomposeSelfFromOutfitAsync();
        }

        /// <summary>Raised to move the customize camera to a subpart; null ends customizing (camera back to default).</summary>
        public event EventHandler<SecondLifeSubpartCamera?>? CustomizeCameraRequested;

        public void BeginAppearanceEditing()
        {
            _customizingAppearance = true;
            _selfWearables.IsEditing = true;
            // changeCameraToCustomizeAvatar (llagentcamera.cpp:2512-2580): force stand up, then ANIM_AGENT_CUSTOMIZE turns
            // the avatar toward the camera behind it.
            if (_session.Client is { } client)
            {
                if (IsSeated)
                {
                    _ = StandAsync();
                }

                _ = SignalCustomizeAnimationAsync(client, start: true);
            }
        }

        /// <summary>Picker swatches: local textures decode from their file, others through the UI texture cache at 64 px.</summary>
        public async Task<global::Avalonia.Media.Imaging.Bitmap?> LoadTextureThumbnailAsync(Guid textureId, CancellationToken cancellationToken)
        {
            if (textureId == Guid.Empty)
            {
                return null;
            }

            if (LocalTextureRegistry.Shared.TryGetPath(textureId, out var path))
            {
                return await Task.Run(() =>
                {
                    try
                    {
                        using var stream = File.OpenRead(path);
                        return global::Avalonia.Media.Imaging.Bitmap.DecodeToWidth(stream, 64);
                    }
                    catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or NotSupportedException)
                    {
                        // TGA and other formats Skia can't open: no swatch, the row says "Local texture".
                        return null;
                    }
                }, cancellationToken).ConfigureAwait(true);
            }

            return _session.Client is { } client
                ? await Textures.GetTextureAsync(client, textureId, cancellationToken, 64).ConfigureAwait(true)
                : null;
        }

        /// <summary>Raised to arm (callback) or disarm (null) the viewport's one-shot pipette pick.</summary>
        public event EventHandler<Action<Guid, int>?>? PipetteRequested;

        /// <summary>
        /// LLToolPipette for the colour and texture pickers: the next world click reports the picked face's texture entry
        /// (its colour 0..1 and texture id), or null for a miss.
        /// </summary>
        public void BeginPipette(Action<LibFopSLop.Avalonia.World.WorldSurfaceMaterial?> picked)
        {
            ArgumentNullException.ThrowIfNull(picked);
            PipetteRequested?.Invoke(this, (objectId, face) =>
            {
                LibFopSLop.Avalonia.World.WorldSurfaceMaterial? material = null;
                if (objectId != Guid.Empty && RenderScene.TryGetObject(objectId, out var worldObject) && (uint)face < (uint)worldObject.FaceMaterials.Count)
                {
                    material = worldObject.FaceMaterials[face];
                }

                DiagnosticsHub.Record("appearance-editor", "Pipette pick.", new { objectId, face, hit = material is not null, color = material is { } m ? new[] { m.Color.X, m.Color.Y, m.Color.Z } : null, texture = material?.TextureId });
                picked(material);
            });
        }

        public void CancelPipette() => PipetteRequested?.Invoke(this, null);

        /// <summary>ApplyColorImmediately for the colour picker; saved with the settings.</summary>
        public bool ColorPickerApplyImmediately
        {
            get => _settings.ApplyColorImmediately;
            set
            {
                if (_settings.ApplyColorImmediately != value)
                {
                    _settings.ApplyColorImmediately = value;
                    _settings.Save();
                }
            }
        }

        /// <summary>The colour picker's user palette slots; saved with the settings.</summary>
        public IReadOnlyList<uint> CustomColorPalette
        {
            get => _settings.ColorPaletteCustom;
            set
            {
                _settings.ColorPaletteCustom = [.. value];
                _settings.Save();
            }
        }

        public void FocusCustomizeCamera(int type, string? editGroup)
        {
            if (SecondLifeWearableEditing.CameraFor(type, editGroup) is { } camera)
            {
                CustomizeCameraRequested?.Invoke(this, camera);
            }
        }

        private async Task SignalCustomizeAnimationAsync(LibFopSLop.Client.SecondLifeClient client, bool start, bool turnsBack = true)
        {
            try
            {
                if (start)
                {
                    await client.Animations.StartAsync(LibFopSLop.Client.AnimationsClient.CustomizeAnimationId, _sessionLifetime.Token);
                }
                else
                {
                    await client.Animations.StopAsync(LibFopSLop.Client.AnimationsClient.CustomizeAnimationId, _sessionLifetime.Token);
                    if (turnsBack == false)
                    {
                        return;
                    }

                    await client.Animations.StartAsync(LibFopSLop.Client.AnimationsClient.CustomizeDoneAnimationId, _sessionLifetime.Token);
                }
            }
            catch (Exception exception) when (exception is InvalidOperationException or TimeoutException or OperationCanceledException)
            {
                DiagnosticsHub.Record("appearance-editor", "Customize animation request failed.", new { start, error = exception.GetType().Name });
            }
        }

        public void EndAppearanceEditing(bool saved)
        {
            _customizingAppearance = false;
            _selfWearables.IsEditing = false;
            RenderScene.AppearanceHints.Clear();
            CustomizeCameraRequested?.Invoke(this, null);
            if (_session.Client is { } animationClient && _holdsStill == false)
            {
                _ = SignalCustomizeAnimationAsync(animationClient, start: false);
            }

            var hadEdits = _appearanceEdits.Count > 0;
            _appearanceEdits = s_noAppearanceEdits;
            _selfWearables.ClearEditTextures();
            LastAppearanceComposition = [];
            if (saved && _session.Client is { } client)
            {
                // Customize end: bump the outfit version so the bake service rebuilds the saved appearance.
                _ = RefreshBakeAfterEditingAsync(client);
            }
            else if (hadEdits)
            {
                // Unsaved edits revert to the worn wearables without any network work.
                ScheduleAppearancePreview(geometry: true, textures: true);
            }

            DiagnosticsHub.Record("appearance-editor", "Appearance editing ended.", new { saved, hadEdits });
        }

        private async Task RefreshBakeAfterEditingAsync(LibFopSLop.Client.SecondLifeClient client)
        {
            try
            {
                var result = await client.Appearance.RefreshBakeAsync(_sessionLifetime.Token);
                DiagnosticsHub.Record("appearance-editor", "Requested a bake after editing.", new
                {
                    version = result.CurrentOutfit.Folder.Version,
                    changed = result.LinksChanged,
                    bake = result.BakeStage?.ToString(),
                });
            }
            catch (Exception exception) when (exception is InvalidOperationException or LibFopSLop.Protocol.Http.GridException
                or TimeoutException or OperationCanceledException)
            {
                DiagnosticsHub.Record("appearance-editor", "Bake request after editing failed.", new
                {
                    error = exception.GetType().Name,
                    exception.Message,
                });
            }

            await RecomposeSelfFromOutfitAsync();
        }

        private Task RecomposeSelfFromOutfitAsync()
        {
            lock (_avatarStateLock)
            {
                return ResolveSelfAppearanceKey() is { } avatarId
                    ? StartSelfWearableComposition(avatarId, _avatarAppearanceParameters[avatarId])
                    : Task.CompletedTask;
            }
        }

        private void ScheduleAppearancePreview(
            bool geometry,
            bool textures,
            IReadOnlyCollection<int>? changedParams = null,
            IReadOnlyCollection<int>? changedSlots = null)
        {
            _appearancePreviewGeometry |= geometry;
            _appearancePreviewTextures |= textures;
            if (textures)
            {
                if (changedParams is null && changedSlots is null)
                {
                    _appearancePreviewAllRegions = true;
                }
                else
                {
                    if (changedParams is not null)
                    {
                        _appearancePreviewParams.UnionWith(changedParams);
                    }

                    if (changedSlots is not null)
                    {
                        _appearancePreviewSlots.UnionWith(changedSlots);
                    }
                }
            }

            if (_appearancePreviewRunning)
            {
                return;
            }

            _appearancePreviewRunning = true;
            _ = RunAppearancePreviewAsync();
        }

        private async Task RunAppearancePreviewAsync()
        {
            try
            {
                while (_appearancePreviewGeometry || _appearancePreviewTextures)
                {
                    var edits = _appearanceEdits;
                    var geometry = _appearancePreviewGeometry;
                    var textures = _appearancePreviewTextures;
                    // Only the layer sets that read a changed param are recomposed; the rest keep their textures.
                    IReadOnlySet<string>? regions = textures && _appearancePreviewAllRegions == false
                        ? SecondLifeWearableCompositor.RegionsAffectedBy(
                            SecondLifeAvatarGeometryBuilder.Definition,
                            _appearancePreviewParams,
                            _appearancePreviewSlots)
                        : null;
                    _appearancePreviewGeometry = false;
                    _appearancePreviewTextures = false;
                    _appearancePreviewAllRegions = false;
                    _appearancePreviewParams.Clear();
                    _appearancePreviewSlots.Clear();
                    if (textures && regions is { Count: 0 } && geometry == false)
                    {
                        continue;
                    }

                    var started = Stopwatch.GetTimestamp();
                    if (textures && _session.Client is { } textureClient)
                    {
                        // A picked texture downloads and decodes first (prioritized); Recompose itself stays network-free.
                        try
                        {
                            await _selfWearables.EnsureEditTexturesAsync(textureClient, edits, _sessionLifetime.Token);
                        }
                        catch (Exception exception) when (exception is LibFopSLop.Protocol.Http.GridException or IOException
                            or InvalidDataException or OperationCanceledException)
                        {
                            DiagnosticsHub.Record("appearance-editor", "A picked texture could not be loaded.", new
                            {
                                error = exception.GetType().Name,
                                exception.Message,
                            });
                        }
                    }

                    textures &= _selfWearables.HasWornTextures;
                    var fetchMs = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                    started = Stopwatch.GetTimestamp();
                    var composition = await Task.Run(() => _selfWearables.Recompose(edits, textures, regions));
                    var composeMs = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                    if (composition is null || _disposed)
                    {
                        return;
                    }

                    started = Stopwatch.GetTimestamp();
                    lock (_avatarStateLock)
                    {
                        if (ResolveSelfAppearanceKey() is not { } avatarId)
                        {
                            return;
                        }

                        ApplySelfCompositionLocked(
                            avatarId,
                            composition,
                            _avatarAppearanceParameters[avatarId],
                            applyTextures: textures,
                            isPreview: true,
                            rebuildGeometry: geometry || textures == false,
                            partialTextures: regions is not null);
                    }

                    if (textures)
                    {
                        LastAppearanceComposition = composition.Textures;
                    }

                    LastAppearancePreview = new AppearancePreviewTiming(
                        edits.Count,
                        geometry,
                        textures,
                        composition.Textures.Count,
                        fetchMs,
                        composeMs,
                        Stopwatch.GetElapsedTime(started).TotalMilliseconds);
                }
            }
            finally
            {
                _appearancePreviewRunning = false;
            }
        }

        /// <summary>The key the self avatar's appearance state is stored under, or null before its first appearance.</summary>
        private Guid? ResolveSelfAppearanceKey()
        {
            foreach (var candidate in (ReadOnlySpan<Guid>)[_selfId, _session.SelfId, _session.Client?.Avatar.Id ?? Guid.Empty])
            {
                if (candidate != Guid.Empty && _avatarAppearanceParameters.ContainsKey(candidate))
                {
                    return candidate;
                }
            }

            return null;
        }
    }

    /// <summary>One appearance preview pass: what it rebuilt and how long the CPU compose and the apply took.</summary>
    public readonly record struct AppearancePreviewTiming(int EditedWearables, bool Geometry, bool Textures, int Regions, double FetchMilliseconds, double ComposeMilliseconds, double ApplyMilliseconds);
}
