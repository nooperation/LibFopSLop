using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>
    /// Build, Options, "Selection level of detail" (DebugSelectionLODs, llvovolume.cpp:1631-1640): selected meshes show one
    /// chosen level of detail whatever their distance, to see how they look from far away. Kept for the session only.
    /// </summary>
    public sealed partial class MainViewModel
    {
        private volatile IReadOnlySet<Guid> _selectedForDetail = new HashSet<Guid>();
        private volatile int _selectionMeshLod = -1;

        /// <summary>The levels in menu order; the first shows what the distance asks for.</summary>
        public IReadOnlyList<string> SelectionDetailLevels { get; } = ["By distance", "High", "Medium", "Low", "Lowest"];

        public int SelectionDetailIndex
        {
            get => _selectionMeshLod < 0 ? 0 : 4 - _selectionMeshLod;
            set
            {
                var lod = value is >= 1 and <= 4 ? 4 - value : -1;
                if (lod == _selectionMeshLod)
                {
                    return;
                }

                _selectionMeshLod = lod;
                _hasRenderObjectLodScan = false;
                OnPropertyChanged();
                DiagnosticsHub.Record("selection-detail", "Selection level of detail set.", new { lod, selected = _selectedForDetail.Count });
            }
        }

        internal void SetSelectedForDetail(IReadOnlySet<Guid> selected)
        {
            _selectedForDetail = selected;
            if (_selectionMeshLod >= 0)
            {
                _hasRenderObjectLodScan = false;
            }
        }

        /// <summary>Diagnostics: the level each selected mesh is asked for at, and the triangles it has now.</summary>
        internal IReadOnlyList<(Guid Id, int Lod, int Triangles)> SelectedMeshDetail()
        {
            var meshes = new List<(Guid, int, int)>();
            foreach (var id in _selectedForDetail)
            {
                if (RenderScene.TryGetObject(id, out var item) == true && item is not null && (item.GeometryType & 0x3F) == 5)
                {
                    meshes.Add((id, item.GeometryLod, (item.Geometry?.Indices.Length ?? 0) / 3));
                }
            }

            return meshes;
        }

        /// <summary>The level chosen for a selected mesh, or null when its distance decides.</summary>
        private int? ChosenMeshLod(Guid objectId)
        {
            var lod = _selectionMeshLod;
            return lod >= 0 && _selectedForDetail.Contains(objectId) == true ? lod : null;
        }
    }
}
