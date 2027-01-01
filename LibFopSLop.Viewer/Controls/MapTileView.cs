using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Media.Immutable;
using Avalonia.Media.TextFormatting;
using Avalonia.Threading;
using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Controls
{
    /// <summary>
    /// A pannable and zoomable Second Life map with region tiles and avatar dots. It is a visual
    /// companion; every map has a textual summary and list of people elsewhere in the UI.
    /// </summary>
    public sealed partial class MapTileView : Control
    {
        public static readonly StyledProperty<MapTileService?> TileServiceProperty =
            AvaloniaProperty.Register<MapTileView, MapTileService?>(nameof(TileService));

        public static readonly StyledProperty<double> CenterRegionXProperty =
            AvaloniaProperty.Register<MapTileView, double>(nameof(CenterRegionX), defaultBindingMode: global::Avalonia.Data.BindingMode.TwoWay);

        public static readonly StyledProperty<double> CenterRegionYProperty =
            AvaloniaProperty.Register<MapTileView, double>(nameof(CenterRegionY), defaultBindingMode: global::Avalonia.Data.BindingMode.TwoWay);

        public static readonly StyledProperty<int> ZoomProperty =
            AvaloniaProperty.Register<MapTileView, int>(nameof(Zoom), 1, defaultBindingMode: global::Avalonia.Data.BindingMode.TwoWay);

        /// <summary>Extra magnification over the native tile resolution. Dots and labels stay legible while the tile is scaled.</summary>
        public static readonly StyledProperty<double> MagnificationProperty =
            AvaloniaProperty.Register<MapTileView, double>(nameof(Magnification), 1.0);

        public static readonly StyledProperty<IReadOnlyList<MapDot>?> DotsProperty =
            AvaloniaProperty.Register<MapTileView, IReadOnlyList<MapDot>?>(nameof(Dots), Array.Empty<MapDot>());

        public static readonly StyledProperty<IReadOnlyList<MapLabel>?> LabelsProperty =
            AvaloniaProperty.Register<MapTileView, IReadOnlyList<MapLabel>?>(nameof(Labels), Array.Empty<MapLabel>());

        public static readonly StyledProperty<bool> ShowCoordinatesProperty =
            AvaloniaProperty.Register<MapTileView, bool>(nameof(ShowCoordinates));

        public static readonly StyledProperty<bool> ShowLabelsProperty =
            AvaloniaProperty.Register<MapTileView, bool>(nameof(ShowLabels), true);

        public static readonly StyledProperty<bool> ShowDotsProperty =
            AvaloniaProperty.Register<MapTileView, bool>(nameof(ShowDots), true);

        public static readonly StyledProperty<bool> IsInteractiveProperty =
            AvaloniaProperty.Register<MapTileView, bool>(nameof(IsInteractive), true);

        /// <summary>Allows the wheel and plus/minus keys to change Zoom. The mini map uses its own magnification buttons.</summary>
        public static readonly StyledProperty<bool> AllowZoomGesturesProperty =
            AvaloniaProperty.Register<MapTileView, bool>(nameof(AllowZoomGestures), true);

        public static readonly StyledProperty<IReadOnlyList<MapMarker>?> MarkersProperty =
            AvaloniaProperty.Register<MapTileView, IReadOnlyList<MapMarker>?>(nameof(Markers), Array.Empty<MapMarker>());

        public static readonly StyledProperty<double> TargetMarkerXProperty =
            AvaloniaProperty.Register<MapTileView, double>(nameof(TargetMarkerX), double.NaN);

        public static readonly StyledProperty<double> TargetMarkerYProperty =
            AvaloniaProperty.Register<MapTileView, double>(nameof(TargetMarkerY), double.NaN);

        public static readonly StyledProperty<IReadOnlyList<MapRegionLayer>?> RegionLayersProperty =
            AvaloniaProperty.Register<MapTileView, IReadOnlyList<MapRegionLayer>?>(nameof(RegionLayers));

        public static readonly StyledProperty<MapViewCone?> ViewConeProperty =
            AvaloniaProperty.Register<MapTileView, MapViewCone?>(nameof(ViewCone));

        /// <summary>Circles around a place, given in regions.</summary>
        public static readonly StyledProperty<MapRings?> RingsProperty =
            AvaloniaProperty.Register<MapTileView, MapRings?>(nameof(Rings));

        public static readonly StyledProperty<double> RotationProperty =
            AvaloniaProperty.Register<MapTileView, double>(nameof(Rotation));

        // MapParcelOutlineColor and MapFrustumColor (skins/default/colors.xml:523-527)
        private static readonly IBrush BorderBrush = new ImmutableSolidColorBrush(Color.Parse("#80FFFF00"));
        private static readonly Pen RingPen = new(new ImmutableSolidColorBrush(Color.Parse("#B0FFFFFF")), 1);
        private static readonly IBrush ConeBrush = new ImmutableSolidColorBrush(Color.Parse("#1AFFFFFF"));
        private const double CellsPerRegion = 64;
        private const double DotReach = 12;
        private static readonly IBrush OceanBrush = new ImmutableSolidColorBrush(Color.Parse("#0A1824"));
        private static readonly IBrush PlaceholderBrush = new ImmutableSolidColorBrush(Color.Parse("#102433"));
        private static readonly IBrush GridBrush = new ImmutableSolidColorBrush(Color.Parse("#22FFFFFF"));
        // Viewer map colors: MapAvatarSelfColor purple, MapAvatarFriendColor yellow,
        // MapAvatarColor green (skins/default/colors.xml).
        private static readonly IBrush SelfBrush = new ImmutableSolidColorBrush(Color.Parse("#B04AD8"));
        private static readonly IBrush FriendBrush = new ImmutableSolidColorBrush(Color.Parse("#FFD54A"));
        private static readonly IBrush OtherBrush = new ImmutableSolidColorBrush(Color.Parse("#45E07E"));
        private static readonly IBrush LandmarkBrush = new ImmutableSolidColorBrush(Color.Parse("#F15BB5"));
        private static readonly IBrush LabelBackground = new ImmutableSolidColorBrush(Color.Parse("#B3121A22"));
        private static readonly IBrush LabelForeground = new ImmutableSolidColorBrush(Color.Parse("#FFFFFFFF"));
        private static readonly IBrush ShadowBrush = new ImmutableSolidColorBrush(Color.Parse("#80000000"));
        private static readonly Pen SelfPen = new(new ImmutableSolidColorBrush(Colors.White), 2);
        private static readonly Pen OtherPen = new(new ImmutableSolidColorBrush(Color.Parse("#CC000000")), 1.5);
        private static readonly IBrush VisitedBrush = new ImmutableSolidColorBrush(Color.Parse("#7FDBCA"));
        private static readonly IBrush NoteBrush = new ImmutableSolidColorBrush(Color.Parse("#FFE27A"));
        private static readonly IBrush InfohubBrush = new ImmutableSolidColorBrush(Color.Parse("#2D9CDB"));
        private static readonly IBrush LandSaleBrush = new ImmutableSolidColorBrush(Color.Parse("#F2C94C"));
        private static readonly IBrush GeneralEventBrush = new ImmutableSolidColorBrush(Color.Parse("#27AE60"));
        private static readonly IBrush ModerateEventBrush = new ImmutableSolidColorBrush(Color.Parse("#F2994A"));
        private static readonly IBrush AdultEventBrush = new ImmutableSolidColorBrush(Color.Parse("#BB6BD9"));
        private static readonly IBrush MarkerGlyphBrush = new ImmutableSolidColorBrush(Colors.White);
        private static readonly IBrush MarkerDarkGlyphBrush = new ImmutableSolidColorBrush(Color.Parse("#202020"));
        private static readonly IBrush LandSaleShade = new ImmutableSolidColorBrush(Color.Parse("#38F2C94C"));
        private static readonly Pen LandSaleShadePen = new(new ImmutableSolidColorBrush(Color.Parse("#88F2C94C")), 1);
        private static readonly IBrush TargetBrush = new ImmutableSolidColorBrush(Color.Parse("#FF2D2D"));
        private static readonly Pen TargetOuterPen = new(new ImmutableSolidColorBrush(Colors.White), 4);
        private static readonly Pen TargetPen = new(TargetBrush, 3);

        private readonly Dictionary<(int Zoom, int X, int Y), Bitmap?> _tileCache = [];
        private readonly HashSet<(int Zoom, int X, int Y)> _requestedTiles = [];
        private readonly Queue<(int Zoom, int X, int Y)> _tileInsertionOrder = new();
        // A long pan decodes a new tile for every step; keep only a bounded window so the map cannot
        // grow the process by hundreds of MB per hour of exploring.
        private const int MaximumCachedTiles = 512;

        // Two screens of region names on the world map; what is over is shaped again
        private const int MaximumShapedTexts = 4096;
        private readonly Dictionary<(string Text, double Size, IBrush Brush), TextLayout> _shapedTexts = [];
        private bool _dragging;
        private bool _dragPanned;
        private Point _dragStart;
        private Point _lastPointer;
        private double _dragStartCenterX;
        private double _dragStartCenterY;

        public MapTileView()
        {
            ClipToBounds = true;
            Focusable = true;
        }

        static MapTileView()
        {
            AffectsRender<MapTileView>(
                TileServiceProperty,
                CenterRegionXProperty,
                CenterRegionYProperty,
                ZoomProperty,
                MagnificationProperty,
                DotsProperty,
                LabelsProperty,
                ShowLabelsProperty,
                ShowCoordinatesProperty,
                ShowDotsProperty,
                MarkersProperty,
                TargetMarkerXProperty,
                TargetMarkerYProperty,
                RegionLayersProperty,
                ViewConeProperty,
                RingsProperty,
                RotationProperty);
        }

        public MapTileService? TileService
        {
            get => GetValue(TileServiceProperty);
            set => SetValue(TileServiceProperty, value);
        }

        public double CenterRegionX
        {
            get => GetValue(CenterRegionXProperty);
            set => SetValue(CenterRegionXProperty, value);
        }

        public double CenterRegionY
        {
            get => GetValue(CenterRegionYProperty);
            set => SetValue(CenterRegionYProperty, value);
        }

        public int Zoom
        {
            get => GetValue(ZoomProperty);
            set => SetValue(ZoomProperty, value);
        }

        public double Magnification
        {
            get => GetValue(MagnificationProperty);
            set => SetValue(MagnificationProperty, value);
        }

        private static double EffectiveMagnification(double magnification)
        {
            return Math.Clamp(magnification, 0.125, 16.0);
        }

        private double CurrentScale => MapTileMath.PixelsPerRegion(MapTileMath.ClampZoom(Zoom)) * EffectiveMagnification(Magnification);

        public IReadOnlyList<MapDot>? Dots
        {
            get => GetValue(DotsProperty);
            set => SetValue(DotsProperty, value);
        }

        public IReadOnlyList<MapLabel>? Labels
        {
            get => GetValue(LabelsProperty);
            set => SetValue(LabelsProperty, value);
        }

        /// <summary>The grid coordinates under each name (llworldmapview.cpp:541).</summary>
        public bool ShowCoordinates
        {
            get => GetValue(ShowCoordinatesProperty);
            set => SetValue(ShowCoordinatesProperty, value);
        }

        public bool ShowLabels
        {
            get => GetValue(ShowLabelsProperty);
            set => SetValue(ShowLabelsProperty, value);
        }

        public bool ShowDots
        {
            get => GetValue(ShowDotsProperty);
            set => SetValue(ShowDotsProperty, value);
        }

        public bool IsInteractive
        {
            get => GetValue(IsInteractiveProperty);
            set => SetValue(IsInteractiveProperty, value);
        }

        public bool AllowZoomGestures
        {
            get => GetValue(AllowZoomGesturesProperty);
            set => SetValue(AllowZoomGesturesProperty, value);
        }

        public IReadOnlyList<MapMarker>? Markers
        {
            get => GetValue(MarkersProperty);
            set => SetValue(MarkersProperty, value);
        }

        public double TargetMarkerX
        {
            get => GetValue(TargetMarkerXProperty);
            set => SetValue(TargetMarkerXProperty, value);
        }

        public double TargetMarkerY
        {
            get => GetValue(TargetMarkerYProperty);
            set => SetValue(TargetMarkerYProperty, value);
        }

        /// <summary>Objects and parcel borders over the tiles.</summary>
        public IReadOnlyList<MapRegionLayer>? RegionLayers
        {
            get => GetValue(RegionLayersProperty);
            set => SetValue(RegionLayersProperty, value);
        }

        public MapRings? Rings
        {
            get => GetValue(RingsProperty);
            set => SetValue(RingsProperty, value);
        }

        public MapViewCone? ViewCone
        {
            get => GetValue(ViewConeProperty);
            set => SetValue(ViewConeProperty, value);
        }

        /// <summary>How far the map is turned around its centre, in radians, clockwise. Names stay upright.</summary>
        public double Rotation
        {
            get => GetValue(RotationProperty);
            set => SetValue(RotationProperty, value);
        }

        /// <summary>The hover text for a place on the map and the avatar next to it. Without it there is none.</summary>
        public Func<double, double, MapDot?, string?>? HoverTextRequested { get; set; }

        public event EventHandler<MapRegionClickedEventArgs>? RegionClicked;
        public event EventHandler<MapRegionClickedEventArgs>? RegionDoubleTapped;
        public event EventHandler? Panned;

        /// <summary>Raised by the wheel when zoom gestures drive detail magnification instead of tile zoom.</summary>
        public event EventHandler<bool>? DetailZoomRequested;

        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
        {
            base.OnPropertyChanged(change);
            if (change.Property == IsInteractiveProperty)
            {
                Focusable = IsInteractive;
            }
        }

        public override void Render(DrawingContext context)
        {
            var bounds = new Rect(Bounds.Size);
            context.FillRectangle(OceanBrush, bounds);
            if (Bounds.Width <= 1 || Bounds.Height <= 1)
            {
                return;
            }

            var service = TileService;
            var zoom = MapTileMath.ClampZoom(Zoom);
            var scale = CurrentScale;
            var centerX = MapTileMath.ClampRegionCoordinate(CenterRegionX);
            var centerY = MapTileMath.ClampRegionCoordinate(CenterRegionY);
            var viewLeft = centerX - Bounds.Width / (2 * scale);
            var viewTop = centerY + Bounds.Height / (2 * scale);

            using (context.PushTransform(TurnMatrix(Rotation)))
            {
                var area = TurnedArea();
                DrawTiles(context, service, zoom, scale, viewLeft, viewTop, area);
                DrawRegionLayers(context, scale, viewLeft, viewTop, area);
                if (zoom <= 4)
                {
                    DrawRegionGrid(context, scale, viewLeft, viewTop, area);
                }

                DrawViewCone(context, scale, viewLeft, viewTop);
                if (Rings is { } rings)
                {
                    var middle = new Point((rings.RegionX - viewLeft) * scale, (viewTop - rings.RegionY) * scale);
                    foreach (var radius in rings.Radii)
                    {
                        context.DrawEllipse(null, RingPen, middle, radius * scale, radius * scale);
                    }
                }
            }

            DrawLabels(context, scale, viewLeft, viewTop);
            if (ShowDots == true)
            {
                // Under the dots: people stand where they arrived last
                DrawMarkers(context, scale, viewLeft, viewTop, underPeople: true);
                DrawDots(context, scale, viewLeft, viewTop);
            }

            DrawMarkers(context, scale, viewLeft, viewTop, underPeople: false);
            DrawTargetMarker(context, scale, viewLeft, viewTop);
        }

        private Matrix TurnMatrix(double angle)
        {
            if (angle == 0)
            {
                return Matrix.Identity;
            }

            var middle = new Rect(Bounds.Size).Center;
            return Matrix.CreateTranslation(-middle.X, -middle.Y) * Matrix.CreateRotation(angle) * Matrix.CreateTranslation(middle.X, middle.Y);
        }

        // What has to be drawn before turning, so that no corner stays empty after it
        private Rect TurnedArea()
        {
            var bounds = new Rect(Bounds.Size);
            if (Rotation == 0)
            {
                return bounds;
            }

            var side = Math.Sqrt((bounds.Width * bounds.Width) + (bounds.Height * bounds.Height));
            return bounds.CenterRect(new Rect(0, 0, side, side));
        }

        private Point ToScreen(double regionX, double regionY, double scale, double viewLeft, double viewTop) =>
            TurnMatrix(Rotation).Transform(new Point((regionX - viewLeft) * scale, (viewTop - regionY) * scale));

        private (double RegionX, double RegionY) ToRegion(Point point)
        {
            var scale = CurrentScale;
            var straight = TurnMatrix(-Rotation).Transform(point);
            return (
                CenterRegionX + ((straight.X - (Bounds.Width / 2)) / scale),
                CenterRegionY - ((straight.Y - (Bounds.Height / 2)) / scale));
        }

        /// <summary>The avatar next to a point of this control, or null.</summary>
        /// <summary>The place on the grid under a point of the control.</summary>
        public (double RegionX, double RegionY) PointToRegion(Point point) => ToRegion(point);

        /// <summary>The nearest mark around a place, or null.</summary>
        public MapMarker? FindMarker(double regionX, double regionY)
        {
            var reach = DotReach / CurrentScale;
            return Markers?
                .Select(marker => (Marker: marker, Distance: Math.Sqrt(Math.Pow(marker.RegionX - regionX, 2) + Math.Pow(marker.RegionY - regionY, 2))))
                .Where(entry => entry.Distance <= reach)
                .OrderByDescending(static entry => entry.Marker.Kind == MapMarkerKind.Note)
                .ThenBy(static entry => entry.Distance)
                .Select(static entry => entry.Marker)
                .FirstOrDefault();
        }

        public MapDot? FindDot(Point point)
        {
            if (ShowDots == false || Dots is null)
            {
                return null;
            }

            var (regionX, regionY) = ToRegion(point);
            var reach = DotReach / CurrentScale;
            return Dots
                .Select(dot => (Dot: dot, Distance: Math.Sqrt(Math.Pow(dot.RegionX - regionX, 2) + Math.Pow(dot.RegionY - regionY, 2))))
                .Where(entry => entry.Distance <= reach)
                .OrderBy(entry => entry.Distance)
                .Select(entry => entry.Dot)
                .FirstOrDefault();
        }

        private void DrawRegionLayers(DrawingContext context, double scale, double viewLeft, double viewTop, Rect area)
        {
            foreach (var layer in RegionLayers ?? [])
            {
                var region = new Rect((layer.GridX - viewLeft) * scale, (viewTop - layer.GridY - 1) * scale, scale, scale);
                if (region.Intersects(area) == false)
                {
                    continue;
                }

                if (layer.Objects is not null)
                {
                    context.DrawImage(layer.Objects, region);
                }

                if (layer.Borders is not null)
                {
                    var cell = scale / CellsPerRegion;
                    using (context.PushTransform(Matrix.CreateScale(cell, cell) * Matrix.CreateTranslation(region.Left, region.Bottom)))
                    {
                        context.DrawGeometry(null, new Pen(BorderBrush, 1 / cell), layer.Borders);
                    }
                }
            }
        }

        private void DrawViewCone(DrawingContext context, double scale, double viewLeft, double viewTop)
        {
            if (ViewCone is not { Angle: > 0, Regions: > 0 } cone)
            {
                return;
            }

            var eye = new Point((cone.RegionX - viewLeft) * scale, (viewTop - cone.RegionY) * scale);
            var radius = cone.Regions * scale;
            var geometry = new StreamGeometry();
            using (var figure = geometry.Open())
            {
                figure.BeginFigure(eye, isFilled: true);
                figure.LineTo(Edge(cone.Heading + (cone.Angle / 2)));
                figure.ArcTo(Edge(cone.Heading - (cone.Angle / 2)), new Size(radius, radius), 0, cone.Angle > Math.PI, SweepDirection.Clockwise);
                figure.EndFigure(isClosed: true);
            }

            context.DrawGeometry(ConeBrush, null, geometry);

            Point Edge(double angle) => new(eye.X + (Math.Cos(angle) * radius), eye.Y - (Math.Sin(angle) * radius));
        }

        private void DrawTiles(DrawingContext context, MapTileService? service, int zoom, double scale, double viewLeft, double viewTop, Rect area)
        {
            var tileRegions = MapTileMath.TileRegions(zoom);
            var tilePixels = tileRegions * scale;
            var firstTileX = MapTileMath.AlignToTileSize((int)Math.Floor(viewLeft + (area.Left / scale)), tileRegions);
            var lastRegionX = viewLeft + (area.Right / scale);
            var bottomRegion = viewTop - (area.Bottom / scale);
            var firstTileY = MapTileMath.AlignToTileSize((int)Math.Floor(bottomRegion), tileRegions);
            var lastRegionY = viewTop - (area.Top / scale);

            for (var tileX = firstTileX; tileX <= lastRegionX; tileX += tileRegions)
            {
                var screenX = (tileX - viewLeft) * scale;
                for (var tileY = firstTileY; tileY <= lastRegionY; tileY += tileRegions)
                {
                    var screenY = (viewTop - (tileY + tileRegions)) * scale;
                    var destination = new Rect(screenX, screenY, tilePixels, tilePixels);
                    if (service is null)
                    {
                        context.FillRectangle(PlaceholderBrush, destination);
                        continue;
                    }

                    var key = (zoom, tileX, tileY);
                    if (_tileCache.TryGetValue(key, out var tile) == false)
                    {
                        context.FillRectangle(PlaceholderBrush, destination);
                        if (_requestedTiles.Add(key) == true)
                        {
                            _ = LoadTileAsync(service, key);
                        }
                    }
                    else if (tile is not null)
                    {
                        context.DrawImage(tile, destination);
                    }
                    else
                    {
                        context.FillRectangle(PlaceholderBrush, destination);
                    }
                }
            }
        }

        private async Task LoadTileAsync(MapTileService service, (int Zoom, int X, int Y) key)
        {
            var tile = await service.GetTileAsync(key.Zoom, key.X, key.Y, CancellationToken.None).ConfigureAwait(true);
            _tileCache[key] = tile;
            _tileInsertionOrder.Enqueue(key);
            while (_tileCache.Count > MaximumCachedTiles && _tileInsertionOrder.Count > 0)
            {
                var oldest = _tileInsertionOrder.Dequeue();
                if (_tileCache.Remove(oldest, out var evicted) == true)
                {
                    evicted?.Dispose();
                    _requestedTiles.Remove(oldest);
                }
            }

            InvalidateVisual();
        }

        /// <summary>Releases cached tile bitmaps when the map view leaves the visual tree.</summary>
        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnDetachedFromVisualTree(e);
            ClearTileCache();
            ClearShapedTexts();
        }

        private void ClearTileCache()
        {
            foreach (var tile in _tileCache.Values)
            {
                tile?.Dispose();
            }

            _tileCache.Clear();
            _requestedTiles.Clear();
            _tileInsertionOrder.Clear();
        }

        private void DrawRegionGrid(DrawingContext context, double scale, double viewLeft, double viewTop, Rect area)
        {
            var firstX = (int)Math.Floor(viewLeft + (area.Left / scale));
            var lastX = (int)Math.Ceiling(viewLeft + (area.Right / scale));
            var firstY = (int)Math.Floor(viewTop - (area.Bottom / scale));
            var lastY = (int)Math.Ceiling(viewTop - (area.Top / scale));
            for (var regionX = firstX; regionX <= lastX; regionX++)
            {
                var x = (regionX - viewLeft) * scale;
                context.DrawLine(new Pen(GridBrush, 1), new Point(x, area.Top), new Point(x, area.Bottom));
            }

            for (var regionY = firstY; regionY <= lastY; regionY++)
            {
                var y = (viewTop - regionY) * scale;
                context.DrawLine(new Pen(GridBrush, 1), new Point(area.Left, y), new Point(area.Right, y));
            }
        }

        internal static string LabelWithCoordinates(MapLabel label) => string.Create(CultureInfo.InvariantCulture, $"{label.Name}\n[{Math.Floor(label.RegionX):0}, {Math.Floor(label.RegionY):0}]");

        private void DrawLabels(DrawingContext context, double scale, double viewLeft, double viewTop)
        {
            if (ShowLabels == false || scale < 28 || Labels is null)
            {
                return;
            }

            foreach (var label in Labels)
            {
                var cell = new Rect(
                    (label.RegionX - viewLeft) * scale,
                    (viewTop - label.RegionY - 1) * scale,
                    scale,
                    scale);
                if (Rotation != 0)
                {
                    // The cell is turned but its name is not: the same size, around the turned middle
                    var middle = ToScreen(label.RegionX + 0.5, label.RegionY + 0.5, scale, viewLeft, viewTop);
                    cell = new Rect(middle.X - (scale / 2), middle.Y - (scale / 2), scale, scale);
                }

                if (cell.Right < 0 || cell.Left > Bounds.Width || cell.Bottom < 0 || cell.Top > Bounds.Height)
                {
                    continue;
                }

                // Every visible region gets its name. Clipping to the region cell keeps long names
                // from hiding neighbouring region labels at tighter zoom levels.
                using (context.PushClip(cell.Intersect(new Rect(Bounds.Size))))
                {
                    var name = ShowCoordinates ? LabelWithCoordinates(label) : label.Name;
                    var usual = Math.Clamp(scale / 14, 9, 13);
                    var text = ShapeText(name, TextSizes.Painted(usual), LabelForeground);
                    if (text.Width > cell.Width - 3)
                    {
                        // Large text that does not fit says less than small text that does
                        text = ShapeText(name, usual, LabelForeground);
                    }

                    var x = cell.X + 3;
                    var y = cell.Y + 2;
                    context.FillRectangle(LabelBackground, new Rect(x - 3, y - 1, text.Width + 6, text.Height + 2), 3);
                    text.Draw(context, new Point(x, y));
                }
            }
        }

        /// <summary>
        /// A label laid out once and drawn many times. The mini map draws again with every turn of the camera, and
        /// shaping each name anew (FormattedText does it for its size and again to draw) was a tenth of the UI
        /// thread's time while the camera moved among 50 people.
        /// </summary>
        private TextLayout ShapeText(string text, double size, IBrush brush)
        {
            if (_shapedTexts.TryGetValue((text, size, brush), out var known))
            {
                return known;
            }

            if (_shapedTexts.Count >= MaximumShapedTexts)
            {
                ClearShapedTexts();
            }

            var layout = new TextLayout(text, Typeface.Default, size, brush);
            _shapedTexts[(text, size, brush)] = layout;
            return layout;
        }

        private void ClearShapedTexts()
        {
            foreach (var layout in _shapedTexts.Values)
            {
                layout.Dispose();
            }

            _shapedTexts.Clear();
        }

        private void DrawDots(DrawingContext context, double scale, double viewLeft, double viewTop)
        {
            if (Dots is null)
            {
                return;
            }

            var visible = new List<(MapDot Dot, double X, double Y)>();
            // Friends lie on top of strangers, and the own dot on top of everybody (llnetmap.cpp, "Sort avatars so non-friends are drawn first")
            foreach (var dot in Dots.OrderBy(static dot => dot.IsSelf ? 3 : dot.IsLandmark ? 2 : dot.IsFriend ? 1 : 0))
            {
                var (x, y) = ToScreen(dot.RegionX, dot.RegionY, scale, viewLeft, viewTop);
                if (x < -30 || x > Bounds.Width + 30 || y < -30 || y > Bounds.Height + 30)
                {
                    continue;
                }

                var brush = dot.IsSelf == true
                    ? SelfBrush
                    : dot.IsLandmark == true
                        ? LandmarkBrush
                        : dot.Rgb is { } rgb
                            ? new ImmutableSolidColorBrush(Color.FromUInt32(0xFF000000 | rgb))
                            : dot.IsFriend == true ? FriendBrush : OtherBrush;
                var radius = dot.IsSelf == true || dot.IsLandmark == true ? 7 : 5;
                context.DrawEllipse(ShadowBrush, null, new Point(x + 1, y + 1), radius + 3, radius + 3);
                context.DrawEllipse(brush, dot.IsSelf == true ? SelfPen : OtherPen, new Point(x, y), radius, radius);
                visible.Add((dot, x, y));
            }

            // Draw every dot before names so a label background cannot hide another avatar's marker.
            var occupied = new List<Rect>();
            foreach (var entry in visible.OrderByDescending(item => item.Dot.IsSelf || item.Dot.IsLandmark))
            {
                if (entry.Dot.IsSelf == false
                    && entry.Dot.IsLandmark == false
                    && (ShowLabels == false || string.IsNullOrEmpty(entry.Dot.Name)))
                {
                    continue;
                }

                var text = ShapeText(entry.Dot.IsSelf == true ? "You" : entry.Dot.Name, TextSizes.Painted(11), LabelForeground);
                var radius = entry.Dot.IsSelf == true || entry.Dot.IsLandmark == true ? 7 : 5;
                if (TryFindLabelOrigin(text, entry.X, entry.Y, radius, occupied, out var origin) == false)
                {
                    continue;
                }

                context.FillRectangle(LabelBackground, new Rect(origin.X - 3, origin.Y - 1, text.Width + 6, text.Height + 2), 3);
                text.Draw(context, origin);
            }
        }

        private void DrawMarkers(DrawingContext context, double scale, double viewLeft, double viewTop, bool underPeople)
        {
            if (Markers is null)
            {
                return;
            }

            // Land-for-sale rows carry the parcel area; shade a square of equivalent area under
            // its marker so a listing is visible even when its icon is small.
            var viewport = new Rect(Bounds.Size);
            foreach (var marker in Markers)
            {
                if (underPeople || marker.Kind != MapMarkerKind.LandForSale || marker.Area <= 0)
                {
                    continue;
                }

                var side = Math.Clamp(Math.Sqrt(marker.Area) / 256.0, 0.08, 1.0);
                var middle = ToScreen(marker.RegionX, marker.RegionY, scale, viewLeft, viewTop);
                var rectX = middle.X - (side * scale / 2);
                var rectY = middle.Y - (side * scale / 2);
                var shade = new Rect(rectX, rectY, side * scale, side * scale).Intersect(viewport);
                if (shade.Width <= 0 || shade.Height <= 0)
                {
                    continue;
                }

                context.FillRectangle(LandSaleShade, shade);
                context.DrawRectangle(null, LandSaleShadePen, shade);
            }

            foreach (var marker in Markers)
            {
                if ((marker.Kind is MapMarkerKind.Visited or MapMarkerKind.Note) != underPeople)
                {
                    continue;
                }

                var (x, y) = ToScreen(marker.RegionX, marker.RegionY, scale, viewLeft, viewTop);
                if (x < -20 || x > Bounds.Width + 20 || y < -20 || y > Bounds.Height + 20)
                {
                    continue;
                }

                var (brush, glyph, glyphBrush) = marker.Kind switch
                {
                    MapMarkerKind.Infohub => (InfohubBrush, "i", MarkerGlyphBrush),
                    MapMarkerKind.LandForSale => (LandSaleBrush, "$", MarkerDarkGlyphBrush),
                    MapMarkerKind.GeneralEvent => (GeneralEventBrush, "E", MarkerGlyphBrush),
                    MapMarkerKind.ModerateEvent => (ModerateEventBrush, "E", MarkerGlyphBrush),
                    MapMarkerKind.AdultEvent => (AdultEventBrush, "E", MarkerGlyphBrush),
                    MapMarkerKind.Note => (NoteBrush, "✎", MarkerDarkGlyphBrush),
                    MapMarkerKind.Visited => (VisitedBrush, "✓", MarkerDarkGlyphBrush),
                    _ => (OtherBrush, "?", MarkerGlyphBrush),
                };
                var center = new Point(x, y);
                if (marker.Kind is MapMarkerKind.Infohub or MapMarkerKind.Visited)
                {
                    context.DrawEllipse(ShadowBrush, null, new Point(x + 1, y + 1), 8, 8);
                    context.DrawEllipse(brush, OtherPen, center, 7, 7);
                }
                else
                {
                    var box = new Rect(x - 7, y - 7, 14, 14);
                    context.DrawRectangle(ShadowBrush, null, new Rect(x - 6, y - 6, 14, 14), 3, 3);
                    context.DrawRectangle(brush, OtherPen, box, 3, 3);
                }

                var text = ShapeText(glyph, 9, glyphBrush);
                text.Draw(context, new Point(x - text.Width / 2, y - text.Height / 2));
            }
        }

        private void DrawTargetMarker(DrawingContext context, double scale, double viewLeft, double viewTop)
        {
            if (double.IsFinite(TargetMarkerX) == false
                || double.IsFinite(TargetMarkerY) == false
                || TargetMarkerX < 0
                || TargetMarkerY < 0)
            {
                return;
            }

            var (x, y) = ToScreen(TargetMarkerX, TargetMarkerY, scale, viewLeft, viewTop);
            if (x < -20 || x > Bounds.Width + 20 || y < -20 || y > Bounds.Height + 20)
            {
                return;
            }

            var center = new Point(x, y);
            context.DrawEllipse(null, TargetOuterPen, center, 10, 10);
            context.DrawEllipse(null, TargetPen, center, 10, 10);
            context.DrawEllipse(TargetBrush, null, center, 2, 2);
        }

        private bool TryFindLabelOrigin(
            TextLayout text,
            double dotX,
            double dotY,
            double radius,
            List<Rect> occupied,
            out Point origin)
        {
            var candidates = new[]
            {
                new Point(dotX + radius + 4, dotY - text.Height / 2),
                new Point(dotX - radius - 4 - text.Width, dotY - text.Height / 2),
                new Point(dotX - text.Width / 2, dotY - radius - 4 - text.Height),
                new Point(dotX - text.Width / 2, dotY + radius + 4),
            };
            var dot = new Rect(dotX - radius, dotY - radius, radius * 2, radius * 2);
            foreach (var candidate in candidates)
            {
                var labelX = Math.Clamp(candidate.X, 2, Math.Max(2, Bounds.Width - text.Width - 8));
                var labelY = Math.Clamp(candidate.Y, 2, Math.Max(2, Bounds.Height - text.Height - 4));
                var background = new Rect(labelX - 3, labelY - 1, text.Width + 6, text.Height + 2);
                var padded = new Rect(background.X - 2, background.Y - 2, background.Width + 4, background.Height + 4);
                // Pushed back from the edge of the map it may come to lie on the dot it names
                if (background.Intersects(dot) || occupied.Any(rect => rect.Intersects(padded)))
                {
                    continue;
                }

                occupied.Add(padded);
                origin = new Point(labelX, labelY);
                return true;
            }

            origin = default;
            return false;
        }

        protected override void OnPointerPressed(PointerPressedEventArgs e)
        {
            base.OnPointerPressed(e);
            if (IsInteractive == false)
            {
                return;
            }

            if (e.Pointer.Type == PointerType.Touch)
            {
                OnTouchPressed(e);
                return;
            }

            var point = e.GetCurrentPoint(this);
            if (point.Properties.IsLeftButtonPressed == false)
            {
                return;
            }

            Focus();
            _dragging = true;
            _dragPanned = false;
            _dragStart = point.Position;
            _lastPointer = point.Position;
            _dragStartCenterX = CenterRegionX;
            _dragStartCenterY = CenterRegionY;
            e.Pointer.Capture(this);
            e.Handled = true;
        }

        protected override void OnPointerMoved(PointerEventArgs e)
        {
            base.OnPointerMoved(e);
            if (e.Pointer.Type == PointerType.Touch)
            {
                if (IsInteractive)
                {
                    OnTouchMoved(e);
                }

                return;
            }

            if (_dragging == false)
            {
                ShowHoverText(e.GetPosition(this));
                return;
            }

            var point = e.GetCurrentPoint(this);
            if (_dragPanned == false
                && Math.Abs(point.Position.X - _dragStart.X) + Math.Abs(point.Position.Y - _dragStart.Y) >= 6)
            {
                _dragPanned = true;
                Panned?.Invoke(this, EventArgs.Empty);
            }

            MoveBy(_lastPointer, point.Position);
            _lastPointer = point.Position;
            InvalidateVisual();
            e.Handled = true;
        }

        private void ShowHoverText(Point point)
        {
            if (HoverTextRequested is null)
            {
                return;
            }

            var (regionX, regionY) = ToRegion(point);
            ToolTip.SetTip(this, HoverTextRequested(regionX, regionY, FindDot(point)));
        }

        protected override void OnPointerReleased(PointerReleasedEventArgs e)
        {
            base.OnPointerReleased(e);
            if (e.Pointer.Type == PointerType.Touch)
            {
                if (IsInteractive)
                {
                    OnTouchReleased(e);
                }

                return;
            }

            if (_dragging == false)
            {
                return;
            }

            _dragging = false;
            e.Pointer.Capture(null);
            var point = e.GetCurrentPoint(this);
            var moved = Math.Abs(point.Position.X - _dragStart.X) + Math.Abs(point.Position.Y - _dragStart.Y);
            if (moved < 6)
            {
                var (regionX, regionY) = ToRegion(point.Position);
                if (regionX >= 0 && regionY >= 0)
                {
                    RegionClicked?.Invoke(this, new MapRegionClickedEventArgs(regionX, regionY));
                }
            }

            e.Handled = true;
        }

        protected override void OnDoubleTapped(TappedEventArgs e)
        {
            base.OnDoubleTapped(e);
            var (regionX, regionY) = ToRegion(e.GetPosition(this));
            if (regionX < 0 || regionY < 0)
            {
                return;
            }

            RegionDoubleTapped?.Invoke(this, new MapRegionClickedEventArgs(regionX, regionY));
            e.Handled = true;
        }

        protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
        {
            base.OnPointerWheelChanged(e);
            if (IsInteractive == false)
            {
                return;
            }

            if (AllowZoomGestures == false)
            {
                if (e.Delta.Y != 0)
                {
                    DetailZoomRequested?.Invoke(this, e.Delta.Y > 0);
                    e.Handled = true;
                }

                return;
            }

            // Windows convention: wheel up zooms in. A lower zoom level shows fewer regions
            // at a larger scale, so wheel up decreases the level.
            var next = MapTileMath.ClampZoom(Zoom + (e.Delta.Y > 0 ? -1 : 1));
            if (next != Zoom)
            {
                Zoom = next;
                InvalidateVisual();
            }

            e.Handled = true;
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (IsInteractive == false)
            {
                return;
            }

            var step = Math.Max(1, MapTileMath.TileRegions(Zoom));
            switch (e.Key)
            {
                case Key.Left:
                    CenterRegionX = MapTileMath.ClampRegionCoordinate(CenterRegionX - step);
                    break;
                case Key.Right:
                    CenterRegionX = MapTileMath.ClampRegionCoordinate(CenterRegionX + step);
                    break;
                case Key.Up:
                    CenterRegionY = MapTileMath.ClampRegionCoordinate(CenterRegionY + step);
                    break;
                case Key.Down:
                    CenterRegionY = MapTileMath.ClampRegionCoordinate(CenterRegionY - step);
                    break;
                case Key.Add or Key.OemPlus when AllowZoomGestures == true:
                    Zoom = MapTileMath.ClampZoom(Zoom - 1);
                    break;
                case Key.Subtract or Key.OemMinus when AllowZoomGestures == true:
                    Zoom = MapTileMath.ClampZoom(Zoom + 1);
                    break;
                default:
                    return;
            }

            InvalidateVisual();
            e.Handled = true;
        }
    }
}
