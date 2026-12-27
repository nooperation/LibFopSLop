using System.Collections.Concurrent;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>Particles of the particle editor: shown on an object only here until they are put into it.</summary>
    public sealed partial class MainViewModel : IParticleHost
    {
        private const string ParticleScriptName = "Particle effect";
        private const int ScriptAssetType = 10;

        // How long the region may take from a compiled script to the changed object
        private static readonly TimeSpan s_particleWait = TimeSpan.FromSeconds(12);

        // Scene objects are also made off the UI thread
        private readonly ConcurrentDictionary<Guid, SimParticleSystem> _particlePreviews = new();

        public SimParticleSystem? GetParticles(Guid objectId) =>
            Client?.Objects.TryGetObservedById(objectId, out var observed) == true ? observed.ParticleSystem : null;

        public void SetParticlePreview(Guid objectId, SimParticleSystem? system)
        {
            if (system is null)
            {
                if (_particlePreviews.TryRemove(objectId, out _) == false)
                {
                    return;
                }
            }
            else
            {
                _particlePreviews[objectId] = system;
            }

            if (Client?.Objects.TryGetObservedById(objectId, out var observed) == true)
            {
                HandleRenderObjectChanged(new ObjectChangedEvent(SceneChange.Updated, observed));
            }
        }

        private SimParticleSystem? ShownParticles(WorldObjectSnapshot worldObject) =>
            _particlePreviews.IsEmpty == false && _particlePreviews.TryGetValue(worldObject.Id, out var preview) ? preview : worldObject.ParticleSystem;

        public async Task<string> SaveParticlesAsync(Guid objectId, SimParticleSystem system, ParticleTarget target)
        {
            if (Client is not { } client)
            {
                return "You are not signed in.";
            }

            var (itemId, isNew) = await FindOrMakeParticleScriptAsync(client, objectId).ConfigureAwait(true);
            if (await RunParticleScriptAsync(client, objectId, itemId, ParticleScript.Write(system, target)).ConfigureAwait(true) is { } problem)
            {
                return problem;
            }

            var isShown = await WaitForParticlesAsync(client, objectId, seen => seen is not null && ParticleScript.IsSame(system, seen)).ConfigureAwait(true);
            DiagnosticsHub.Record("particle-editor", "Particles put into an object.", new { objectId, itemId, isNew, isShown });
            return isShown
                ? "The object has these particles now, for everyone."
                : "The script is in the object, but the region does not show its particles. Scripts may be off here, or another script sets them.";
        }

        // The particles stay when only the script is deleted, so a script has to end them
        public async Task<string> StopParticlesAsync(Guid objectId)
        {
            if (Client is not { } client)
            {
                return "You are not signed in.";
            }

            var (itemId, _) = await FindOrMakeParticleScriptAsync(client, objectId).ConfigureAwait(true);
            if (await RunParticleScriptAsync(client, objectId, itemId, ParticleScript.WriteStop()).ConfigureAwait(true) is { } problem)
            {
                return problem;
            }

            var isGone = await WaitForParticlesAsync(client, objectId, static seen => seen is null).ConfigureAwait(true);
            if (isGone)
            {
                await client.Objects.RemoveInventoryItemAsync(objectId, itemId, SessionToken).ConfigureAwait(true);
            }

            DiagnosticsHub.Record("particle-editor", "Particles of an object ended.", new { objectId, isGone });
            return isGone
                ? "The object has no particles any more."
                : "The object still has particles. Scripts may be off here, or another script sets them.";
        }

        private async Task<(Guid ItemId, bool IsNew)> FindOrMakeParticleScriptAsync(SecondLifeClient client, Guid objectId)
        {
            var contents = await client.Objects.GetInventoryAsync(objectId, SessionToken).ConfigureAwait(true);
            foreach (var item in contents.Items.Select(static entry => entry.Details.Item))
            {
                if (item.AssetType != ScriptAssetType || item.Name.StartsWith(ParticleScriptName, StringComparison.Ordinal) == false)
                {
                    continue;
                }

                // A script of that name that somebody wrote is not ours to replace
                var source = await client.Objects.GetScriptSourceAsync(objectId, item.Id, SessionToken).ConfigureAwait(true);
                if (source.Source.StartsWith(ParticleScript.Header, StringComparison.Ordinal))
                {
                    return (item.Id, false);
                }
            }

            var made = await client.Objects.CreateScriptAsync(objectId, ParticleScriptName, cancellationToken: SessionToken).ConfigureAwait(true);
            return (made.Details.Item.Id, true);
        }

        /// <summary>Null when the script compiled.</summary>
        private async Task<string?> RunParticleScriptAsync(SecondLifeClient client, Guid objectId, Guid itemId, string source)
        {
            var result = await client.Objects.UploadScriptAsync(objectId, itemId, source, running: true, SessionToken).ConfigureAwait(true);
            return result.Compiled ? null : $"The script did not compile: {string.Join(" ", result.Errors)}";
        }

        private async Task<bool> WaitForParticlesAsync(SecondLifeClient client, Guid objectId, Func<SimParticleSystem?, bool> isWanted)
        {
            var deadline = TrueTime.UtcNow.UtcDateTime + s_particleWait;
            while (TrueTime.UtcNow.UtcDateTime < deadline)
            {
                if (client.Objects.TryGetObservedById(objectId, out _) && isWanted(GetParticles(objectId)))
                {
                    return true;
                }

                await Task.Delay(200, SessionToken).ConfigureAwait(true);
            }

            return false;
        }
    }
}
