using LibFopSLop.Avalonia.Character;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Tests;

public sealed class AppearanceEditorTests
{
    private static readonly Guid ShapeItem = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid ShirtItem = Guid.Parse("22222222-2222-2222-2222-222222222222");

    [Fact]
    public void ShapeSectionsAndSlidersFollowTheOfficialPanel()
    {
        var definition = SecondLifeAvatarGeometryBuilder.Definition;

        var sections = SecondLifeWearableEditing.SectionsFor(SecondLifeWearableTypes.Shape, SecondLifeVisualParamSex.Female);
        var body = SecondLifeWearableEditing.ParamsInGroup(definition, SecondLifeWearableTypes.Shape, "shape_body", SecondLifeVisualParamSex.Female);

        Assert.Equal(["Body", "Head", "Eyes", "Ears", "Nose", "Mouth", "Chin", "Torso", "Legs"], sections.Select(section => section.Title));
        // Tweakable params only (Fat_* are group 1), in edit_group_order: Height, Thickness, Body Fat, Hover.
        Assert.Equal([33, 34, 637, 11001], body.Select(parameter => parameter.Id));
        Assert.Equal("Short", body[0].Editor!.LabelMin);
        Assert.Equal("Tall", body[0].Editor!.LabelMax);
    }

    [Fact]
    public void SexFiltersSubpartsAndClothingHasAColorSection()
    {
        Assert.DoesNotContain(
            SecondLifeWearableEditing.SectionsFor(SecondLifeWearableTypes.Hair, SecondLifeVisualParamSex.Female),
            section => section.EditGroup == "hair_facial");
        Assert.Contains(
            SecondLifeWearableEditing.SectionsFor(SecondLifeWearableTypes.Hair, SecondLifeVisualParamSex.Male),
            section => section.EditGroup == "hair_facial");
        Assert.DoesNotContain(
            SecondLifeWearableEditing.SectionsFor(SecondLifeWearableTypes.Physics, SecondLifeVisualParamSex.Male),
            section => section.EditGroup.StartsWith("physics_breasts", StringComparison.Ordinal));
        Assert.Equal([803, 804, 805], SecondLifeWearableEditing.FabricColorParams(4).ToArray());
        var color = SecondLifeWearableEditing.ParamsInGroup(SecondLifeAvatarGeometryBuilder.Definition, 4, "colorpicker", SecondLifeVisualParamSex.Female);
        Assert.Equal([803, 804, 805], color.Select(parameter => parameter.Id).Order());
    }

    [Fact]
    public void PreviewSplitsGeometryFromTextureParams()
    {
        var definition = SecondLifeAvatarGeometryBuilder.Definition;

        Assert.True(SecondLifeWearableEditing.AffectsGeometry(definition, 33));
        Assert.False(SecondLifeWearableEditing.AffectsTextures(definition, 33));
        Assert.True(SecondLifeWearableEditing.AffectsTextures(definition, 803));
        Assert.False(SecondLifeWearableEditing.AffectsGeometry(definition, 803));
    }

    [Fact]
    public void EditingPreviewsTracksDirtyRevertsAndSavesTheEditedWeights()
    {
        var host = new FakeHost();
        var editor = new AppearanceEditorViewModel(host);

        Assert.True(editor.SelectType(SecondLifeWearableTypes.Shape));
        Assert.False(editor.IsDirty);
        Assert.Contains(editor.Sections, section => section.Title == "Body");

        Assert.True(editor.SetParam(33, 1.5f));
        Assert.True(editor.IsDirty);
        Assert.True(editor.CanSave);
        var (edits, geometry, textures) = host.Previews[^1];
        Assert.True(geometry);
        Assert.False(textures);
        Assert.Equal(1.5f, edits[ShapeItem].Parameters[33]);

        // Moving it back to the saved value clears the pending edit.
        Assert.True(editor.SetParam(33, 0.25f));
        Assert.False(editor.IsDirty);
        Assert.Empty(host.Previews[^1].Edits);

        editor.SetParam(33, -1f);
        editor.RevertCommand.Execute(null);
        Assert.False(editor.IsDirty);
        Assert.Equal(0.25f, editor.Sections[0].Params.Single(row => row.Id == 33).Value);

        editor.SetParam(34, 0.8f);
        editor.Name = "Taller";
        editor.SaveCommand.Execute(null);
        var saved = Assert.Single(host.Saves);
        Assert.Equal(ShapeItem, saved.Worn.ItemId);
        Assert.Equal(0.8f, saved.Edited.Parameters[34]);
        Assert.Equal(0.25f, saved.Edited.Parameters[33]);
        Assert.Equal("Taller", saved.Name);
        Assert.False(editor.IsDirty);

        editor.Close();
        Assert.True(host.EndedSaved);
    }

    [Fact]
    public void ColorEditsPreviewTexturesAndNoModifyAllowsOnlySaveAs()
    {
        var host = new FakeHost();
        var editor = new AppearanceEditorViewModel(host);

        Assert.True(editor.SelectItem(ShirtItem));
        var color = Assert.Single(editor.Sections, section => section.IsColor);
        Assert.Equal(3, color.Params.Count);
        color.Params[0].Percent = 50;

        Assert.True(host.Previews[^1].Textures);
        Assert.False(host.Previews[^1].Geometry);
        Assert.True(editor.IsDirty);
        Assert.False(editor.CanSave);
        Assert.True(editor.CanSaveAs);
        Assert.NotEmpty(editor.PermissionNote);
        Assert.Equal(0.5f, editor.EditedWearable(ShirtItem)!.Parameters[color.Params[0].Id], 3);
        Assert.Equal([color.Params[0].Id], host.ChangedParams[^1]!);
    }

    [Fact]
    public async Task GeometrySlidersOfOpenSectionsRequestBothHintsAfterChangesSettle()
    {
        var host = new FakeHost();
        var editor = new AppearanceEditorViewModel(host);
        Assert.True(editor.SelectItem(ShapeItem));

        var body = editor.Sections[0];
        Assert.True(body.IsExpanded);
        var height = Assert.Single(body.Params, row => row.Id == 33);
        Assert.True(height.HasHints);
        // Morph sliders have thumbnails too (the classic body re-morphed); a closed section asks for none.
        Assert.True(editor.Sections.SelectMany(section => section.Params).Single(row => row.Id == 5).HasHints);

        await WaitForAsync(() => editor.HintPasses > 0);
        Assert.Contains((33, height.Minimum), host.HintRequests);
        Assert.Contains((33, height.Maximum), host.HintRequests);
        Assert.All(host.HintRequests, request => Assert.Contains(body.Params, row => row.Id == request.Parameter && row.HasHints));

        // A change re-renders after the settle delay; a click on a hint steps a tenth of the range.
        var before = height.Value;
        height.StepTowardHint(maximum: true);
        Assert.Equal(Math.Min(height.Maximum, before + (height.Maximum - height.Minimum) / 10f), height.Value, 4);
        var passes = editor.HintPasses;
        await WaitForAsync(() => editor.HintPasses > passes);
        height.HoldTowardHint(maximum: false, 0.2f);
        Assert.Equal(Math.Min(height.Maximum, before + (height.Maximum - height.Minimum) / 10f) - 0.1f, height.Value, 4);
    }

    private static async Task WaitForAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (condition() == false)
        {
            Assert.True(DateTime.UtcNow < deadline, "Timed out waiting for the hint pass.");
            await Task.Delay(20);
        }
    }

    [Fact]
    public void CustomizeCameraFramesTheFirstSubpartAndFollowsExpandedSections()
    {
        var host = new FakeHost();
        var editor = new AppearanceEditorViewModel(host);
        Assert.Equal(1, host.Begun);
        editor.SelectItem(ShapeItem);
        Assert.Equal((SecondLifeWearableTypes.Shape, "shape_body"), host.CameraFocus[^1]);

        editor.Sections.Single(section => section.EditGroup == "shape_nose").IsExpanded = true;
        Assert.Equal((SecondLifeWearableTypes.Shape, "shape_nose"), host.CameraFocus[^1]);

        // Official SubpartEntry values: the nose frames the head, legs the pelvis, physics never moves the camera.
        var nose = SecondLifeWearableEditing.CameraFor(SecondLifeWearableTypes.Shape, "shape_nose")!;
        Assert.Equal("mHead", nose.Joint);
        Assert.Equal(new System.Numerics.Vector3(-0.5f, 0.05f, 0.07f), nose.CameraOffset);
        Assert.Equal("mPelvis", SecondLifeWearableEditing.CameraFor(5, "colorpicker")!.Joint);
        Assert.Equal(new System.Numerics.Vector3(-2f, 0.1f, 0.3f), SecondLifeWearableEditing.CameraFor(8, null)!.CameraOffset);
        Assert.Null(SecondLifeWearableEditing.CameraFor(SecondLifeWearableTypes.Physics, "physics_advanced"));
        Assert.Equal("mPelvis", SecondLifeWearableEditing.CameraFor(SecondLifeWearableTypes.Alpha, null)!.Joint);
    }

    [Fact]
    public void NewWearablesWriteDefaultsAndOwnerPermissions()
    {
        var creator = Guid.Parse("dddddddd-0000-0000-0000-000000000001");
        var tattoo = SecondLifeWearable.CreateNew(SecondLifeWearableTypes.Tattoo, creator);
        Assert.Equal("New Tattoo", tattoo.Name);
        var text = System.Text.Encoding.UTF8.GetString(tattoo.Write(SecondLifeAvatarGeometryBuilder.Definition));
        Assert.StartsWith("LLWearable version 22\nNew Tattoo\n", text);
        Assert.Contains("\t\tbase_mask\t7fffffff\n", text);
        Assert.Contains("\t\tnext_owner_mask\t00082000\n", text);
        Assert.Contains($"\t\tcreator_id\t{creator:D}\n\t\towner_id\t{creator:D}\n", text);
        Assert.Contains("type 14\n", text);
        // Tattoo slots default to IMG_DEFAULT_AVATAR (no texture), in slot order.
        Assert.Contains("textures 3\n26 c228d1cf-4b5d-4ba8-84f4-899a0796aa97\n27 c228d1cf", text);
        var parsed = SecondLifeWearable.Parse(System.Text.Encoding.UTF8.GetBytes(text));
        Assert.Equal(SecondLifeWearableTypes.Tattoo, parsed.Type);
        Assert.Equal("New Tattoo", parsed.Name);
    }

    [Fact]
    public async Task CreateWearsAndSelectsTheNewWearable()
    {
        var host = new FakeHost();
        var editor = new AppearanceEditorViewModel(host);
        var before = editor.Wearables.Count;
        editor.SelectedNewType = editor.NewTypes[SecondLifeWearableTypes.Tattoo];

        Assert.True(await editor.CreateAsync(editor.SelectedNewType!.Type));

        Assert.Equal([SecondLifeWearableTypes.Tattoo], host.Created);
        Assert.Equal(before + 1, editor.Wearables.Count);
        Assert.Equal(SecondLifeWearableTypes.Tattoo, editor.SelectedWearable!.Worn.Type);
        Assert.Equal(3, editor.Textures.Count);
        Assert.Contains("Created", editor.Status);
        Assert.False(await editor.CreateAsync(99));

        // Clothing comes off again; body parts cannot.
        Assert.True(editor.CanTakeOff);
        Assert.True(await editor.TakeOffAsync());
        Assert.Equal(before, editor.Wearables.Count);
        editor.SelectItem(ShapeItem);
        Assert.False(editor.CanTakeOff);
        Assert.False(await editor.TakeOffAsync());
    }

    [Fact]
    public void TexturePickersFollowTheOfficialPanelTables()
    {
        Assert.Empty(SecondLifeWearableEditing.TexturePickers(SecondLifeWearableTypes.Shape));
        Assert.Equal([0, 5, 6], SecondLifeWearableEditing.TexturePickers(SecondLifeWearableTypes.Skin).Select(picker => picker.Slot));
        Assert.All(SecondLifeWearableEditing.TexturePickers(SecondLifeWearableTypes.Skin), picker => Assert.True(picker.AllowNone));
        Assert.Equal(["Upper Fabric", "Lower Fabric"], SecondLifeWearableEditing.TexturePickers(8).Select(picker => picker.Label));
        Assert.Equal([28, 27, 26], SecondLifeWearableEditing.TexturePickers(SecondLifeWearableTypes.Tattoo).Select(picker => picker.Slot));
        Assert.Equal(11, SecondLifeWearableEditing.TexturePickers(SecondLifeWearableTypes.Universal).Count);
        var alpha = SecondLifeWearableEditing.TexturePickers(SecondLifeWearableTypes.Alpha);
        Assert.Equal([21, 22, 23, 24, 25], alpha.Select(picker => picker.Slot));
        Assert.All(alpha, picker => Assert.True(picker.IsAlpha));
        Assert.False(SecondLifeWearableEditing.TexturePickers(4)[0].AllowNone);
        // Every picker slot belongs to its wearable type.
        for (var type = 0; type < SecondLifeWearableTypes.Count; type++)
        {
            foreach (var picker in SecondLifeWearableEditing.TexturePickers(type))
            {
                Assert.Equal(type, SecondLifeWearableTypes.TextureOwner(picker.Slot));
            }
        }
    }

    [Fact]
    public void TextureEditsPreviewTheSlotSaveWithTheWearableAndRevert()
    {
        var host = new FakeHost();
        var editor = new AppearanceEditorViewModel(host);
        editor.SelectItem(ShirtItem);
        var row = Assert.Single(editor.Textures);
        Assert.Equal(1, row.Slot);
        var picked = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001");

        row.Text = picked.ToString();

        Assert.Equal(picked, row.TextureId);
        // The row's swatch follows the texture: the worn one on open, then the picked one.
        Assert.Equal(picked, host.ThumbnailRequests[^1]);
        Assert.Contains(SecondLifeWearableTypes.DefaultTexture(1), host.ThumbnailRequests);
        Assert.Equal([1], host.ChangedSlots[^1]!);
        Assert.Empty(host.ChangedParams[^1]!);
        Assert.True(host.Previews[^1].Textures);
        Assert.False(host.Previews[^1].Geometry);
        Assert.Equal(picked, editor.EditedWearable(ShirtItem)!.Textures[1]);
        Assert.True(editor.IsDirty);
        Assert.True(editor.CanSaveAs);

        // None is not offered for fabric, but an explicit empty id still becomes IMG_DEFAULT_AVATAR.
        editor.SetTexture(1, Guid.Empty);
        Assert.Equal(SecondLifeWearableTypes.DefaultAvatarTexture, row.TextureId);
        Assert.True(row.IsNone);

        editor.RevertCommand.Execute(null);
        Assert.False(editor.IsDirty);
        Assert.Equal(SecondLifeWearableTypes.DefaultTexture(1), editor.Textures[0].TextureId);
        Assert.False(editor.SetTexture(3, picked));
    }

    [Fact]
    public void LocalTexturesPreviewButBlockSavingUntilReplaced()
    {
        var host = new FakeHost();
        var editor = new AppearanceEditorViewModel(host);
        editor.SelectItem(ShirtItem);
        var local = Guid.Parse("bbbbbbbb-0000-0000-0000-000000000001");
        var edited = Guid.Parse("bbbbbbbb-0000-0000-0000-000000000002");
        host.LocalTextures.Add(local);
        host.LocalTextures.Add(edited);

        editor.SetTexture(1, local);

        Assert.True(editor.Textures[0].IsLocal);
        Assert.True(editor.HasLocalTexture);
        Assert.False(editor.CanSave);
        Assert.False(editor.CanSaveAs);
        Assert.Contains("local texture", editor.PermissionNote, StringComparison.OrdinalIgnoreCase);

        // The file was saved again: the pending edit follows the new id (updateUserLayers).
        Assert.Equal(1, editor.ReplaceTextureId(local, edited));
        Assert.Equal(edited, editor.Textures[0].TextureId);
        Assert.Equal([1], host.ChangedSlots[^1]!);

        editor.SetTexture(1, Guid.Parse("cccccccc-0000-0000-0000-000000000001"));
        Assert.False(editor.HasLocalTexture);
        Assert.True(editor.CanSaveAs);
    }

    [Fact]
    public void SkinBodyPaintTexturePaintsTheUpperBody()
    {
        var definition = SecondLifeAvatarGeometryBuilder.Definition;
        var weights = definition.ParametersById.Values.ToDictionary(parameter => parameter.Id, parameter => parameter.DefaultWeight);
        var red = new byte[8 * 8 * 4];
        for (var i = 0; i < red.Length; i += 4)
        {
            red[i] = 255;
            red[i + 3] = 255;
        }

        var paint = new LibFopSLop.Avalonia.World.WorldTextureAsset(Guid.NewGuid(), 8, 8, red, HasAlpha: false);
        var skin = new SecondLifeWearableInstance(
            SecondLifeWearableTypes.Skin,
            new Dictionary<int, LibFopSLop.Avalonia.World.WorldTextureAsset> { [5] = paint },
            new Dictionary<int, float>());
        var region = Assert.Single(SecondLifeWearableCompositor.Compose(
            definition, [skin], weights, SecondLifeVisualParamSex.Female, 64, new HashSet<string> { "upper_body" }));
        var center = (32 * 64 + 32) * 4;
        Assert.True(region.Rgba[center] > 200 && region.Rgba[center + 1] < 80, $"rgb {region.Rgba[center]},{region.Rgba[center + 1]},{region.Rgba[center + 2]}");
    }

    [Fact]
    public void RegionsFollowChangedTextureSlots()
    {
        var definition = SecondLifeAvatarGeometryBuilder.Definition;
        Assert.Equal(["lower_body"], SecondLifeWearableCompositor.RegionsAffectedBy(definition, [], [2]));
        Assert.Equal(["eyes"], SecondLifeWearableCompositor.RegionsAffectedBy(definition, [], [3]));
        Assert.Contains("head", SecondLifeWearableCompositor.RegionsAffectedBy(definition, [], [23]));
    }

    [Fact]
    public void ShapeSexSwitchRebuildsSexFilteredSlidersAndRecordsTheMaleParam()
    {
        var host = new FakeHost();
        var editor = new AppearanceEditorViewModel(host);
        editor.SelectItem(ShapeItem);
        Assert.True(editor.IsShape);
        Assert.True(editor.CanChangeSex);
        Assert.True(editor.IsFemale);
        Assert.Contains(editor.Sections.SelectMany(section => section.Params), row => row.Id == 105);

        editor.IsMale = true;

        Assert.True(editor.IsMale);
        Assert.DoesNotContain(editor.Sections.SelectMany(section => section.Params), row => row.Id == 105);
        Assert.Equal(1f, editor.EditedWearable(ShapeItem)!.Parameters[80]);
        // Sex swaps morphs and layer params: geometry and every texture region.
        Assert.True(host.Previews[^1].Geometry);
        Assert.True(host.Previews[^1].Textures);
        Assert.Null(host.ChangedParams[^1]);

        editor.IsFemale = true;
        Assert.Contains(editor.Sections.SelectMany(section => section.Params), row => row.Id == 105);
        Assert.False(editor.IsDirty);

        editor.SelectItem(ShirtItem);
        Assert.False(editor.IsShape);
    }

    [Fact]
    public void SwatchHexSetsTheThreeFabricParamsInOnePreview()
    {
        var host = new FakeHost();
        var editor = new AppearanceEditorViewModel(host);
        editor.SelectItem(ShirtItem);
        var color = Assert.Single(editor.Sections, section => section.IsColor);
        Assert.Equal([803, 804, 805], color.Params.Select(row => row.Id));
        Assert.Equal("#FFFFFF", color.Hex);
        var before = host.Previews.Count;

        color.Hex = "#3366cc";

        Assert.Equal(before + 1, host.Previews.Count);
        Assert.Equal([803, 804, 805], host.ChangedParams[^1]!);
        var edited = editor.EditedWearable(ShirtItem)!;
        Assert.Equal(0x33 / 255f, edited.Parameters[803], 4);
        Assert.Equal(0x66 / 255f, edited.Parameters[804], 4);
        Assert.Equal(0xCC / 255f, edited.Parameters[805], 4);
        Assert.Equal("#3366CC", color.Hex);
        Assert.Equal(0xFF3366CCu, color.SwatchMediaColor.ToUInt32());

        color.Hex = "nonsense";
        Assert.Equal(before + 1, host.Previews.Count);
    }

    [Fact]
    public void ColourEditsRecomposeOnlyTheLayerSetsThatReadThem()
    {
        var definition = SecondLifeAvatarGeometryBuilder.Definition;

        // Shirt fabric colour paints the upper body only; skin pigment is a global colour on every skin layer set.
        Assert.Equal(["upper_body"], SecondLifeWearableCompositor.RegionsAffectedBy(definition, [803]));
        var skin = SecondLifeWearableCompositor.RegionsAffectedBy(definition, [111]);
        Assert.Contains("head", skin);
        Assert.Contains("upper_body", skin);
        Assert.Contains("lower_body", skin);
        Assert.DoesNotContain("eyes", skin);
        // A morph-only param touches no layer set.
        Assert.Empty(SecondLifeWearableCompositor.RegionsAffectedBy(definition, [33]));
        // Texture slots map too: the shirt slot is only on the upper body.
        Assert.Equal(["upper_body"], SecondLifeWearableCompositor.RegionsAffectedBy(definition, [], [SecondLifeAvatarTextureIndices.UpperShirt]));
    }

    [Fact]
    public void RegionFilteredComposeReturnsOnlyTheRequestedRegionsAndMatchesTheFullCompose()
    {
        var definition = SecondLifeAvatarGeometryBuilder.Definition;
        var weights = definition.ParametersById.Values.ToDictionary(parameter => parameter.Id, parameter => parameter.DefaultWeight);
        var wearables = new List<SecondLifeWearableInstance>
        {
            new(4, new Dictionary<int, LibFopSLop.Avalonia.World.WorldTextureAsset>(), new Dictionary<int, float> { [803] = 0.2f }),
        };

        var full = SecondLifeWearableCompositor.Compose(definition, wearables, weights, SecondLifeVisualParamSex.Female, 64);
        var partial = SecondLifeWearableCompositor.Compose(
            definition, wearables, weights, SecondLifeVisualParamSex.Female, 64, new HashSet<string> { "upper_body" }, parallel: true);
        var parallel = SecondLifeWearableCompositor.Compose(definition, wearables, weights, SecondLifeVisualParamSex.Female, 64, parallel: true);

        var region = Assert.Single(partial);
        Assert.Equal("upper_body", region.BodyRegion);
        Assert.Equal(full.Single(texture => texture.BodyRegion == "upper_body").Rgba, region.Rgba);
        Assert.Equal(full.Select(texture => texture.BodyRegion), parallel.Select(texture => texture.BodyRegion));
        Assert.All(full.Zip(parallel), pair => Assert.Equal(pair.First.Rgba, pair.Second.Rgba));
    }

    [Fact]
    public void CachedComposeMatchesTheFullComposeAcrossEditsAndReusesTheCollapsedTail()
    {
        var definition = SecondLifeAvatarGeometryBuilder.Definition;
        var weights = definition.ParametersById.Values.ToDictionary(parameter => parameter.Id, parameter => parameter.DefaultWeight);
        int Param(string name) => definition.ParametersById.Values.First(parameter => parameter.Name == name).Id;
        var shirtTexture = new LibFopSLop.Avalonia.World.WorldTextureAsset(
            Guid.NewGuid(), 4, 4, Enumerable.Range(0, 64).Select(index => (byte)(index * 37)).ToArray(), HasAlpha: true);
        var shirtWeights = new Dictionary<int, float> { [803] = 0.2f, [804] = 0.7f, [805] = 0.4f };
        var cache = new SecondLifeComposeCache();
        var lipstick = Param("Lipstick");
        var pigment = Param("Pigment");

        // A drag of one slider (shirt red), then lipstick, then skin pigment (the base layer), then the shirt texture away.
        var steps = new List<Action>
        {
            () => { },
            () => shirtWeights[803] = 0.3f,
            () => shirtWeights[803] = 0.45f,
            () => shirtWeights[803] = 0.9f,
            () => weights[lipstick] = 0.6f,
            () => weights[lipstick] = 0.8f,
            () => weights[lipstick] = 1f,
            () => weights[pigment] = 0.1f,
            () => weights[pigment] = 0.2f,
            () => weights[pigment] = 0.95f,
        };
        foreach (var step in steps)
        {
            step();
            var wearables = new List<SecondLifeWearableInstance>
            {
                new(4, new Dictionary<int, LibFopSLop.Avalonia.World.WorldTextureAsset> { [1] = shirtTexture }, new Dictionary<int, float>(shirtWeights)),
            };
            var full = SecondLifeWearableCompositor.Compose(definition, wearables, weights, SecondLifeVisualParamSex.Female, 64);
            var cached = SecondLifeWearableCompositor.Compose(definition, wearables, weights, SecondLifeVisualParamSex.Female, 64, parallel: true, cache: cache);
            Assert.Equal(full.Select(texture => texture.BodyRegion), cached.Select(texture => texture.BodyRegion));
            foreach (var (expected, actual) in full.Zip(cached))
            {
                // The collapsed map reassociates float products; a byte may round the other way.
                for (var index = 0; index < expected.Rgba.Length; index++)
                {
                    Assert.True(Math.Abs(expected.Rgba[index] - actual.Rgba[index]) <= 1, $"{expected.BodyRegion}[{index}] {expected.Rgba[index]} vs {actual.Rgba[index]}");
                }
            }
        }

        // Each slider's first step seeds; its next steps reuse the snapshot and tail.
        Assert.True(cache.Hits >= 4, $"hits {cache.Hits} seeds {cache.Seeds} full {cache.FullComposes}");
        Assert.True(cache.Seeds >= 3, $"seeds {cache.Seeds}");
    }

    [Fact]
    public void NumbersGoToAFileAndBack()
    {
        var host = new FakeHost();
        var editor = new AppearanceEditorViewModel(host);
        editor.SelectType(SecondLifeWearableTypes.Shape);
        editor.SetParam(33, 1.5f);
        var text = editor.WriteNumbers()!;
        Assert.Contains("<linden_genepool version=\"1.0\">", text);
        Assert.Contains("id=\"33\"", text);
        Assert.Contains("value=\"1.500\"", text);
        Assert.DoesNotContain("wearable=\"skin\"", text);

        editor.RevertCommand.Execute(null);
        Assert.False(editor.IsDirty);
        Assert.True(editor.LoadNumbers(text) > 50);
        Assert.Equal(1.5f, host.Previews[^1].Edits[ShapeItem].Parameters[33]);
        Assert.Equal(1.5f, editor.Sections[0].Params.Single(row => row.Id == 33).Value);
        // Only what differs from the saved shape is a change
        Assert.Equal(1.5f, Assert.Single(editor.EditedWearable(ShapeItem)!.Parameters, pair => pair.Key == 33).Value);
        editor.SetParam(33, 0.25f);
        Assert.False(editor.IsDirty);
    }

    [Fact]
    public void AFileCanChangeTheSexAndIsKeptWithinTheSliders()
    {
        var editor = new AppearanceEditorViewModel(new FakeHost());
        editor.SelectType(SecondLifeWearableTypes.Shape);
        // As the official viewer writes it, with the other wearables along
        Assert.Equal(2, editor.LoadNumbers("""
            <?xml version="1.0" encoding="US-ASCII" standalone="yes"?>
            <linden_genepool version="1.0">
            	<archetype name="???">
            		<!-- wearable: shape -->
            		<param id="80" name="male" display="Male" value="1.000" u8="255" type="unknown" wearable="shape" group="0"/>
            		<param id="33" name="Height" display="Height" value="99.000" u8="255" type="param_skeleton" wearable="shape" group="0"/>
            		<param id="111" name="Pigment" display="Pigment" value="0.500" u8="127" type="param_color" wearable="skin" group="0"/>
            		<param id="x" value="1"/>
            	</archetype>
            </linden_genepool>
            """));
        Assert.True(editor.IsMale);
        Assert.Equal(SecondLifeAvatarGeometryBuilder.Definition.ParametersById[33].MaxWeight, editor.Sections[0].Params.Single(row => row.Id == 33).Value);
    }

    [Theory]
    [InlineData("nonsense")]
    [InlineData("<linden_genepool><archetype><param id=\"111\" value=\"1\"/></archetype></linden_genepool>")]
    [InlineData("<!DOCTYPE a [<!ENTITY b \"c\">]><a>&b;</a>")]
    public void OtherFilesAreRefused(string text)
    {
        var editor = new AppearanceEditorViewModel(new FakeHost());
        editor.SelectType(SecondLifeWearableTypes.Shape);
        Assert.Throws<InvalidDataException>(() => editor.LoadNumbers(text));
        Assert.False(editor.IsDirty);
    }

    [Fact]
    public void NumbersOfAProtectedThingStayWhereTheyAre()
    {
        var editor = new AppearanceEditorViewModel(new FakeHost());
        Assert.True(editor.SelectItem(ShirtItem));
        Assert.False(editor.CanSaveNumbers);
        Assert.Null(editor.WriteNumbers());
        Assert.False(editor.CanLoadNumbers);
    }

    private sealed class FakeHost : IAppearanceEditorHost
    {
        private readonly List<SecondLifeWornWearable> _worn;

        public FakeHost()
        {
            _worn =
            [
                new SecondLifeWornWearable(
                    Guid.NewGuid(),
                    new InventoryItem(ShapeItem, Guid.NewGuid(), "My Shape", string.Empty, 13, 18, 0) { OwnerMask = 0x7FFFFFFF },
                    SecondLifeWearableTypes.Shape,
                    new SecondLifeWearable("My Shape", string.Empty, 0, new Dictionary<int, float> { [33] = 0.25f }, new Dictionary<int, Guid>())),
                new SecondLifeWornWearable(
                    Guid.NewGuid(),
                    new InventoryItem(ShirtItem, Guid.NewGuid(), "Shirt", string.Empty, 5, 18, 4) { OwnerMask = 0x8000 },
                    4,
                    new SecondLifeWearable("Shirt", string.Empty, 4, new Dictionary<int, float>(), new Dictionary<int, Guid>())),
            ];
        }

        public IReadOnlyList<SecondLifeWornWearable> WornWearables => _worn;

        public SecondLifeVisualParamSex SelfSex => SecondLifeVisualParamSex.Female;

        public List<(IReadOnlyDictionary<Guid, SecondLifeWearable> Edits, bool Geometry, bool Textures)> Previews { get; } = [];

        public List<(SecondLifeWornWearable Worn, SecondLifeWearable Edited, string Name)> Saves { get; } = [];

        public bool EndedSaved { get; private set; }

        public List<IReadOnlyCollection<int>?> ChangedParams { get; } = [];

        public List<IReadOnlyCollection<int>?> ChangedSlots { get; } = [];

        public HashSet<Guid> LocalTextures { get; } = [];

        public bool IsLocalTexture(Guid textureId) => LocalTextures.Contains(textureId);

        public List<int> Created { get; } = [];

        public int Begun { get; private set; }

        public List<(int Type, string? EditGroup)> CameraFocus { get; } = [];

        public void BeginAppearanceEditing() => Begun++;

        public List<Guid> ThumbnailRequests { get; } = [];

        public Task<global::Avalonia.Media.Imaging.Bitmap?> LoadTextureThumbnailAsync(Guid textureId, CancellationToken cancellationToken)
        {
            ThumbnailRequests.Add(textureId);
            return Task.FromResult<global::Avalonia.Media.Imaging.Bitmap?>(null);
        }

        public void FocusCustomizeCamera(int type, string? editGroup) => CameraFocus.Add((type, editGroup));

        public List<(int Parameter, float Weight)> HintRequests { get; } = [];

        public Task<global::Avalonia.Media.Imaging.Bitmap?> RenderParamHintAsync(int type, Guid itemId, string? editGroup, int parameterId, float weight, CancellationToken cancellationToken)
        {
            HintRequests.Add((parameterId, weight));
            return Task.FromResult<global::Avalonia.Media.Imaging.Bitmap?>(null);
        }

        public Task TakeOffWearableAsync(SecondLifeWornWearable worn)
        {
            _worn.Remove(worn);
            return Task.CompletedTask;
        }

        public Task<Guid> CreateWearableAsync(int type)
        {
            Created.Add(type);
            var itemId = Guid.NewGuid();
            var wearable = SecondLifeWearable.CreateNew(type, Guid.NewGuid());
            _worn.Add(new SecondLifeWornWearable(
                Guid.NewGuid(),
                new InventoryItem(itemId, Guid.NewGuid(), wearable.Name, string.Empty, type <= 3 ? 13 : 5, 18, 0) { OwnerMask = 0x7FFFFFFF },
                type,
                wearable));
            return Task.FromResult(itemId);
        }

        public void PreviewWearables(
            IReadOnlyDictionary<Guid, SecondLifeWearable> edits,
            bool geometry,
            bool textures,
            IReadOnlyCollection<int>? changedParams = null,
            IReadOnlyCollection<int>? changedSlots = null)
        {
            Previews.Add((edits, geometry, textures));
            ChangedParams.Add(changedParams);
            ChangedSlots.Add(changedSlots);
        }

        public Task SaveWearableAsync(SecondLifeWornWearable worn, SecondLifeWearable edited, string name)
        {
            Saves.Add((worn, edited, name));
            return Task.CompletedTask;
        }

        public Task SaveWearableAsAsync(SecondLifeWornWearable worn, SecondLifeWearable edited, string name)
        {
            Saves.Add((worn, edited, name));
            return Task.CompletedTask;
        }

        public void EndAppearanceEditing(bool saved)
        {
            EndedSaved = saved;
        }
    }
}
