using System.Diagnostics;
using System.Globalization;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using LibFopSLop.Avalonia.Controls;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Views
{
    public sealed record HeavyObjectRow(HeavyObject Item, string Name)
    {
        public string Distance => string.Create(CultureInfo.CurrentCulture, $"{Item.Distance:0} m");

        public string Parts => Item.Parts.ToString("N0", CultureInfo.CurrentCulture);

        public string Triangles => Item.Triangles.ToString("N0", CultureInfo.CurrentCulture);

        public string Textures => Megabytes(Item.TextureBytes);

        public string OwnTextures => Megabytes(Item.OwnTextureBytes);

        public override string ToString() =>
            $"{Name}, {Distance} away, {Parts} parts, {Triangles} triangles, {Textures} of textures, {OwnTextures} only its own";

        internal static string Megabytes(long bytes) => string.Create(CultureInfo.CurrentCulture, $"{bytes / (1024.0 * 1024.0):0.0} MB");
    }

    /// <summary>Lists the objects around that cost the most to draw, to hide them.</summary>
    public partial class HeavyObjectsWindow : Window
    {
        private const int ShownRows = 100;
        private readonly MainViewModel? _owner;
        private readonly Func<WorldViewport?>? _viewport;
        private IReadOnlyList<HeavyObject> _measured = [];
        private bool _isMeasuring;

        public HeavyObjectsWindow()
        {
            InitializeComponent();
        }

        public HeavyObjectsWindow(MainViewModel owner, Func<WorldViewport?> viewport)
            : this()
        {
            _owner = owner;
            _viewport = viewport;
            owner.HiddenObjectsChanged += OnHiddenObjectsChanged;
            Closed += (_, _) => owner.HiddenObjectsChanged -= OnHiddenObjectsChanged;
            OrderBox.SelectionChanged += (_, _) =>
            {
                ShowRows();
                _ = ReadNamesAsync(owner);
            };
            ObjectList.SelectionChanged += (_, _) => UpdateButtons();
            ObjectList.DoubleTapped += (_, _) => LookAtSelected();
            ObjectList.KeyDown += OnListKeyDown;
            Opened += (_, _) => _ = MeasureAsync();
            UpdateButtons();
        }

        private HeavyObjectRow[] Selected => ObjectList.SelectedItems?.OfType<HeavyObjectRow>().ToArray() ?? [];

        private void OnHiddenObjectsChanged(object? sender, EventArgs e) => _ = MeasureAsync();

        private async Task MeasureAsync()
        {
            if (_isMeasuring || _owner is not { } owner)
            {
                return;
            }

            if (_viewport?.Invoke() is not { } viewport)
            {
                StatusText.Text = "The world view is not open.";
                return;
            }

            _isMeasuring = true;
            try
            {
                var textures = viewport.CaptureTextureBytes();
                var scene = owner.RenderScene.Capture(includeAttachmentState: false);
                var hidden = owner.DerenderedObjects;
                var camera = owner.RenderCamera.CapturePose().Eye;
                var drawDistance = owner.EffectiveWorldDrawDistance;
                var factor = WorldMeshBuilder.RenderVolumeLodFactor;
                var started = Stopwatch.GetTimestamp();
                _measured = await Task.Run(() => HeavyObjects.Measure(scene, textures, hidden, camera, drawDistance, factor));
                var triangles = _measured.Sum(static item => (long)item.Triangles);
                StatusText.Text = string.Create(
                    CultureInfo.CurrentCulture,
                    $"{_measured.Count:N0} objects with {triangles:N0} triangles. All textures loaded now take {HeavyObjectRow.Megabytes(textures.Values.Sum())}.");
                DiagnosticsHub.Record("heavy-objects", "Objects measured.", new
                {
                    objects = _measured.Count,
                    triangles,
                    textures = textures.Count,
                    textureBytes = textures.Values.Sum(),
                    milliseconds = Stopwatch.GetElapsedTime(started).TotalMilliseconds,
                });
                ShowRows();
            }
            finally
            {
                _isMeasuring = false;
            }

            await ReadNamesAsync(owner);
        }

        private void ShowRows()
        {
            if (_owner is not { } owner)
            {
                return;
            }

            var selected = Selected.Select(static row => row.Item.Id).ToHashSet();
            var rows = HeavyObjects.Heaviest(_measured, (HeavyObjectOrder)Math.Max(0, OrderBox.SelectedIndex), ShownRows)
                .Select(item => new HeavyObjectRow(item, owner.ObservedObjectName(item.Id) ?? "(no name yet)"))
                .ToArray();
            ObjectList.ItemsSource = rows;
            foreach (var row in rows.Where(row => selected.Contains(row.Item.Id)))
            {
                ObjectList.SelectedItems?.Add(row);
            }

            UpdateButtons();
        }

        /// <summary>The grid tells the names only when asked, and some answers take a moment.</summary>
        private async Task ReadNamesAsync(MainViewModel owner)
        {
            var unnamed = ObjectList.Items.OfType<HeavyObjectRow>().Select(static row => row.Item.Id).Where(id => owner.ObservedObjectName(id) is null).ToArray();
            if (unnamed.Length == 0 || await owner.AskForObjectNamesAsync(unnamed) == false)
            {
                return;
            }

            await Task.Delay(TimeSpan.FromSeconds(2));
            if (IsVisible)
            {
                ShowRows();
            }
        }

        private void UpdateButtons()
        {
            var count = Selected.Length;
            LookButton.IsEnabled = count == 1;
            HideButton.IsEnabled = count > 0;
        }

        private void LookAtSelected()
        {
            if (Selected is [var row])
            {
                _owner?.ZoomToObject(row.Item.Id, row.Item.Position);
            }
        }

        private void OnListKeyDown(object? sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                LookAtSelected();
                e.Handled = true;
            }
            else if (e.Key == Key.Delete)
            {
                HideSelected();
                e.Handled = true;
            }
        }

        private void HideSelected()
        {
            foreach (var row in Selected)
            {
                _owner?.DerenderObject(row.Item.Id);
            }
        }

        private void OnLookClick(object? sender, RoutedEventArgs e) => LookAtSelected();

        private void OnHideClick(object? sender, RoutedEventArgs e) => HideSelected();

        private void OnHiddenClick(object? sender, RoutedEventArgs e) => (Owner as MainWindow)?.ShowHiddenObjects();

        private void OnRefreshClick(object? sender, RoutedEventArgs e) => _ = MeasureAsync();

        private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
    }
}
