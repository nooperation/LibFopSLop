namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>
    /// Build > Options selection filters (llviewermenu.cpp:8786-8842). The four persisted ones save to the viewer
    /// settings; Select Reflection Probes is session-only, as its settings.xml Persist 0 says.
    /// </summary>
    public partial class MainViewModel
    {
        private bool _worldSelectReflectionProbes;

        /// <summary>Select Only My Objects (SelectOwnedOnly).</summary>
        public bool WorldSelectOwnedOnly
        {
            get => _settings.SelectOwnedOnly;
            set
            {
                if (_settings.SelectOwnedOnly == value)
                {
                    return;
                }

                _settings.SelectOwnedOnly = value;
                _settings.Save();
                OnPropertyChanged();
            }
        }

        /// <summary>Select Only Movable Objects (SelectMovableOnly).</summary>
        public bool WorldSelectMovableOnly
        {
            get => _settings.SelectMovableOnly;
            set
            {
                if (_settings.SelectMovableOnly == value)
                {
                    return;
                }

                _settings.SelectMovableOnly = value;
                _settings.Save();
                OnPropertyChanged();
            }
        }

        /// <summary>Only objects the agent may copy. This client's addition.</summary>
        public bool WorldSelectCopyableOnly
        {
            get => _settings.SelectCopyableOnly;
            set
            {
                if (_settings.SelectCopyableOnly == value)
                {
                    return;
                }

                _settings.SelectCopyableOnly = value;
                _settings.Save();
                OnPropertyChanged();
            }
        }

        /// <summary>Only objects the agent cannot move. This client's addition.</summary>
        public bool WorldSelectLockedOnly
        {
            get => _settings.SelectLockedOnly;
            set
            {
                if (_settings.SelectLockedOnly == value)
                {
                    return;
                }

                _settings.SelectLockedOnly = value;
                _settings.Save();
                OnPropertyChanged();
            }
        }

        /// <summary>Select Invisible Objects (SelectInvisibleObjects).</summary>
        public bool WorldSelectInvisibleObjects
        {
            get => _settings.SelectInvisibleObjects;
            set
            {
                if (_settings.SelectInvisibleObjects == value)
                {
                    return;
                }

                _settings.SelectInvisibleObjects = value;
                _settings.Save();
                OnPropertyChanged();
            }
        }

        /// <summary>Select Reflection Probes (SelectReflectionProbes, session only).</summary>
        public bool WorldSelectReflectionProbes
        {
            get => _worldSelectReflectionProbes;
            set => SetProperty(ref _worldSelectReflectionProbes, value);
        }

        /// <summary>Select By Surrounding (RectangleSelectInclusive).</summary>
        public bool WorldRectangleSelectInclusive
        {
            get => _settings.RectangleSelectInclusive;
            set
            {
                if (_settings.RectangleSelectInclusive == value)
                {
                    return;
                }

                _settings.RectangleSelectInclusive = value;
                _settings.Save();
                OnPropertyChanged();
            }
        }
    }
}
