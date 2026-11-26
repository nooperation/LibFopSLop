using System.Numerics;
using LibFopSLop.Client;

namespace LibFopSLop.Cli
{
    internal static partial class Program
    {
        private static async Task<int> VerifyAvatarAsync(SmokeClientProfile profile, bool verifyMovement, bool verifyJump, CancellationToken token)
        {
            await using var client = new SecondLifeClient(receiveNearbyChat: false);
            var hoverApplied = false;
            AvatarPositionEvent? position = null;
            var movementObserved = false;
            var logout = LogoutOutcome.NotConnected;
            try
            {
                await client.ConnectAsync(profile.Username, profile.Credential, profile.Location ?? "last", token);
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
                deadline.CancelAfter(TimeSpan.FromSeconds(15));
                await using var events = client.ReadEventsAsync(deadline.Token).GetAsyncEnumerator();
                while (await events.MoveNextAsync() == true)
                {
                    var update = events.Current;
                    if (update is AvatarHoverInitializationEvent hover)
                    {
                        hoverApplied = hover.Applied;
                        WriteSmokeEvent("avatar", hover.FailureCode ?? "NeutralHoverHeightAccepted");
                        if (hover.Applied == false)
                        {
                            break;
                        }
                    }
                    else if (update is AvatarPositionEvent avatar)
                    {
                        if (position is null)
                        {
                            WriteSmokeEvent("avatar", "InitialSelfPositionReceived");
                        }

                        position = avatar;
                    }
                    else if (update is ConnectionEvent { Stage: ConnectionStage.Closed })
                    {
                        break;
                    }

                    if (hoverApplied == true && position is not null)
                    {
                        break;
                    }
                }

                if (verifyMovement == true && hoverApplied == true && position is not null)
                {
                    movementObserved = await VerifyDisplacementAsync(client, events, position, deadline.Token);
                }
                else if (verifyJump == true && hoverApplied == true && position is not null)
                {
                    movementObserved = await VerifyJumpAsync(client, events, position, deadline.Token);
                }
            }
            catch (ConnectionException error)
            {
                WriteSmokeEvent("failure", error.Code, error.Stage);
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            {
                var code = hoverApplied && position is not null ? "MovementObservationTimedOut" : "InitializationObservationTimedOut";
                WriteSmokeEvent("avatar", code);
            }
            finally
            {
                logout = await client.DisconnectAsync();
                WriteSmokeEvent("logout", logout.ToString());
            }

            var passed = hoverApplied && position is not null && ((verifyMovement == false && verifyJump == false) || movementObserved) && logout == LogoutOutcome.PeerConfirmed;
            return passed ? 0 : 1;
        }

        private static async Task<bool> VerifyJumpAsync(SecondLifeClient client, IAsyncEnumerator<ClientEvent> events, AvatarPositionEvent initial, CancellationToken token)
        {
            await client.Movement.JumpAsync(token);
            var airborne = false;
            var landed = false;
            var descended = false;
            var peak = initial.Position.Z;
            while (await events.MoveNextAsync() == true)
            {
                switch (events.Current)
                {
                    case ConnectionEvent { Stage: ConnectionStage.Closed }:
                        return false;
                    case AvatarJumpPhaseEvent phase:
                        WriteSmokeEvent("avatar", "JumpPhase" + phase.Phase);
                        if (phase.Phase == AvatarJumpPhase.Airborne)
                        {
                            airborne = true;
                        }
                        else if (phase.Phase is AvatarJumpPhase.Landing or AvatarJumpPhase.Inactive && airborne == true)
                        {
                            landed = true;
                        }
                        break;
                    case AvatarPositionEvent next when next.RegionHandle == initial.RegionHandle:
                        peak = MathF.Max(peak, next.Position.Z);
                        if (airborne == true && peak - next.Position.Z >= 0.25f)
                        {
                            descended = true;
                        }
                        break;
                }

                if (landed == true && descended == true)
                {
                    WriteSmokeEvent("avatar", "JumpDescentAndLandingObserved");
                    return true;
                }
            }

            return false;
        }

        private static async Task<bool> VerifyDisplacementAsync(
            SecondLifeClient client,
            IAsyncEnumerator<ClientEvent> events,
            AvatarPositionEvent initial,
            CancellationToken token)
        {
            await client.Movement.PulseAsync(MovementControls.Forward, TimeSpan.FromMilliseconds(450), token);
            while (await events.MoveNextAsync() == true)
            {
                if (events.Current is ConnectionEvent { Stage: ConnectionStage.Closed })
                {
                    return false;
                }

                // Do not mistake the avatar settling vertically at the spawn point for walking.
                if (events.Current is AvatarPositionEvent next && next.RegionHandle == initial.RegionHandle)
                {
                    var delta = next.Position - initial.Position;
                    if (new Vector2(delta.X, delta.Y).LengthSquared() >= 0.0625f)
                    {
                        await client.Movement.StopAsync(token);
                        WriteSmokeEvent("avatar", "HorizontalMovementObserved");
                        return true;
                    }
                }
            }

            return false;
        }
    }
}