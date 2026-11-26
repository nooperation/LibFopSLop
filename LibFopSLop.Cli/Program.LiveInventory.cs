using LibFopSLop.Client;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Cli
{
    internal static partial class Program
    {
        private static async Task<int> VerifyInventoryAsync(SmokeClientProfile profile, CancellationToken token)
        {
            await using var client = new SecondLifeClient(receiveNearbyChat: false);
            var confirmed = false;
            var logout = LogoutOutcome.NotConnected;
            try
            {
                await client.ConnectAsync(profile.Username, profile.Credential, profile.Location ?? "last", token);
                if (client.GetInventorySkeleton() is not { Folders.Count: > 0 } skeleton)
                {
                    WriteSmokeEvent("inventory", "PersonalSkeletonMissing");
                    return 1;
                }

                WriteSmokeEvent("inventory", "PersonalSkeletonReceived", count: skeleton.Folders.Count);
                var root = await client.FetchInventoryFolderAsync(skeleton.RootId, cancellationToken: token);
                WriteSmokeEvent("inventory", "PersonalRootFetched", count: root.Folders.Count + root.Items.Count + root.Links.Count);
                await foreach (var update in client.ReadEventsAsync(token))
                {
                    if (update is ConnectionFailureEvent failure)
                    {
                        WriteSmokeEvent("failure", failure.Code, failure.Stage);
                        break;
                    }
                    if (update is not OutfitInitializationEvent outfit)
                    {
                        continue;
                    }

                    WriteSmokeEvent("outfit", outfit.Stage.ToString(), httpError: outfit.ErrorCode?.ToString());
                    if (outfit.Stage != OutfitInitializationStage.BakeAccepted)
                    {
                        confirmed = outfit.Stage == OutfitInitializationStage.SimulatorConfirmed;
                        break;
                    }
                }
            }
            catch (ConnectionException error)
            {
                WriteSmokeEvent("failure", error.Code, error.Stage);
            }
            catch (GridException error)
            {
                WriteSmokeEvent("inventory", error.Code.ToString(), httpStatus: error.HttpStatus);
            }
            finally
            {
                logout = await client.DisconnectAsync();
                WriteSmokeEvent("logout", logout.ToString());
            }

            return confirmed && logout == LogoutOutcome.PeerConfirmed ? 0 : 1;
        }
    }
}