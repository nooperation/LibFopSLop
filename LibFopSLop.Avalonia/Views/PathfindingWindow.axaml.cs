using System.Globalization;
using System.Numerics;
using System.Text;
using Avalonia.Controls;
using Avalonia.Interactivity;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Avalonia.World;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Avalonia.Views
{
    public enum PathfindingWindowMode
    {
        Linksets,
        Characters,
    }

    /// <summary>
    /// Read-only pathfinding list behind menu_object.xml's "Show in Region Objects"
    /// (Pathfinding.Linksets.Select) and "Show in characters" (Pathfinding.Characters.Select).
    /// The official floaters fetch RegionObjects/CharacterProperties and select the clicked object's
    /// row; this window does the same and marks matched rows with '*'. Editing linkset use and
    /// walkability coefficients is not exposed yet.
    /// </summary>
    public partial class PathfindingWindow : Window
    {
        private readonly MainViewModel? _owner;
        private readonly PathfindingWindowMode _mode;
        private readonly IReadOnlyList<Guid> _selectedIds = [];
        private readonly string? _filterName;
        private bool _busy;
        private IReadOnlyList<PathfindingLinkset> _linksets = [];
        private IReadOnlyList<PathfindingCharacter> _characters = [];

        public PathfindingWindow()
        {
            InitializeComponent();
        }

        public PathfindingWindow(
            MainViewModel owner,
            PathfindingWindowMode mode,
            IReadOnlyList<Guid> selectedIds,
            string? filterName)
            : this()
        {
            _owner = owner;
            _mode = mode;
            _selectedIds = selectedIds;
            _filterName = filterName;
            var label = mode == PathfindingWindowMode.Linksets ? "Region Objects" : "Characters";
            Title = $"Pathfinding — {label}";
            HeadingText.Text = $"Pathfinding {label}";
            SubtitleText.Text = string.IsNullOrWhiteSpace(filterName)
                ? "Rows fetched from the region pathfinding capability; '*' marks the clicked selection."
                : $"Rows fetched from the region pathfinding capability; '*' marks the clicked selection ({filterName}).";
            Opened += async (_, _) => await RefreshAsync();
            Closed += (_, _) => ClearBeacons();
        }

        private async void OnRefreshClick(object? sender, RoutedEventArgs e)
        {
            await RefreshAsync();
        }

        private void OnCloseClick(object? sender, RoutedEventArgs e)
        {
            ClearBeacons();
            Close();
        }

        private void OnShowBeaconsChanged(object? sender, RoutedEventArgs e)
        {
            UpdateBeacons();
        }

        private void ClearBeacons()
        {
            _owner?.RequestDebugBeacons([]);
        }

        /// <summary>
        /// The official pathfinding floaters draw a debug beacon for every selected scroll-list
        /// row; this window has no row selection, so it beacons the matched ('*') rows instead.
        /// </summary>
        private void UpdateBeacons()
        {
            if (_owner is null)
            {
                return;
            }

            if (ShowBeaconsCheck.IsChecked != true)
            {
                ClearBeacons();
                return;
            }

            var beacons = new List<WorldDebugBeacon>();
            if (_mode == PathfindingWindowMode.Linksets)
            {
                foreach (var linkset in _linksets)
                {
                    if (_selectedIds.Contains(linkset.Id))
                    {
                        beacons.Add(new WorldDebugBeacon
                        {
                            Position = linkset.Position,
                            Label = DisplayName(linkset.Name),
                            Color = new Vector4(0.2f, 0.4f, 1f, 1f),
                            WidthPixels = 6f,
                        });
                    }
                }
            }
            else
            {
                foreach (var character in _characters)
                {
                    if (_selectedIds.Contains(character.Id))
                    {
                        beacons.Add(new WorldDebugBeacon
                        {
                            Position = character.Position,
                            Label = DisplayName(character.Name),
                            Color = new Vector4(1f, 0.2f, 0.2f, 1f),
                            WidthPixels = 6f,
                        });
                    }
                }
            }

            _owner.RequestDebugBeacons(beacons);
        }

        private async Task RefreshAsync()
        {
            if (_owner is null || _busy)
            {
                return;
            }

            _busy = true;
            StatusText.Text = "Loading…";
            MatchText.Text = string.Empty;
            try
            {
                var builder = new StringBuilder();
                var matches = 0;
                if (_mode == PathfindingWindowMode.Linksets)
                {
                    var linksets = await _owner.LoadPathfindingLinksetsAsync(_owner.SessionToken);
                    _linksets = linksets;
                    _characters = [];
                    builder.AppendLine("Use  *  Linkset UUID                          Name  |  LI  |  Phantom/Category  |  A/B/C/D  |  Position  |  Owner");
                    foreach (var linkset in linksets.OrderBy(item => item.Name, StringComparer.OrdinalIgnoreCase))
                    {
                        var selected = _selectedIds.Contains(linkset.Id);
                        if (selected)
                        {
                            matches++;
                        }

                        builder.Append(selected ? "*  " : "   ")
                            .Append(linkset.Use).Append("  ")
                            .Append(linkset.Id.ToString("D")).Append("  ")
                            .Append(DisplayName(linkset.Name)).Append("  |  ")
                            .Append(linkset.LandImpact).Append("  |  ")
                            .Append(linkset.Phantom).Append('/').Append(linkset.NavMeshCategory).Append("  |  ")
                            .Append(linkset.WalkabilityA).Append('/').Append(linkset.WalkabilityB).Append('/')
                            .Append(linkset.WalkabilityC).Append('/').Append(linkset.WalkabilityD).Append("  |  ")
                            .Append(Format(linkset.Position)).Append("  |  ")
                            .Append(linkset.OwnerId == Guid.Empty ? "-" : linkset.OwnerId.ToString("D"))
                            .AppendLine();
                    }

                    StatusText.Text = $"{linksets.Count} linkset(s) from RegionObjects.";
                }
                else
                {
                    var characters = await _owner.LoadPathfindingCharactersAsync(_owner.SessionToken);
                    _characters = characters;
                    _linksets = [];
                    builder.AppendLine("   Character UUID                          Name  |  CPU  |  Horizontal/Length/Radius  |  Position  |  Owner");
                    foreach (var character in characters.OrderBy(item => item.Name, StringComparer.OrdinalIgnoreCase))
                    {
                        var selected = _selectedIds.Contains(character.Id);
                        if (selected)
                        {
                            matches++;
                        }

                        builder.Append(selected ? "*  " : "   ")
                            .Append(character.Id.ToString("D")).Append("  ")
                            .Append(DisplayName(character.Name)).Append("  |  ")
                            .Append(character.CpuTime.ToString("0.000", CultureInfo.InvariantCulture)).Append("  |  ")
                            .Append(character.Horizontal).Append('/')
                            .Append(character.Length.ToString("0.###", CultureInfo.InvariantCulture)).Append('/')
                            .Append(character.Radius.ToString("0.###", CultureInfo.InvariantCulture)).Append("  |  ")
                            .Append(Format(character.Position)).Append("  |  ")
                            .Append(character.OwnerId == Guid.Empty ? "-" : character.OwnerId.ToString("D"))
                            .AppendLine();
                    }

                    StatusText.Text = $"{characters.Count} character(s) from CharacterProperties.";
                }

                RowsText.Text = builder.ToString();
                MatchText.Text = matches == 0
                    ? "No selected object matched a row."
                    : $"Matched {matches} selected object{(matches == 1 ? string.Empty : "s")}.";
                UpdateBeacons();
                DiagnosticsHub.Record("pathfinding", "Pathfinding window loaded.", new
                {
                    mode = _mode.ToString(),
                    rows = RowsText.Text.Length,
                    matches,
                    selected = _selectedIds,
                });
            }
            catch (Exception exception) when (exception is GridException or InvalidOperationException
                or ObjectException or HttpRequestException)
            {
                _linksets = [];
                _characters = [];
                ClearBeacons();
                RowsText.Text = string.Empty;
                MatchText.Text = string.Empty;
                StatusText.Text = exception switch
                {
                    GridException { Code: GridErrorCode.CapabilityNotGranted } =>
                        "This region does not grant the pathfinding capability (RetrieveNavMeshSrc).",
                    _ => exception.Message,
                };
                DiagnosticsHub.Record("pathfinding", "Pathfinding window load failed.", new
                {
                    mode = _mode.ToString(),
                    error = exception.Message,
                });
            }
            finally
            {
                _busy = false;
            }
        }

        private static string DisplayName(string name)
        {
            return string.IsNullOrWhiteSpace(name) ? "(unnamed)" : name;
        }

        private static string Format(System.Numerics.Vector3 position)
        {
            return string.Format(
                CultureInfo.InvariantCulture,
                "{0:0.00},{1:0.00},{2:0.00}",
                position.X,
                position.Y,
                position.Z);
        }
    }
}
