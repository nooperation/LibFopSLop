using System.Globalization;
using System.Numerics;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Avalonia.World;
using LibFopSLop.Client;
using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>
    /// The build floater's Object/Features/Texture/Contents/General panels in one scoped window.
    /// The Object tab sends the official MultipleObjectUpdate path (one absolute transform for a
    /// single root, a shared delta for a Shift selection); the other tabs edit the focused root.
    /// Fields are read-only when any selected root lacks effective modify rights, matching the
    /// official floater's disabled controls. Everything is exposed through AutomationProperties so
    /// agents can drive and verify it through UI Automation.
    /// </summary>
    public partial class ObjectEditWindow : Window
    {
        private sealed record Choice<T>(string Label, T Value)
        {
            public override string ToString() => Label;
        }

        private static readonly Choice<ObjectClickAction>[] s_clickActions =
        [
            new("Touch (default)", ObjectClickAction.Touch),
            new("Sit on object", ObjectClickAction.Sit),
            new("Buy object", ObjectClickAction.Buy),
            new("Pay object", ObjectClickAction.Pay),
            new("Open", ObjectClickAction.Open),
            new("Zoom", ObjectClickAction.Zoom),
            new("Ignore object", ObjectClickAction.Ignore),
            new("None", ObjectClickAction.Disabled),
        ];

        private static readonly Choice<ObjectMaterial>[] s_materials =
        [
            new("Stone", ObjectMaterial.Stone),
            new("Metal", ObjectMaterial.Metal),
            new("Glass", ObjectMaterial.Glass),
            new("Wood", ObjectMaterial.Wood),
            new("Flesh", ObjectMaterial.Flesh),
            new("Plastic", ObjectMaterial.Plastic),
            new("Rubber", ObjectMaterial.Rubber),
            new("Light", ObjectMaterial.Light),
        ];

        private static readonly Choice<PrimitiveKind>[] s_kinds =
        [
            new("Cube", PrimitiveKind.Cube),
            new("Cylinder", PrimitiveKind.Cylinder),
            new("Prism", PrimitiveKind.Prism),
            new("Sphere", PrimitiveKind.Sphere),
            new("Torus", PrimitiveKind.Torus),
            new("Tube", PrimitiveKind.Tube),
            new("Ring", PrimitiveKind.Ring),
            new("Sculpted", SculptedKind),
        ];

        // The Sculpted base type (MI_SCULPT) is not a preset volume: it switches the prim to a sculpt entry.
        private const PrimitiveKind SculptedKind = (PrimitiveKind)255;
        private const byte SculptTypeMesh = 5;

        // LLPanelObject's "sculpt type control" entries (Sphere, Torus, Plane, Cylinder); None shows as Plane.
        private static readonly Choice<byte>[] s_sculptStitching =
        [
            new("Sphere", 1),
            new("Torus", 2),
            new("Plane", 3),
            new("Cylinder", 4),
        ];

        private static readonly Choice<int>[] s_holeShapes =
        [
            new("Same as profile", 0),
            new("Circle", 1),
            new("Square", 2),
            new("Triangle", 3),
        ];

        private static readonly Choice<byte>[] s_shiny =
        [
            new("None", 0),
            new("Low", 1),
            new("Medium", 2),
            new("High", 3),
        ];

        private static readonly Choice<byte>[] s_bump =
        [
            new("None", 0),
            new("Brightness", 1),
            new("Darkness", 2),
            new("Brightness and darkness", 3),
        ];

        private static readonly Choice<byte>[] s_mapping =
        [
            new("Default", 0),
            new("Planar", 1),
        ];

        private static readonly Choice<PbrTextureState>[] s_pbrTextureStates =
        [
            new("Inherit (base)", PbrTextureState.Inherit),
            new("None (clear)", PbrTextureState.None),
            new("Texture", PbrTextureState.Texture),
        ];

        private static readonly Choice<PbrAlphaMode>[] s_pbrAlphaModes =
        [
            new("Opaque", PbrAlphaMode.Opaque),
            new("Blend", PbrAlphaMode.Blend),
            new("Mask", PbrAlphaMode.Mask),
        ];

        private readonly MainViewModel? _owner;
        private Guid _objectId;
        private string _name = string.Empty;
        private IReadOnlyList<Guid> _rootIds = [];
        private WorldObjectSnapshot? _snapshot;
        private ObjectProperties? _properties;
        private ObjectSurfaceFace? _faceValue;
        private int _loadedFace = -1;
        private PbrMaterialOverride? _pbrMaterial;
        private int _pbrLoadedFace = -1;
        private bool _canMove;
        private bool _canModify;
        private bool _ownedByYou;
        private bool _refreshing;
        private int _landImpactRequest;
        private string? _landImpactInFlight;
        private string? _landImpactLoadedKey;
        private int _landImpactLoadedValue;

        /// <summary>The last land-impact line shown, for diagnostics: (roots, land impact or null while unknown).</summary>
        internal (int Objects, int? LandImpact) LandImpactState { get; private set; }
        private Guid _ownerId;
        private Guid _creatorId;
        private readonly Dictionary<Guid, string> _residentNames = [];

        public ObjectEditWindow()
        {
            InitializeComponent();
            ClickActionBox.ItemsSource = s_clickActions;
            MaterialBox.ItemsSource = s_materials;
            KindBox.ItemsSource = s_kinds;
            SculptStitchBox.ItemsSource = s_sculptStitching;
            ShapeHoleShapeBox.ItemsSource = s_holeShapes;
            ShinyBox.ItemsSource = s_shiny;
            BumpBox.ItemsSource = s_bump;
            MappingBox.ItemsSource = s_mapping;
            PhysicsShapeBox.ItemsSource = s_physicsShapes;
            ProbeVolumeBox.ItemsSource = s_probeVolumes;
            ProbeUpdateBox.ItemsSource = s_probeUpdates;
            PbrAlphaModeBox.ItemsSource = s_pbrAlphaModes;
            PbrBaseColorTextureStateBox.ItemsSource = s_pbrTextureStates;
            PbrNormalTextureStateBox.ItemsSource = s_pbrTextureStates;
            PbrMetallicTextureStateBox.ItemsSource = s_pbrTextureStates;
            PbrEmissiveTextureStateBox.ItemsSource = s_pbrTextureStates;
            InitializeMaps();
            InitializeNumberFields();
            Opened += async (_, _) =>
            {
                RefreshFromScene();
                await LoadPropertiesAsync();
                await LoadFaceAsync();
                await LoadPbrFaceAsync();
                await LoadPhysicsAsync();
            };
        }

        public ObjectEditWindow(
            MainViewModel owner,
            Guid objectId,
            string name,
            IReadOnlyList<Guid>? rootIds = null)
            : this()
        {
            _owner = owner;
            _objectId = objectId;
            _name = name;
            _rootIds = NormalizeRoots(objectId, rootIds);
            GroupPanel.GroupChanged += (_, _) => _ = LoadPropertiesAsync();
        }

        private void OnObjectWeightsClick(object? sender, RoutedEventArgs e) => (Owner as MainWindow)?.ShowObjectWeights(_rootIds);

        public void UpdateTargets(Guid objectId, string name, IReadOnlyList<Guid>? rootIds)
        {
            _objectId = objectId;
            _name = name;
            _rootIds = NormalizeRoots(objectId, rootIds);
            (Owner as MainWindow)?.OpenObjectWeightsWindow?.Weights?.SetRoots(_rootIds);
            _properties = null;
            _faceValue = null;
            _loadedFace = -1;
            _pbrMaterial = null;
            _pickedPbrMaterial = Guid.Empty;
            _pbrLoadedFace = -1;
            if (_owner is not null)
            {
                RefreshFromScene();
                _ = LoadPropertiesAsync();
                _ = LoadFaceAsync();
                _ = LoadPbrFaceAsync();
                _ = LoadMediaAsync();
                _ = LoadPhysicsAsync();
            }
        }

        /// <summary>
        /// Opens the Texture tab on a face picked with the Select Face tool, like LLToolFace's
        /// double-click showing the build floater's Texture panel for the selected texture entry.
        /// </summary>
        /// <summary>menu_object.xml "Edit PBR material": bring the PBR tab forward.</summary>
        public void SelectPbrTab()
        {
            foreach (var item in EditTabs.Items)
            {
                if (item is TabItem { Header: "PBR" } tab)
                {
                    EditTabs.SelectedItem = tab;
                    return;
                }
            }
        }

        public void ApplySelectedFace(int faceIndex)
        {
            if (faceIndex < 0)
            {
                return;
            }

            var text = faceIndex.ToString(CultureInfo.InvariantCulture);
            FaceBox.Text = text;
            PbrFaceBox.Text = text;
            EditTabs.SelectedIndex = 2;
            if (_owner is not null)
            {
                _ = LoadFaceAsync();
                _ = LoadPbrFaceAsync();
                _ = LoadMediaAsync();
            }
        }

        private ObjectPositionSpace PositionSpaceOf(WorldObjectSnapshot snapshot)
        {
            if (snapshot.ParentLocalId == 0)
            {
                return ObjectPositionSpace.Region;
            }

            return _owner?.IsWornRoot(snapshot) == true ? ObjectPositionSpace.AttachmentPoint : ObjectPositionSpace.Linkset;
        }

        private int WornPointOf(WorldObjectSnapshot snapshot)
        {
            return _owner?.RenderScene.TryGetObject(snapshot.Id, out var current) == true ? current?.AttachmentPoint ?? 0 : 0;
        }

        private (TextBox X, TextBox Y, TextBox Z) VectorBoxes(object? sender)
        {
            return ((sender as Control)?.Tag as string) switch
            {
                "rotation" => (RotationXBox, RotationYBox, RotationZBox),
                "size" => (ScaleXBox, ScaleYBox, ScaleZBox),
                _ => (PositionXBox, PositionYBox, PositionZBox),
            };
        }

        /// <summary>LLPanelObject::onCopyPos/onCopySize/onCopyRot: the row as a vector on the clipboard.</summary>
        private async void OnCopyVectorClick(object? sender, RoutedEventArgs e)
        {
            var (x, y, z) = VectorBoxes(sender);
            var text = ObjectTransformFields.FormatVector(x.Text, y.Text, z.Text);
            if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
            {
                await clipboard.SetTextAsync(text);
                SetStatus($"Copied {text}.");
            }
        }

        /// <summary>
        /// LLPanelObject::onPastePos/onPasteSize/onPasteRot, which also apply at once. The value comes from the system
        /// clipboard, so one copied from a script or another viewer works too.
        /// </summary>
        private async void OnPasteVectorClick(object? sender, RoutedEventArgs e)
        {
            var (x, y, z) = VectorBoxes(sender);
            var text = TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard ? await clipboard.TryGetTextAsync() : null;
            if (ObjectTransformFields.TryParseVector(text, out var value) == false)
            {
                SetStatus("The clipboard does not hold a vector such as <1, 2, 3>.");
                return;
            }

            x.Text = FormatTransform(value.X);
            y.Text = FormatTransform(value.Y);
            z.Text = FormatTransform(value.Z);
            OnApplyClick(sender, e);
        }

        private async void OnCopyTransformClick(object? sender, RoutedEventArgs e)
        {
            if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
            {
                await clipboard.SetTextAsync(ObjectTransformFields.FormatTransform(
                    ObjectTransformFields.FormatVector(PositionXBox.Text, PositionYBox.Text, PositionZBox.Text),
                    ObjectTransformFields.FormatVector(RotationXBox.Text, RotationYBox.Text, RotationZBox.Text),
                    ObjectTransformFields.FormatVector(ScaleXBox.Text, ScaleYBox.Text, ScaleZBox.Text)));
                SetStatus("Copied position, rotation and size.");
            }
        }

        private async void OnPasteTransformClick(object? sender, RoutedEventArgs e)
        {
            var text = TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard ? await clipboard.TryGetTextAsync() : null;
            if (ObjectTransformFields.TryParseTransform(text, out var position, out var rotation, out var size) == false)
            {
                SetStatus("The clipboard does not hold a position, a rotation and a size.");
                return;
            }

            foreach (var (box, value) in new[]
            {
                (PositionXBox, position.X), (PositionYBox, position.Y), (PositionZBox, position.Z),
                (RotationXBox, rotation.X), (RotationYBox, rotation.Y), (RotationZBox, rotation.Z),
                (ScaleXBox, size.X), (ScaleYBox, size.Y), (ScaleZBox, size.Z),
            })
            {
                box.Text = FormatTransform(value);
            }

            OnApplyClick(sender, e);
        }

        private void RefreshFromScene()
        {
            if (_owner is null)
            {
                SetStatus("Not connected.");
                _canMove = false;
                _canModify = false;
                _ownedByYou = false;
                SetEditable();
                return;
            }

            var observed = _owner.Client?.Objects.GetObserved() ?? [];
            var byId = observed.ToDictionary(snapshot => snapshot.Id);
            byId.TryGetValue(_objectId, out var anchor);
            _snapshot = anchor;
            if (anchor is not { } snapshot)
            {
                TargetText.Text = _name;
                InfoText.Text = "The object is no longer observed in this region.";
                _canMove = false;
                _canModify = false;
                _ownedByYou = false;
                SetEditable();
                SetStatus("Refresh the selection and try Edit again.");
                return;
            }

            var displayName = DisplayNameOf(snapshot, _name);
            var prims = snapshot.LinksetPrimCount;
            var observedRoots = new List<WorldObjectSnapshot>(_rootIds.Count);
            foreach (var id in _rootIds)
            {
                if (byId.TryGetValue(id, out var candidate) && candidate.Pcode != 47)
                {
                    observedRoots.Add(candidate);
                }
            }

            var missing = _rootIds.Count - observedRoots.Count;
            var activeGroupId = _owner.Client?.Groups.ActiveGroup?.GroupId ?? Guid.Empty;
            var permissions = ObjectEditPermissions.Combine(
                observedRoots,
                _properties,
                _owner.SelfId,
                activeGroupId);
            var complete = missing == 0 && observedRoots.Count == _rootIds.Count;
            _canMove = complete && permissions.CanMove;
            _canModify = complete && permissions.CanModify;
            _ownedByYou = complete && permissions.OwnedByYou;

            if (_rootIds.Count > 1)
            {
                TargetText.Text = $"{observedRoots.Count} selected object{(observedRoots.Count == 1 ? string.Empty : "s")}";
                InfoText.Text =
                    $"Anchor {displayName} ({_objectId:D}) · local ID {snapshot.LocalId}"
                    + (prims is { } count ? $" · {count} prim{(count == 1 ? string.Empty : "s")}" : string.Empty)
                    + $" · {_rootIds.Count} root{(_rootIds.Count == 1 ? string.Empty : "s")} selected"
                    + " · transforms use the anchor's delta on every root; other tabs edit the anchor.";
            }
            else
            {
                TargetText.Text = displayName;
                var kind = PositionSpaceOf(snapshot) switch
                {
                    ObjectPositionSpace.AttachmentPoint =>
                        $"Worn on {AttachmentPoints.DisplayName((AttachmentPoint)WornPointOf(snapshot))} (position is the offset from that point)",
                    ObjectPositionSpace.Linkset => "Linked part (position is the offset from its root)",
                    _ => "Linkset root",
                };
                InfoText.Text =
                    $"{kind} · {_objectId:D} · local ID {snapshot.LocalId}"
                    + (prims is { } count ? $" · {count} prim{(count == 1 ? string.Empty : "s")}" : string.Empty);
            }

            PermissionText.Text = missing > 0
                ? $"{missing} selected root{(missing == 1 ? " is" : "s are")} no longer observed; the editor is read-only."
                : PermissionSummary(_rootIds.Count > 1 ? $"all {observedRoots.Count} selected roots" : "this object");

            var position = snapshot.Position ?? Vector3.Zero;
            var rotation = snapshot.Rotation ?? Quaternion.Identity;
            var scale = snapshot.Scale ?? Vector3.One;
            PositionXBox.Text = FormatTransform(position.X);
            PositionYBox.Text = FormatTransform(position.Y);
            PositionZBox.Text = FormatTransform(position.Z);
            var euler = SecondLifeRotation.ToDisplayEulerDegrees(rotation);
            RotationXBox.Text = FormatTransform(euler.X);
            RotationYBox.Text = FormatTransform(euler.Y);
            RotationZBox.Text = FormatTransform(euler.Z);
            ScaleXBox.Text = FormatTransform(scale.X);
            ScaleYBox.Text = FormatTransform(scale.Y);
            ScaleZBox.Text = FormatTransform(scale.Z);

            RefreshObjectOptions(snapshot);
            RefreshFeatures(snapshot);
            RefreshIdentity(snapshot);
            SetEditable();
            var way = observedRoots.Count == 2 ? ObjectDistance.Between(observedRoots[0], observedRoots[1]) : null;
            DistanceText.IsVisible = way is not null;
            DistanceText.Text = way is { } known ? ObjectDistance.Describe(known) : string.Empty;
            _ = LoadLandImpactAsync(observedRoots);
        }

        private string DescribeRoom() => _owner?.CurrentParcel is { } parcel
            ? ObjectWeightsViewModel.DescribeRoom(parcel.SimWideTotalPrims, parcel.SimWideMaxPrims, _owner.RegionObjectCapacity)
            : string.Empty;

        /// <summary>
        /// The build floater's "[OBJ_COUNT] objects selected, land impact [LAND_IMPACT]" line (llfloatertools.cpp:484-544):
        /// the sum of each selected non-attachment root's linkset resource cost from GetObjectCost
        /// (LLObjectSelection::getSelectedLinksetCost, llselectmgr.cpp:8069-8096), truncated to an integer. It is
        /// re-read on every refresh, which follows each edit, as the official cost goes stale on full updates.
        /// </summary>
        private async Task LoadLandImpactAsync(IReadOnlyList<WorldObjectSnapshot> observedRoots)
        {
            var count = observedRoots.Count;
            var label = $"{count} object{(count == 1 ? string.Empty : "s")} selected";
            var roots = new List<Guid>(count);
            var keyBuilder = new System.Text.StringBuilder();
            foreach (var root in observedRoots)
            {
                // Attachments have no land impact (getSelectedLinksetCost skips isAttachment()).
                if (root.ParentLocalId == 0)
                {
                    roots.Add(root.Id);
                    // The official cost goes stale on full object updates; the observed fields that change land
                    // impact (prim count, size, shape) stand in for that, so plain refreshes reuse the answer.
                    keyBuilder.Append(root.Id).Append(':').Append(root.LinksetPrimCount).Append(':')
                        .Append(root.Scale).Append(':').Append(root.Kind).Append(';');
                }
            }

            var key = keyBuilder.ToString();
            if (key.Length > 0 && key == _landImpactInFlight)
            {
                return;
            }

            if (key.Length > 0 && key == _landImpactLoadedKey)
            {
                LandImpactState = (count, _landImpactLoadedValue);
                LandImpactText.Text = $"{label}, land impact {_landImpactLoadedValue.ToString(CultureInfo.CurrentCulture)}{DescribeRoom()}";
                return;
            }

            var request = ++_landImpactRequest;

            if (_owner?.Client is not { } client || roots.Count == 0)
            {
                LandImpactState = (count, roots.Count == 0 ? 0 : null);
                LandImpactText.Text = roots.Count == 0 ? $"{label}, land impact 0" : label + DescribeRoom();
                return;
            }

            LandImpactState = (count, null);
            LandImpactText.Text = $"{label}, land impact …";
            _landImpactInFlight = key;
            try
            {
                var total = 0f;
                for (var start = 0; start < roots.Count; start += 16)
                {
                    var chunk = roots.GetRange(start, Math.Min(16, roots.Count - start));
                    var costs = await client.Objects.GetServerCostsAsync(chunk);
                    foreach (var cost in costs)
                    {
                        if (chunk.Contains(cost.ObjectId))
                        {
                            total += cost.LinkedSetResourceCost;
                        }
                    }
                }

                if (request != _landImpactRequest)
                {
                    return;
                }

                var impact = (int)total;
                _landImpactLoadedKey = key;
                _landImpactLoadedValue = impact;
                LandImpactState = (count, impact);
                DiagnosticsHub.Record("object-edit", "Selection land impact loaded.", new
                {
                    objects = count,
                    roots,
                    linksetCost = total,
                    landImpact = impact,
                });
                LandImpactText.Text = $"{label}, land impact {impact.ToString(CultureInfo.CurrentCulture)}{DescribeRoom()}";
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                if (request == _landImpactRequest)
                {
                    LandImpactText.Text = $"{label}, land impact unavailable ({exception.Message})";
                    DiagnosticsHub.Record("object-edit", "Selection land impact failed.", new { objects = count, error = exception.Message });
                }
            }
            finally
            {
                if (request == _landImpactRequest)
                {
                    _landImpactInFlight = null;
                }
            }
        }

        private void RefreshObjectOptions(WorldObjectSnapshot snapshot)
        {
            _refreshing = true;
            try
            {
                var locked = _properties is { } properties
                    ? (properties.OwnerMask & (uint)ObjectPermissionBits.Move) == 0
                    : _ownedByYou && snapshot.Flags.HasFlag(ObjectFlags.CanMove) == false;
                LockedCheck.IsChecked = locked;
                Facts.SetCanChange(LockedCheck, _ownedByYou);
                PhysicalCheck.IsChecked = snapshot.Flags.HasFlag(ObjectFlags.Physics);
                TemporaryCheck.IsChecked = snapshot.Flags.HasFlag(ObjectFlags.Temporary);
                PhantomCheck.IsChecked = snapshot.Flags.HasFlag(ObjectFlags.Phantom);
                SearchCheck.IsChecked = snapshot.Flags.HasFlag(ObjectFlags.IncludeInSearch);
                SelectChoice(ClickActionBox, snapshot.ClickAction ?? ObjectClickAction.Touch);
                SelectChoice(MaterialBox, snapshot.Material ?? ObjectMaterial.Wood);
                // llpanelobject.cpp:630: a prim with a sculpt entry shows the Sculpted base type.
                SelectChoice(KindBox, snapshot.ExtraParams?.Sculpt is not null ? SculptedKind : snapshot.Kind ?? PrimitiveKind.Cube);
            }
            finally
            {
                _refreshing = false;
            }
        }

        private void RefreshFeatures(WorldObjectSnapshot snapshot)
        {
            _refreshing = true;
            try
            {
                var light = snapshot.ExtraParams?.Light;
                LightEnabledCheck.IsChecked = light is not null;
                LightRedBox.Text = Format((byte)(light?.Red ?? 255));
                LightGreenBox.Text = Format((byte)(light?.Green ?? 255));
                LightBlueBox.Text = Format((byte)(light?.Blue ?? 255));
                LightAlphaBox.Text = Format((byte)(light?.Alpha ?? 128));
                LightRadiusBox.Text = Format(light?.Radius ?? 10);
                LightCutoffBox.Text = Format(light?.Cutoff ?? 45);
                LightFalloffBox.Text = Format(light?.Falloff ?? 0.75f);

                var flexible = snapshot.ExtraParams?.Flexible;
                FlexibleEnabledCheck.IsChecked = flexible is not null;
                FlexTensionBox.Text = Format(flexible?.Tension ?? 1);
                FlexAirFrictionBox.Text = Format(flexible?.AirFriction ?? 0);
                FlexGravityBox.Text = Format(flexible?.Gravity ?? 0);
                FlexWindBox.Text = Format(flexible?.WindSensitivity ?? 0);
                FlexSoftnessBox.Text = (flexible?.SimulateLod ?? 2).ToString(CultureInfo.InvariantCulture);
                FlexForceXBox.Text = Format(flexible?.UserForce.X ?? 0);
                FlexForceYBox.Text = Format(flexible?.UserForce.Y ?? 0);
                FlexForceZBox.Text = Format(flexible?.UserForce.Z ?? 0);
                RefreshProjectorAndProbe(snapshot);

                var sculpt = snapshot.ExtraParams?.Sculpt;
                SculptPanel.IsVisible = sculpt is not null;
                if (sculpt is not null)
                {
                    var stitching = (byte)(sculpt.SculptType & ObjectSculpt.TypeMask);
                    ShowAssetId(SculptTextureBox, sculpt.TextureId);
                    SelectChoice(SculptStitchBox, stitching is >= 1 and <= 4 ? stitching : (byte)3);
                    SculptMirrorCheck.IsChecked = (sculpt.SculptType & ObjectSculpt.MirrorFlag) != 0;
                    SculptInvertCheck.IsChecked = (sculpt.SculptType & ObjectSculpt.InvertFlag) != 0;
                    SculptHintText.Text = stitching == SculptTypeMesh
                        ? "A mesh object: only Inside out can change (llpanelobject.cpp:1124-1136)."
                        : "Stitching, Mirror and Inside out apply with the texture. A local texture is seen only in this viewer.";
                }

                var shape = snapshot.Shape;
                ShapeCutBeginBox.Text = FormatShape(shape is { } cut ? ObjectShapeParameterConversion.CutBegin(cut) : 0f);
                ShapeCutEndBox.Text = FormatShape(shape is { } cutEnd ? ObjectShapeParameterConversion.CutEnd(cutEnd) : 1f);
                ShapeSliceBeginBox.Text = FormatShape(shape is { } slice ? ObjectShapeParameterConversion.SliceBegin(slice) : 0f);
                ShapeSliceEndBox.Text = FormatShape(shape is { } sliceEnd ? ObjectShapeParameterConversion.SliceEnd(sliceEnd) : 1f);
                ShapeHollowBox.Text = FormatShape(shape is { } hollow ? ObjectShapeParameterConversion.Hollow(hollow) : 0f);
                ShapeTwistBeginBox.Text = FormatShape(shape is { } twistBegin ? ObjectShapeParameterConversion.TwistBeginDegrees(twistBegin) : 0f);
                ShapeTwistBox.Text = FormatShape(shape is { } twist ? ObjectShapeParameterConversion.TwistDegrees(twist) : 0f);
                ShapeTaperXBox.Text = FormatShape(shape is { } taperX ? ObjectShapeParameterConversion.TaperX(taperX) : 0f);
                ShapeTaperYBox.Text = FormatShape(shape is { } taperY ? ObjectShapeParameterConversion.TaperY(taperY) : 0f);
                ShapeShearXBox.Text = FormatShape(shape is { } shearX ? ObjectShapeParameterConversion.ShearX(shearX) : 0f);
                ShapeShearYBox.Text = FormatShape(shape is { } shearY ? ObjectShapeParameterConversion.ShearY(shearY) : 0f);
                ShapeHoleSizeXBox.Text = FormatShape(shape is { } holeX
                    ? ObjectShapeParameterConversion.DisplayScaleX(holeX, snapshot.Kind)
                    : 1f);
                ShapeHoleSizeYBox.Text = FormatShape(shape is { } holeY
                    ? ObjectShapeParameterConversion.DisplayScaleY(holeY, snapshot.Kind)
                    : 1f);
                var scaleLabel = ObjectShapeParameterConversion.ScaleIsTopSize(snapshot.Kind)
                    ? "Top size"
                    : snapshot.Kind == PrimitiveKind.Sphere ? "Dimple" : "Hole size";
                ShapeScaleXLabel.Text = $"{scaleLabel} X";
                ShapeScaleYLabel.Text = $"{scaleLabel} Y";
                ShapeRevolutionsBox.Text = FormatShape(shape is { } revolutions ? ObjectShapeParameterConversion.Revolutions(revolutions) : 1f);
                ShapeSkewBox.Text = FormatShape(shape is { } skew ? ObjectShapeParameterConversion.Skew(skew) : 0f);
                ShapeRadiusOffsetBox.Text = FormatShape(shape is { } radius ? ObjectShapeParameterConversion.RadiusOffset(radius) : 0f);
                SelectChoice(ShapeHoleShapeBox, shape is { } holeShape ? ObjectShapeParameterConversion.HoleShape(holeShape) : 0);
                ShapeProfileCurveText.Text = shape is { } profile ? $"0x{profile.ProfileCurve:X2}" : "—";
                ShapePathCurveText.Text = shape is { } path ? $"0x{path.PathCurve:X2}" : "—";
            }
            finally
            {
                _refreshing = false;
            }
        }

        private void RefreshIdentity(WorldObjectSnapshot snapshot)
        {
            var name = _properties?.Name is { Length: > 0 } propertyName
                ? propertyName
                : snapshot.Properties?.Name ?? _name;
            var description = _properties?.Description ?? snapshot.Properties?.Description ?? string.Empty;
            NameBox.Text = name;
            DescriptionBox.Text = description;

            _ownerId = _properties?.OwnerId ?? snapshot.OwnerId;
            _creatorId = _properties?.CreatorId ?? Guid.Empty;
            UpdateResidentLink(OwnerLinkButton, _ownerId, "Owner");
            UpdateResidentLink(CreatorLinkButton, _creatorId, "Creator");
            GroupPanel.Show(_owner, _properties, _rootIds, snapshot.ParentLocalId == 0, snapshot.Flags.HasFlag(ObjectFlags.GroupOwned));
            LinksetText.Text =
                $"Local ID {snapshot.LocalId} · linkset prims {snapshot.LinksetPrimCount?.ToString(CultureInfo.InvariantCulture) ?? "?"}"
                + $" · flags: {snapshot.Flags}";

            ContentsSummaryText.Text = snapshot.Flags.HasFlag(ObjectFlags.InventoryEmpty)
                ? "The object reports an empty task inventory."
                : "The object reports task-inventory items. Open the contents window for the item list and actions.";
        }

        /// <summary>
        /// Renders a resident UUID as the standard accent-coloured link with the resolved name and
        /// the shared resident context menu (profile, IM, friend, teleport, report, block, copy).
        /// </summary>
        private void UpdateResidentLink(Button button, Guid agentId, string label)
        {
            if (agentId == Guid.Empty)
            {
                button.Content = "(unknown)";
                button.IsEnabled = false;
                button.ContextMenu = null;
                AutomationProperties.SetName(button, $"{label}: unknown");
                ToolTip.SetTip(button, null);
                return;
            }

            var name = _residentNames.TryGetValue(agentId, out var resolved) && string.IsNullOrWhiteSpace(resolved) == false
                ? resolved
                : _owner?.DisplayNameFor(agentId, string.Empty) ?? string.Empty;
            var display = _owner?.RlvNameFor(agentId, string.IsNullOrWhiteSpace(name) ? agentId.ToString("D") : name) ?? name;
            button.Content = display;
            button.IsEnabled = _owner is not null;
            AutomationProperties.SetName(button, $"{label}: {display}");
            ToolTip.SetTip(
                button,
                $"{display}\n{agentId:D}\nClick to view the profile; right-click for resident actions.");
            button.ContextMenu = _owner is null ? null : ResidentMenu.Build(_owner, this, agentId, display);
        }

        private void OnOwnerLinkClick(object? sender, RoutedEventArgs e)
        {
            OpenResidentProfile(_ownerId, OwnerLinkButton);
        }

        private void OnCreatorLinkClick(object? sender, RoutedEventArgs e)
        {
            OpenResidentProfile(_creatorId, CreatorLinkButton);
        }

        private void OpenResidentProfile(Guid agentId, Button button)
        {
            if (_owner is null || agentId == Guid.Empty)
            {
                return;
            }

            var name = button.Content?.ToString() ?? agentId.ToString("D");
            _owner.RequestResidentProfile(agentId, name);
        }

        /// <summary>
        /// Enables exactly what the current permissions allow: move/rotate need CanMove, size and
        /// every other property need CanModify. Lock needs ownership alone (llpanelobject.cpp:465-467), or nobody could unlock.
        /// </summary>
        private void SetEditable()
        {
            var canMove = _canMove;
            var canModify = _canModify;

            Facts.SetCanChange(PositionXBox, canMove);
            Facts.SetCanChange(PositionYBox, canMove);
            Facts.SetCanChange(PositionZBox, canMove);
            Facts.SetCanChange(RotationXBox, canMove);
            Facts.SetCanChange(RotationYBox, canMove);
            Facts.SetCanChange(RotationZBox, canMove);
            Facts.SetCanChange(ScaleXBox, canModify);
            Facts.SetCanChange(ScaleYBox, canModify);
            Facts.SetCanChange(ScaleZBox, canModify);
            ApplyButton.IsEnabled = canMove || canModify;
            PastePositionButton.IsEnabled = canMove;
            PasteRotationButton.IsEnabled = canMove;
            PasteSizeButton.IsEnabled = canModify;
            PasteAllButton.IsEnabled = canMove && canModify;
            SnapButton.IsEnabled = canMove;
            LineUpPanel.IsEnabled = canMove;
            LineUpPanel.IsVisible = _rootIds.Count > 1;

            Facts.SetCanChange(LockedCheck, _ownedByYou);
            // A face without a material can be given one, unlike its overrides
            AssignPbrMaterialButton.IsEnabled = canModify;
            PickPbrMaterialButton.IsEnabled = canModify;
            ShowPbrFields(hasMaterial: _pbrMaterial is not null);
            BlankPbrMaterialButton.IsEnabled = canModify;
            RemovePbrMaterialButton.IsEnabled = canModify;
            Facts.SetCanChange(PhysicalCheck, canModify);
            Facts.SetCanChange(TemporaryCheck, canModify);
            Facts.SetCanChange(PhantomCheck, canModify);
            Facts.SetCanChange(SearchCheck, canModify);
            Facts.SetCanChange(ClickActionBox, canModify);
            Facts.SetCanChange(MaterialBox, canModify);
            // The base type and stitching are locked on mesh, as LLPanelObject disables them (llpanelobject.cpp:1103-1130).
            var isMesh = (_snapshot?.ExtraParams?.Sculpt?.SculptType & ObjectSculpt.TypeMask) == SculptTypeMesh;
            Facts.SetCanChange(KindBox, canModify && isMesh == false);
            ApplyKindButton.IsEnabled = canModify && isMesh == false;
            Facts.SetCanChange(SculptTextureBox, canModify && isMesh == false);
            SculptPickButton.IsEnabled = canModify && isMesh == false;
            SculptLocalButton.IsEnabled = canModify && isMesh == false;
            Facts.SetCanChange(SculptStitchBox, canModify && isMesh == false);
            Facts.SetCanChange(SculptMirrorCheck, canModify && isMesh == false);
            Facts.SetCanChange(SculptInvertCheck, canModify);
            ApplySculptButton.IsEnabled = canModify;
            LinkButton.IsEnabled = canModify && _rootIds.Count > 1;
            UnlinkButton.IsEnabled = canModify && (_snapshot?.LinksetPrimCount ?? 1) > 1;
            Facts.SetCanChange(NameBox, canModify);
            Facts.SetCanChange(DescriptionBox, canModify);
            SaveTextButton.IsEnabled = canModify;
            // LLViewerObject::allowOpen: the task inventory opens for its owner or an effective modifier.
            OpenContentsButton.IsEnabled = canModify || _ownedByYou;

            Facts.SetCanChange(LightEnabledCheck, canModify);
            Facts.SetCanChange(LightRedBox, canModify);
            Facts.SetCanChange(LightGreenBox, canModify);
            Facts.SetCanChange(LightBlueBox, canModify);
            Facts.SetCanChange(LightAlphaBox, canModify);
            Facts.SetCanChange(LightRadiusBox, canModify);
            Facts.SetCanChange(LightCutoffBox, canModify);
            Facts.SetCanChange(LightFalloffBox, canModify);
            ApplyLightButton.IsEnabled = canModify;
            ClearLightButton.IsEnabled = canModify;

            Facts.SetCanChange(FlexTensionBox, canModify);
            Facts.SetCanChange(FlexAirFrictionBox, canModify);
            Facts.SetCanChange(FlexGravityBox, canModify);
            Facts.SetCanChange(FlexWindBox, canModify);
            ApplyFlexibleButton.IsEnabled = canModify;
            SetFeaturesEditable(canModify);
            ClearFlexibleButton.IsEnabled = canModify;

            // A sculpt replaces the volume geometry; the official floater hides every shape control
            // for MI_SCULPT (llpanelobject.cpp updateShapeControls), so keep the block read-only.
            var canShape = canModify && _snapshot?.ExtraParams?.Sculpt is null;
            Facts.SetCanChange(ShapeCutBeginBox, canShape);
            Facts.SetCanChange(ShapeCutEndBox, canShape);
            Facts.SetCanChange(ShapeSliceBeginBox, canShape);
            Facts.SetCanChange(ShapeSliceEndBox, canShape);
            Facts.SetCanChange(ShapeHollowBox, canShape);
            Facts.SetCanChange(ShapeHoleShapeBox, canShape);
            Facts.SetCanChange(ShapeTwistBeginBox, canShape);
            Facts.SetCanChange(ShapeTwistBox, canShape);
            Facts.SetCanChange(ShapeTaperXBox, canShape);
            Facts.SetCanChange(ShapeTaperYBox, canShape);
            Facts.SetCanChange(ShapeShearXBox, canShape);
            Facts.SetCanChange(ShapeShearYBox, canShape);
            Facts.SetCanChange(ShapeHoleSizeXBox, canShape);
            Facts.SetCanChange(ShapeHoleSizeYBox, canShape);
            Facts.SetCanChange(ShapeRevolutionsBox, canShape);
            Facts.SetCanChange(ShapeSkewBox, canShape);
            Facts.SetCanChange(ShapeRadiusOffsetBox, canShape);
            ApplyShapeParametersButton.IsEnabled = canShape;

            Facts.SetCanChange(TextureIdBox, canModify);
            Facts.SetCanChange(ColorRedBox, canModify);
            Facts.SetCanChange(ColorGreenBox, canModify);
            Facts.SetCanChange(ColorBlueBox, canModify);
            Facts.SetCanChange(TransparencyBox, canModify);
            Facts.SetCanChange(GlowBox, canModify);
            Facts.SetCanChange(ShinyBox, canModify);
            Facts.SetCanChange(BumpBox, canModify);
            Facts.SetCanChange(MappingBox, canModify);
            Facts.SetCanChange(FullbrightCheck, canModify);
            Facts.SetCanChange(OffsetSBox, canModify);
            Facts.SetCanChange(OffsetTBox, canModify);
            Facts.SetCanChange(ScaleSBox, canModify);
            Facts.SetCanChange(ScaleTBox, canModify);
            Facts.SetCanChange(TextureRotationBox, canModify);
            Facts.SetCanChange(RepeatsPerMeterBox, canModify);
            SetMapsEditable(canModify);
            ApplyFaceButton.IsEnabled = canModify;
            // Media settings follow the object's modify rights (LLFloaterMediaSettings is read-only without them).
            ApplyMediaButton.IsEnabled = canModify;
            RemoveMediaButton.IsEnabled = canModify;
            Facts.SetCanChange(MediaHomeUrlBox, canModify);
            Facts.SetCanChange(MediaCurrentUrlBox, canModify);
            Facts.SetCanChange(MediaAutoPlayCheck, canModify);
            Facts.SetCanChange(MediaAutoLoopCheck, canModify);
            Facts.SetCanChange(MediaAutoScaleCheck, canModify);
            Facts.SetCanChange(MediaAutoZoomCheck, canModify);
            Facts.SetCanChange(MediaFirstClickCheck, canModify);
        }

        private string PermissionSummary(string target)
        {
            return (_canMove, _canModify) switch
            {
                (true, true) => $"You can move, rotate and modify {target}.",
                (true, false) => $"You can move and rotate {target}, but cannot change size or other properties.",
                (false, true) => $"You can change size and properties of {target}, but cannot move or rotate it.",
                _ => $"You do not have move or modify permission for {target}; the editor is read-only.",
            };
        }

        private static IReadOnlyList<Guid> NormalizeRoots(Guid objectId, IReadOnlyList<Guid>? rootIds)
        {
            var roots = rootIds is { Count: > 0 }
                ? rootIds.Where(id => id != Guid.Empty).Distinct().ToArray()
                : [objectId];
            return roots
                .Where(id => id != objectId)
                .Prepend(objectId)
                .Distinct()
                .ToArray();
        }

        private static string DisplayNameOf(WorldObjectSnapshot snapshot, string fallback)
        {
            return snapshot.Properties?.Name is { Length: > 0 } propertyName
                ? propertyName
                : snapshot.Text is { Length: > 0 } text
                    ? text
                    : fallback;
        }

        private async Task LoadPropertiesAsync()
        {
            if (_owner is null || _objectId == Guid.Empty)
            {
                return;
            }

            var properties = await _owner.LoadObjectPropertiesAsync(_objectId);
            if (properties is null || properties.Id != _objectId)
            {
                return;
            }

            _properties = properties;
            RefreshFromScene();

            var ids = new[] { properties.OwnerId, properties.CreatorId }
                .Where(id => id != Guid.Empty)
                .Distinct()
                .ToArray();
            if (ids.Length == 0)
            {
                return;
            }

            try
            {
                var names = await _owner.ResolveResidentNamesAsync(ids, _owner.SessionToken);
                foreach (var pair in names)
                {
                    if (string.IsNullOrWhiteSpace(pair.Value) == false)
                    {
                        _residentNames[pair.Key] = pair.Value;
                    }
                }

                RefreshFromScene();
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                // The UUID stays as the clickable fallback when the name service is unavailable.
                SetStatus($"Could not resolve resident names: {exception.Message}");
            }
        }

        private async Task LoadFaceAsync()
        {
            if (_owner is null || _objectId == Guid.Empty)
            {
                return;
            }

            if (TryReadFace(FaceBox.Text, out var face, out var error) == false)
            {
                FaceInfoText.Text = error;
                return;
            }

            var value = await _owner.LoadObjectSurfaceFaceAsync(_objectId, face);
            if (value is null)
            {
                FaceInfoText.Text = $"Face {face} could not be read.";
                TextureStatusText.Show("The simulator did not return the face.");
                return;
            }

            _loadedFace = face;
            _faceValue = value;
            RefreshTextureFields(face, value);
            FaceInfoText.Text = $"Face {face} loaded.";
            TextureStatusText.Show("Face values loaded from the current object update.");
            await LoadMapsAsync(face, value);
        }

        private void RefreshTextureFields(int face, ObjectSurfaceFace value)
        {
            _refreshing = true;
            try
            {
                FaceBox.Text = face.ToString(CultureInfo.InvariantCulture);
                ShowAssetId(TextureIdBox, value.TextureId);
                ColorRedBox.Text = value.Red.ToString(CultureInfo.InvariantCulture);
                ColorGreenBox.Text = value.Green.ToString(CultureInfo.InvariantCulture);
                ColorBlueBox.Text = value.Blue.ToString(CultureInfo.InvariantCulture);
                TransparencyBox.Text = SurfaceFields.TransparencyPercent(value.Alpha).ToString("0.#", CultureInfo.InvariantCulture);
                GlowBox.Text = Format(SurfaceFields.Glow(value.Glow));
                SelectChoice(ShinyBox, value.Shiny);
                SelectChoice(BumpBox, value.Bumpmap);
                SelectChoice(MappingBox, value.TexGen);
                FullbrightCheck.IsChecked = value.Fullbright;
                OffsetSBox.Text = FormatShape(SurfaceFields.Offset(value.OffsetS));
                OffsetTBox.Text = FormatShape(SurfaceFields.Offset(value.OffsetT));
                _shownMapping = value.TexGen;
                ScaleSBox.Text = FormatShape(value.ScaleS * ShownRepeats(value.TexGen));
                ScaleTBox.Text = FormatShape(value.ScaleT * ShownRepeats(value.TexGen));
                TextureRotationBox.Text = Format(SurfaceFields.RotationDegrees(value.Rotation));
                ShowRepeatsPerMeter(face, value.ScaleS, value.ScaleT, value.TexGen);
            }
            finally
            {
                _refreshing = false;
            }
        }

        private async void OnApplyClick(object? sender, RoutedEventArgs e)
        {
            WorkOutSums();
            if (_owner is null)
            {
                return;
            }

            if (_snapshot is null)
            {
                SetStatus("The object is not in view any more. Press Refresh to look for it again.");
                return;
            }

            if (_canMove == false && _canModify == false)
            {
                SetStatus(_rootIds.Count > 1
                    ? "You may not move or change every one of these objects."
                    : "You may not move or change this object.");
                return;
            }

            if (ObjectTransformFields.TryParsePosition(
                    PositionXBox.Text, PositionYBox.Text, PositionZBox.Text, out var position, out var error, PositionSpaceOf(_snapshot)) == false
                || ObjectTransformFields.TryParseRotation(
                    RotationXBox.Text, RotationYBox.Text, RotationZBox.Text, out var rotationDegrees, out error) == false
                || ObjectTransformFields.TryParseScale(
                    ScaleXBox.Text, ScaleYBox.Text, ScaleZBox.Text, out var scale, out error) == false)
            {
                // The message begins with the name of the field
                TextBox[] fields = [PositionXBox, PositionYBox, PositionZBox, RotationXBox, RotationYBox, RotationZBox, ScaleXBox, ScaleYBox, ScaleZBox];
                if (fields.FirstOrDefault(box => error?.StartsWith(AutomationProperties.GetName(box)?.Replace(" degrees", string.Empty) ?? "-", StringComparison.Ordinal) == true) is { } refused)
                {
                    GoTo(refused);
                }

                SetStatus(error ?? "Enter a position, a rotation and a size.");
                return;
            }

            Quaternion rotation;
            try
            {
                rotation = SecondLifeRotation.FromEulerDegrees(rotationDegrees);
            }
            catch (ArgumentOutOfRangeException exception)
            {
                SetStatus(exception.Message);
                return;
            }

            ApplyButton.IsEnabled = false;
            SetStatus("Applying…");
            try
            {
                if (_rootIds.Count > 1)
                {
                    var batch = await _owner.ApplyObjectGroupTransformAsync(
                        _objectId,
                        _rootIds,
                        position,
                        rotation,
                        scale,
                        move: _canMove,
                        resize: _canModify);
                    if (batch.Success)
                    {
                        RefreshFromScene();
                        SetStatus($"Position, rotation and size applied to {_rootIds.Count} objects.");
                    }
                    else
                    {
                        SetStatus($"The position, rotation and size were not applied: {batch.Error}");
                    }
                }
                else
                {
                    var outcome = await _owner.ApplyObjectTransformAsync(
                        _objectId,
                        position,
                        rotation,
                        scale,
                        move: _canMove,
                        resize: _canModify);
                    if (outcome.Success)
                    {
                        RefreshFromScene();
                        SetStatus("Position, rotation and size applied.");
                    }
                    else
                    {
                        SetStatus($"The position, rotation and size were not applied: {outcome.Error}");
                    }
                }
            }
            finally
            {
                ApplyButton.IsEnabled = _canMove || _canModify;
            }
        }

        private async void OnSnapClick(object? sender, RoutedEventArgs e)
        {
            if (_owner is { } owner)
            {
                await MoveObjectsAsync(owner.SnapObjectsToGridAsync(_rootIds));
            }
        }

        private async void OnLineUpClick(object? sender, RoutedEventArgs e)
        {
            if (_owner is { } owner && sender is Button { Tag: string axis })
            {
                await MoveObjectsAsync(owner.LineUpObjectsAsync(_rootIds, int.Parse(axis), (LineUpMode)Math.Max(0, LineUpModeBox.SelectedIndex)));
            }
        }

        private void OnCopyStepSizeClick(object? sender, RoutedEventArgs e)
        {
            if (_owner?.MeasureObjects(_rootIds) is { } size)
            {
                CopyStepXBox.Text = size.X.ToString("0.###", CultureInfo.InvariantCulture);
                CopyStepYBox.Text = "0";
                CopyStepZBox.Text = "0";
            }
        }

        private void OnCopyRingClick(object? sender, RoutedEventArgs e)
        {
            CopyTurnBox.Text = CopySteps.RingDegrees((int)(CopiesBox.Value ?? 1)).ToString("0.####", CultureInfo.InvariantCulture);
        }

        private async void OnMakeCopiesClick(object? sender, RoutedEventArgs e)
        {
            WorkOutSums();
            if (_owner is not { } owner)
            {
                return;
            }

            if (ObjectTransformFields.TryParseVector($"{CopyStepXBox.Text} {CopyStepYBox.Text} {CopyStepZBox.Text}", out var step) == false)
            {
                SetStatus("The distances between the copies have to be numbers.");
                return;
            }

            if (TryReadFloat(CopyTurnBox, "turn", -360, 360, out var degrees, out var error) == false)
            {
                SetStatus(error ?? "The turn has to be a number of degrees.");
                return;
            }

            CopiesPanel.IsEnabled = false;
            try
            {
                var count = (int)(CopiesBox.Value ?? 1);
                SetStatus(await owner.MakeCopiesAsync(_rootIds, count, step, degrees, new Progress<int>(made => SetStatus($"Making copy {made + 1} of {count}…"))));
            }
            finally
            {
                CopiesPanel.IsEnabled = true;
            }
        }

        private async Task MoveObjectsAsync(Task<string> move)
        {
            SnapButton.IsEnabled = false;
            LineUpPanel.IsEnabled = false;
            SetStatus("Moving…");
            var result = await move;
            RefreshFromScene();
            SetStatus(result);
        }

        private async void OnLockedChanged(object? sender, RoutedEventArgs e)
        {
            if (_refreshing || _owner is null || _ownedByYou == false)
            {
                return;
            }

            var outcome = await _owner.ApplyObjectLockedAsync(_rootIds, LockedCheck.IsChecked == true);
            SetStatus(Describe(outcome, "Lock state"));
            // The box shows the owner's rights, which came with the properties
            await LoadPropertiesAsync();
        }

        private async void OnBehaviorChanged(object? sender, RoutedEventArgs e)
        {
            if (_refreshing || _owner is null || _canModify == false)
            {
                return;
            }

            var behavior = new ObjectBehavior(
                Physics: PhysicalCheck.IsChecked == true,
                Temporary: TemporaryCheck.IsChecked == true,
                Phantom: PhantomCheck.IsChecked == true);
            var outcome = await _owner.ApplyObjectBehaviorAsync(_rootIds, behavior);
            SetStatus(Describe(outcome, "Object flags"));
            RefreshFromScene();
        }

        private async void OnSearchChanged(object? sender, RoutedEventArgs e)
        {
            if (_refreshing || _owner is null || _canModify == false)
            {
                return;
            }

            var outcome = await _owner.ApplyObjectIncludeInSearchAsync(
                _rootIds,
                SearchCheck.IsChecked == true);
            SetStatus(Describe(outcome, "Show in search"));
            RefreshFromScene();
        }

        private async void OnClickActionChanged(object? sender, SelectionChangedEventArgs e)
        {
            if (_refreshing || _owner is null || _canModify == false)
            {
                return;
            }

            if (ClickActionBox.SelectedItem is not Choice<ObjectClickAction> choice)
            {
                return;
            }

            var outcome = await _owner.ApplyObjectClickActionAsync(_rootIds, choice.Value);
            var note = outcome.Success && choice.Value == ObjectClickAction.Pay && _owner.TakeMoney(_rootIds) == false
                ? " It will only work with a script that has a money() event."
                : string.Empty;
            SetStatus(Describe(outcome, "Click action") + note);
            RefreshFromScene();
        }

        private async void OnMaterialChanged(object? sender, SelectionChangedEventArgs e)
        {
            if (_refreshing || _owner is null || _canModify == false)
            {
                return;
            }

            if (MaterialBox.SelectedItem is not Choice<ObjectMaterial> choice)
            {
                return;
            }

            var outcome = await _owner.ApplyObjectMaterialAsync(_rootIds, choice.Value);
            SetStatus(Describe(outcome, "Surface material"));
            RefreshFromScene();
        }

        private async void OnLinkClick(object? sender, RoutedEventArgs e)
        {
            if (_owner is null || _canModify == false)
            {
                return;
            }

            var outcome = await _owner.LinkSelectedObjectRootsAsync(_rootIds);
            if (outcome.Success)
            {
                // The first selected root is the link root; keep the editor focused on it.
                _rootIds = [_objectId];
            }

            SetStatus(Describe(outcome, "Link"));
            RefreshFromScene();
        }

        private async void OnUnlinkClick(object? sender, RoutedEventArgs e)
        {
            if (_owner is null || _canModify == false)
            {
                return;
            }

            if (await _owner.MayUnlinkAsync([_objectId]) == false)
            {
                return;
            }

            var outcome = await _owner.UnlinkSelectedObjectAsync(_objectId);
            SetStatus(Describe(outcome, "Unlink"));
            RefreshFromScene();
        }

        private async void OnApplyKindClick(object? sender, RoutedEventArgs e)
        {
            if (_owner is null || _canModify == false)
            {
                return;
            }

            if (KindBox.SelectedItem is not Choice<PrimitiveKind> choice)
            {
                return;
            }

            if (choice.Value == SculptedKind)
            {
                if (_snapshot?.ExtraParams?.Sculpt is not null)
                {
                    SetStatus("The object is already sculpted; change the map on the Features tab.");
                    return;
                }

                var sculpted = await _owner.MakeObjectSculptedAsync(_objectId);
                SetStatus(Describe(sculpted, "Sculpted shape"));
                RefreshFromScene();
                return;
            }

            var outcome = await _owner.ApplyObjectKindAsync(_objectId, choice.Value);
            SetStatus(Describe(outcome, "Primitive shape"));
            RefreshFromScene();
        }

        private void OnSculptPickClick(object? sender, RoutedEventArgs e)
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
                    ShowAssetId(SculptTextureBox, assetId);
                    SetStatus("Picked a sculpt texture; press Apply sculpt to use it.");
                },
                CurrentName());
            window.Show(this);
        }

        private void OnSculptLocalClick(object? sender, RoutedEventArgs e)
        {
            if (_owner is null)
            {
                return;
            }

            var window = new LocalTexturesWindow(_owner, worldId =>
            {
                ShowAssetId(SculptTextureBox, worldId);
                SetStatus("Picked a local sculpt texture; press Apply sculpt to use it (seen only in this viewer).");
            });
            window.Show(this);
        }

        /// <summary>LLPanelObject::sendSculpt: the texture, stitching and Mirror/Inside out flags in one sculpt entry.</summary>
        private async void OnApplySculptClick(object? sender, RoutedEventArgs e)
        {
            if (_owner is null || _canModify == false || _snapshot?.ExtraParams?.Sculpt is not { } current)
            {
                return;
            }

            if (TryReadGuid(SculptTextureBox, out var textureId, out var error) == false || textureId == Guid.Empty)
            {
                SetStatus(error ?? "Enter a sculpt texture UUID.");
                return;
            }

            var currentType = (byte)(current.SculptType & ObjectSculpt.TypeMask);
            byte type;
            if (currentType == SculptTypeMesh)
            {
                // Mesh keeps its type and mirror bit; only Inside out is editable.
                type = (byte)((current.SculptType & ~ObjectSculpt.InvertFlag) | (SculptInvertCheck.IsChecked == true ? ObjectSculpt.InvertFlag : 0));
                textureId = current.TextureId;
            }
            else
            {
                type = SculptStitchBox.SelectedItem is Choice<byte> stitch ? stitch.Value : (byte)1;
                if (SculptMirrorCheck.IsChecked == true)
                {
                    type |= ObjectSculpt.MirrorFlag;
                }

                if (SculptInvertCheck.IsChecked == true)
                {
                    type |= ObjectSculpt.InvertFlag;
                }
            }

            var outcome = await _owner.ApplyObjectSculptAsync(_objectId, new ObjectSculpt(textureId, type));
            SetStatus(Describe(outcome, "Sculpt"));
            RefreshFromScene();
        }

        private async void OnApplyShapeParametersClick(object? sender, RoutedEventArgs e)
        {
            WorkOutSums();
            if (_owner is null || _canModify == false)
            {
                return;
            }

            if (_snapshot?.Shape is not { } baseline)
            {
                SetStatus("The object's shape parameters have not been observed yet; refresh and retry.");
                return;
            }

            if (_snapshot.ExtraParams?.Sculpt is not null)
            {
                SetStatus("A sculpted prim's volume parameters are not editable; clear the sculpt first.");
                return;
            }

            var twistMax = ObjectShapeParameterConversion.TwistMaxDegrees(baseline);
            if (TryReadFloat(ShapeCutBeginBox, "path cut begin", 0f, 0.98f, out var cutBegin, out var error) == false
                || TryReadFloat(ShapeCutEndBox, "path cut end", 0.02f, 1f, out var cutEnd, out error) == false
                || TryReadFloat(ShapeSliceBeginBox, "slice begin", 0f, 0.98f, out var sliceBegin, out error) == false
                || TryReadFloat(ShapeSliceEndBox, "slice end", 0.02f, 1f, out var sliceEnd, out error) == false
                || TryReadFloat(ShapeHollowBox, "hollow", 0f, 1f, out var hollow, out error) == false
                || TryReadFloat(ShapeTwistBeginBox, "twist begin", -twistMax, twistMax, out var twistBegin, out error) == false
                || TryReadFloat(ShapeTwistBox, "twist end", -twistMax, twistMax, out var twist, out error) == false
                || TryReadFloat(ShapeTaperXBox, "taper X", -1f, 1f, out var taperX, out error) == false
                || TryReadFloat(ShapeTaperYBox, "taper Y", -1f, 1f, out var taperY, out error) == false
                || TryReadFloat(ShapeShearXBox, "top shear X", -0.5f, 0.5f, out var shearX, out error) == false
                || TryReadFloat(ShapeShearYBox, "top shear Y", -0.5f, 0.5f, out var shearY, out error) == false
                || TryReadFloat(ShapeHoleSizeXBox, "hole size X", 0f, 1f, out var holeX, out error) == false
                || TryReadFloat(ShapeHoleSizeYBox, "hole size Y", 0f, 1f, out var holeY, out error) == false
                || TryReadFloat(ShapeRevolutionsBox, "revolutions", 1f, 4f, out var revolutions, out error) == false
                || TryReadFloat(ShapeSkewBox, "skew", -1f, 1f, out var skew, out error) == false
                || TryReadFloat(ShapeRadiusOffsetBox, "radius offset", -1f, 1f, out var radiusOffset, out error) == false)
            {
                SetStatus(error ?? "Enter valid shape parameter values.");
                return;
            }

            if (cutBegin > cutEnd - 0.02f)
            {
                SetStatus("Path cut begin must be at least 0.02 below the end.");
                return;
            }

            if (sliceBegin > sliceEnd - 0.02f)
            {
                SetStatus("Slice begin must be at least 0.02 below the end.");
                return;
            }

            var holeShape = ShapeHoleShapeBox.SelectedItem is Choice<int> choice ? choice.Value : 0;
            var shape = baseline with
            {
                PathBegin = ObjectShapeParameterConversion.WireCutBegin(cutBegin),
                PathEnd = ObjectShapeParameterConversion.WireCutEnd(cutEnd),
                ProfileBegin = ObjectShapeParameterConversion.WireSliceBegin(sliceBegin),
                ProfileEnd = ObjectShapeParameterConversion.WireSliceEnd(sliceEnd),
                ProfileHollow = ObjectShapeParameterConversion.WireHollow(hollow),
                PathTwistBegin = ObjectShapeParameterConversion.WireTwistBegin(twistBegin, twistMax),
                PathTwist = ObjectShapeParameterConversion.WireTwist(twist, twistMax),
                PathTaperX = ObjectShapeParameterConversion.WireTaperX(taperX),
                PathTaperY = ObjectShapeParameterConversion.WireTaperY(taperY),
                PathShearX = ObjectShapeParameterConversion.WireShearX(shearX),
                PathShearY = ObjectShapeParameterConversion.WireShearY(shearY),
                PathScaleX = ObjectShapeParameterConversion.WireDisplayScaleX(holeX, _snapshot.Kind),
                PathScaleY = ObjectShapeParameterConversion.WireDisplayScaleY(holeY, _snapshot.Kind),
                PathRevolutions = ObjectShapeParameterConversion.WireRevolutions(revolutions),
                PathSkew = ObjectShapeParameterConversion.WireSkew(skew),
                PathRadiusOffset = ObjectShapeParameterConversion.WireRadiusOffset(radiusOffset),
            };
            shape = ObjectShapeParameterConversion.WithHoleShape(shape, holeShape);

            var outcome = await _owner.ApplyObjectShapeParametersAsync(_objectId, shape);
            SetStatus(Describe(outcome, "Shape parameters"));
            RefreshFromScene();
        }

        private async void OnApplyLightClick(object? sender, RoutedEventArgs e)
        {
            WorkOutSums();
            if (_owner is null || _canModify == false)
            {
                return;
            }

            if (TryReadByte(LightRedBox, "light red", out var red, out var error) == false
                || TryReadByte(LightGreenBox, "light green", out var green, out error) == false
                || TryReadByte(LightBlueBox, "light blue", out var blue, out error) == false
                || TryReadByte(LightAlphaBox, "light alpha", out var alpha, out error) == false
                || TryReadFloat(LightRadiusBox, "light radius", ObjectLight.MinimumRadius, ObjectLight.MaximumRadius, out var radius, out error) == false
                || TryReadFloat(LightCutoffBox, "light cutoff", ObjectLight.MinimumCutoff, ObjectLight.MaximumCutoff, out var cutoff, out error) == false
                || TryReadFloat(LightFalloffBox, "light falloff", ObjectLight.MinimumFalloff, ObjectLight.MaximumFalloff, out var falloff, out error) == false)
            {
                SetStatus(error ?? "Enter valid light values.");
                return;
            }

            var outcome = await _owner.ApplyObjectLightAsync(
                _objectId,
                new ObjectLight(red, green, blue, alpha, radius, cutoff, falloff));
            SetStatus(Describe(outcome, "Light"));
            RefreshFromScene();
        }

        private async void OnClearLightClick(object? sender, RoutedEventArgs e)
        {
            if (_owner is null || _canModify == false)
            {
                return;
            }

            var outcome = await _owner.ClearObjectLightAsync(_objectId);
            SetStatus(Describe(outcome, "Clear light"));
            RefreshFromScene();
        }

        private async void OnLightEnabledChanged(object? sender, RoutedEventArgs e)
        {
            if (_refreshing || _owner is null || _canModify == false)
            {
                return;
            }

            if (LightEnabledCheck.IsChecked == true)
            {
                OnApplyLightClick(sender, e);
                return;
            }

            var outcome = await _owner.ClearObjectLightAsync(_objectId);
            SetStatus(Describe(outcome, "Clear light"));
            RefreshFromScene();
        }

        private async void OnApplyFlexibleClick(object? sender, RoutedEventArgs e)
        {
            WorkOutSums();
            if (_owner is null || _canModify == false)
            {
                return;
            }

            if (TryReadFloat(FlexTensionBox, "tension", 0, ObjectFlexible.MaximumTension, out var tension, out var error) == false
                || TryReadFloat(FlexAirFrictionBox, "air friction", 0, ObjectFlexible.MaximumAirFriction, out var airFriction, out error) == false
                || TryReadFloat(FlexGravityBox, "gravity", ObjectFlexible.MinimumGravity, ObjectFlexible.MaximumGravity, out var gravity, out error) == false
                || TryReadFloat(FlexWindBox, "wind sensitivity", 0, ObjectFlexible.MaximumWindSensitivity, out var wind, out error) == false
                || TryReadFloat(FlexSoftnessBox, "softness", 0, 3, out var softness, out error) == false
                || TryReadFloat(FlexForceXBox, "force X", -10, 10, out var forceX, out error) == false
                || TryReadFloat(FlexForceYBox, "force Y", -10, 10, out var forceY, out error) == false
                || TryReadFloat(FlexForceZBox, "force Z", -10, 10, out var forceZ, out error) == false)
            {
                SetStatus(error ?? "Enter valid flexible-path values.");
                return;
            }

            var outcome = await _owner.ApplyObjectFlexibleAsync(
                _objectId,
                new ObjectFlexible(tension, airFriction, gravity, wind, new Vector3(forceX, forceY, forceZ), (int)softness));
            SetStatus(Describe(outcome, "Flexible path"));
            RefreshFromScene();
        }

        private async void OnClearFlexibleClick(object? sender, RoutedEventArgs e)
        {
            if (_owner is null || _canModify == false)
            {
                return;
            }

            var outcome = await _owner.ClearObjectFlexibleAsync(_objectId);
            SetStatus(Describe(outcome, "Clear flexible path"));
            RefreshFromScene();
        }

        private async void OnFlexibleEnabledChanged(object? sender, RoutedEventArgs e)
        {
            if (_refreshing || _owner is null || _canModify == false)
            {
                return;
            }

            if (FlexibleEnabledCheck.IsChecked == true)
            {
                OnApplyFlexibleClick(sender, e);
                return;
            }

            var outcome = await _owner.ClearObjectFlexibleAsync(_objectId);
            SetStatus(Describe(outcome, "Clear flexible path"));
            RefreshFromScene();
        }

        private async void OnLoadFaceClick(object? sender, RoutedEventArgs e)
        {
            if (_refreshing)
            {
                return;
            }

            await LoadFaceAsync();
            await LoadMediaAsync();
        }

        private async void OnLoadMediaClick(object? sender, RoutedEventArgs e) => await LoadMediaAsync();

        /// <summary>Reads the face's media entry into the Media section.</summary>
        private async Task LoadMediaAsync()
        {
            string? error = null;
            if (_owner is null || _objectId == Guid.Empty || TryReadFace(FaceBox.Text, out var face, out error) == false)
            {
                MediaStatusText.Show(error ?? "Select an object and a face first.");
                return;
            }

            MediaStatusText.Show("Loading media…");
            var media = await _owner.LoadObjectMediaAsync(_objectId);
            if (media is null)
            {
                MediaStatusText.Show("The region did not return the object's media.");
                return;
            }

            var entry = face < media.Faces.Count ? media.Faces[face] : ObjectMediaEntry.None;
            ShowMediaEntry(face, entry, media.Faces.Count);
            MediaStatusText.Show(string.Empty);
        }

        private void ShowMediaEntry(int face, ObjectMediaEntry entry, int faceCount)
        {
            MediaInfoText.Text = entry.HasMedia
                ? $"Face {face} has media ({faceCount} faces reported)."
                : $"Face {face} has no media. Enter a home URL and apply to add it.";
            MediaHomeUrlBox.Text = entry.HomeUrl;
            MediaCurrentUrlBox.Text = entry.CurrentUrl;
            MediaAutoPlayCheck.IsChecked = entry.AutoPlay;
            MediaAutoLoopCheck.IsChecked = entry.AutoLoop;
            MediaAutoScaleCheck.IsChecked = entry.AutoScale;
            MediaAutoZoomCheck.IsChecked = entry.AutoZoom;
            MediaFirstClickCheck.IsChecked = entry.FirstClickInteract;
            _loadedMedia = entry;
        }

        private ObjectMediaEntry _loadedMedia = ObjectMediaEntry.None;

        private async void OnApplyMediaClick(object? sender, RoutedEventArgs e)
        {
            string? error = null;
            if (_owner is null || _objectId == Guid.Empty || TryReadFace(FaceBox.Text, out var face, out error) == false)
            {
                MediaStatusText.Show(error ?? "Select an object and a face first.");
                return;
            }

            var home = (MediaHomeUrlBox.Text ?? string.Empty).Trim();
            var current = (MediaCurrentUrlBox.Text ?? string.Empty).Trim();
            if (home.Length == 0 && current.Length == 0)
            {
                MediaStatusText.Show("Enter a home URL, or use Remove media.");
                return;
            }

            // Editing keeps the loaded entry's other settings (controls, size, whitelist, permissions); new media starts
            // from LLMediaEntry's defaults.
            var baseline = _loadedMedia.HasMedia ? _loadedMedia : MainViewModel.NewMediaEntry(home);
            var entry = baseline with
            {
                HasMedia = true,
                HomeUrl = home,
                CurrentUrl = current.Length > 0 ? current : home,
                AutoPlay = MediaAutoPlayCheck.IsChecked == true,
                AutoLoop = MediaAutoLoopCheck.IsChecked == true,
                AutoScale = MediaAutoScaleCheck.IsChecked == true,
                AutoZoom = MediaAutoZoomCheck.IsChecked == true,
                FirstClickInteract = MediaFirstClickCheck.IsChecked == true,
            };
            await SendMediaAsync(face, entry, "Applied media to face");
        }

        private async void OnRemoveMediaClick(object? sender, RoutedEventArgs e)
        {
            string? error = null;
            if (_owner is null || _objectId == Guid.Empty || TryReadFace(FaceBox.Text, out var face, out error) == false)
            {
                MediaStatusText.Show(error ?? "Select an object and a face first.");
                return;
            }

            await SendMediaAsync(face, ObjectMediaEntry.None, "Removed media from face");
        }

        private async Task SendMediaAsync(int face, ObjectMediaEntry entry, string done)
        {
            ApplyMediaButton.IsEnabled = false;
            RemoveMediaButton.IsEnabled = false;
            MediaStatusText.Show("Sending media…");
            try
            {
                var outcome = await _owner!.ApplyObjectMediaFaceAsync(_objectId, face, entry);
                if (outcome.Success && outcome.Media is { } media)
                {
                    ShowMediaEntry(face, face < media.Faces.Count ? media.Faces[face] : ObjectMediaEntry.None, media.Faces.Count);
                    MediaStatusText.Show($"{done} {face}; the region confirmed it (media version {media.Version}).");
                }
                else
                {
                    MediaStatusText.Show($"Could not update the media: {outcome.Error}");
                }
            }
            finally
            {
                ApplyMediaButton.IsEnabled = _canModify;
                RemoveMediaButton.IsEnabled = _canModify;
            }
        }

        private void OnBlankTextureClick(object? sender, RoutedEventArgs e)
        {
            ShowAssetId(TextureIdBox, Guid.Empty);
        }

        /// <summary>The texture picker's Local mode (LT1): the chosen file's client-only id goes into the texture box.</summary>
        private void OnLocalTextureClick(object? sender, RoutedEventArgs e)
        {
            if (_owner is null)
            {
                return;
            }

            var window = new LocalTexturesWindow(_owner, worldId =>
            {
                ShowAssetId(TextureIdBox, worldId);
                SetStatus("Picked a local texture; press Apply to use it on the face.");
            });
            window.Show(this);
        }

        private async void OnApplyFaceClick(object? sender, RoutedEventArgs e)
        {
            WorkOutSums();
            if (_owner is null || _canModify == false)
            {
                return;
            }

            if (TryReadFace(FaceBox.Text, out var face, out var error) == false
                || TryReadGuid(TextureIdBox, out var textureId, out error) == false
                || TryReadByte(ColorRedBox, "red", out var red, out error) == false
                || TryReadByte(ColorGreenBox, "green", out var green, out error) == false
                || TryReadByte(ColorBlueBox, "blue", out var blue, out error) == false
                || TryReadFloat(TransparencyBox, "transparency", 0, 100, out var transparency, out error) == false
                || TryReadFloat(GlowBox, "glow", 0, 1, out var glow, out error) == false
                || TryReadFloat(OffsetSBox, "offset S", -1, 1, out var offsetS, out error) == false
                || TryReadFloat(OffsetTBox, "offset T", -1, 1, out var offsetT, out error) == false
                || TryReadFloat(ScaleSBox, "scale S", -1000, 1000, out var scaleS, out error) == false
                || TryReadFloat(ScaleTBox, "scale T", -1000, 1000, out var scaleT, out error) == false
                || TryReadFloat(TextureRotationBox, "rotation", -360, 360, out var rotation, out error) == false)
            {
                SetStatus(error ?? "Enter valid face values.");
                return;
            }

            var shiny = SelectedValue(ShinyBox, (byte)0);
            var bump = SelectedValue(BumpBox, (byte)0);
            var mapping = SelectedValue(MappingBox, (byte)0);
            var mediaFlags = (byte)((_faceValue?.MediaFlags ?? 0) & ~0x06);
            mediaFlags |= (byte)((mapping & 0x03) << 1);
            var packed = (byte)((bump & 0x1F)
                | (FullbrightCheck.IsChecked == true ? 0x20 : 0)
                | ((shiny & 0x03) << 6));
            var value = new ObjectSurfaceFace(
                textureId,
                red,
                green,
                blue,
                SurfaceFields.PackTransparency(transparency),
                scaleS / ShownRepeats(mapping),
                scaleT / ShownRepeats(mapping),
                SurfaceFields.PackOffset(offsetS),
                SurfaceFields.PackOffset(offsetT),
                SurfaceFields.PackRotation(rotation),
                packed,
                mediaFlags,
                SurfaceFields.PackGlow(glow),
                _faceValue?.MaterialId ?? Guid.Empty);
            var outcome = EveryFaceCheck.IsChecked == true
                ? await _owner.ApplySurfaceToEveryFaceAsync(_objectId, value)
                : await _owner.ApplyObjectSurfaceFaceAsync(_objectId, face, value);
            SetStatus(Describe(outcome, "Texture face"));
            await LoadFaceAsync();
        }

        private async void OnSaveTextClick(object? sender, RoutedEventArgs e)
        {
            if (_owner is null || _canModify == false)
            {
                return;
            }

            var outcome = await _owner.ApplyObjectTextAsync(
                _objectId,
                NameBox.Text ?? string.Empty,
                DescriptionBox.Text ?? string.Empty);
            SetStatus(Describe(outcome, "Name and description"));
            await LoadPropertiesAsync();
        }

        /// <summary>
        /// Loads the face's base asset with the streamed override delta applied (the document
        /// LLMaterialEditor edits) and fills the PBR tab. Faces without a base material are
        /// refused, matching the official editor's getRenderMaterialID precondition.
        /// </summary>
        private async Task LoadPbrFaceAsync()
        {
            if (_owner is null || _objectId == Guid.Empty)
            {
                return;
            }

            if (TryReadFace(PbrFaceBox.Text, out var face, out var error) == false)
            {
                PbrFaceInfoText.Text = error;
                return;
            }

            try
            {
                var loaded = await _owner.LoadPbrFaceMaterialAsync(_objectId, face, _owner.SessionToken);
                if (loaded is null)
                {
                    _pbrMaterial = null;
                    _pbrLoadedFace = -1;
                    if (_pickedPbrMaterial == Guid.Empty)
                    {
                        AssetIds.Clear(PbrMaterialIdBox);
                    }

                    PbrFaceInfoText.Text = $"Face {face} has no base PBR material.";
                    PbrStatusText.Show("Overrides require a base material on this face.");
                    ShowPbrFields(hasMaterial: false);
                    return;
                }

                _pbrLoadedFace = face;
                _pbrMaterial = loaded.Material;
                RefreshPbrFields(loaded);
                ShowPbrFields(hasMaterial: true);
                PbrFaceInfoText.Text = $"Face {face} loaded ({(loaded.HasOverride ? "override" : "base material")}).";
                PbrStatusText.Show(loaded.MaterialId == Guid.Empty || loaded.MaterialId == MaterialCodec.BlankAssetId
                    ? "The face uses the default PBR material."
                    : "Material values loaded.");
            }
            catch (Exception exception) when (exception is GridException or FormatException
                or InvalidOperationException or HttpRequestException)
            {
                _pbrMaterial = null;
                _pbrLoadedFace = -1;
                PbrFaceInfoText.Text = $"PBR face {face} could not be loaded.";
                PbrStatusText.Show(exception.Message);
                ShowPbrFields(hasMaterial: false);
            }
        }

        private void RefreshPbrFields(MainViewModel.PbrFaceMaterial loaded)
        {
            _refreshing = true;
            try
            {
                var material = loaded.Material;
                PbrFaceBox.Text = loaded.Face.ToString(CultureInfo.InvariantCulture);
                _pickedPbrMaterial = Guid.Empty;
                if (loaded.MaterialId == Guid.Empty || loaded.MaterialId == MaterialCodec.BlankAssetId)
                {
                    AssetIds.Clear(PbrMaterialIdBox);
                }
                else
                {
                    ShowAssetId(PbrMaterialIdBox, loaded.MaterialId);
                }

                PbrRedBox.Text = Format(material.BaseColor.X);
                PbrGreenBox.Text = Format(material.BaseColor.Y);
                PbrBlueBox.Text = Format(material.BaseColor.Z);
                PbrAlphaBox.Text = Format(material.BaseColor.W);
                PbrMetallicBox.Text = Format(material.MetallicFactor);
                PbrRoughnessBox.Text = Format(material.RoughnessFactor);
                PbrEmissiveRedBox.Text = Format(material.EmissiveColor.X);
                PbrEmissiveGreenBox.Text = Format(material.EmissiveColor.Y);
                PbrEmissiveBlueBox.Text = Format(material.EmissiveColor.Z);
                SelectChoice(PbrAlphaModeBox, material.AlphaMode);
                PbrCutoffBox.Text = Format(material.AlphaCutoff);
                PbrDoubleSidedCheck.IsChecked = material.DoubleSided;
                RefreshPbrTexture(PbrBaseColorTextureStateBox, PbrBaseColorTextureBox, material.BaseColorTexture);
                RefreshPbrTexture(PbrNormalTextureStateBox, PbrNormalTextureBox, material.NormalTexture);
                RefreshPbrTexture(PbrMetallicTextureStateBox, PbrMetallicTextureBox, material.MetallicRoughnessTexture);
                RefreshPbrTexture(PbrEmissiveTextureStateBox, PbrEmissiveTextureBox, material.EmissiveTexture);
            }
            finally
            {
                _refreshing = false;
            }
        }

        private void RefreshPbrTexture(
            ComboBox stateBox,
            TextBox textureBox,
            PbrTextureBinding binding)
        {
            SelectChoice(stateBox, binding.State);
            if (binding.State == PbrTextureState.Texture)
            {
                ShowAssetId(textureBox, binding.TextureId);
            }
            else
            {
                AssetIds.Clear(textureBox);
            }
        }

        private void OnPbrLoadClick(object? sender, RoutedEventArgs e)
        {
            _ = LoadPbrFaceAsync();
        }

        /// <summary>Opens the inventory texture picker and writes the chosen asset UUID into a slot.</summary>
        private void OnPbrPickTextureClick(object? sender, RoutedEventArgs e)
        {
            if (_owner is null || sender is not Button { Tag: string slot })
            {
                return;
            }

            var window = new InventoryItemPickerWindow(
                _owner,
                InventoryPickKind.Texture,
                assetId =>
                {
                    if (TryResolvePbrTexture(slot, out var stateBox, out var textureBox))
                    {
                        SelectChoice(stateBox, PbrTextureState.Texture);
                        ShowAssetId(textureBox, assetId);
                        PbrStatusText.Show("Picked a texture; press Apply to use it.");
                    }
                },
                slot);
            window.Show(this);
        }

        /// <summary>
        /// The PBR picker's Local mode (LT2b, LLTextureCtrl local tab): a local file's client-only id goes into the slot.
        /// Edits to the file reload in this viewer through the retired-id swap; other residents see the id as missing.
        /// </summary>
        private void OnPbrLocalTextureClick(object? sender, RoutedEventArgs e)
        {
            if (_owner is null || sender is not Button { Tag: string slot })
            {
                return;
            }

            var window = new LocalTexturesWindow(_owner, worldId =>
            {
                if (TryResolvePbrTexture(slot, out var stateBox, out var textureBox))
                {
                    SelectChoice(stateBox, PbrTextureState.Texture);
                    ShowAssetId(textureBox, worldId);
                    PbrStatusText.Show("Picked a local texture; it is seen only in this viewer.");
                }
            });
            window.Show(this);
        }

        private bool TryResolvePbrTexture(string slot, out ComboBox stateBox, out TextBox textureBox)
        {
            (stateBox, textureBox) = slot switch
            {
                "BaseColor" => (PbrBaseColorTextureStateBox, PbrBaseColorTextureBox),
                "Normal" => (PbrNormalTextureStateBox, PbrNormalTextureBox),
                "Metallic" => (PbrMetallicTextureStateBox, PbrMetallicTextureBox),
                "Emissive" => (PbrEmissiveTextureStateBox, PbrEmissiveTextureBox),
                _ => (null!, null!),
            };
            return stateBox is not null;
        }

        private void OnPbrPickMaterialClick(object? sender, RoutedEventArgs e)
        {
            if (_owner is null)
            {
                return;
            }

            var window = new InventoryItemPickerWindow(
                _owner,
                InventoryPickKind.Material,
                assetId =>
                {
                    _pickedPbrMaterial = assetId;
                    ShowAssetId(PbrMaterialIdBox, assetId);
                    PbrStatusText.Show("Picked a base material; press Assign to apply it.");
                },
                CurrentName());
            window.Show(this);
        }

        /// <summary>The material chosen from the inventory and not assigned yet.</summary>
        private Guid _pickedPbrMaterial;

        private void OnPbrAssignMaterialClick(object? sender, RoutedEventArgs e)
        {
            // A hidden id of the face itself is not taken: it would carry the material to the other selected objects
            var assetId = _pickedPbrMaterial;
            if (assetId == Guid.Empty && Guid.TryParse(PbrMaterialIdBox.Text, out assetId) == false)
            {
                PbrStatusText.Show("Pick a material asset first.");
                return;
            }

            _ = AssignPbrMaterialAsync(assetId);
        }

        private void OnPbrBlankMaterialClick(object? sender, RoutedEventArgs e) => _ = AssignPbrMaterialAsync(MaterialCodec.BlankAssetId);

        private void OnPbrRemoveMaterialClick(object? sender, RoutedEventArgs e) => _ = AssignPbrMaterialAsync(Guid.Empty);

        private async Task AssignPbrMaterialAsync(Guid assetId)
        {
            if (_owner is null || _canModify == false)
            {
                return;
            }

            if (TryReadFace(PbrFaceBox.Text, out var face, out var error) == false && PbrEveryFaceCheck.IsChecked != true)
            {
                PbrStatusText.Show(error ?? "Enter a valid face.");
                return;
            }

            var targets = _rootIds.Count > 0 ? _rootIds : [_objectId];
            var outcome = await _owner.AssignPbrBaseMaterialAsync(targets, PbrEveryFaceCheck.IsChecked == true ? null : face, assetId, _owner.SessionToken);
            if (outcome.Success)
            {
                await LoadPbrFaceAsync();
            }

            PbrStatusText.Show(Describe(outcome, assetId == Guid.Empty ? "PBR material removal" : "PBR base material"));
        }

        private async void OnPbrApplyClick(object? sender, RoutedEventArgs e)
        {
            WorkOutSums();
            if (_owner is null || _canModify == false)
            {
                return;
            }

            if (TryReadPbrMaterial(out var material, out var face, out var error) == false)
            {
                PbrStatusText.Show(error ?? "Enter valid PBR values.");
                return;
            }

            var targets = _rootIds.Count > 0 ? _rootIds : [_objectId];
            var outcome = await _owner.ApplyPbrFaceMaterialAsync(targets, face, material, _owner.SessionToken);
            PbrStatusText.Show(Describe(outcome, "PBR override"));
            if (outcome.Success)
            {
                // Show exactly what was sent; the simulator's override stream may arrive later.
                _pbrMaterial = material;
                _pbrLoadedFace = face;
            }
        }

        private async void OnPbrClearClick(object? sender, RoutedEventArgs e)
        {
            if (_owner is null || _canModify == false)
            {
                return;
            }

            if (TryReadFace(PbrFaceBox.Text, out var face, out var error) == false)
            {
                PbrStatusText.Show(error ?? "Enter a valid face.");
                return;
            }

            var targets = _rootIds.Count > 0 ? _rootIds : [_objectId];
            var outcome = await _owner.ClearPbrFaceMaterialAsync(targets, face, _owner.SessionToken);
            if (outcome.Success)
            {
                await LoadPbrFaceAsync();
            }

            PbrStatusText.Show(Describe(outcome, "PBR override clear"));
        }

        private bool TryReadPbrMaterial(
            out PbrMaterialOverride material,
            out int face,
            out string? error)
        {
            material = PbrMaterialOverride.Default;
            if (TryReadFace(PbrFaceBox.Text, out face, out error) == false
                || TryReadUnit(PbrRedBox, "base color red", out var red, out error) == false
                || TryReadUnit(PbrGreenBox, "base color green", out var green, out error) == false
                || TryReadUnit(PbrBlueBox, "base color blue", out var blue, out error) == false
                || TryReadUnit(PbrAlphaBox, "base color alpha", out var alpha, out error) == false
                || TryReadUnit(PbrMetallicBox, "metallic", out var metallic, out error) == false
                || TryReadUnit(PbrRoughnessBox, "roughness", out var roughness, out error) == false
                || TryReadUnit(PbrEmissiveRedBox, "emissive red", out var emissiveRed, out error) == false
                || TryReadUnit(PbrEmissiveGreenBox, "emissive green", out var emissiveGreen, out error) == false
                || TryReadUnit(PbrEmissiveBlueBox, "emissive blue", out var emissiveBlue, out error) == false
                || TryReadUnit(PbrCutoffBox, "alpha cutoff", out var cutoff, out error) == false
                || TryReadPbrTexture(
                    PbrBaseColorTextureStateBox, PbrBaseColorTextureBox, _pbrMaterial?.BaseColorTexture,
                    "base color texture", out var baseColorTexture, out error) == false
                || TryReadPbrTexture(
                    PbrNormalTextureStateBox, PbrNormalTextureBox, _pbrMaterial?.NormalTexture,
                    "normal texture", out var normalTexture, out error) == false
                || TryReadPbrTexture(
                    PbrMetallicTextureStateBox, PbrMetallicTextureBox, _pbrMaterial?.MetallicRoughnessTexture,
                    "metallic-roughness texture", out var metallicTexture, out error) == false
                || TryReadPbrTexture(
                    PbrEmissiveTextureStateBox, PbrEmissiveTextureBox, _pbrMaterial?.EmissiveTexture,
                    "emissive texture", out var emissiveTexture, out error) == false)
            {
                return false;
            }

            material = new PbrMaterialOverride(
                baseColorTexture,
                normalTexture,
                metallicTexture,
                emissiveTexture,
                new Vector4(red, green, blue, alpha),
                metallic,
                roughness,
                new Vector3(emissiveRed, emissiveGreen, emissiveBlue),
                SelectedValue(PbrAlphaModeBox, PbrAlphaMode.Opaque),
                cutoff,
                PbrDoubleSidedCheck.IsChecked == true)
            {
                // The editor always writes explicit values, including default OPAQUE/single-sided.
                AlphaModeSpecified = true,
                DoubleSidedSpecified = true,
            };
            error = null;
            return true;
        }

        private static bool TryReadPbrTexture(
            ComboBox stateBox,
            TextBox textureBox,
            PbrTextureBinding? previous,
            string label,
            out PbrTextureBinding binding,
            out string? error)
        {
            var state = SelectedValue(stateBox, PbrTextureState.Inherit);
            var transform = previous?.EffectiveTransform ?? PbrTextureTransform.Default;
            switch (state)
            {
                case PbrTextureState.Texture:
                    if (TryReadGuid(textureBox, out var textureId, out error) == false)
                    {
                        binding = PbrTextureBinding.Inherit;
                        error = $"Enter the {label} UUID.";
                        return false;
                    }

                    binding = new PbrTextureBinding(PbrTextureState.Texture, textureId, transform);
                    break;
                case PbrTextureState.None:
                    binding = new PbrTextureBinding(PbrTextureState.None, Guid.Empty, transform);
                    break;
                default:
                    binding = previous?.State == PbrTextureState.Inherit ? previous : PbrTextureBinding.Inherit;
                    break;
            }

            error = null;
            return true;
        }

        private static bool TryReadUnit(TextBox box, string label, out float value, out string? error)
        {
            return TryReadFloat(box, label, 0f, 1f, out value, out error);
        }

        /// <summary>A face without a material has no values to show; without the right to change it they can still be read.</summary>
        private void ShowPbrFields(bool hasMaterial)
        {
            foreach (var button in new[]
            {
                ApplyPbrButton, ClearPbrButton,
                PbrBaseColorPickButton, PbrBaseColorLocalButton, PbrNormalPickButton, PbrNormalLocalButton,
                PbrMetallicPickButton, PbrMetallicLocalButton, PbrEmissivePickButton, PbrEmissiveLocalButton,
            })
            {
                button.IsEnabled = hasMaterial && _canModify;
            }

            Control[] fields =
            [
                PbrRedBox, PbrGreenBox, PbrBlueBox, PbrAlphaBox,
                PbrMetallicBox, PbrRoughnessBox, PbrEmissiveRedBox, PbrEmissiveGreenBox,
                PbrEmissiveBlueBox, PbrAlphaModeBox, PbrCutoffBox, PbrDoubleSidedCheck,
                PbrBaseColorTextureStateBox, PbrBaseColorTextureBox, PbrNormalTextureStateBox, PbrNormalTextureBox,
                PbrMetallicTextureStateBox, PbrMetallicTextureBox, PbrEmissiveTextureStateBox, PbrEmissiveTextureBox,
            ];
            foreach (var field in fields)
            {
                field.IsEnabled = hasMaterial;
                Facts.SetCanChange(field, _canModify);
            }
        }

        private void OnPropertiesClick(object? sender, RoutedEventArgs e)
        {
            _owner?.RequestObjectProperties(_objectId, CurrentName());
        }

        private void OnOpenContentsClick(object? sender, RoutedEventArgs e)
        {
            if (_owner is null)
            {
                return;
            }

            var window = new ObjectContentsWindow(_owner, _objectId, CurrentName());
            (Owner as MainWindow)?.TakeInventoryDrops(window);
            window.Show(this);
        }

        private void OnBulkPermissionsClick(object? sender, RoutedEventArgs e)
        {
            if (_owner is null)
            {
                return;
            }

            new BulkPermissionsWindow(_owner, _rootIds.Count > 0 ? _rootIds : [_objectId], CurrentName()).Show(this);
        }

        private string CurrentName()
        {
            return _snapshot is { } snapshot ? DisplayNameOf(snapshot, _name) : _name;
        }

        private async void OnRefreshClick(object? sender, RoutedEventArgs e)
        {
            RefreshFromScene();
            await LoadPropertiesAsync();
            await LoadFaceAsync();
            await LoadPbrFaceAsync();
            SetStatus(_snapshot is null ? "Object not observed." : "Refreshed from the current object update.");
        }

        private void OnCloseClick(object? sender, RoutedEventArgs e)
        {
            Close();
        }

        private void SetStatus(string message)
        {
            StatusText.Show(message);
        }

        private static string Describe(MainViewModel.ObjectEditOutcome outcome, string label)
        {
            if (outcome.Success == false)
            {
                return $"{label} failed: {outcome.Error}";
            }

            return outcome.Applied > 1
                ? $"{label} applied to {outcome.Applied} objects."
                : $"{label} applied.";
        }

        private static void SelectChoice<T>(ComboBox box, T value)
        {
            if (box.ItemsSource is null)
            {
                return;
            }

            foreach (var item in box.ItemsSource)
            {
                if (item is Choice<T> choice && EqualityComparer<T>.Default.Equals(choice.Value, value))
                {
                    box.SelectedItem = choice;
                    return;
                }
            }

            // Unknown/reserved wire values (for example a texture mapping mode 2 or 3) fall back to
            // the first choice instead of leaving a stale selection from the previous object.
            box.SelectedIndex = 0;
        }

        private static T SelectedValue<T>(ComboBox box, T fallback)
        {
            return box.SelectedItem is Choice<T> choice ? choice.Value : fallback;
        }

        private static bool TryReadFace(string? text, out int face, out string? error)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                face = 0;
                error = null;
                return true;
            }

            if (int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out face) == false
                || face is < 0 or > ObjectSurfaceCodec.MaximumFaceCount - 1)
            {
                error = $"Face must be 0-{ObjectSurfaceCodec.MaximumFaceCount - 1}.";
                face = 0;
                return false;
            }

            error = null;
            return true;
        }

        /// <summary>To the field that was refused, with its text selected, so that the right value can be written at once.</summary>
        private static void GoTo(TextBox box)
        {
            box.Focus(NavigationMethod.Directional);
            box.SelectAll();
        }

        private static bool TryReadByte(TextBox box, string label, out byte value, out string? error)
        {
            if (byte.TryParse(box.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value) == false)
            {
                GoTo(box);
                error = $"Enter a {label} value from 0 to 255.";
                return false;
            }

            error = null;
            return true;
        }

        private static bool TryReadFloat(
            TextBox box,
            string label,
            float minimum,
            float maximum,
            out float value,
            out string? error)
        {
            if (float.TryParse(box.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) == false
                || float.IsFinite(value) == false
                || value < minimum
                || value > maximum)
            {
                GoTo(box);
                error = $"Enter a {label} value from {Format(minimum)} to {Format(maximum)}.";
                return false;
            }

            error = null;
            return true;
        }

        private void ShowAssetId(TextBox box, Guid id) => AssetIds.Show(box, id, _owner?.MayShowAssetId(id) == true);

        private static bool TryReadGuid(TextBox box, out Guid value, out string? error)
        {
            if (AssetIds.TryRead(box, out value) == false)
            {
                error = "Enter a texture UUID (or use Blank).";
                return false;
            }

            error = null;
            return true;
        }

        /// <summary>Position, rotation and size keep five decimals, as the official spinners do; three moved an object on Apply.</summary>
        private static string FormatTransform(float value)
        {
            return value.ToString("0.#####", CultureInfo.InvariantCulture);
        }

        private static string Format(float value)
        {
            return value.ToString("0.###", CultureInfo.InvariantCulture);
        }

        /// <summary>Shape quanta are as small as 0.00002, so keep more digits than the metric fields.</summary>
        private static string FormatShape(float value)
        {
            return value.ToString("0.#####", CultureInfo.InvariantCulture);
        }

        private static string Format(byte value)
        {
            return value.ToString(CultureInfo.InvariantCulture);
        }
    }
}
