using Avalonia;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Controls
{
    /// <summary>
    /// Holds the scenery still for people whom movement or flicker makes ill: moving textures, water, clouds, stars,
    /// spinning objects and the wind in flexible ones; particles are left out. Whoever or whatever goes somewhere still moves.
    /// </summary>
    public partial class WorldViewport
    {
        public static readonly StyledProperty<bool> LessMotionProperty =
            AvaloniaProperty.Register<WorldViewport, bool>(nameof(LessMotion));

        // Copied from the property, which only the UI thread may read
        private bool _lessMotion;
        private float _sceneryTimeSeconds;
        private float _sceneryTimeOffset;

        public bool LessMotion
        {
            get => GetValue(LessMotionProperty);
            set => SetValue(LessMotionProperty, value);
        }

        private void ApplyLessMotion(bool lessMotion)
        {
            _lessMotion = lessMotion;
            _flexibleSimulator.IsCalm = lessMotion;
            DiagnosticsHub.Record("renderer", "Less motion changed.", new { lessMotion });
            RequestNextFrameRendering();
        }

        /// <summary>The time of moving textures, water and sky: stands still with less motion and goes on from there after it.</summary>
        private void AdvanceSceneryTime()
        {
            if (_timeFrozen)
            {
                _sceneryTimeSeconds = _shaderTimeSeconds;
            }
            else if (_lessMotion)
            {
                _sceneryTimeOffset = _sceneryTimeSeconds - _shaderTimeSeconds;
            }
            else
            {
                _sceneryTimeSeconds = _shaderTimeSeconds + _sceneryTimeOffset;
            }
        }
    }
}
