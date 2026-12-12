using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    internal static class ObjectDeRezRejectChecks
    {
        /// <summary>
        /// Sends the one DeRezObject destination that skips the viewer's local permission preflight (ReturnToOwner,
        /// llviewermenu.cpp:5045-5059) for an object the sender does not own. The simulator rejects the foreign
        /// return: on Second Life the rejection arrives as an AlertMessage containing "permission" rather than a
        /// DeRezAck Success=false, so this check accepts either signal. The owner must still see the object after.
        /// </summary>
        public static async Task RunAsync(SecondLifeClient owner, SecondLifeClient attacker, Guid objectId, CancellationToken token)
        {
            var state = await attacker.Objects.GetStateAsync(objectId, token);
            if (state.ParentLocalId != 0)
            {
                throw new LiveCheckException("DeRezRejectFixtureNotRoot");
            }

            using var events = attacker.Subscribe<ClientEvent>();
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, deadline.Token);
            await using var reader = events.ReadAllAsync(stop.Token).GetAsyncEnumerator(stop.Token);
            var transaction = await attacker.Objects.DeRezAsync([objectId], ObjectDeRezDestination.ReturnToOwner, cancellationToken: token);
            try
            {
                while (await reader.MoveNextAsync() == true)
                {
                    switch (reader.Current)
                    {
                        case ObjectDeRezAcknowledgedEvent ack when ack.TransactionId == transaction:
                            if (ack.Success == true)
                            {
                                throw new LiveCheckException("ForeignReturnWasNotRejected");
                            }

                            await ConfirmRetainedAsync(owner, objectId, token, "DeRezAckRejected");
                            return;
                        case SimulatorAlertEvent alert when alert.Message.Contains("permission", StringComparison.OrdinalIgnoreCase):
                            await ConfirmRetainedAsync(owner, objectId, token, "PermissionAlert");
                            return;
                    }
                }
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested && token.IsCancellationRequested == false)
            {
            }

            throw new LiveCheckException("DeRezRejectSignalMissing");
        }

        private static async Task ConfirmRetainedAsync(SecondLifeClient owner, Guid objectId, CancellationToken token, string signal)
        {
            // Rejected means the owner's object must remain in place; a silent return would be a server bug we
            // should surface, not a pass.
            var retained = await owner.Objects.GetStateAsync(objectId, token);
            if (retained.Id != objectId)
            {
                throw new LiveCheckException("RejectedReturnRemovedObject");
            }

            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "object-derez-reject",
                code = "ForeignReturnRejectedAndObjectRetained",
                signal,
                owner = owner.Avatar.Id,
                destination = ObjectDeRezDestination.ReturnToOwner.ToString(),
            }));
        }
    }
}
