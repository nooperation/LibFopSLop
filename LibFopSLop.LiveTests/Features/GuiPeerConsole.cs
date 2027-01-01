using System.Text.Json;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.LiveTests.Features
{
    /// <summary>
    /// The second account as a peer that takes one command per line on standard input and prints what it receives, so a
    /// check can drive the viewer and the peer in step. Everything goes to the target only; there is no nearby chat.
    /// </summary>
    internal static class GuiPeerConsole
    {
        public static async Task RunAsync(SecondLifeClient client, Guid target, CancellationToken token)
        {
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
            using var events = client.Subscribe<ClientEvent>();
            var conference = Guid.Empty;
            var shop = new GuiPeerShop(client);
            var watching = WatchAsync(events, invited => conference = invited, stop.Token);
            Report("Ready", null);
            try
            {
                while (await Console.In.ReadLineAsync(token) is { } line)
                {
                    var parts = line.Trim().Split(' ', 2);
                    var text = parts.Length > 1 ? parts[1] : "Peer check";
                    if (parts[0] == "quit")
                    {
                        break;
                    }

                    try
                    {
                        switch (parts[0])
                        {
                            case "":
                                continue;
                            case "im":
                                await client.Chat.SendDirectAsync(target, text, token);
                                break;
                            case "typing":
                                await client.Chat.SetTypingAsync(target, text != "off", token);
                                break;
                            case "lure":
                                await client.Teleport.OfferAsync(target, text, token);
                                break;
                            case "request":
                                await client.Teleport.RequestFromAsync(target, text, token);
                                break;
                            case "friend":
                                await client.Friends.OfferAsync(target, text, token);
                                break;
                            case "rights":
                                // What the target may do as a friend: online 1, map 2, objects 4
                                await client.Friends.GrantRightsAsync(target, int.Parse(text, System.Globalization.CultureInfo.InvariantCulture), token);
                                break;
                            case "buddy":
                                Report("Buddy", client.Friends.Buddies.FirstOrDefault(buddy => buddy.AgentId == target));
                                continue;
                            case "conference":
                                conference = await client.Chat.StartConferenceAsync([target], token);
                                await client.Chat.SendConferenceMessageAsync(conference, text, token);
                                break;
                            case "confsay":
                                await client.Chat.SendConferenceMessageAsync(conference, text, token);
                                break;
                            case "group":
                                // Only the test group, never another one the account may be in
                                var group = client.Groups.Memberships.First(membership => membership.Name == "Bad Coders").GroupId;
                                if (client.Groups.GetChatSessionId(group) is null)
                                {
                                    await client.Groups.StartChatAsync(group, token);
                                }

                                await client.Groups.SendChatAsync(group, text, token);
                                Report("Group", new { id = group });
                                break;
                            case "groupmute":
                                // Text chat of the target off or on, for a test of what the muted side sees
                                var moderated = client.Groups.Memberships.First(membership => membership.Name == "Bad Coders").GroupId;
                                await client.Chat.MuteConferenceSpeakerAsync(moderated, target, muteText: text != "off", cancellationToken: token);
                                break;
                            case "confaccept":
                                await client.Chat.AcceptConferenceAsync(conference, token);
                                break;
                            case "confleave":
                                await client.Chat.LeaveConferenceAsync(conference, token);
                                break;
                            case "offer":
                                await client.Inventory.OfferItemAsync(target, await FindItemAsync(client, text, token), token);
                                break;
                            case "shop":
                                // A box that takes money and is for sale; "price" changes what it costs, "close" deletes it
                                Report("Shop", new { id = await shop.OpenAsync(token) });
                                break;
                            case "price":
                                await shop.SetPriceAsync(int.Parse(text, System.Globalization.CultureInfo.InvariantCulture), token);
                                break;
                            case "close":
                                await shop.CloseAsync();
                                break;
                            case "pay":
                                // Always L$1: for a payment that comes in, or to give back what a check paid
                                var paid = await client.Money.GiveAsync(target, 1, text, token);
                                Report("Paid", new { paid.Success, paid.Amount });
                                break;
                            default:
                                Report("Unknown", new { command = parts[0] });
                                continue;
                        }

                        Report("Done", new { command = parts[0] });
                    }
                    catch (Exception error) when (error is not OperationCanceledException)
                    {
                        Report("Failed", new { command = parts[0], error = error.GetType().Name, message = error.Message, status = (error as GridException)?.HttpStatus?.ToString() });
                    }
                }
            }
            finally
            {
                await stop.CancelAsync();
                await watching;
                await shop.CloseAsync();
            }
        }

        private static async Task<Guid> FindItemAsync(SecondLifeClient client, string name, CancellationToken token)
        {
            var skeleton = client.Inventory.GetSkeleton() ?? throw new LiveCheckException("InventoryMissing");
            foreach (var folder in skeleton.Folders.Where(folder => folder.PreferredType == 7))
            {
                var contents = await client.Inventory.FetchFolderAsync(folder.Id, cancellationToken: token);
                if (contents.Items.FirstOrDefault(item => item.Name.Contains(name, StringComparison.OrdinalIgnoreCase)) is { } item)
                {
                    return item.Id;
                }
            }

            throw new LiveCheckException("OfferItemMissing");
        }

        private static async Task WatchAsync(EventSubscription<ClientEvent> events, Action<Guid> invited, CancellationToken token)
        {
            try
            {
                await foreach (var received in events.ReadAllAsync(token))
                {
                    if (received is ConferenceInvitationEvent invitation)
                    {
                        invited(invitation.ConferenceId);
                    }

                    if (received is InstantMessageReceivedEvent or InstantMessageTypingEvent or ConferenceMessageReceivedEvent or ConferenceInvitationEvent
                        or TeleportMessageEvent or SystemInstantMessageEvent or NearbyChatTypingEvent or RegionEnteredEvent
                        or FriendshipAcceptedEvent or FriendshipTerminatedEvent or FriendRightsChangedEvent
                        || received.GetType().Name.Contains("Offer", StringComparison.Ordinal))
                    {
                        Report(received.GetType().Name, new { text = received.ToString() });
                    }
                }
            }
            catch (OperationCanceledException)
            {
            }
        }

        private static void Report(string code, object? data)
        {
            Console.WriteLine(JsonSerializer.Serialize(new { kind = "gui-peer-console", code, data }));
        }
    }
}
