using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>
    /// Bumps, pushes and hits (<c>LLFloaterBump</c>, llfloaterbump.cpp:99-170): MeanCollisionAlert rows kept for
    /// the session, named through the name cache before they are listed.
    /// </summary>
    public sealed partial class MainViewModel
    {
        public CollisionHistory Collisions { get; } = new();

        public event EventHandler? BumpsRequested;

        public void RequestBumps()
        {
            BumpsRequested?.Invoke(this, EventArgs.Empty);
        }

        private void HandleCollisionAlert(CollisionAlertEvent alert)
        {
            List<Guid>? unnamed = null;
            foreach (var collision in alert.Collisions)
            {
                if (Collisions.Add(collision.Perpetrator, (MeanCollisionType)collision.CollisionType, collision.Time, collision.Magnitude) is { } added)
                {
                    (unnamed ??= []).Add(added.Perpetrator);
                }
            }

            DiagnosticsHub.Record("bumps", "Collision alert.", new
            {
                count = alert.Collisions.Count,
                rows = Collisions.Count,
                types = alert.Collisions.Select(collision => collision.CollisionType).ToArray(),
            });
            if (unnamed is not null)
            {
                _ = NameCollisionsAsync(unnamed);
            }
        }

        private async Task NameCollisionsAsync(IReadOnlyCollection<Guid> perpetrators)
        {
            try
            {
                var names = await ResolveResidentNamesAsync(perpetrators, _sessionLifetime.Token).ConfigureAwait(true);
                foreach (var (id, name) in names)
                {
                    Collisions.SetName(id, RlvNameFor(id, name));
                }
            }
            catch (Exception error) when (error is not OperationCanceledException || _sessionLifetime.IsCancellationRequested == false)
            {
                DiagnosticsHub.Record("bumps", "Collision names unavailable.", new { error = error.GetType().Name, error.Message });
            }
        }

        /// <summary>Diagnostics: feeds a synthetic alert through the same path as a simulator one.</summary>
        public void InjectCollisionForDiagnostics(Guid perpetrator, byte type, float magnitude)
        {
            var now = (uint)DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            HandleCollisionAlert(new CollisionAlertEvent([new Protocol.Wire.SimCollision(_session.SelfId, perpetrator, now, magnitude, type)]));
        }
    }
}
