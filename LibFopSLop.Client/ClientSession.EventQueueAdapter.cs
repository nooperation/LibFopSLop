using LibFopSLop.Protocol;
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

            HandleLlsdEventCore(message, context.Movement.RegionHandle, login);
        }

        /// <summary>
        /// Shared EventQueueGet adapter for one region's queue. The viewer runs one LLEventPoll per sim and
        /// feeds each batch through the same template handlers (lleventpoll.cpp:95-112, message.cpp:106-140),
        /// so the active region's queue and each child region's queue use this same switch; only the region
        /// handle carried by the message differs.
        /// </summary>
        private void HandleLlsdEventCore(SimulatorQueueMessage message, ulong regionHandle, LoginData login)
        {
            if (ClientTraceSwitches.Packets)
            {
                Console.Error.WriteLine($"[eq {regionHandle:x}] {message.Name}");
                if (message.Name == "EstablishAgentCommunication")
                {
                    Console.Error.WriteLine("[eac] " + LlsdXml.Write(message.Body));
                }
            }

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
                case "EstablishAgentCommunication":
                    ObserveEstablishAgentCommunicationLlsd(message.Body, login);
                    break;
                case "EnableSimulator" when SimMessages.TryReadEnableSimulatorLlsd(message.Body, out var simulator):
                    ObserveEnableSimulatorLlsd(simulator);
                    break;
                case "CoarseLocationUpdate" when SimMessages.TryReadCoarseLocationsLlsd(message.Body, int.MaxValue, out var locations):
                    ObserveCoarseLocationsLlsd(locations, regionHandle, fromEventQueue: true);
                    break;
                case "RemoveInventoryItem" when SimMessages.TryReadRemoveInventoryItemLlsd(message.Body, login.Agent, out var removedItems):
                    foreach (var itemId in removedItems)
                    {
                        _events.TryWrite(new InventoryItemRemovedEvent(itemId));
                    }

                    break;
                case "RemoveInventoryFolder" when SimMessages.TryReadRemoveInventoryFolderLlsd(message.Body, login.Agent, out var removedFolders):
                    _personalFolders?.Remove(removedFolders);
                    _events.TryWrite(new InventoryFoldersRemovedEvent(removedFolders));
                    break;
                case "RemoveInventoryObjects" when SimMessages.TryReadRemoveInventoryObjectsLlsd(message.Body, login.Agent, out var removedObjectFolders, out var removedObjectItems):
                    _personalFolders?.Remove(removedObjectFolders);
                    _events.TryWrite(new InventoryObjectsRemovedEvent(removedObjectFolders, removedObjectItems));
                    break;
                case "SaveAssetIntoInventory" when SimMessages.TryReadSaveAssetIntoInventoryLlsd(message.Body, login.Agent, out var saved):
                    _events.TryWrite(new InventoryAssetSavedEvent(saved.ItemId, saved.NewAssetId));
                    break;
                case "MoveInventoryItem" when SimMessages.TryReadMoveInventoryItemsLlsd(message.Body, login.Agent, out var moves):
                    foreach (var move in moves)
                    {
                        _personalFolders?.ForgetVersion(move.FolderId);
                    }

                    _events.TryWrite(new InventoryItemsMovedEvent(Array.AsReadOnly(moves.Select(move => new InventoryMovedItem(move.ItemId, move.FolderId, move.NewName)).ToArray())));
                    break;
                case "SimConsoleResponse" when message.Body is LlsdXml.Map console
                    && console.Entries.GetValueOrDefault("body") is LlsdXml.Scalar<string> consoleBody:
                    _events.TryWrite(new SimConsoleResponseEvent(consoleBody.Data));
                    break;
                case "AgentStateUpdate":
                    ObserveAgentStateUpdate(message.Body);
                    break;
                case "NavMeshStatusUpdate":
                    ObserveNavMeshStatusUpdate(message.Body);
                    break;
            }
        }
    }
}
