namespace LibFopSLop.Avalonia.World
{
    /// <summary>
    /// Fixed 3x3 terrain patch neighbourhood stored inline, so per-patch and per-grass-object samplers
    /// avoid heap allocations while resolving the common patch ± one neighbour sampling range.
    /// </summary>
    internal struct TerrainPatchGrid3x3
    {
        private WorldTerrainPatch? _patch0;
        private WorldTerrainPatch? _patch1;
        private WorldTerrainPatch? _patch2;
        private WorldTerrainPatch? _patch3;
        private WorldTerrainPatch? _patch4;
        private WorldTerrainPatch? _patch5;
        private WorldTerrainPatch? _patch6;
        private WorldTerrainPatch? _patch7;
        private WorldTerrainPatch? _patch8;

        public WorldTerrainPatch? this[int row, int column]
        {
            get
            {
                return (row * 3 + column) switch
                {
                    0 => _patch0,
                    1 => _patch1,
                    2 => _patch2,
                    3 => _patch3,
                    4 => _patch4,
                    5 => _patch5,
                    6 => _patch6,
                    7 => _patch7,
                    _ => _patch8,
                };
            }
            set
            {
                switch (row * 3 + column)
                {
                    case 0:
                        _patch0 = value;
                        break;
                    case 1:
                        _patch1 = value;
                        break;
                    case 2:
                        _patch2 = value;
                        break;
                    case 3:
                        _patch3 = value;
                        break;
                    case 4:
                        _patch4 = value;
                        break;
                    case 5:
                        _patch5 = value;
                        break;
                    case 6:
                        _patch6 = value;
                        break;
                    case 7:
                        _patch7 = value;
                        break;
                    default:
                        _patch8 = value;
                        break;
                }
            }
        }
    }
}
