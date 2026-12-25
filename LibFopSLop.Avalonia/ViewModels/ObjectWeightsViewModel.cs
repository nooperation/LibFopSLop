using System.Globalization;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.World;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>
    /// Object Weights (<c>LLFloaterObjectWeights</c>, llfloaterobjectweights.cpp, floater_object_weights.xml; OW1) for the
    /// Edit window's selected roots: Selected (objects, prims), Weights of selected (download, physics, server from
    /// ResourceCostSelected; display from the render cost), Land impacts (the selection's linkset cost and the parcel's
    /// sim-wide prims and capacity, capped by the region's max tasks, :282-308) and Rendering/LOD info. Values refresh when
    /// the window asks, not per frame.
    /// </summary>
    public sealed class ObjectWeightsViewModel : ObservableObject
    {
        private static readonly string[] s_lodNames = ["Lowest", "Low", "Medium", "High"];
        private readonly MainViewModel _owner;
        private readonly Func<(float FieldOfView, int Width, int Height)> _projection;
        private IReadOnlyList<Guid> _rootIds;
        private int _refreshGeneration;
        private string _objects = "-";
        private string _prims = "-";
        private string _download = "-";
        private string _physics = "-";
        private string _server = "-";
        private string _display = "-";
        private string _selectedImpact = "-";
        private string _rezzedOnLand = "-";
        private string _remainingCapacity = "-";
        private string _totalCapacity = "-";
        private string _lodLevel = "-";
        private string _trianglesShown = "-";
        private string _pixelArea = "-";
        private string _highTriangles = "-";
        private string _mediumTriangles = "-";
        private string _lowTriangles = "-";
        private string _lowestTriangles = "-";
        private string _status = string.Empty;

        public ObjectWeightsViewModel(MainViewModel owner, IReadOnlyList<Guid> rootIds, Func<(float FieldOfView, int Width, int Height)> projection)
        {
            _owner = owner;
            _rootIds = rootIds;
            _projection = projection;
        }

        public string Objects { get => _objects; private set => SetProperty(ref _objects, value); }
        public string Prims { get => _prims; private set => SetProperty(ref _prims, value); }
        public string Download { get => _download; private set => SetProperty(ref _download, value); }
        public string Physics { get => _physics; private set => SetProperty(ref _physics, value); }
        public string Server { get => _server; private set => SetProperty(ref _server, value); }
        public string Display { get => _display; private set => SetProperty(ref _display, value); }
        public string SelectedImpact { get => _selectedImpact; private set => SetProperty(ref _selectedImpact, value); }
        public string RezzedOnLand { get => _rezzedOnLand; private set => SetProperty(ref _rezzedOnLand, value); }
        public string RemainingCapacity { get => _remainingCapacity; private set => SetProperty(ref _remainingCapacity, value); }
        public string TotalCapacity { get => _totalCapacity; private set => SetProperty(ref _totalCapacity, value); }
        public string LodLevel { get => _lodLevel; private set => SetProperty(ref _lodLevel, value); }
        public string TrianglesShown { get => _trianglesShown; private set => SetProperty(ref _trianglesShown, value); }
        public string PixelArea { get => _pixelArea; private set => SetProperty(ref _pixelArea, value); }
        public string HighTriangles { get => _highTriangles; private set => SetProperty(ref _highTriangles, value); }
        public string MediumTriangles { get => _mediumTriangles; private set => SetProperty(ref _mediumTriangles, value); }
        public string LowTriangles { get => _lowTriangles; private set => SetProperty(ref _lowTriangles, value); }
        public string LowestTriangles { get => _lowestTriangles; private set => SetProperty(ref _lowestTriangles, value); }
        public string Status { get => _status; private set => SetProperty(ref _status, value); }

        /// <summary>The last render-side numbers (diagnostics).</summary>
        public WorldObjectRenderInfo? RenderInfo { get; private set; }

        /// <summary>The last ResourceCostSelected answer (diagnostics).</summary>
        public SelectionCost? Cost { get; private set; }

        public IReadOnlyList<Guid> RootIds => _rootIds;

        /// <summary>Follows the Edit window's selection.</summary>
        public void SetRoots(IReadOnlyList<Guid> rootIds)
        {
            _rootIds = rootIds;
            _ = RefreshAsync();
        }

        public async Task RefreshAsync()
        {
            var generation = ++_refreshGeneration;
            var roots = _rootIds.Where(id => id != Guid.Empty).Distinct().ToArray();
            if (roots.Length == 0 || _owner.Client is not { } client)
            {
                ShowNothingSelected();
                return;
            }

            Status = "Loading…";
            RefreshLandCapacity();

            // Render numbers from one scene capture, off the UI thread (prim LOD counts rebuild shape templates).
            var snapshot = _owner.RenderScene.Capture(includeAttachmentState: false);
            var camera = _owner.RenderCamera.CapturePose().Eye;
            var (fieldOfView, width, height) = _projection();
            var lodFactor = WorldMeshBuilder.RenderVolumeLodFactor;
            var render = await Task.Run(() => WorldObjectWeights.Compute(snapshot, roots, camera, fieldOfView, width, height, lodFactor)).ConfigureAwait(true);
            if (generation != _refreshGeneration)
            {
                return;
            }

            RenderInfo = render;
            Objects = render.Roots.ToString(CultureInfo.CurrentCulture);
            Prims = render.Parts.ToString(CultureInfo.CurrentCulture);
            Display = render.DisplayWeight.ToString(CultureInfo.CurrentCulture);
            LodLevel = render.Lod is >= 0 and <= 3 ? s_lodNames[render.Lod] : "Multiple";
            TrianglesShown = render.TrianglesShown.ToString(CultureInfo.CurrentCulture);
            PixelArea = render.PixelArea.ToString(CultureInfo.CurrentCulture);
            var meshNote = render.MeshLodsPartial ? "*" : string.Empty;
            HighTriangles = render.HighTriangles.ToString(CultureInfo.CurrentCulture) + meshNote;
            MediumTriangles = render.MediumTriangles.ToString(CultureInfo.CurrentCulture) + meshNote;
            LowTriangles = render.LowTriangles.ToString(CultureInfo.CurrentCulture) + meshNote;
            LowestTriangles = render.LowestTriangles.ToString(CultureInfo.CurrentCulture) + meshNote;

            string? error = null;
            try
            {
                var cost = await client.Objects.GetSelectionCostAsync(roots).ConfigureAwait(true);
                if (generation != _refreshGeneration)
                {
                    return;
                }

                Cost = cost;
                Download = cost.Streaming.ToString("0.0", CultureInfo.CurrentCulture);
                Physics = cost.Physics.ToString("0.0", CultureInfo.CurrentCulture);
                Server = cost.Simulation.ToString("0.0", CultureInfo.CurrentCulture);
            }
            catch (Exception exception) when (exception is GridException or InvalidOperationException or HttpRequestException)
            {
                // setErrorStatus (llfloaterobjectweights.cpp:162-171) shows "nothing selected" in the weight rows.
                Download = Physics = Server = "-";
                error = exception.Message;
            }

            try
            {
                var impact = await _owner.GetSelectionLandImpactAsync(roots).ConfigureAwait(true);
                if (generation != _refreshGeneration)
                {
                    return;
                }

                SelectedImpact = impact?.ToString(CultureInfo.CurrentCulture) ?? "-";
            }
            catch (Exception exception) when (exception is GridException or InvalidOperationException or HttpRequestException)
            {
                SelectedImpact = "-";
                error ??= exception.Message;
            }

            Status = error is null
                ? render.MeshLodsPartial ? "* Mesh parts count only their loaded LOD." : string.Empty
                : $"Weights unavailable: {error}";
            DiagnosticsHub.Record("object-weights", "Object weights refreshed.", Snapshot());
        }

        /// <summary>The displayed values (diagnostics).</summary>
        public object Snapshot() => new
        {
            roots = _rootIds,
            Objects,
            Prims,
            Download,
            Physics,
            Server,
            Display,
            SelectedImpact,
            RezzedOnLand,
            RemainingCapacity,
            TotalCapacity,
            LodLevel,
            TrianglesShown,
            PixelArea,
            HighTriangles,
            MediumTriangles,
            LowTriangles,
            LowestTriangles,
            Status,
            truncated = RenderInfo?.LodBreakdownTruncated,
        };

        /// <summary>updateLandImpacts: the parcel's sim-wide prims, capped by the region's max tasks.</summary>
        private void RefreshLandCapacity()
        {
            if (_owner.CurrentParcel is not { } parcel)
            {
                RezzedOnLand = RemainingCapacity = TotalCapacity = "-";
                return;
            }

            var (rezzed, total) = LandCapacity(parcel.SimWideTotalPrims, parcel.SimWideMaxPrims, _owner.RegionObjectCapacity);
            RezzedOnLand = rezzed.ToString(CultureInfo.CurrentCulture);
            TotalCapacity = total.ToString(CultureInfo.CurrentCulture);
            RemainingCapacity = (total - rezzed).ToString(CultureInfo.CurrentCulture);
        }

        internal static (int Rezzed, int Total) LandCapacity(int simWideTotalPrims, int simWideMaxPrims, uint regionMaxTasks) =>
            (simWideTotalPrims, regionMaxTasks > 0 ? (int)Math.Min(simWideMaxPrims, regionMaxTasks) : simWideMaxPrims);

        /// <summary>How much more the land you are on takes, for the end of a sentence; empty when that is not known.</summary>
        internal static string DescribeRoom(int simWideTotalPrims, int simWideMaxPrims, uint regionMaxTasks)
        {
            var (rezzed, total) = LandCapacity(simWideTotalPrims, simWideMaxPrims, regionMaxTasks);
            if (total <= 0)
            {
                return string.Empty;
            }

            return total > rezzed ? $"; this land has room for {total - rezzed:N0} more" : "; this land is full";
        }

        private void ShowNothingSelected()
        {
            RenderInfo = null;
            Cost = null;
            Objects = Prims = "0";
            Download = Physics = Server = Display = SelectedImpact = "-";
            LodLevel = TrianglesShown = PixelArea = HighTriangles = MediumTriangles = LowTriangles = LowestTriangles = "-";
            RefreshLandCapacity();
            Status = "Nothing selected.";
        }
    }
}
