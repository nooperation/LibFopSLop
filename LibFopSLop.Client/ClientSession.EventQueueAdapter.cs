using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    /// <summary>
    /// EventQueueGet delivers template messages as LLSD. The viewer feeds those bodies through the same template
    /// handlers it uses for UDP (lleventpoll.cpp:95-112, message.cpp:106-140), so the adapter below decodes the
    /// messages that are normally UDP-blacklisted/deprecated and hands them to the shared observation paths.
    /// </summary>
    internal sealed partial class ClientSession
    {
        private void HandleLlsdEvent(SimulatorQueueMessage message, RegionContext context)
        {
            if (_login is not { } login)
            {
                return;
            }

            var regionHandle = context.Movement.RegionHandle;
            switch (message.Name)
            {
                case "ParcelProperties" when SimMessages.TryReadParcelPropertiesLlsd(message.Body, out var parcel):
                    ObserveParcelPropertiesLlsd(parcel, regionHandle);
                    break;
                case "ParcelObjectOwnersReply" when SimMessages.TryReadParcelObjectOwnersLlsd(message.Body, out var owners):
                    ObserveParcelObjectOwnersLlsd(owners);
                    break;
                case "LandStatReply" when SimMessages.TryReadLandStatReplyLlsd(message.Body, out var report):
                    ObserveLandStatLlsd(report);
                    break;
                case "PlacesReply" when SimMessages.TryReadPlacesReplyLlsd(message.Body, out var places):
                    ObservePlacesLlsd(places);
                    break;
                case "TeleportFinish" when SimMessages.TryReadTeleportFinishLlsd(message.Body, out var finish):
                    ObserveTeleportFinishLlsd(finish, login);
                    break;
                case "TeleportFailed" when SimMessages.TryReadTeleportFailureLlsd(message.Body, out var failure):
                    ObserveTeleportFailureLlsd(failure, login);
                    break;
                case "CrossedRegion" when SimMessages.TryReadCrossedRegionLlsd(message.Body, out var crossed):
                    ObserveCrossedRegionLlsd(crossed, login);
                    break;
                case "EnableSimulator" when SimMessages.TryReadEnableSimulatorLlsd(message.Body, out var simulator):
                    ObserveEnableSimulatorLlsd(simulator);
                    break;
                case "CoarseLocationUpdate" when SimMessages.TryReadCoarseLocationsLlsd(message.Body, int.MaxValue, out var locations):
                    ObserveCoarseLocationsLlsd(locations);
                    break;
            }
        }
    }
}
