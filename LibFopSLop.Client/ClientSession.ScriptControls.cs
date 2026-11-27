using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    /// <summary>Simulator control deltas, not an attributed object grant or authoritative full control-state snapshot.</summary>
    public sealed record ScriptControlChange(bool TakeControls, uint Controls, bool PassToAgent);
    public sealed record ScriptControlsChangedEvent(uint PacketSequence, IReadOnlyList<ScriptControlChange> Changes) : ClientEvent;
    public sealed record ScriptControlReleaseRequestedEvent : ClientEvent;

    internal sealed partial class ClientSession
    {
        internal async Task RequestScriptControlReleaseAsync(CancellationToken token)
        {
            var context = GetRegionContext();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            var body = SimMessages.ForceReleaseScriptControls(_login!.Agent, _login.Session);
            await QueueObjectPacketAsync(MessageId.ForceScriptControlRelease, body, stop.Token).ConfigureAwait(false);
            _events.TryWrite(new ScriptControlReleaseRequestedEvent());
        }

        private void ObserveScriptControlChanges(Packet packet)
        {
            if (SimMessages.TryReadScriptControlChanges(packet.Body, out var changes) == false)
            {
                _events.TryWrite(new ScriptPermissionDiagnosticEvent("MalformedScriptControlChange"));
                return;
            }
            var rows = changes.Select(change => new ScriptControlChange(change.TakeControls, change.Controls, change.PassToAgent)).ToArray();
            _events.TryWrite(new ScriptControlsChangedEvent(packet.Sequence, Array.AsReadOnly(rows)));
        }
    }
}
