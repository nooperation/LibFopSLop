using System.Text.Json;
using LibFopSLop.Client;
using LibFopSLop.Client.Animations;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>The <c>animationOverrider</c> action. Runs on the UI thread.</summary>
    public sealed partial class DesktopDiagnosticsServer
    {
        private async Task<object> RunAnimationOverriderAsync(JsonElement root, CancellationToken token)
        {
            if (ReadFlag(root, "open") && GetUiTopLevel() is MainWindow main)
            {
                main.ShowAnimationOverrider();
            }

            var client = _viewModel.Client;
            IReadOnlyList<string> problems = [];
            var notecard = ReadString(root, "notecard", string.Empty);
            if (Guid.TryParse(notecard, out var notecardId) && Guid.TryParse(ReadString(root, "folder", string.Empty), out var folderId) && client is not null)
            {
                var contents = await client.Inventory.FetchFolderAsync(folderId, cancellationToken: token).ConfigureAwait(true);
                problems = contents.Items.FirstOrDefault(item => item.Id == notecardId) is { } item
                    ? await _viewModel.ImportAnimationNotecardAsync(item).ConfigureAwait(true)
                    : ["The notecard is not in that folder."];
            }

            var probeText = ReadString(root, "probeNotecard", string.Empty);
            if (probeText.Length > 0 && Guid.TryParse(ReadString(root, "folder", string.Empty), out var probeFolder) && client is not null)
            {
                // A notecard made for the check; it goes to the Trash again
                var probe = await client.Inventory.CreateNotecardAsync(probeFolder, "Overrider probe", "probe", token).ConfigureAwait(true);
                try
                {
                    await client.Inventory.SaveNotecardAsync(probe.Id, probeText, token).ConfigureAwait(true);
                    problems = await _viewModel.ImportAnimationNotecardAsync(probe).ConfigureAwait(true);
                }
                finally
                {
                    await client.Inventory.TrashItemAsync(probe.Id, token).ConfigureAwait(true);
                }
            }

            var importFolder = ReadString(root, "importFolder", string.Empty);
            if (importFolder.Length > 0)
            {
                problems = _viewModel.AnimationOverrideFolders().FirstOrDefault(folder => folder.Name.StartsWith(importFolder, StringComparison.Ordinal)) is { } found
                    ? await _viewModel.ImportAnimationFolderAsync(found).ConfigureAwait(true)
                    : ["There is no such set in the inventory."];
            }

            var store = _viewModel.AnimationOverrides;
            var changed = false;
            if (ReadString(root, "newSet", string.Empty) is { Length: > 0 } newSet)
            {
                store.Add(new AnimationOverrideSet { Name = newSet });
                changed = true;
            }

            if (ReadString(root, "deleteSet", string.Empty) is { Length: > 0 } deleted)
            {
                changed |= store.Sets.RemoveAll(set => set.Name == deleted) > 0;
            }

            if (OverrideStates.Parse(ReadString(root, "state", string.Empty)) is { } state && store.Current() is { } current)
            {
                var target = current.For(state);
                if (Guid.TryParse(ReadString(root, "add", string.Empty), out var assetId))
                {
                    target.Steps.Add(new OverrideStep(new OverrideAnimation(ReadString(root, "name", "Animation"), assetId)));
                }

                if (TryReadNumber(root, "seconds", out var seconds))
                {
                    target.CycleSeconds = seconds;
                }

                changed = true;
            }

            if (ReadOptionalFlag(root, "sits") is { } sits && store.Current() is { } sitting)
            {
                sitting.ReplaceSits = sits;
                changed = true;
            }

            if (ReadOptionalFlag(root, "enabled") is { } enabled)
            {
                store.Enabled = enabled;
                changed = true;
            }

            if (changed)
            {
                _viewModel.ApplyAnimationOverrideChange();
            }

            if (TryReadNumber(root, "move", out var steps))
            {
                _viewModel.MoveAnimationOverride((int)steps);
            }

            AvatarAnimationState? observed = null;
            try
            {
                observed = client?.Animations.GetObserved();
            }
            catch (InvalidOperationException)
            {
                // Not signed in
            }

            return new
            {
                store.Enabled,
                store.Selected,
                sets = store.Sets.Select(static set => new { set.Name, set.AnimationCount, set.ReplaceSits, states = set.States.ToDictionary(static pair => pair.Key.ToString(), static pair => pair.Value.Steps.Select(static step => step.Name)) }),
                folders = _viewModel.AnimationOverrideFolders().Select(static folder => folder.Name),
                state = _viewModel.AnimationOverrideState?.ToString(),
                playing = _viewModel.AnimationOverridesPlaying,
                signalled = observed?.Animations.Select(static signal => new
                {
                    signal.Id,
                    signal.Sequence,
                    signal.SourceObjectId,
                    state = OverrideStates.OfAnimation(signal.Id)?.ToString(),
                }),
                problems,
            };
        }
    }
}
