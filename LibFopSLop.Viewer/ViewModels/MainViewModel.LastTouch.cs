using System.Runtime.CompilerServices;
using LibFopSLop.Avalonia.Models;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>Touching the last touched object again, at the same spot, without having to find it.</summary>
    public sealed partial class MainViewModel
    {
        private Guid _lastTouchedId;
        // An object of its own for the sake of starting faster, see docs/android-todo.md, PH35
        private StrongBox<TouchSurfaceInfo>? _lastTouchedSurface;

        private void RememberTouch(Guid objectId, TouchSurfaceInfo? surface)
        {
            _lastTouchedId = objectId;
            _lastTouchedSurface = surface is { } touched ? new StrongBox<TouchSurfaceInfo>(touched) : null;
        }

        public async Task TouchAgainAsync()
        {
            if (_session.Client is not { } client)
            {
                return;
            }

            if (_lastTouchedId == Guid.Empty)
            {
                AddSystemMessage("You have not touched anything yet.", ChatMessageKind.System);
            }
            else if (client.Objects.FindObserved(_lastTouchedId) is null)
            {
                AddSystemMessage("What you touched last is not around any more.", ChatMessageKind.System);
            }
            else
            {
                await TouchObjectAsync(_lastTouchedId, ResolveObjectDisplayName(_lastTouchedId) ?? "the object", _lastTouchedSurface?.Value).ConfigureAwait(true);
            }
        }
    }
}
