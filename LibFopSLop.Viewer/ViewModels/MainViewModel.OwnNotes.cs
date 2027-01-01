using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>Writing notecards without the editor window of the desktop.</summary>
    public sealed partial class MainViewModel
    {
        public NoteWriter WriteNote() => WriteNote(Guid.Empty, string.Empty, string.Empty, []);

        public NoteWriter WriteNote(Guid itemId, string name, string text, IReadOnlyList<NotecardEmbeddedRow> rows) =>
            new(ScriptDraftStore.ForAccount(Settings.PathAccountName), itemId, name, text, rows);

        /// <returns>Why it was not saved, in words; empty when it was.</returns>
        public async Task<string> SaveNoteAsync(NoteWriter note)
        {
            ArgumentNullException.ThrowIfNull(note);
            if (note.Problem is { } problem)
            {
                return problem;
            }

            if (_session.Client is not { } client || client.Inventory.GetSkeleton() is not { } skeleton)
            {
                return "You are not signed in.";
            }

            var wasNew = note.IsNew;
            try
            {
                await note.SaveAsync(CreateAsync, (itemId, text) => client.Inventory.SaveNotecardAsync(itemId, text, SessionToken)).ConfigureAwait(true);
                // Its content has another id now
                if (InventoryCache.TryGetItem(note.ItemId, out var item))
                {
                    await ReadChangedFolderAsync(client, item.ParentId).ConfigureAwait(true);
                }

                DiagnosticsHub.Record("own-note", wasNew ? "Written." : "Changed.", new { note.ItemId, note.Name, note.Text.Length });
                return string.Empty;
            }
            catch (OperationCanceledException)
            {
                return "It was not saved: you were signed out.";
            }
            catch (Exception exception)
            {
                DiagnosticsHub.Record("own-note", "Not saved.", new { note.ItemId, code = exception.GetType().Name, exception.Message });
                return wasNew && note.IsNew == false
                    ? $"{note.Name} is in your notecards, but what you wrote is not in it yet: {ErrorText.Describe(exception)}"
                    : $"It was not saved: {ErrorText.Describe(exception)}";
            }

            async Task<Guid> CreateAsync(string name)
            {
                var folder = skeleton.Folders.FirstOrDefault(known => known.PreferredType == OwnThings.Notecard && known.ParentId == skeleton.RootId)?.Id ?? skeleton.RootId;
                var item = await client.Inventory.CreateNotecardAsync(folder, name, cancellationToken: SessionToken, nextOwnerMask: GetPermissionDefaults(PermissionDefaultsCategory.Notecards).NextOwnerMask).ConfigureAwait(true);
                InventoryCache.RememberItemInFolder(folder, item, InventorySource.Personal);
                await ApplyCreatedItemDefaultsAsync(client, item, PermissionDefaultsCategory.Notecards).ConfigureAwait(true);
                return item.Id;
            }
        }
    }
}
