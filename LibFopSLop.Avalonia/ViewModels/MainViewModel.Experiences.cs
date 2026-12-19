using System.Collections.ObjectModel;
using System.Globalization;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;
using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>Experiences (XP1): a session cache of experience rows, the event log, and window requests.</summary>
    public sealed partial class MainViewModel
    {
        private const int MaximumExperienceEvents = 500;
        private readonly Dictionary<Guid, ExperienceRow> _experienceRows = [];

        public event EventHandler? ExperiencesRequested;

        public event EventHandler<Guid>? ExperienceProfileRequested;

        /// <summary>A profile changed the resident's preference; open lists re-read (the official experience_permission pump).</summary>
        public event EventHandler<Guid>? ExperiencePreferenceChanged;

        internal void NotifyExperiencePreferenceChanged(Guid experienceId)
        {
            ExperiencePreferenceChanged?.Invoke(this, experienceId);
        }

        /// <summary>The Experience log (<c>LLExperienceLog</c>), newest first; repeats of the last event bump its count.</summary>
        public ObservableCollection<ExperienceEventItem> ExperienceEvents { get; } = [];

        public void RequestExperiences()
        {
            ExperiencesRequested?.Invoke(this, EventArgs.Empty);
        }

        public void RequestExperienceProfile(Guid experienceId)
        {
            if (experienceId != Guid.Empty)
            {
                ExperienceProfileRequested?.Invoke(this, experienceId);
            }
        }

        internal void RememberExperiences(IEnumerable<ExperienceRow> rows)
        {
            foreach (var row in rows)
            {
                _experienceRows[row.PublicId] = row;
                foreach (var entry in ExperienceEvents)
                {
                    if (entry.ExperienceId == row.PublicId)
                    {
                        entry.ExperienceName = row.Name;
                    }
                }
            }
        }

        /// <summary>Fetches rows not yet cached, 81 per request (the library batches the public_id query).</summary>
        internal async Task ResolveExperiencesAsync(IReadOnlyList<Guid> ids, CancellationToken token)
        {
            if (Client is not { } client)
            {
                return;
            }

            var missing = ids.Where(id => id != Guid.Empty && _experienceRows.ContainsKey(id) == false).ToArray();
            if (missing.Length == 0)
            {
                return;
            }

            RememberExperiences(await client.Experiences.GetManyAsync(missing, token).ConfigureAwait(true));
        }

        internal ExperienceItem ExperienceItemFor(Guid id) =>
            _experienceRows.TryGetValue(id, out var row) ? ToExperienceItem(row) : new ExperienceItem(id, id.ToString("D"), string.Empty, string.Empty);

        internal ExperienceItem ToExperienceItem(ExperienceRow row) =>
            new(row.PublicId, string.IsNullOrWhiteSpace(row.Name) ? row.PublicId.ToString("D") : row.Name, row.Description,
                ExperienceFields.MaturityText(ExperienceFields.Integer(row.Fields.Entries, "maturity")));

        /// <summary>
        /// LLExperienceLog::handleExperienceMessage (llexperiencelog.cpp:81-118): an event equal to the newest one (same
        /// experience, object, owner, parcel and permission) bumps its count and time instead of adding a row.
        /// </summary>
        private void HandleExperienceLog(ExperienceLogReceivedEvent log)
        {
            var fields = log.Entry is LlsdXml.Map map ? map.Entries : new Dictionary<string, LlsdXml.Value>();
            var permission = ExperienceFields.Integer(fields, "Permission");
            var ownerId = ExperienceFields.Uuid(fields, "OwnerID");
            var time = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
            if (ExperienceEvents.Count > 0 && ExperienceEvents[0] is { } last
                && last.ExperienceId == log.PublicId && last.ObjectName == log.ObjectName && last.OwnerId == ownerId
                && last.ParcelName == log.ParcelName && last.Permission == permission)
            {
                last.Count++;
                last.Time = time;
                return;
            }

            var name = _experienceRows.TryGetValue(log.PublicId, out var row) ? row.Name : log.PublicId.ToString("D");
            ExperienceEvents.Insert(0, new ExperienceEventItem(log.PublicId, name, permission, ExperiencePermissionText(permission),
                log.ObjectName, log.ParcelName, ownerId, time));
            while (ExperienceEvents.Count > MaximumExperienceEvents)
            {
                ExperienceEvents.RemoveAt(ExperienceEvents.Count - 1);
            }

            DiagnosticsHub.Record("experiences", "Experience event logged.", new { experience = log.PublicId, permission, objectName = log.ObjectName, parcel = log.ParcelName });
            if (_experienceRows.ContainsKey(log.PublicId) == false)
            {
                _ = ResolveExperienceNameAsync(log.PublicId, _sessionLifetime.Token);
            }
        }

        private async Task ResolveExperienceNameAsync(Guid experienceId, CancellationToken token)
        {
            try
            {
                await ResolveExperiencesAsync([experienceId], token).ConfigureAwait(true);
            }
            catch (Exception error) when (error is HttpRequestException or InvalidOperationException or OperationCanceledException or FormatException)
            {
            }
        }

        /// <summary>ExperiencePermissionShort<N> (strings.xml:4330-4339).</summary>
        internal static string ExperiencePermissionText(int permission) => permission switch
        {
            1 => "Take Controls",
            3 => "Trigger Animations",
            4 => "Attach",
            9 => "Track Camera",
            10 => "Control Camera",
            11 => "Teleport",
            12 => "Permission",
            16 => "Sit",
            17 => "Environment",
            _ => "Unknown operation: " + permission.ToString(CultureInfo.InvariantCulture),
        };
    }
}
