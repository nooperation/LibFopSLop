using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Media.Immutable;
using Avalonia.Threading;
using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Controls
{
    /// <summary>
    /// A pannable and zoomable Second Life map with region tiles and avatar dots. It is a visual
    /// companion; every map has a textual summary and list of people elsewhere in the UI.
    /// </summary>
    public sealed class MapTileView : Control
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
                ShowDotsProperty,
                MarkersProperty,
                TargetMarkerXProperty,
                TargetMarkerYProperty);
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

            DrawTiles(context, service, zoom, scale, viewLeft, viewTop);
            if (zoom <= 4)
            {
                DrawRegionGrid(context, scale, viewLeft, viewTop);
            }

            DrawLabels(context, scale, viewLeft, viewTop);
            if (ShowDots == true)
            {
                DrawDots(context, scale, viewLeft, viewTop);
            }

            DrawMarkers(context, scale, viewLeft, viewTop);
            DrawTargetMarker(context, scale, viewLeft, viewTop);
        }

        private void DrawTiles(DrawingContext context, MapTileService? service, int zoom, double scale, double viewLeft, double viewTop)
        {
            var tileRegions = MapTileMath.TileRegions(zoom);
            var tilePixels = tileRegions * scale;
            var firstTileX = MapTileMath.AlignToTileSize((int)Math.Floor(viewLeft), tileRegions);
            var lastRegionX = viewLeft + Bounds.Width / scale;
            var bottomRegion = viewTop - Bounds.Height / scale;
            var firstTileY = MapTileMath.AlignToTileSize((int)Math.Floor(bottomRegion), tileRegions);
            var lastRegionY = viewTop;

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

        private void DrawRegionGrid(DrawingContext context, double scale, double viewLeft, double viewTop)
        {
            var firstX = (int)Math.Floor(viewLeft);
            var lastX = (int)Math.Ceiling(viewLeft + Bounds.Width / scale);
            var firstY = (int)Math.Floor(viewTop - Bounds.Height / scale);
            var lastY = (int)Math.Ceiling(viewTop);
            for (var regionX = firstX; regionX <= lastX; regionX++)
            {
                var x = (regionX - viewLeft) * scale;
                context.DrawLine(new Pen(GridBrush, 1), new Point(x, 0), new Point(x, Bounds.Height));
            }

            for (var regionY = firstY; regionY <= lastY; regionY++)
            {
                var y = (viewTop - regionY) * scale;
                context.DrawLine(new Pen(GridBrush, 1), new Point(0, y), new Point(Bounds.Width, y));
            }
        }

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
                if (cell.Right < 0 || cell.Left > Bounds.Width || cell.Bottom < 0 || cell.Top > Bounds.Height)
                {
                    continue;
                }

                // Every visible region gets its name. Clipping to the region cell keeps long names
                // from hiding neighbouring region labels at tighter zoom levels.
                using (context.PushClip(cell.Intersect(new Rect(Bounds.Size))))
                {
                    var text = new FormattedText(
                        label.Name,
                        CultureInfo.CurrentCulture,
                        FlowDirection.LeftToRight,
                        Typeface.Default,
                        Math.Clamp(scale / 14, 9, 13),
                        LabelForeground);
                    var x = cell.X + 3;
                    var y = cell.Y + 2;
                    context.FillRectangle(LabelBackground, new Rect(x - 3, y - 1, text.Width + 6, text.Height + 2), 3);
                    context.DrawText(text, new Point(x, y));
                }
            }
        }

        private void DrawDots(DrawingContext context, double scale, double viewLeft, double viewTop)
        {
            if (Dots is null)
            {
                return;
            }

            var visible = new List<(MapDot Dot, double X, double Y)>();
            foreach (var dot in Dots)
            {
                var x = (dot.RegionX - viewLeft) * scale;
                var y = (viewTop - dot.RegionY) * scale;
                if (x < -30 || x > Bounds.Width + 30 || y < -30 || y > Bounds.Height + 30)
                {
                    continue;
                }

                var brush = dot.IsSelf == true
                    ? SelfBrush
                    : dot.IsLandmark == true
                        ? LandmarkBrush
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

                var text = new FormattedText(
                    entry.Dot.IsSelf == true ? "You" : entry.Dot.Name,
                    CultureInfo.CurrentCulture,
                    FlowDirection.LeftToRight,
                    Typeface.Default,
                    11,
                    LabelForeground);
                var radius = entry.Dot.IsSelf == true || entry.Dot.IsLandmark == true ? 7 : 5;
                if (TryFindLabelOrigin(text, entry.X, entry.Y, radius, occupied, out var origin) == false)
                {
                    continue;
                }

                context.FillRectangle(LabelBackground, new Rect(origin.X - 3, origin.Y - 1, text.Width + 6, text.Height + 2), 3);
                context.DrawText(text, origin);
            }
        }

        private void DrawMarkers(DrawingContext context, double scale, double viewLeft, double viewTop)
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
                if (marker.Kind != MapMarkerKind.LandForSale || marker.Area <= 0)
                {
                    continue;
                }

                var side = Math.Clamp(Math.Sqrt(marker.Area) / 256.0, 0.08, 1.0);
                var rectX = (marker.RegionX - side / 2 - viewLeft) * scale;
                var rectY = (viewTop - marker.RegionY - side / 2) * scale;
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
                var x = (marker.RegionX - viewLeft) * scale;
                var y = (viewTop - marker.RegionY) * scale;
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
                    _ => (OtherBrush, "?", MarkerGlyphBrush),
                };
                var center = new Point(x, y);
                if (marker.Kind == MapMarkerKind.Infohub)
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

                var text = new FormattedText(
                    glyph,
                    CultureInfo.CurrentCulture,
                    FlowDirection.LeftToRight,
                    Typeface.Default,
                    9,
                    glyphBrush);
                context.DrawText(text, new Point(x - text.Width / 2, y - text.Height / 2));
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

            var x = (TargetMarkerX - viewLeft) * scale;
            var y = (viewTop - TargetMarkerY) * scale;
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
            FormattedText text,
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
            foreach (var candidate in candidates)
            {
                var labelX = Math.Clamp(candidate.X, 2, Math.Max(2, Bounds.Width - text.Width - 8));
                var labelY = Math.Clamp(candidate.Y, 2, Math.Max(2, Bounds.Height - text.Height - 4));
                var background = new Rect(labelX - 3, labelY - 1, text.Width + 6, text.Height + 2);
                var padded = new Rect(background.X - 2, background.Y - 2, background.Width + 4, background.Height + 4);
                if (occupied.Any(rect => rect.Intersects(padded)))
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
            if (_dragging == false)
            {
                return;
            }

            var point = e.GetCurrentPoint(this);
            if (_dragPanned == false
                && Math.Abs(point.Position.X - _dragStart.X) + Math.Abs(point.Position.Y - _dragStart.Y) >= 6)
            {
                _dragPanned = true;
                Panned?.Invoke(this, EventArgs.Empty);
            }

            var scale = CurrentScale;
            var deltaX = (point.Position.X - _lastPointer.X) / scale;
            var deltaY = (point.Position.Y - _lastPointer.Y) / scale;
            _lastPointer = point.Position;
            CenterRegionX = MapTileMath.ClampRegionCoordinate(CenterRegionX - deltaX);
            CenterRegionY = MapTileMath.ClampRegionCoordinate(CenterRegionY + deltaY);
            InvalidateVisual();
            e.Handled = true;
        }

        protected override void OnPointerReleased(PointerReleasedEventArgs e)
        {
            base.OnPointerReleased(e);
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
                var scale = CurrentScale;
                var viewLeft = CenterRegionX - Bounds.Width / (2 * scale);
                var viewTop = CenterRegionY + Bounds.Height / (2 * scale);
                var regionX = viewLeft + point.Position.X / scale;
                var regionY = viewTop - point.Position.Y / scale;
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
            var point = e.GetPosition(this);
            var scale = CurrentScale;
            var viewLeft = CenterRegionX - Bounds.Width / (2 * scale);
            var viewTop = CenterRegionY + Bounds.Height / (2 * scale);
            var regionX = viewLeft + point.X / scale;
            var regionY = viewTop - point.Y / scale;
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
