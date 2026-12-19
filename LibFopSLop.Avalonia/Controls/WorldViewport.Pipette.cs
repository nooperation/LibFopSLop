using Avalonia;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Controls
{
    public sealed partial class WorldViewport
    {
        private Action<Guid, int>? _pipetteCallback;

        /// <summary>
        /// Arms LLToolPipette, a transient tool: the next left click in the world picks a prim face and calls back with its
        /// object id and face index, or (Guid.Empty, -1) for a miss, an avatar or a face-less hit
        /// (LLToolPipette::pickCallback, lltoolpipette.cpp:106-122). Null disarms.
        /// </summary>
        public void ArmPipette(Action<Guid, int>? callback)
        {
            EnsureUiThread();
            _pipetteCallback = callback;
        }

        public bool IsPipetteArmed => _pipetteCallback is not null;

        private bool TryHandlePipetteClick(Point position)
        {
            if (_pipetteCallback is not { } callback)
            {
                return false;
            }

            _pipetteCallback = null;
            if (TryPickAt(position, includeTerrain: false, out var objectId, out _, out _, out var surface)
                && Scene is { } scene
                && scene.TryGetObject(objectId, out var worldObject)
                && worldObject.Shape != WorldPrimitiveShape.Avatar
                && surface is { FaceIndex: >= 0 } pick)
            {
                callback(objectId, pick.FaceIndex);
            }
            else
            {
                callback(Guid.Empty, -1);
            }

            return true;
        }
    }
}
