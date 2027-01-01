using System.Globalization;
using System.Numerics;
using Avalonia.Controls;
using Avalonia.Interactivity;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>The Features tab beyond light and flexible path, and copy and paste between parts (LLPanelVolume, LLPanelFace).</summary>
    public partial class ObjectEditWindow
    {
        // The official ranges: floater_tools.xml, panel Features
        private const float ProjectorMostFov = 3;
        private const float ProjectorMostFocus = 20;

        /// <summary>LLLightImageParams: a quarter turn wide, in focus, no ambiance (llprimitive.cpp:2191).</summary>
        private static readonly Vector3 s_projectorDefaults = new(MathF.PI / 2, 0, 0);

        private static readonly Choice<ObjectPhysicsShapeType>[] s_physicsShapes =
        [
            new("Prim", ObjectPhysicsShapeType.Primitive),
            new("Convex hull", ObjectPhysicsShapeType.ConvexHull),
            new("None", ObjectPhysicsShapeType.None),
        ];

        private static readonly Choice<bool>[] s_probeVolumes = [new("Ball", false), new("Box", true)];

        private static readonly Choice<byte>[] s_probeUpdates =
        [
            new("Surroundings", 0),
            new("Surroundings and people", SimReflectionProbeParams.Dynamic),
            new("Mirror", SimReflectionProbeParams.Mirror),
            new("Mirror with people", SimReflectionProbeParams.Mirror | SimReflectionProbeParams.Dynamic),
        ];

        private ObjectPhysicsSnapshot? _physics;

        private void RefreshProjectorAndProbe(WorldObjectSnapshot snapshot)
        {
            var image = snapshot.ExtraParams?.LightImage;
            var throws = image?.Direction ?? s_projectorDefaults;
            if (image is null)
            {
                AssetIds.Clear(ProjectorTextureBox);
            }
            else
            {
                ShowAssetId(ProjectorTextureBox, image.TextureId);
            }

            ProjectorFovBox.Text = Format(throws.X);
            ProjectorFocusBox.Text = Format(throws.Y);
            ProjectorAmbianceBox.Text = Format(throws.Z);

            var probe = snapshot.ExtraParams?.ReflectionProbe;
            ProbeEnabledCheck.IsChecked = probe is not null;
            SelectChoice(ProbeVolumeBox, probe is not null && (probe.Flags & SimReflectionProbeParams.BoxVolume) != 0);
            SelectChoice(ProbeUpdateBox, (byte)((probe?.Flags ?? 0) & (SimReflectionProbeParams.Dynamic | SimReflectionProbeParams.Mirror)));
            ProbeAmbianceBox.Text = Format(probe?.Ambiance ?? 0);
            ProbeNearClipBox.Text = Format(probe?.ClipDistance ?? 0);

            AnimatedMeshPanel.IsVisible = snapshot.ParentLocalId == 0 && IsMesh(snapshot);
            AnimatedMeshCheck.IsChecked = ((snapshot.ExtraParams?.ExtendedMesh?.Flags ?? 0) & SimExtendedMeshParams.AnimatedMeshEnabled) != 0;
        }

        private void SetFeaturesEditable(bool canModify)
        {
            var hasLight = canModify && _snapshot?.ExtraParams?.Light is not null;
            foreach (var box in new[] { ProjectorTextureBox, ProjectorFovBox, ProjectorFocusBox, ProjectorAmbianceBox })
            {
                Facts.SetCanChange(box, hasLight);
            }

            ProjectorPickButton.IsEnabled = hasLight;
            ProjectorNoneButton.IsEnabled = hasLight;
            ApplyProjectorButton.IsEnabled = hasLight;

            foreach (var box in new[] { FlexSoftnessBox, FlexForceXBox, FlexForceYBox, FlexForceZBox, PhysicsGravityBox, PhysicsFrictionBox, PhysicsDensityBox, PhysicsRestitutionBox })
            {
                Facts.SetCanChange(box, canModify);
            }

            var canFlex = canModify && _snapshot is { } part && (part.ExtraParams?.Flexible is not null || ObjectsClient.CanBeFlexible(part));
            Facts.SetCanChange(FlexibleEnabledCheck, canFlex);
            ApplyFlexibleButton.IsEnabled = canFlex;

            Facts.SetCanChange(PhysicsShapeBox, canModify);
            ApplyPhysicsButton.IsEnabled = canModify && _physics is not null;

            var canProbe = canModify && _snapshot is { } snapshot && IsMesh(snapshot) == false;
            Facts.SetCanChange(ProbeEnabledCheck, canProbe);
            Facts.SetCanChange(ProbeVolumeBox, canProbe);
            Facts.SetCanChange(ProbeUpdateBox, canProbe);
            Facts.SetCanChange(ProbeAmbianceBox, canProbe);
            Facts.SetCanChange(ProbeNearClipBox, canProbe);
            ApplyProbeButton.IsEnabled = canProbe && _snapshot?.ExtraParams?.ReflectionProbe is not null;
            Facts.SetCanChange(AnimatedMeshCheck, canModify);

            // The official viewer copies only from what may be modified
            CopyLightButton.IsEnabled = canModify;
            CopyFeaturesButton.IsEnabled = canModify;
            CopyFaceButton.IsEnabled = canModify;
            PasteLightButton.IsEnabled = canModify && _owner?.CopiedLight is not null;
            PasteFeaturesButton.IsEnabled = canModify && _owner?.CopiedFeatures is not null;
            PasteColorButton.IsEnabled = canModify && _owner?.CopiedFaces is not null;
            PasteTextureButton.IsEnabled = canModify && _owner?.CopiedFaces is not null;
        }

        private static bool IsMesh(WorldObjectSnapshot snapshot)
            => (snapshot.ExtraParams?.Sculpt?.SculptType & ObjectSculpt.TypeMask) == SculptTypeMesh;

        /// <summary>What a paste changes: all selected objects, or only the part when a linked part is being edited.</summary>
        private IReadOnlyList<Guid> PasteTargets()
            => _snapshot is { ParentLocalId: 0 } && _rootIds.Count > 0 ? _rootIds : [_objectId];

        private async Task LoadPhysicsAsync()
        {
            if (_owner is null || _objectId == Guid.Empty)
            {
                return;
            }

            var objectId = _objectId;
            _physics = null;
            ApplyPhysicsButton.IsEnabled = false;
            PhysicsHintText.Text = "Reading the physics values…";
            var (physics, error) = await _owner.LoadObjectPhysicsAsync(objectId);
            if (objectId != _objectId)
            {
                return;
            }

            _physics = physics;
            if (physics is null)
            {
                PhysicsHintText.Text = error;
                return;
            }

            SelectChoice(PhysicsShapeBox, physics.ShapeType);
            PhysicsGravityBox.Text = physics.GravityMultiplier is { } gravity ? Format(gravity) : string.Empty;
            PhysicsFrictionBox.Text = physics.Friction is { } friction ? Format(friction) : string.Empty;
            PhysicsDensityBox.Text = physics.Density is { } density ? Format(density) : string.Empty;
            PhysicsRestitutionBox.Text = physics.Restitution is { } restitution ? Format(restitution) : string.Empty;
            PhysicsHintText.Text = "Gravity -1 to 28, friction 0-255, density 1-22587 (in 100 kg/m³), restitution 0-1. An empty field stays as it is. Only a linked part can have the shape None.";
            ApplyPhysicsButton.IsEnabled = _canModify;
        }

        private async void OnApplyPhysicsClick(object? sender, RoutedEventArgs e)
        {
            WorkOutSums();
            if (_owner is null || _canModify == false)
            {
                return;
            }

            if (TryReadOptional(PhysicsGravityBox, "gravity", -1, 28, out var gravity, out var error) == false
                || TryReadOptional(PhysicsFrictionBox, "friction", 0, 255, out var friction, out error) == false
                || TryReadOptional(PhysicsDensityBox, "density", 1, 22587, out var density, out error) == false
                || TryReadOptional(PhysicsRestitutionBox, "restitution", 0, 1, out var restitution, out error) == false)
            {
                SetStatus(error ?? "Enter valid physics values.");
                return;
            }

            var change = new ObjectPhysicsChange(SelectedValue(PhysicsShapeBox, ObjectPhysicsShapeType.Primitive), density, friction, restitution, gravity);
            SetStatus(Describe(await _owner.ApplyObjectPhysicsAsync(_objectId, change), "Physics"));
            await LoadPhysicsAsync();
        }

        private void OnProjectorPickClick(object? sender, RoutedEventArgs e)
        {
            if (_owner is null)
            {
                return;
            }

            var window = new InventoryItemPickerWindow(
                _owner,
                InventoryPickKind.Texture,
                assetId =>
                {
                    ShowAssetId(ProjectorTextureBox, assetId);
                    SetStatus("Picked a texture; press Apply projector to use it.");
                },
                CurrentName());
            window.Show(this);
        }

        private async void OnProjectorNoneClick(object? sender, RoutedEventArgs e)
        {
            if (_owner is null || _canModify == false)
            {
                return;
            }

            SetStatus(Describe(await _owner.ApplyObjectProjectorAsync(_objectId, null), "No projector"));
            RefreshFromScene();
        }

        private async void OnApplyProjectorClick(object? sender, RoutedEventArgs e)
        {
            WorkOutSums();
            if (_owner is null || _canModify == false)
            {
                return;
            }

            if (TryReadGuid(ProjectorTextureBox, out var texture, out _) == false || texture == Guid.Empty)
            {
                SetStatus("Pick a texture for the projector first.");
                return;
            }

            if (TryReadFloat(ProjectorFovBox, "field of view", 0, ProjectorMostFov, out var fov, out var error) == false
                || TryReadFloat(ProjectorFocusBox, "focus", -ProjectorMostFocus, ProjectorMostFocus, out var focus, out error) == false
                || TryReadFloat(ProjectorAmbianceBox, "ambiance", 0, 1, out var ambiance, out error) == false)
            {
                SetStatus(error ?? "Enter valid projector values.");
                return;
            }

            SetStatus(Describe(await _owner.ApplyObjectProjectorAsync(_objectId, new ObjectLightImage(texture, new Vector3(fov, focus, ambiance))), "Projector"));
            RefreshFromScene();
        }

        private async void OnProbeEnabledChanged(object? sender, RoutedEventArgs e)
        {
            if (_refreshing || _owner is null || _canModify == false)
            {
                return;
            }

            if (ProbeEnabledCheck.IsChecked != true)
            {
                SetStatus(Describe(await _owner.ApplyObjectProbeAsync(_objectId, null), "No reflection probe"));
                RefreshFromScene();
                return;
            }

            // The official viewer's ReflectionProbeApplied question
            if (_owner.ConfirmAsync is not { } confirm
                || await confirm(
                    "Make this a reflection probe?",
                    "The part becomes an invisible, phantom ball or box as large as the probe. Its shape and look do not come back when you switch the probe off.") == false)
            {
                RefreshFromScene();
                return;
            }

            await ApplyProbeAsync();
            if (_owner.WorldSelectReflectionProbes == false)
            {
                SetStatus(StatusText.Text + " To select it later, switch on Select Reflection Probes in the Build menu.");
            }
        }

        private async void OnApplyProbeClick(object? sender, RoutedEventArgs e) => await ApplyProbeAsync();

        private async Task ApplyProbeAsync()
        {
            WorkOutSums();
            if (_owner is null || _canModify == false)
            {
                return;
            }

            if (TryReadFloat(ProbeAmbianceBox, "ambiance", 0, ObjectReflectionProbe.MaximumAmbiance, out var ambiance, out var error) == false
                || TryReadFloat(ProbeNearClipBox, "near clip", 0, ObjectReflectionProbe.MaximumClipDistance, out var nearClip, out error) == false)
            {
                SetStatus(error ?? "Enter valid probe values.");
                return;
            }

            var shows = SelectedValue(ProbeUpdateBox, (byte)0);
            var mirror = (shows & SimReflectionProbeParams.Mirror) != 0;
            // A mirror is always a box (llpanelvolume.cpp:1480)
            var probe = new ObjectReflectionProbe(ambiance, nearClip, mirror || SelectedValue(ProbeVolumeBox, false), (shows & SimReflectionProbeParams.Dynamic) != 0, mirror);
            SetStatus(Describe(await _owner.ApplyObjectProbeAsync(_objectId, probe), "Reflection probe"));
            RefreshFromScene();
        }

        private async void OnAnimatedMeshChanged(object? sender, RoutedEventArgs e)
        {
            if (_refreshing || _owner is null || _canModify == false)
            {
                return;
            }

            SetStatus(Describe(await _owner.SetAnimatedMeshAsync(_objectId, AnimatedMeshCheck.IsChecked == true), "Animated mesh"));
            RefreshFromScene();
        }

        private async void OnCopyFeaturesClick(object? sender, RoutedEventArgs e)
        {
            if (_owner is not null)
            {
                SetStatus(await _owner.CopyFeaturesAsync(_objectId));
                SetFeaturesEditable(_canModify);
            }
        }

        private async void OnPasteFeaturesClick(object? sender, RoutedEventArgs e)
        {
            if (_owner is not null && _canModify)
            {
                SetStatus("Pasting the features…");
                SetStatus(Describe(await _owner.PasteFeaturesAsync(PasteTargets()), "Features"));
                RefreshFromScene();
                await LoadPhysicsAsync();
            }
        }

        private void OnCopyLightClick(object? sender, RoutedEventArgs e)
        {
            if (_owner is not null)
            {
                SetStatus(_owner.CopyLight(_objectId));
                SetFeaturesEditable(_canModify);
            }
        }

        private async void OnPasteLightClick(object? sender, RoutedEventArgs e)
        {
            if (_owner is not null && _canModify)
            {
                SetStatus("Pasting the light…");
                SetStatus(Describe(await _owner.PasteLightAsync(PasteTargets()), "Light"));
                RefreshFromScene();
            }
        }

        private async void OnCopyFaceClick(object? sender, RoutedEventArgs e)
        {
            if (_owner is not null && TryReadPasteFace(out var face))
            {
                SetStatus(await _owner.CopyFacesAsync(_objectId, face));
                SetFeaturesEditable(_canModify);
            }
        }

        private async void OnPasteColorClick(object? sender, RoutedEventArgs e)
        {
            if (_owner is not null && _canModify && TryReadPasteFace(out var face))
            {
                SetStatus("Pasting the colour…");
                SetStatus(Describe(await _owner.PasteFaceColorsAsync(PasteTargets(), face), "Colour"));
                await LoadFaceAsync();
            }
        }

        private async void OnPasteTextureClick(object? sender, RoutedEventArgs e)
        {
            if (_owner is not null && _canModify && TryReadPasteFace(out var face))
            {
                SetStatus("Pasting the texture…");
                var outcome = await _owner.PasteFaceTexturesAsync(PasteTargets(), face);
                var left = outcome.Success ? _owner.CopiedFaces?.LeftOut ?? 0 : 0;
                SetStatus(Describe(outcome, "Texture") + (left == 0 || _owner.CopiedFromSamePart(PasteTargets()) ? string.Empty : $" {left} of the copied textures or materials stayed behind, because you may not copy them."));
                await LoadFaceAsync();
                await LoadPbrFaceAsync();
            }
        }

        /// <summary>The texture in the box in the place of the one the loaded face has, on every part of the selected objects.</summary>
        private async void OnReplaceTextureClick(object? sender, RoutedEventArgs e)
        {
            if (_owner is not { } owner || _canModify == false || _faceValue is not { } face)
            {
                return;
            }

            if (TryReadGuid(TextureIdBox, out var textureId, out var error) == false)
            {
                SetStatus(error ?? "Choose a texture first.");
                return;
            }

            if (textureId == face.TextureId)
            {
                SetStatus("Choose the new texture first. The one above is what the face has now.");
                return;
            }

            ReplaceTextureButton.IsEnabled = false;
            try
            {
                SetStatus("Replacing the texture…");
                SetStatus(await owner.ReplaceTextureInObjectsAsync(PasteTargets(), face.TextureId, textureId));
                await LoadFaceAsync();
            }
            finally
            {
                ReplaceTextureButton.IsEnabled = _canModify;
            }
        }

        /// <summary>The face in the box, or null for all of them.</summary>
        private bool TryReadPasteFace(out int? face)
        {
            face = null;
            if (EveryFaceCheck.IsChecked == true)
            {
                return true;
            }

            if (TryReadFace(FaceBox.Text, out var one, out var error) == false)
            {
                SetStatus(error ?? "Enter a valid face.");
                return false;
            }

            face = one;
            return true;
        }

        private static bool TryReadOptional(TextBox box, string label, float minimum, float maximum, out float? value, out string? error)
        {
            value = null;
            error = null;
            if (string.IsNullOrWhiteSpace(box.Text))
            {
                return true;
            }

            if (TryReadFloat(box, label, minimum, maximum, out var read, out error) == false)
            {
                return false;
            }

            value = read;
            return true;
        }
    }
}
