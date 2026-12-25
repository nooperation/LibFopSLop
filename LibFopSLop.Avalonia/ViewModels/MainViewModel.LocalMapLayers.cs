using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>Objects and parcel borders on the Nearby map.</summary>
    public sealed partial class MainViewModel
    {
        private const float DefaultWaterHeight = 20f;
        private readonly Dictionary<ulong, (uint[] Pixels, Bitmap Image)> _localMapObjects = [];
        private readonly Dictionary<ulong, (long Revision, Geometry Lines)> _localMapBorders = [];
        private IReadOnlyList<MapRegionLayer> _localMapLayers = [];
        private bool _isPaintingLocalMap;
        private bool _paintsLocalMapAgain;

        public IReadOnlyList<MapRegionLayer> LocalMapLayers
        {
            get => _localMapLayers;
            private set => SetProperty(ref _localMapLayers, value);
        }

        public bool LocalMapShowsObjects
        {
            get => _settings.LocalMapShowObjects;
            set => SaveLocalMapSetting(value, _settings.LocalMapShowObjects, () => _settings.LocalMapShowObjects = value);
        }

        public bool LocalMapMarksPhysical
        {
            get => _settings.LocalMapMarkPhysical;
            set => SaveLocalMapSetting(value, _settings.LocalMapMarkPhysical, () => _settings.LocalMapMarkPhysical = value);
        }

        public bool LocalMapMarksScripted
        {
            get => _settings.LocalMapMarkScripted;
            set => SaveLocalMapSetting(value, _settings.LocalMapMarkScripted, () => _settings.LocalMapMarkScripted = value);
        }

        public bool LocalMapShowsParcels
        {
            get => _settings.LocalMapShowParcels;
            set => SaveLocalMapSetting(value, _settings.LocalMapShowParcels, () => _settings.LocalMapShowParcels = value);
        }

        public bool LocalMapShowsRanges
        {
            get => _settings.LocalMapShowRanges;
            set => SaveLocalMapSetting(value, _settings.LocalMapShowRanges, () => _settings.LocalMapShowRanges = value);
        }

        public bool LocalMapCameraAtTop
        {
            get => _settings.LocalMapCameraAtTop;
            set => SaveLocalMapSetting(value, _settings.LocalMapCameraAtTop, () => _settings.LocalMapCameraAtTop = value);
        }

        /// <summary>Reads the regions again. Only while the map is on screen; the painting runs on another thread.</summary>
        public async Task RefreshLocalMapLayersAsync()
        {
            if (_isPaintingLocalMap)
            {
                // The choices may have changed since that began
                _paintsLocalMapAgain = true;
                return;
            }

            if (State != SessionState.Connected || _session.Client is not { } client || client.Regions.Current is not { } region)
            {
                ClearLocalMapLayers();
                return;
            }

            _isPaintingLocalMap = true;
            try
            {
                var water = new Dictionary<ulong, float>(_neighborWaterHeights)
                {
                    [region.Handle] = RenderWaterHeight ?? DefaultWaterHeight,
                };
                var (marksPhysical, marksScripted) = (LocalMapMarksPhysical, LocalMapMarksScripted);
                var painted = LocalMapShowsObjects
                    ? await Task.Run(() => LocalMapLayer.Paint(client.Objects.GetObserved(), water, marksPhysical, marksScripted)).ConfigureAwait(true)
                    : [];
                if (State != SessionState.Connected || _session.Client != client)
                {
                    ClearLocalMapLayers();
                    return;
                }

                PublishLocalMapLayers(client, water.Keys, painted);
            }
            catch (Exception exception) when (exception is InvalidOperationException)
            {
                DiagnosticsHub.Record("local-map", "The map layers were not read.", new { error = exception.Message });
            }
            finally
            {
                _isPaintingLocalMap = false;
            }

            if (_paintsLocalMapAgain)
            {
                _paintsLocalMapAgain = false;
                await RefreshLocalMapLayersAsync().ConfigureAwait(true);
            }
        }

        private void PublishLocalMapLayers(SecondLifeClient client, IEnumerable<ulong> regions, Dictionary<ulong, uint[]> painted)
        {
            var layers = new List<MapRegionLayer>();
            foreach (var handle in regions.Order())
            {
                Bitmap? objects = null;
                if (painted.TryGetValue(handle, out var pixels))
                {
                    if (_localMapObjects.TryGetValue(handle, out var before) == false || before.Pixels.AsSpan().SequenceEqual(pixels) == false)
                    {
                        before = (pixels, CreateMapImage(pixels));
                        _localMapObjects[handle] = before;
                    }

                    objects = before.Image;
                }

                Geometry? borders = null;
                if (LocalMapShowsParcels && client.Parcels.GetOverlay(handle) is { } overlay)
                {
                    if (_localMapBorders.TryGetValue(handle, out var before) == false || before.Revision != overlay.Revision)
                    {
                        before = (overlay.Revision, CreateBorderLines(overlay));
                        _localMapBorders[handle] = before;
                    }

                    borders = before.Lines;
                }

                var (gridX, gridY) = RegionDistance.GridFromHandle(handle);
                layers.Add(new MapRegionLayer(gridX, gridY, objects, borders));
            }

            foreach (var gone in _localMapObjects.Keys.Except(painted.Keys).ToList())
            {
                _localMapObjects.Remove(gone);
            }

            foreach (var gone in _localMapBorders.Keys.Except(regions).ToList())
            {
                _localMapBorders.Remove(gone);
            }

            if (layers.SequenceEqual(LocalMapLayers) == false)
            {
                LocalMapLayers = layers;
            }
        }

        /// <summary>The square metres shown as moving and as scripted (diagnostics).</summary>
        internal (int Physical, int Scripted) CountMarkedOnLocalMap()
        {
            return (
                _localMapObjects.Values.Sum(static layer => layer.Pixels.Count(static pixel => pixel == LocalMapLayer.Physical)),
                _localMapObjects.Values.Sum(static layer => layer.Pixels.Count(static pixel => pixel == LocalMapLayer.WithScript)));
        }

        // The images are left to the garbage collector: the renderer may still draw the last frame with them
        private void ClearLocalMapLayers()
        {
            _localMapObjects.Clear();
            _localMapBorders.Clear();
            if (LocalMapLayers.Count > 0)
            {
                LocalMapLayers = [];
            }
        }

        private static WriteableBitmap CreateMapImage(uint[] pixels)
        {
            var image = new WriteableBitmap(
                new PixelSize(LocalMapLayer.Size, LocalMapLayer.Size),
                new Vector(96, 96),
                PixelFormat.Bgra8888,
                AlphaFormat.Premul);
            using var target = image.Lock();
            var bytes = MemoryMarshal.AsBytes(pixels.AsSpan()).ToArray();
            for (var row = 0; row < LocalMapLayer.Size; row++)
            {
                Marshal.Copy(bytes, row * LocalMapLayer.Size * 4, target.Address + (row * target.RowBytes), LocalMapLayer.Size * 4);
            }

            return image;
        }

        private static StreamGeometry CreateBorderLines(ParcelOverlaySnapshot overlay)
        {
            var lines = new StreamGeometry();
            using var context = lines.Open();
            foreach (var border in LocalMapLayer.FindBorders(overlay.Cells))
            {
                context.BeginFigure(new Point(border.FromX, -border.FromY), isFilled: false);
                context.LineTo(new Point(border.ToX, -border.ToY));
                context.EndFigure(isClosed: false);
            }

            return lines;
        }

        private void SaveLocalMapSetting(bool value, bool before, Action store, [System.Runtime.CompilerServices.CallerMemberName] string? name = null)
        {
            if (value == before)
            {
                return;
            }

            store();
            _settings.Save();
            OnPropertyChanged(name);
            _ = RefreshLocalMapLayersAsync();
        }
    }
}
