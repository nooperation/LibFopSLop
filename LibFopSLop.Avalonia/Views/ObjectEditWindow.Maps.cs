using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Avalonia.World;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>The Texture tab's normal and specular maps, and choosing pictures and colours for a face (LLPanelFace).</summary>
    public partial class ObjectEditWindow
    {
        private static readonly Choice<int>[] s_alphaModes =
        [
            new("None", FaceMaps.ModeNone),
            new("Alpha blending", FaceMaps.ModeBlend),
            new("Alpha masking", FaceMaps.ModeMask),
            new("Emissive mask", FaceMaps.ModeEmissive),
        ];

        private ColorPickerWindow? _colorPicker;

        private void InitializeMaps()
        {
            AlphaModeBox.ItemsSource = s_alphaModes;
            Closed += (_, _) => _colorPicker?.Close(false);
        }

        private void SetMapsEditable(bool canModify)
        {
            Facts.SetCanChange(MapsFields, canModify);
            foreach (var button in new[]
            {
                PickTextureButton, BlankTextureButton, LocalTextureButton, ReplaceTextureButton, FaceColorButton,
                PickNormalMapButton, NoNormalMapButton, PickSpecularMapButton, NoSpecularMapButton, SpecularColorButton,
            })
            {
                button.IsEnabled = canModify;
            }

            ApplyMapsButton.IsEnabled = canModify && _mapsLoaded;
        }

        private bool _mapsLoaded;

        /// <summary>The face the map fields were filled for, and what they said then.</summary>
        private (Guid ObjectId, int Face, string Text) _mapsShown;

        private string MapsText()
            => string.Join('|', _numberFields.Where(field => IsMapField(field.Box)).Select(static field => field.Box.Text)
                .Append(NormalMapBox.Text).Append(SpecularMapBox.Text).Append(AlphaModeBox.SelectedIndex.ToString(CultureInfo.InvariantCulture)));

        private bool IsMapField(TextBox box) => MapsFields.IsLogicalAncestorOf(box);

        private async Task LoadMapsAsync(int face, ObjectSurfaceFace surface)
        {
            var objectId = _objectId;
            if (_mapsLoaded && _mapsShown.ObjectId == objectId && _mapsShown.Face == face && _mapsShown.Text != MapsText())
            {
                // Values typed here and not sent yet outlive applying the picture above
                return;
            }

            _mapsLoaded = false;
            ApplyMapsButton.IsEnabled = false;
            MapsStatusText.Show("Reading the maps…");
            var maps = await _owner!.LoadFaceMapsAsync(objectId, surface);
            if (objectId != _objectId || face != _loadedFace)
            {
                return;
            }

            if (maps is null)
            {
                MapsStatusText.Show("The region did not say which maps the face has.");
                return;
            }

            var material = maps.Material ?? LegacyMaterial.Default with { DiffuseAlphaMode = FaceMaps.UsualMode(maps.HasAlpha) };
            var shown = ShownRepeats(surface.TexGen);
            ShowAssetId(NormalMapBox, material.NormalMap);
            NormalRepeatXBox.Text = FormatShape(material.NormalRepeatX * shown);
            NormalRepeatYBox.Text = FormatShape(material.NormalRepeatY * shown);
            NormalOffsetXBox.Text = FormatShape(material.NormalOffsetX);
            NormalOffsetYBox.Text = FormatShape(material.NormalOffsetY);
            NormalRotationBox.Text = Format(float.RadiansToDegrees(material.NormalRotation));
            ShowAssetId(SpecularMapBox, material.SpecularMap);
            SpecularRepeatXBox.Text = FormatShape(material.SpecularRepeatX * shown);
            SpecularRepeatYBox.Text = FormatShape(material.SpecularRepeatY * shown);
            SpecularOffsetXBox.Text = FormatShape(material.SpecularOffsetX);
            SpecularOffsetYBox.Text = FormatShape(material.SpecularOffsetY);
            SpecularRotationBox.Text = Format(float.RadiansToDegrees(material.SpecularRotation));
            SpecularRedBox.Text = Format(material.SpecularRed);
            SpecularGreenBox.Text = Format(material.SpecularGreen);
            SpecularBlueBox.Text = Format(material.SpecularBlue);
            GlossinessBox.Text = Format(material.SpecularExponent);
            EnvironmentBox.Text = Format(material.EnvironmentIntensity);
            SelectChoice(AlphaModeBox, maps.HasAlpha ? material.DiffuseAlphaMode : FaceMaps.ModeNone);
            AlphaCutoffBox.Text = Format(material.AlphaMaskCutoff);
            AlphaModeBox.IsEnabled = maps.HasAlpha;
            AlphaCutoffBox.IsEnabled = maps.HasAlpha;
            _mapsLoaded = true;
            _mapsShown = (_objectId, face, MapsText());
            ApplyMapsButton.IsEnabled = _canModify;
            MapsStatusText.Show(_owner.Client?.Objects.GetPbrMaterialFaces(_objectId).Any(row => row.Face == face) == true
                ? "This face has a PBR material, which hides these maps in viewers that show PBR."
                : maps.HasAlpha
                    ? string.Empty
                    : "The texture has no alpha channel, so there is no transparency mode to choose.");
        }

        private async void OnApplyMapsClick(object? sender, RoutedEventArgs e)
        {
            if (_owner is null || _canModify == false || _mapsLoaded == false)
            {
                return;
            }

            WorkOutSums();
            if (TryReadPasteFace(out var face) == false)
            {
                return;
            }

            if (TryReadMaps(out var wanted, out var error) == false)
            {
                SetStatus(error ?? "Enter valid values for the maps.");
                return;
            }

            ApplyMapsButton.IsEnabled = false;
            SetStatus("Sending the maps…");
            var outcome = await _owner.ApplyFaceMapsAsync(_objectId, face, wanted);
            SetStatus(Describe(outcome, "Normal and shine maps"));
            if (outcome.Success)
            {
                _mapsLoaded = false;
            }
            else
            {
                ApplyMapsButton.IsEnabled = _canModify;
            }

            await LoadFaceAsync();
        }

        private bool TryReadMaps(out LegacyMaterial material, out string? error)
        {
            material = LegacyMaterial.Default;
            // Repeats up to 10000 as in panel_tools_texture.xml; stored times 10000 in 32 bits
            const float most = 10000;
            var shown = ShownRepeats(_faceValue?.TexGen ?? 0);
            if (TryReadGuid(NormalMapBox, out var normal, out error) == false
                || TryReadFloat(NormalRepeatXBox, "normal map scale S", -most, most, out var normalX, out error) == false
                || TryReadFloat(NormalRepeatYBox, "normal map scale T", -most, most, out var normalY, out error) == false
                || TryReadFloat(NormalOffsetXBox, "normal map offset S", -1, 1, out var normalOffsetX, out error) == false
                || TryReadFloat(NormalOffsetYBox, "normal map offset T", -1, 1, out var normalOffsetY, out error) == false
                || TryReadFloat(NormalRotationBox, "normal map rotation", -360, 360, out var normalRotation, out error) == false
                || TryReadGuid(SpecularMapBox, out var specular, out error) == false
                || TryReadFloat(SpecularRepeatXBox, "shine map scale S", -most, most, out var specularX, out error) == false
                || TryReadFloat(SpecularRepeatYBox, "shine map scale T", -most, most, out var specularY, out error) == false
                || TryReadFloat(SpecularOffsetXBox, "shine map offset S", -1, 1, out var specularOffsetX, out error) == false
                || TryReadFloat(SpecularOffsetYBox, "shine map offset T", -1, 1, out var specularOffsetY, out error) == false
                || TryReadFloat(SpecularRotationBox, "shine map rotation", -360, 360, out var specularRotation, out error) == false
                || TryReadByte(SpecularRedBox, "shine red", out var red, out error) == false
                || TryReadByte(SpecularGreenBox, "shine green", out var green, out error) == false
                || TryReadByte(SpecularBlueBox, "shine blue", out var blue, out error) == false
                || TryReadByte(GlossinessBox, "glossiness", out var glossiness, out error) == false
                || TryReadByte(EnvironmentBox, "environment", out var environment, out error) == false
                || TryReadByte(AlphaCutoffBox, "mask cutoff", out var cutoff, out error) == false)
            {
                return false;
            }

            material = new LegacyMaterial(
                normal,
                normalOffsetX,
                normalOffsetY,
                normalX / shown,
                normalY / shown,
                float.DegreesToRadians(normalRotation),
                specular,
                specularOffsetX,
                specularOffsetY,
                specularX / shown,
                specularY / shown,
                float.DegreesToRadians(specularRotation),
                red,
                green,
                blue,
                255,
                glossiness,
                environment,
                SelectedValue(AlphaModeBox, FaceMaps.ModeNone),
                cutoff);
            return true;
        }

        // ---- Dropped from the inventory ----------------------------------------------------------------------------

        internal Guid ObjectId => _objectId;

        internal bool IsShowingContents => _canModify && ContentTab.IsSelected;

        /// <summary>The field for a texture under the pointer.</summary>
        internal TextBox? TextureBoxAt(Visual at)
            => _canModify && at.FindAncestorOfType<TextBox>(includeSelf: true) is { } box && (box == TextureIdBox || box == NormalMapBox || box == SpecularMapBox)
                ? box
                : null;

        internal Task TakeTextureAsync(TextBox box, Guid texture, string name)
        {
            ShowAssetId(box, texture);
            SetStatus($"{name} is in the field; press {(box == TextureIdBox ? "Apply face" : "Apply maps")} to use it.");
            return Task.CompletedTask;
        }

        internal async Task NoteContentsDropAsync(string status)
        {
            await LoadPropertiesAsync();
            SetStatus(status);
        }

        // ---- Choosing pictures and colours -------------------------------------------------------------------------

        private void OnPickFaceTextureClick(object? sender, RoutedEventArgs e) => PickTexture(TextureIdBox, "Apply face");

        private void OnPickNormalMapClick(object? sender, RoutedEventArgs e) => PickTexture(NormalMapBox, "Apply maps");

        private void OnPickSpecularMapClick(object? sender, RoutedEventArgs e) => PickTexture(SpecularMapBox, "Apply maps");

        private void OnNoNormalMapClick(object? sender, RoutedEventArgs e) => ShowAssetId(NormalMapBox, Guid.Empty);

        private void OnNoSpecularMapClick(object? sender, RoutedEventArgs e) => ShowAssetId(SpecularMapBox, Guid.Empty);

        private void PickTexture(TextBox box, string button)
        {
            if (_owner is null)
            {
                return;
            }

            new InventoryItemPickerWindow(
                _owner,
                InventoryPickKind.Texture,
                assetId =>
                {
                    ShowAssetId(box, assetId);
                    SetStatus($"Picked a texture; press {button} to use it.");
                },
                CurrentName()).Show(this);
        }

        private void OnFaceColorClick(object? sender, RoutedEventArgs e) => PickColor(ColorRedBox, ColorGreenBox, ColorBlueBox, "Apply face");

        private void OnSpecularColorClick(object? sender, RoutedEventArgs e) => PickColor(SpecularRedBox, SpecularGreenBox, SpecularBlueBox, "Apply maps");

        /// <summary>The colour goes into the fields; nothing is sent before Apply.</summary>
        private void PickColor(TextBox red, TextBox green, TextBox blue, string button)
        {
            if (_owner is not { } owner)
            {
                return;
            }

            WorkOutSums();
            _colorPicker?.Close(false);
            static float Read(TextBox box) => byte.TryParse(box.Text, out var value) ? value / 255f : 1f;
            var picker = new ColorPickerViewModel(Read(red), Read(green), Read(blue), owner.CustomColorPalette, owner.ColorPickerApplyImmediately);
            picker.CustomPaletteChanged += palette => owner.CustomColorPalette = palette;
            picker.PipetteRequested += () => owner.BeginPipette(material => picker.ApplyPipette(material?.Color));
            picker.PipetteCancelled += owner.CancelPipette;
            var window = new ColorPickerWindow(picker);
            _colorPicker = window;
            window.Closed += (_, _) =>
            {
                if (picker.IsPipetteActive)
                {
                    owner.CancelPipette();
                }

                if (window.Accepted)
                {
                    red.Text = Format(SurfaceFields.PackGlow(picker.Red));
                    green.Text = Format(SurfaceFields.PackGlow(picker.Green));
                    blue.Text = Format(SurfaceFields.PackGlow(picker.Blue));
                    SetStatus($"Colour chosen; press {button} to use it.");
                }

                if (ReferenceEquals(_colorPicker, window))
                {
                    _colorPicker = null;
                }
            };
            window.Show(this);
        }
    }
}
