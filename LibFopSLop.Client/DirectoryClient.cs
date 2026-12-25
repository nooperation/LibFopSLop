using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    /// <summary>One legacy directory person row.</summary>
    public sealed record DirectoryPerson(Guid AgentId, string FirstName, string LastName, string Group, bool Online, int Reputation)
    {
        public string DisplayName => string.IsNullOrEmpty(LastName) ? FirstName : $"{FirstName} {LastName}";
    }

    /// <summary>One legacy directory group row.</summary>
    public sealed record DirectoryGroup(Guid GroupId, string Name, int Members, float SearchOrder);

    public enum DirectoryQueryKind { People, Groups, Events, Places, Classifieds }

    /// <summary>Published for reply status blocks, including zero-row banned-word answers.</summary>
    public sealed record DirectoryQueryStatusEvent(DirectoryQueryKind Kind, Guid QueryId, IReadOnlyList<uint> Statuses) : ClientEvent;

    /// <summary>One legacy directory event row; <see cref="Status"/> is the paired DirEventsReply status flags.</summary>
    public sealed record DirectoryEvent(Guid OwnerId, string Name, uint EventId, string Date, uint UnixTime, uint EventFlags, uint Status);

    /// <summary>One classifieds search row; <see cref="ClassifiedFlags"/> uses the viewer's U8 classified flags.</summary>
    public sealed record DirectoryClassified(Guid ClassifiedId, string Name, byte ClassifiedFlags, DateTimeOffset CreationDate, DateTimeOffset ExpirationDate, int PriceForListing, uint Status)
    {
        public bool IsMature => (ClassifiedFlags & Protocol.Wire.ClassifiedFlags.Mature) != 0;

        public bool IsAutoRenew => (ClassifiedFlags & Protocol.Wire.ClassifiedFlags.AutoRenew) != 0;
    }

    /// <summary>One legacy directory place row; <see cref="Status"/> is the paired DirPlacesReply status flags.</summary>
    public sealed record DirectoryPlace(Guid ParcelId, string Name, bool ForSale, bool Auction, float Dwell, uint Status);

    /// <summary>
    /// The viewer's legacy directory queries. The viewer still reaches these through its <c>legacy_search</c> floater, and
    /// this grid still answers them, so a missing reply is reported as a timeout rather than as "no results".
    /// </summary>
    public sealed class DirectoryClient
    {
        private readonly SecondLifeClient _client;

        internal DirectoryClient(SecondLifeClient client)
        {
            _client = client;
        }

        /// <summary>Searches residents by name through the legacy directory (DirFindQuery).</summary>
        public async Task<IReadOnlyList<DirectoryPerson>> FindPeopleAsync(string query, int start = 0, bool onlineOnly = false, CancellationToken cancellationToken = default)
        {
            var flags = DirFindFlags.People | (onlineOnly == true ? DirFindFlags.Online : 0u);
            var rows = await _client.GetConnectedSession().QueryDirectoryPeopleAsync(query, flags, start, cancellationToken).ConfigureAwait(false);
            return rows.Where(row => row.AgentId != Guid.Empty)
                .Select(row => new DirectoryPerson(row.AgentId, row.FirstName, row.LastName, row.Group, row.Online, row.Reputation)).ToArray();
        }

        /// <summary>
        /// Searches the events running now or starting later, in every category and every rating the resident chose to see.
        /// An empty query lists them all.
        /// </summary>
        public Task<IReadOnlyList<DirectoryEvent>> FindEventsAsync(string query, int start = 0, CancellationToken cancellationToken = default)
        {
            return FindEventsAsync(query, "u", 0, null, start, cancellationToken);
        }

        /// <summary>
        /// Searches events with a query text sent as it is. The grid wants the form "date|category|text"
        /// (llpaneldirevents.cpp:158-176) and finds nothing for a bare word.
        /// </summary>
        public async Task<IReadOnlyList<DirectoryEvent>> FindEventsAsync(string query, uint flags, int start = 0, CancellationToken cancellationToken = default)
        {
            var rows = await _client.GetConnectedSession().QueryDirectoryEventsAsync(query, flags, start, cancellationToken).ConfigureAwait(false);
            return rows.Where(row => row.OwnerId != Guid.Empty)
                .Select(row => new DirectoryEvent(row.OwnerId, row.Name, row.EventId, row.Date, row.UnixTime, row.EventFlags, row.Status)).ToArray();
        }

        /// <summary>
        /// Searches events with the viewer's "date|category|text" query form. Pass "u" for the current date, or the
        /// number of days from today; flags select the event scope and maturity bits, by default what the resident may see.
        /// </summary>
        public Task<IReadOnlyList<DirectoryEvent>> FindEventsAsync(
            string query,
            string date,
            uint category,
            uint? flags = null,
            int start = 0,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(query);
            ArgumentNullException.ThrowIfNull(date);
            if (date.Contains('|') == true)
            {
                throw new ArgumentException("The event date cannot contain a pipe.", nameof(date));
            }

            return FindEventsAsync($"{date}|{category}|{query}", flags ?? (DirFindFlags.DateEvents | RatingFlags()), start, cancellationToken);
        }

        /// <summary>Searches groups by name through the legacy directory (DirFindQuery with the group flag).</summary>
        public async Task<IReadOnlyList<DirectoryGroup>> FindGroupsAsync(string query, int start = 0, CancellationToken cancellationToken = default)
        {
            var flags = DirFindFlags.Groups | DirFindFlags.FilterMature;
            var rows = await _client.GetConnectedSession().QueryDirectoryGroupsAsync(query, flags, start, cancellationToken).ConfigureAwait(false);
            return rows.Where(row => row.GroupId != Guid.Empty)
                .Select(row => new DirectoryGroup(row.GroupId, row.Name, row.Members, row.SearchOrder)).ToArray();
        }

        /// <summary>
        /// Reads one event's record through EventInfoRequest, the message the viewer's event panel and notifier send.
        /// The legacy event datasource may not answer, in which case this throws RegionException("EventInfoTimeout").
        /// </summary>
        public async Task<DirectoryEventInfo> GetEventInfoAsync(uint eventId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfZero(eventId);
            return await _client.GetConnectedSession().GetEventInfoAsync(eventId, cancellationToken).ConfigureAwait(false);
        }

        /// <summary>Adds or removes a notification for an event; the simulator sends no reply, so this completes on send.</summary>
        public Task SetEventNotificationAsync(uint eventId, bool add, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfZero(eventId);
            return _client.GetConnectedSession().SetEventNotificationAsync(eventId, add, cancellationToken);
        }

        /// <summary>
        /// Searches classifieds through the legacy directory (DirClassifiedQuery). Category zero means any category;
        /// the status flags report a banned word or an empty result set, so check them before treating a reply as "no matches".
        /// </summary>
        public async Task<IReadOnlyList<DirectoryClassified>> FindClassifiedsAsync(
            string query,
            int start = 0,
            uint category = 0,
            bool? includeMature = null,
            bool? includeAdult = null,
            CancellationToken cancellationToken = default,
            bool includeGeneral = true)
        {
            var flags = Protocol.Wire.ClassifiedFlags.PackQuery(
                includeGeneral,
                includeMature ?? (RatingFlags() & DirFindFlags.IncludeMature) != 0,
                includeAdult ?? (RatingFlags() & DirFindFlags.IncludeAdult) != 0,
                autoRenew: false);
            var rows = await _client.GetConnectedSession()
                .QueryDirectoryClassifiedsAsync(query, flags, category, start, cancellationToken).ConfigureAwait(false);
            return rows.Where(row => row.ClassifiedId != Guid.Empty).Select(row => new DirectoryClassified(
                row.ClassifiedId,
                row.Name,
                row.ClassifiedFlags,
                DateTimeOffset.FromUnixTimeSeconds(row.CreationDate),
                DateTimeOffset.FromUnixTimeSeconds(row.ExpirationDate),
                row.PriceForListing,
                row.Status)).ToArray();
        }

        /// <summary>
        /// Searches places through the legacy directory (DirPlacesQuery). The viewer documents that region-name filtering is
        /// gone, so the region name is always empty; category -1 means "any".
        /// </summary>
        public Task<IReadOnlyList<DirectoryPlace>> FindPlacesAsync(string query, int start = 0, sbyte category = -1, CancellationToken cancellationToken = default)
        {
            return FindPlacesAsync(query, RatingFlags() | DirFindFlags.DwellSort, start, category, cancellationToken);
        }

        // The ratings the official panels include when the resident may see them (llpaneldirevents.cpp:152-155)
        private uint RatingFlags()
        {
            return _client.GetConnectedSession().PreferredContentAccess switch
            {
                Protocol.Http.MaturityPreference.Adult => DirFindFlags.IncludePg | DirFindFlags.IncludeMature | DirFindFlags.IncludeAdult,
                Protocol.Http.MaturityPreference.Mature => DirFindFlags.IncludePg | DirFindFlags.IncludeMature,
                _ => DirFindFlags.IncludePg,
            };
        }

        /// <summary>Searches places with caller-selected maturity flags; the viewer adds mature/adult bits when allowed.</summary>
        public async Task<IReadOnlyList<DirectoryPlace>> FindPlacesAsync(string query, uint flags, int start = 0, sbyte category = -1, CancellationToken cancellationToken = default)
        {
            var rows = await _client.GetConnectedSession().QueryDirectoryPlacesAsync(query, flags, category, start, cancellationToken).ConfigureAwait(false);
            return rows.Where(row => row.ParcelId != Guid.Empty)
                .Select(row => new DirectoryPlace(row.ParcelId, row.Name, row.ForSale, row.Auction, row.Dwell, row.Status)).ToArray();
        }
    }

    internal sealed partial class ClientSession
    {
        private readonly QuietReplyAccumulator<Guid, SimDirPerson> _directoryPeople;
        private readonly QuietReplyAccumulator<Guid, SimDirGroup> _directoryGroups;
        private readonly QuietReplyAccumulator<Guid, SimDirPlace> _directoryPlaces;
        private readonly QuietReplyAccumulator<Guid, SimDirEvent> _directoryEvents;
        private readonly QuietReplyAccumulator<Guid, SimDirClassified> _directoryClassifieds;

        internal async Task<IReadOnlyList<SimDirPerson>> QueryDirectoryPeopleAsync(string query, uint flags, int start, CancellationToken token)
        {
            var queryId = PrepareDirectoryQuery(query, start);
            var completion = new TaskCompletionSource<IReadOnlyList<SimDirPerson>>(TaskCreationOptions.RunContinuationsAsynchronously);
            if (_directoryPeople.Begin(queryId, completion) == false)
            {
                throw new InvalidOperationException("The directory query id is already awaiting a reply.");
            }

            try
            {
                await SendDirectoryQueryAsync(queryId, query, flags, start, token).ConfigureAwait(false);
                return await AwaitDirectoryReplyAsync(completion.Task, token, queryId).ConfigureAwait(false);
            }
            finally
            {
                _directoryPeople.Cancel(queryId);
            }
        }

        internal async Task<IReadOnlyList<SimDirGroup>> QueryDirectoryGroupsAsync(string query, uint flags, int start, CancellationToken token)
        {
            var queryId = PrepareDirectoryQuery(query, start);
            var completion = new TaskCompletionSource<IReadOnlyList<SimDirGroup>>(TaskCreationOptions.RunContinuationsAsynchronously);
            if (_directoryGroups.Begin(queryId, completion) == false)
            {
                throw new InvalidOperationException("The directory query id is already awaiting a reply.");
            }

            try
            {
                await SendDirectoryQueryAsync(queryId, query, flags, start, token).ConfigureAwait(false);
                return await AwaitDirectoryReplyAsync(completion.Task, token, queryId).ConfigureAwait(false);
            }
            finally
            {
                _directoryGroups.Cancel(queryId);
            }
        }

        internal async Task<IReadOnlyList<SimDirPlace>> QueryDirectoryPlacesAsync(string query, uint flags, sbyte category, int start, CancellationToken token)
        {
            var queryId = PrepareDirectoryQuery(query, start);
            var completion = new TaskCompletionSource<IReadOnlyList<SimDirPlace>>(TaskCreationOptions.RunContinuationsAsynchronously);
            if (_directoryPlaces.Begin(queryId, completion) == false)
            {
                throw new InvalidOperationException("The directory query id is already awaiting a reply.");
            }

            try
            {
                var login = _login!;
                await SendRawAsync(
                    MessageId.DirPlacesQuery,
                    SimMessages.DirPlacesQuery(login.Agent, login.Session, queryId, query, flags, category, string.Empty, start),
                    true,
                    true,
                    token).ConfigureAwait(false);
                return await AwaitDirectoryReplyAsync(completion.Task, token, queryId).ConfigureAwait(false);
            }
            finally
            {
                _directoryPlaces.Cancel(queryId);
            }
        }

        internal async Task<IReadOnlyList<SimDirEvent>> QueryDirectoryEventsAsync(string query, uint flags, int start, CancellationToken token)
        {
            var queryId = PrepareDirectoryQuery(query, start);
            var completion = new TaskCompletionSource<IReadOnlyList<SimDirEvent>>(TaskCreationOptions.RunContinuationsAsynchronously);
            if (_directoryEvents.Begin(queryId, completion) == false)
            {
                throw new InvalidOperationException("The directory query id is already awaiting a reply.");
            }

            try
            {
                await SendDirectoryQueryAsync(queryId, query, flags, start, token).ConfigureAwait(false);
                return await AwaitDirectoryReplyAsync(completion.Task, token, queryId).ConfigureAwait(false);
            }
            finally
            {
                _directoryEvents.Cancel(queryId);
            }
        }

        internal async Task<IReadOnlyList<SimDirClassified>> QueryDirectoryClassifiedsAsync(string query, byte flags, uint category, int start, CancellationToken token)
        {
            var queryId = PrepareDirectoryQuery(query, start);
            var completion = new TaskCompletionSource<IReadOnlyList<SimDirClassified>>(TaskCreationOptions.RunContinuationsAsynchronously);
            if (_directoryClassifieds.Begin(queryId, completion) == false)
            {
                throw new InvalidOperationException("The directory query id is already awaiting a reply.");
            }

            try
            {
                var login = _login!;
                await SendRawAsync(
                    MessageId.DirClassifiedQuery,
                    SimMessages.DirClassifiedQuery(login.Agent, login.Session, queryId, query, flags, category, start),
                    true,
                    true,
                    token).ConfigureAwait(false);
                return await AwaitDirectoryReplyAsync(completion.Task, token, queryId).ConfigureAwait(false);
            }
            finally
            {
                _directoryClassifieds.Cancel(queryId);
            }
        }

        private static Guid PrepareDirectoryQuery(string query, int start)
        {
            ArgumentNullException.ThrowIfNull(query);
            if (query.Length == 0)
            {
                throw new ArgumentException("The directory query must not be empty.", nameof(query));
            }

            ArgumentOutOfRangeException.ThrowIfNegative(start);
            return Guid.NewGuid();
        }

        private Task SendDirectoryQueryAsync(Guid queryId, string query, uint flags, int start, CancellationToken token)
        {
            var login = _login!;
            // DirFindQuery is Zerocoded in the template; the encoder only sets the flag when compression shortens the datagram.
            return SendRawAsync(MessageId.DirFindQuery, SimMessages.DirFindQuery(login.Agent, login.Session, queryId, query, flags, start), true, true, token);
        }

        private async Task<T> AwaitDirectoryReplyAsync<T>(Task<T> reply, CancellationToken token, Guid queryId)
        {
            var context = GetRegionContext();
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20), _services.Time);
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(linked.Token, deadline.Token);
            try
            {
                return await reply.WaitAsync(stop.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested == true && linked.IsCancellationRequested == false)
            {
                throw new ObjectException("DirectoryQueryTimeout", queryId);
            }
        }

        private void ObserveDirectoryReply(Packet packet, LoginData login)
        {
            switch (packet.Message)
            {
                case MessageId.DirPeopleReply:
                    if (SimMessages.TryReadDirPeopleReply(packet.Body, out var peopleAgent, out var peopleQuery, out var people) == true
                        && peopleAgent == login.Agent)
                    {
                        _directoryPeople.Add(peopleQuery, people);
                    }

                    break;
                case MessageId.DirPlacesReply:
                    if (SimMessages.TryReadDirPlacesReply(packet.Body, out var placesAgent, out var placesQuery, out var places, out var placeStatuses) == true && placesAgent == login.Agent)
                    {
                        _events.TryWrite(new DirectoryQueryStatusEvent(DirectoryQueryKind.Places, placesQuery, placeStatuses));
                        _directoryPlaces.Add(placesQuery, places);
                    }

                    break;
                case MessageId.DirEventsReply:
                    if (SimMessages.TryReadDirEventsReply(packet.Body, out var eventsAgent, out var eventsQuery, out var events, out var eventStatuses) == true && eventsAgent == login.Agent)
                    {
                        _events.TryWrite(new DirectoryQueryStatusEvent(DirectoryQueryKind.Events, eventsQuery, eventStatuses));
                        _directoryEvents.Add(eventsQuery, events);
                    }

                    break;
                case MessageId.DirClassifiedReply:
                    if (SimMessages.TryReadDirClassifiedReply(
                        packet.Body,
                        out var classifiedAgent,
                        out var classifiedQuery,
                        out var classifieds,
                        out var classifiedStatuses) == true && classifiedAgent == login.Agent)
                    {
                        _events.TryWrite(new DirectoryQueryStatusEvent(DirectoryQueryKind.Classifieds, classifiedQuery, classifiedStatuses));
                        _directoryClassifieds.Add(classifiedQuery, classifieds);
                    }

                    break;
                case MessageId.DirGroupsReply:
                    if (SimMessages.TryReadDirGroupsReply(packet.Body, out var groupsAgent, out var groupsQuery, out var groups) == true
                        && groupsAgent == login.Agent)
                    {
                        _directoryGroups.Add(groupsQuery, groups);
                    }

                    break;
            }
        }
    }
}
