using Avalonia.Markup.Xaml;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Controls
{
    /// <summary>
    /// The world view joined to its view model: every setting it follows (WorldView.axaml) and every request that needs
    /// nothing but the view model for its answer. Requests that open something are left to whoever shows this view.
    /// </summary>
    public sealed partial class WorldView : WorldViewport
    {
        private MainViewModel? _viewModel;

        public WorldView()
        {
            AvaloniaXamlLoader.Load(this);
            FrameUpdating += (_, _) => PrepareFrame();
            PerformanceTuningChanged += (_, update) => _viewModel?.ApplyPerformanceTunerChanges(update);
            ScriptErrorIconClicked += (_, objectId) => _viewModel?.OpenScriptDebugFor(objectId);
            ObjectGrabMoved += (_, move) => _viewModel?.MoveObjectGrab(move.GrabPosition);
            ObjectSpinDeltaRequested += (_, delta) => _viewModel?.SpinObjectGrab(delta.DeltaX, delta.DeltaY, delta.PitchAxis);
            GrabEdgeTurnRequested += (_, request) => _viewModel?.YawBy(request.DeltaYaw);
            // LLSelectMgr::updatePointAt / LLToolGrabBase::handleObjectHit broadcast the selection hint so
            // nearby viewers see the avatar point at the object; the client throttles and owns the effect id.
            PointAtChanged += (_, request) => _viewModel?.UpdatePointAt(request.ObjectId, request.LocalOffset, request.Grab);
            LookAtChanged += (_, request) => _viewModel?.UpdateSelectionLookAt(request.ObjectId, request.LocalOffset);
            IsSelfSeated = () => _viewModel?.IsSeated == true;
            // Left-drag camera steering turns the body (LLToolPie::steerCameraWithMouse); the local heading must
            // change synchronously.
            CameraSteerRequested += (_, request) => _viewModel?.SteerCameraBy(request.DeltaYaw);
            CameraSteerEnded += (_, _) => _viewModel?.EndCameraSteering();
            // A script that took the left mouse button receives clicks as AgentUpdate control flags instead of
            // the world selection (LLAgent::leftButtonGrabbed, script_trigger_lbutton).
            ScriptLeftButtonGrabbed = mouselook => _viewModel?.IsLeftButtonGrabbed(mouselook) == true;
            MediaFaceClicked = (objectId, face) => _viewModel?.HandleMediaFaceClick(objectId, face) == true;
            ScriptMouseButtonRequested += (_, request) =>
            {
                _ = _viewModel?.SendScriptMouseButtonAsync(request.Down);
            };
        }

        /// <summary>Styles and lists of the world view mean this one too.</summary>
        protected override Type StyleKeyOverride => typeof(WorldViewport);

        protected override void OnDataContextChanged(EventArgs e)
        {
            base.OnDataContextChanged(e);
            if (DataContext is MainViewModel viewModel && ReferenceEquals(_viewModel, viewModel) == false)
            {
                Attach(viewModel);
            }
        }

        private void Attach(MainViewModel viewModel)
        {
            _viewModel = viewModel;
            // The texture-demand scan prefers the projected size of geometry the viewport actually
            // submitted last second over the object-level radius estimate.
            viewModel.DrawnTextureRadiiProvider = () => CaptureDrawnTextureProjectedRadii();
            viewModel.TextureDemandFocalScaleProvider = () => TextureDemandFocalScale;
            FaceCountResolver = viewModel.ResolveObjectFaceCount;
            viewModel.DebugBeaconsRequested += OnDebugBeacons;
            viewModel.FoundObjectBeaconsRequested += OnFoundObjectBeacons;
            viewModel.RenderParcelOverlayChanged += OnParcelOverlayChanged;
            SetParcelOverlay(viewModel.RenderParcelOverlay);
        }

        /// <summary>Lets go of the view model, which outlives this view: nothing of it may stay in memory. It is not used again.</summary>
        public void Release()
        {
            if (_viewModel is not { } viewModel)
            {
                return;
            }

            viewModel.DebugBeaconsRequested -= OnDebugBeacons;
            viewModel.FoundObjectBeaconsRequested -= OnFoundObjectBeacons;
            viewModel.RenderParcelOverlayChanged -= OnParcelOverlayChanged;
            viewModel.DrawnTextureRadiiProvider = null;
            viewModel.TextureDemandFocalScaleProvider = null;
            _viewModel = null;
            DataContext = null;
        }

        private void OnDebugBeacons(object? sender, IReadOnlyList<WorldDebugBeacon> beacons) => SetDebugBeacons(beacons, WorldDebugBeaconSource.Pathfinding);

        private void OnFoundObjectBeacons(object? sender, IReadOnlyList<WorldDebugBeacon> beacons) => SetDebugBeacons(beacons, WorldDebugBeaconSource.ObjectSearch);

        private void OnParcelOverlayChanged(object? sender, EventArgs e) => SetParcelOverlay(_viewModel?.RenderParcelOverlay);

        private void PrepareFrame()
        {
            if (_viewModel is not { } viewModel)
            {
                return;
            }

            viewModel.RefreshRenderCamera();
            if (Bounds.Height > 0)
            {
                viewModel.WorldViewAspectRatio = Bounds.Width / Bounds.Height;
            }

            viewModel.UpdateAgentLookAt(LookAtPointer);
            // The grab tool sends region-local positions; the scene frame is the agent region, and
            // neighbour objects render at an offset, so only same-region objects may be grabbed.
            ActiveRegionHandle = viewModel.RenderFrameRegion(viewModel.Client?.Avatar.Location?.RegionHandle ?? 0);
            AnimeshPalettes = viewModel.AnimeshPalettes;
            AnimeshPaletteRevision = viewModel.AnimeshPaletteRevision;
            TextureDemandBuckets = viewModel.TextureDemandBuckets;
        }
    }
}
