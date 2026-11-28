using System.Collections.Concurrent;
using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    /// <summary>An event record read through EventInfoRequest/EventInfoReply.</summary>
    public sealed record DirectoryEventInfo(uint EventId, string Creator, string Name, string Category, string Description,
        string Date, uint DateUtc, uint Duration, uint Cover, uint Amount, string SimName, double GlobalX, double GlobalY,
        double GlobalZ, uint EventFlags);

    /// <summary>Published whenever an EventInfoReply is received, including replies nobody is waiting for.</summary>
    public sealed record EventInfoReceivedEvent(DirectoryEventInfo Info) : ClientEvent;

    internal sealed partial class ClientSession
    {
        private readonly ConcurrentDictionary<uint, TaskCompletionSource<SimEventInfo>> _eventInfo = new();

        /// <summary>
        /// Reads one event record through EventInfoRequest, the message the viewer's event panel and event notifier send.
        /// A missing reply raises <c>EventInfoTimeout</c> after 20 seconds.
        /// </summary>
        public async Task<DirectoryEventInfo> GetEventInfoAsync(uint eventId, CancellationToken token)
        {
            ArgumentOutOfRangeException.ThrowIfZero(eventId);
            var completion = new TaskCompletionSource<SimEventInfo>(TaskCreationOptions.RunContinuationsAsynchronously);
            if (_eventInfo.TryAdd(eventId, completion) == false)
            {
                throw new RegionException("EventInfoRequestInProgress");
            }

            try
            {
                var login = _login!;
                await SendRawAsync(MessageId.EventInfoRequest, SimMessages.EventInfoRequest(login.Agent, login.Session, eventId),
                    true, false, token).ConfigureAwait(false);
                var context = GetRegionContext();
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20), _services.Time);
                using var stop = CancellationTokenSource.CreateLinkedTokenSource(linked.Token, deadline.Token);
                try
                {
                    var info = await completion.Task.WaitAsync(stop.Token).ConfigureAwait(false);
                    return Convert(info);
                }
                catch (OperationCanceledException) when (deadline.IsCancellationRequested == true && linked.IsCancellationRequested == false)
                {
                    throw new RegionException("EventInfoTimeout");
                }
            }
            finally
            {
                _eventInfo.TryRemove(eventId, out _);
            }
        }

        /// <summary>Adds or removes the agent's notification for an event; the simulator sends no reply.</summary>
        public Task SetEventNotificationAsync(uint eventId, bool add, CancellationToken token)
        {
            ArgumentOutOfRangeException.ThrowIfZero(eventId);
            var login = _login!;
            return SendRawAsync(add == true ? MessageId.EventNotificationAddRequest : MessageId.EventNotificationRemoveRequest,
                SimMessages.EventNotificationRequest(login.Agent, login.Session, eventId), true, false, token);
        }

        private void ObserveEventInfo(Packet packet, LoginData login)
        {
            if (SimMessages.TryReadEventInfoReply(packet.Body, out var agentId, out var info) == false || agentId != login.Agent)
            {
                return;
            }

            if (_eventInfo.TryRemove(info.EventId, out var waiting) == true)
            {
                waiting.TrySetResult(info);
            }

            _events.TryWrite(new EventInfoReceivedEvent(Convert(info)));
        }

        private static DirectoryEventInfo Convert(SimEventInfo info)
        {
            return new DirectoryEventInfo(info.EventId, info.Creator, info.Name, info.Category, info.Description, info.Date,
                info.DateUtc, info.Duration, info.Cover, info.Amount, info.SimName, info.GlobalX, info.GlobalY, info.GlobalZ,
                info.EventFlags);
        }
    }
}