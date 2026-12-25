using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>The texts this script or notecard had before (<see cref="TextVersionStore"/>).</summary>
    public sealed partial class EditorViewModel
    {
        private TextVersionStore? _versions;

        private TextVersionStore Versions => _versions ??= TextVersionStore.ForAccount(_owner.Settings.PathAccountName);

        public IReadOnlyList<TextVersion> ListVersions() => Versions.List(ItemId, DraftObjectId);

        public string? ReadVersion(TextVersion version) => Versions.Read(version);

        /// <summary>
        /// A notecard with items inside is left out: its text holds places for the items, and an earlier text would point to
        /// items it no longer has.
        /// </summary>
        public bool KeepsVersions => _embeddedRows.Count == 0;

        private void KeepVersion(string? before, string saved)
        {
            if (KeepsVersions == false)
            {
                return;
            }

            var versions = Versions;
            var kept = versions.Keep(ItemId, DraftObjectId, before, saved, DateTime.UtcNow);
            DiagnosticsHub.Record("text-versions", kept ? "Kept." : "Not kept.", new { ItemId, objectId = DraftObjectId, characters = saved.Length });
            _ = Task.Run(versions.Trim);
        }
    }
}
