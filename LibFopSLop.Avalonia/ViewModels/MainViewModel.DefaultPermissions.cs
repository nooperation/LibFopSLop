using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>
    /// Default permissions for new content (DP1, LLFloaterPermsDefault / LLFloaterPerms). Each category's row lives in the
    /// viewer settings; Objects also goes to the AgentPreferences capability once per session and after every change,
    /// as sendInitialPerms/updateCap do (llfloaterperms.cpp:177-206, llviewerregion.cpp:3545).
    /// </summary>
    public sealed partial class MainViewModel
    {
        private int _defaultPermissionsSent;

        public event EventHandler? DefaultPermissionsRequested;

        public void RequestDefaultPermissions() => DefaultPermissionsRequested?.Invoke(this, EventArgs.Empty);

        /// <summary>The user's row for <paramref name="category"/>, or the official default when unset.</summary>
        public PermissionDefaults GetPermissionDefaults(PermissionDefaultsCategory category) =>
            _settings.DefaultPermissions.TryGetValue(category.ToString(), out var row) && row is not null
                ? row
                : PermissionDefaults.Official(category);

        /// <summary>Stores every row, saves the settings and sends the Objects row (the floater's OK).</summary>
        public void SetPermissionDefaults(IReadOnlyDictionary<PermissionDefaultsCategory, PermissionDefaults> rows)
        {
            foreach (var (category, row) in rows)
            {
                if (row == PermissionDefaults.Official(category))
                {
                    _settings.DefaultPermissions.Remove(category.ToString());
                }
                else
                {
                    _settings.DefaultPermissions[category.ToString()] = row;
                }
            }

            _settings.Save();
            DiagnosticsHub.Record("default-permissions", "Default permissions saved.", new { rows = rows.Count });
            _ = SendObjectDefaultPermissionsAsync();
        }

        /// <summary>sendInitialPerms: the first connected session posts the Objects row once.</summary>
        private void SendInitialDefaultPermissions()
        {
            if (Interlocked.Exchange(ref _defaultPermissionsSent, 1) == 0)
            {
                _ = SendObjectDefaultPermissionsAsync();
            }
        }

        /// <summary>updateCapCoro: posts the Objects row to AgentPreferences (the library retries five times).</summary>
        public async Task<bool> SendObjectDefaultPermissionsAsync()
        {
            var client = _session.Client;
            if (client is null)
            {
                return false;
            }

            var objects = GetPermissionDefaults(PermissionDefaultsCategory.Objects);
            try
            {
                await client.Agent.SetDefaultObjectPermissionsAsync(
                    (ObjectPermissionBits)objects.GroupMask,
                    (ObjectPermissionBits)objects.EveryoneMask,
                    (ObjectPermissionBits)objects.NextOwnerMask,
                    _sessionLifetime.Token).ConfigureAwait(true);
                DiagnosticsHub.Record("default-permissions", "Default object permissions sent.", new
                {
                    group = objects.GroupMask,
                    everyone = objects.EveryoneMask,
                    nextOwner = objects.NextOwnerMask,
                });
                return true;
            }
            catch (OperationCanceledException)
            {
                return false;
            }
            catch (Exception error)
            {
                DiagnosticsHub.Record("default-permissions", "Default object permissions failed.", new { code = error.GetType().Name, error.Message });
                return false;
            }
        }

        /// <summary>
        /// set_default_permissions (llviewerinventory.cpp:1060-1074, llagentwearables.cpp:63-78): a new item created with
        /// the category's next-owner mask also gets its group and everyone masks when they differ from the item's.
        /// </summary>
        internal async Task ApplyCreatedItemDefaultsAsync(SecondLifeClient client, InventoryItem item, PermissionDefaultsCategory category)
        {
            var row = GetPermissionDefaults(category);
            if ((item.GroupMask ?? 0) == row.GroupMask && (item.EveryoneMask ?? 0) == row.EveryoneMask)
            {
                return;
            }

            try
            {
                await client.Inventory.UpdateItemPropertiesAsync(
                    item.Id,
                    cancellationToken: _sessionLifetime.Token,
                    groupMask: row.GroupMask,
                    everyoneMask: row.EveryoneMask).ConfigureAwait(true);
                DiagnosticsHub.Record("default-permissions", "Created item default permissions applied.", new
                {
                    itemId = item.Id,
                    category = category.ToString(),
                    group = row.GroupMask,
                    everyone = row.EveryoneMask,
                });
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception error)
            {
                DiagnosticsHub.Record("default-permissions", "Created item default permissions failed.", new { itemId = item.Id, code = error.GetType().Name });
            }
        }
    }
}
