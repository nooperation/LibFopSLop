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

    /// <summary>One legacy directory event row; <see cref="Status"/> is the paired DirEventsReply status flags.</summary>
    public sealed record DirectoryEvent(Guid OwnerId, string Name, uint EventId, string Date, uint UnixTime, uint EventFlags, uint Status);

    /// <summary>One legacy land-for-sale row (DirLandReply).</summary>
    public sealed record DirectoryLand(Guid ParcelId, string Name, bool Auction, bool ForSale, int SalePrice, int ActualArea);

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
        public async Task<IReadOnlyList<DirectoryPerson>> FindPeopleAsync(string query, int start = 0,
            bool onlineOnly = false, CancellationToken cancellationToken = default)
        {
            var flags = DirFindFlags.People | DirFindFlags.IncludeNewViewer | (onlineOnly == true ? DirFindFlags.Online : 0u);
            var rows = await _client.GetConnectedSession().QueryDirectoryPeopleAsync(query, flags, start, cancellationToken).ConfigureAwait(false);
            return rows.Select(row => new DirectoryPerson(row.AgentId, row.FirstName, row.LastName, row.Group, row.Online, row.Reputation)).ToArray();
        }

        /// <summary>
        /// Searches events through the legacy directory (DirFindQuery with the event flag). The viewer prefixes its text with
        /// a category id and a pipe; pass that through unchanged when mirroring the legacy floater.
        /// </summary>
        public async Task<IReadOnlyList<DirectoryEvent>> FindEventsAsync(string query, int start = 0,
            CancellationToken cancellationToken = default)
        {
            var flags = DirFindFlags.Events | DirFindFlags.IncludeNewViewer;
            var rows = await _client.GetConnectedSession().QueryDirectoryEventsAsync(query, flags, start, cancellationToken).ConfigureAwait(false);
            return rows.Select(row => new DirectoryEvent(row.OwnerId, row.Name, row.EventId, row.Date, row.UnixTime, row.EventFlags, row.Status)).ToArray();
        }

        /// <summary>Searches groups by name through the legacy directory (DirFindQuery with the group flag).</summary>
        public async Task<IReadOnlyList<DirectoryGroup>> FindGroupsAsync(string query, int start = 0,
            CancellationToken cancellationToken = default)
        {
            var flags = DirFindFlags.Groups | DirFindFlags.NameSort | DirFindFlags.IncludeNewViewer;
            var rows = await _client.GetConnectedSession().QueryDirectoryGroupsAsync(query, flags, start, cancellationToken).ConfigureAwait(false);
            return rows.Select(row => new DirectoryGroup(row.GroupId, row.Name, row.Members, row.SearchOrder)).ToArray();
        }

        /// <summary>
        /// Searches land for sale (DirLandQuery). <paramref name="searchType"/> uses <see cref="DirLandSearchType"/>; price and
        /// area only apply with the matching limit flags. The template marks DirLandReply UDPDeprecated.
        /// </summary>
        public async Task<IReadOnlyList<DirectoryLand>> FindLandAsync(uint searchType = DirLandSearchType.All, uint flags = 0,
            int price = 0, int area = 0, int start = 0, CancellationToken cancellationToken = default)
        {
            var rows = await _client.GetConnectedSession().QueryDirectoryLandAsync(searchType, flags, price, area, start, cancellationToken).ConfigureAwait(false);
            return rows.Select(row => new DirectoryLand(row.ParcelId, row.Name, row.Auction, row.ForSale, row.SalePrice, row.ActualArea)).ToArray();
        }

        /// <summary>
        /// Searches places through the legacy directory (DirPlacesQuery). The viewer documents that region-name filtering is
        /// gone, so the region name is always empty; category -1 means "any".
        /// </summary>
        public async Task<IReadOnlyList<DirectoryPlace>> FindPlacesAsync(string query, int start = 0, sbyte category = -1,
            CancellationToken cancellationToken = default)
        {
            var flags = DirFindFlags.IncludePg | DirFindFlags.IncludeMature | DirFindFlags.DwellSort;
            var rows = await _client.GetConnectedSession().QueryDirectoryPlacesAsync(query, flags, category, start, cancellationToken).ConfigureAwait(false);
            return rows.Select(row => new DirectoryPlace(row.ParcelId, row.Name, row.ForSale, row.Auction, row.Dwell, row.Status)).ToArray();
        }
    }

    internal sealed partial class ClientSession
    {
        private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, TaskCompletionSource<IReadOnlyList<SimDirPerson>>> _directoryPeople = new();
        private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, TaskCompletionSource<IReadOnlyList<SimDirGroup>>> _directoryGroups = new();
        private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, TaskCompletionSource<IReadOnlyList<SimDirPlace>>> _directoryPlaces = new();
        private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, TaskCompletionSource<IReadOnlyList<SimDirLand>>> _directoryLand = new();
        private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, TaskCompletionSource<IReadOnlyList<SimDirEvent>>> _directoryEvents = new();

        internal async Task<IReadOnlyList<SimDirPerson>> QueryDirectoryPeopleAsync(string query, uint flags, int start, CancellationToken token)
        {
            var queryId = PrepareDirectoryQuery(query, start);
            var completion = new TaskCompletionSource<IReadOnlyList<SimDirPerson>>(TaskCreationOptions.RunContinuationsAsynchronously);
            _directoryPeople[queryId] = completion;
            try
            {
                await SendDirectoryQueryAsync(queryId, query, flags, start, token).ConfigureAwait(false);
                return await AwaitDirectoryReplyAsync(completion.Task, token, queryId).ConfigureAwait(false);
            }
            finally
            {
                _directoryPeople.TryRemove(queryId, out _);
            }
        }

        internal async Task<IReadOnlyList<SimDirGroup>> QueryDirectoryGroupsAsync(string query, uint flags, int start, CancellationToken token)
        {
            var queryId = PrepareDirectoryQuery(query, start);
            var completion = new TaskCompletionSource<IReadOnlyList<SimDirGroup>>(TaskCreationOptions.RunContinuationsAsynchronously);
            _directoryGroups[queryId] = completion;
            try
            {
                await SendDirectoryQueryAsync(queryId, query, flags, start, token).ConfigureAwait(false);
                return await AwaitDirectoryReplyAsync(completion.Task, token, queryId).ConfigureAwait(false);
            }
            finally
            {
                _directoryGroups.TryRemove(queryId, out _);
            }
        }

        internal async Task<IReadOnlyList<SimDirPlace>> QueryDirectoryPlacesAsync(string query, uint flags, sbyte category, int start,
            CancellationToken token)
        {
            var queryId = PrepareDirectoryQuery(query, start);
            var completion = new TaskCompletionSource<IReadOnlyList<SimDirPlace>>(TaskCreationOptions.RunContinuationsAsynchronously);
            _directoryPlaces[queryId] = completion;
            try
            {
                var login = _login!;
                await SendRawAsync(MessageId.DirPlacesQuery,
                    SimMessages.DirPlacesQuery(login.Agent, login.Session, queryId, query, flags, category, string.Empty, start),
                    true, true, token).ConfigureAwait(false);
                return await AwaitDirectoryReplyAsync(completion.Task, token, queryId).ConfigureAwait(false);
            }
            finally
            {
                _directoryPlaces.TryRemove(queryId, out _);
            }
        }

        internal async Task<IReadOnlyList<SimDirEvent>> QueryDirectoryEventsAsync(string query, uint flags, int start, CancellationToken token)
        {
            var queryId = PrepareDirectoryQuery(query, start);
            var completion = new TaskCompletionSource<IReadOnlyList<SimDirEvent>>(TaskCreationOptions.RunContinuationsAsynchronously);
            _directoryEvents[queryId] = completion;
            try
            {
                await SendDirectoryQueryAsync(queryId, query, flags, start, token).ConfigureAwait(false);
                return await AwaitDirectoryReplyAsync(completion.Task, token, queryId).ConfigureAwait(false);
            }
            finally
            {
                _directoryEvents.TryRemove(queryId, out _);
            }
        }

        internal async Task<IReadOnlyList<SimDirLand>> QueryDirectoryLandAsync(uint searchType, uint flags, int price, int area, int start,
            CancellationToken token)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(start);
            var login = _login!;
            var queryId = Guid.NewGuid();
            var completion = new TaskCompletionSource<IReadOnlyList<SimDirLand>>(TaskCreationOptions.RunContinuationsAsynchronously);
            _directoryLand[queryId] = completion;
            try
            {
                await SendRawAsync(MessageId.DirLandQuery,
                    SimMessages.DirLandQuery(login.Agent, login.Session, queryId, flags, searchType, price, area, start),
                    true, true, token).ConfigureAwait(false);
                return await AwaitDirectoryReplyAsync(completion.Task, token, queryId).ConfigureAwait(false);
            }
            finally
            {
                _directoryLand.TryRemove(queryId, out _);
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
            return SendRawAsync(MessageId.DirFindQuery,
                SimMessages.DirFindQuery(login.Agent, login.Session, queryId, query, flags, start), true, true, token);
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
                        && peopleAgent == login.Agent
                        && _directoryPeople.TryGetValue(peopleQuery, out var waitingPeople) == true)
                    {
                        waitingPeople.TrySetResult(people);
                    }

                    break;
                case MessageId.DirPlacesReply:
                    if (SimMessages.TryReadDirPlacesReply(packet.Body, out var placesAgent, out var placesQuery, out var places, out _) == true
                        && placesAgent == login.Agent
                        && _directoryPlaces.TryGetValue(placesQuery, out var waitingPlaces) == true)
                    {
                        waitingPlaces.TrySetResult(places);
                    }

                    break;
                case MessageId.DirEventsReply:
                    if (SimMessages.TryReadDirEventsReply(packet.Body, out var eventsAgent, out var eventsQuery, out var events) == true
                        && eventsAgent == login.Agent
                        && _directoryEvents.TryGetValue(eventsQuery, out var waitingEvents) == true)
                    {
                        waitingEvents.TrySetResult(events);
                    }

                    break;
                case MessageId.DirLandReply:
                    if (SimMessages.TryReadDirLandReply(packet.Body, out var landAgent, out var landQuery, out var land) == true
                        && landAgent == login.Agent
                        && _directoryLand.TryGetValue(landQuery, out var waitingLand) == true)
                    {
                        waitingLand.TrySetResult(land);
                    }

                    break;
                case MessageId.DirGroupsReply:
                    if (SimMessages.TryReadDirGroupsReply(packet.Body, out var groupsAgent, out var groupsQuery, out var groups) == true
                        && groupsAgent == login.Agent
                        && _directoryGroups.TryGetValue(groupsQuery, out var waitingGroups) == true)
                    {
                        waitingGroups.TrySetResult(groups);
                    }

                    break;
            }
        }
    }
}