using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    /// <summary>Simulator control deltas, not an attributed object grant or authoritative full control-state snapshot.</summary>
    public sealed record ScriptControlChange(bool TakeControls, uint Controls, bool PassToAgent);
    public sealed record ScriptControlsChangedEvent(uint PacketSequence, IReadOnlyList<ScriptControlChange> Changes) : ClientEvent;
    public sealed record ScriptControlReleaseRequestedEvent : ClientEvent;

    internal sealed partial class ClientSession
    {
        private const int TotalControls = 32;
        // indra_constants.h:315-316 — the per-mode left-click control indices.
        private const int LeftButtonIndex = 28;
        private const int MouseLookLeftButtonIndex = 30;
        private readonly int[] _controlsTakenCount = new int[TotalControls];
        private readonly int[] _controlsTakenPassedOnCount = new int[TotalControls];

        internal bool AnyControlGrabbed
        {
            get
            {
                for (var index = 0; index < TotalControls; index++)
                {
                    if (Volatile.Read(ref _controlsTakenCount[index]) > 0 || Volatile.Read(ref _controlsTakenPassedOnCount[index]) > 0)
                    {
                        return true;
                    }
                }

                return false;
            }
        }

        internal bool IsControlGrabbed(int controlIndex)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(controlIndex);
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(controlIndex, TotalControls);
            return Volatile.Read(ref _controlsTakenCount[controlIndex]) > 0;
        }

        /// <summary>
        /// LLAgent::leftButtonGrabbed (llagent.cpp:3493-3501): a script took the left mouse button for the
        /// active camera mode, whether or not the control is also passed on to the agent. A grabbed click
        /// becomes the AgentUpdate button control instead of reaching the UI (llviewerinput.cpp:931-967).
        /// </summary>
        internal bool LeftButtonGrabbed(bool mouselook)
        {
            var index = mouselook ? MouseLookLeftButtonIndex : LeftButtonIndex;
            return Volatile.Read(ref _controlsTakenCount[index]) > 0
                || Volatile.Read(ref _controlsTakenPassedOnCount[index]) > 0;
        }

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
            foreach (var change in rows)
            {
                var counts = change.PassToAgent == true ? _controlsTakenPassedOnCount : _controlsTakenCount;
                var delta = change.TakeControls == true ? 1 : -1;
                for (var index = 0; index < TotalControls; index++)
                {
                    if ((change.Controls & (1u << index)) == 0)
                    {
                        continue;
                    }

                    var next = Math.Max(0, counts[index] + delta);
                    Volatile.Write(ref counts[index], next);
                }
            }

            _events.TryWrite(new ScriptControlsChangedEvent(packet.Sequence, Array.AsReadOnly(rows)));
        }
    }
}
