using Android;
using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Media;
using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client;

namespace LibFopSLop.Phone;

/// <summary>Tells through Android what arrives while the app is not on the screen.</summary>
internal static class PhoneNotifications
{
    public const string SessionChannel = "session";
    public const string ConversationExtra = "conversation";
    public const string NoticeExtra = "notice";
    public const string AnswerExtra = "answer";
    private const string MessageChannel = "messages";
    private const string RequestChannel = "requests";
    private const string CallChannel = "calls";
    private const string CallTag = "message-call";
    private const string DeclineAction = "org.libfopslop.viewer.DECLINE";
    private const string NoticeChannel = "group-notices";
    private const string MessageTag = "message";
    private const string ReplyAction = "org.libfopslop.viewer.REPLY";
    private const string ReadAction = "org.libfopslop.viewer.READ";
    private const string DismissedAction = "org.libfopslop.viewer.DISMISSED";
    private const string ReplyKey = "text";
    private const int PermissionRequest = 1;

    // Android shows about this many lines of a chat
    private const int MostLines = 6;

    // What the notification of each chat shows. Used on the main thread only.
    private static readonly Dictionary<Guid, Told> s_told = [];
    private static MainViewModel? s_viewModel;
    private static bool s_isInFront = true;
    private static bool s_hasAsked;

    /// <summary>One line of a chat's notification. No sender: said by the user, from the notification.</summary>
    private sealed record Line(string? Sender, string Text, long Time);

    /// <summary>The notification of one chat, with its lines oldest first. It outlives the session, and the list of chats with it.</summary>
    private sealed class Told
    {
        public string Title { get; set; } = string.Empty;

        public bool IsGroup { get; set; }

        public List<Line> Lines { get; } = [];
    }

    /// <summary>The app's own shape in the status bar, so that it is not taken for the phone's text messages.</summary>
    public static int StatusIcon => Resource.Drawable.ic_stat;

    public static NotificationManager? Manager => Application.Context.GetSystemService(Context.NotificationService) as NotificationManager;

    public static void Follow(MainViewModel viewModel)
    {
        s_viewModel = viewModel;
        Manager?.CreateNotificationChannel(new NotificationChannel(SessionChannel, "Signed in", NotificationImportance.Low));
        Manager?.CreateNotificationChannel(new NotificationChannel(MessageChannel, "Messages", NotificationImportance.High));
        Manager?.CreateNotificationChannel(new NotificationChannel(RequestChannel, "Requests and offers", NotificationImportance.High));
        var calls = new NotificationChannel(CallChannel, "Voice calls", NotificationImportance.High);
        // As the telephone rings
        calls.SetSound(RingtoneManager.GetDefaultUri(RingtoneType.Ringtone),
            new AudioAttributes.Builder().SetUsage(AudioUsageKind.NotificationRingtone)!.SetContentType(AudioContentType.Sonification)!.Build());
        calls.EnableVibration(true);
        Manager?.CreateNotificationChannel(calls);
        // Without a sound, as some groups announce something every hour. Of low importance Android would put them
        // under "Signed in" in one bundle, where a tap opens the app and not the notice.
        var notices = new NotificationChannel(NoticeChannel, "Notices of your groups", NotificationImportance.Default);
        notices.SetSound(null, null);
        Manager?.CreateNotificationChannel(notices);
        viewModel.GroupNoticeReceived += (_, entry) =>
        {
            if (viewModel.IsDoNotDisturb == false && viewModel.IsGroupQuiet(entry.GroupId) == false)
            {
                Tell(OpenApp(Application.Context, null, entry.Id), $"{entry.GroupName}: {entry.Title}", entry.Message, NoticeChannel, $"{MessageTag}-notice-{entry.GroupId}");
            }
        };
        viewModel.TeleportOfferReceived += (_, offer) =>
            TellRequest(viewModel, offer.SenderId, $"{offer.SenderName} {(offer.Kind == TeleportMessageKind.Request ? "wants to teleport to you" : "offers you a teleport")}", PlaceText.Readable(offer.Text));
        viewModel.FriendshipOfferReceived += (_, offer) => TellRequest(viewModel, offer.SenderId, $"{offer.SenderName} wants to be your friend", offer.Text);
        viewModel.GroupInvitationReceived += (_, invitation) => TellRequest(viewModel, invitation.GroupId, $"{invitation.SenderName} invites you to a group", invitation.Text);
        viewModel.ConferenceInvitationReceived += (_, invitation) => TellRequest(viewModel, invitation.SenderId, $"{invitation.SenderName} invites you to a conference", invitation.InitialText ?? string.Empty);
        viewModel.InventoryOfferReceived += (_, offer) =>
        {
            // Objects give things to everybody who comes near
            if (offer.Source == InventoryOfferSource.Resident)
            {
                TellRequest(viewModel, offer.SenderId, $"{offer.SenderName} offers you an item", offer.Text);
            }
        };
        viewModel.PropertyChanged += (_, change) =>
        {
            if (change.PropertyName == nameof(MainViewModel.HasIncomingVoiceCall))
            {
                TellCall(viewModel);
            }
        };
        viewModel.VoiceCallMissed += (_, call) =>
            Tell(OpenApp(Application.Context, call.CallerId), "Missed voice call", $"{viewModel.VoiceNameOf(call.CallerId, call.CallerName)} called you in Second Life.", MessageChannel, $"{MessageTag}-{call.CallerId}");
        viewModel.MessagePopupRequested += static (_, request) => TellMessage(request.Conversation, request.Message);
        viewModel.PropertyChanged += static (_, change) =>
        {
            // "Reply" is offered only while it can be done
            if (change.PropertyName == nameof(MainViewModel.IsConnected))
            {
                foreach (var id in s_told.Keys.ToArray())
                {
                    Show(id, isNew: false);
                }
            }
        };
        viewModel.DisconnectedNoticeRequested += static (_, reason) => Tell(OpenApp(Application.Context, null), "Signed out", reason, MessageChannel, $"{MessageTag}-signed-out");
    }

    public static void SetInFront(bool isInFront)
    {
        s_isInFront = isInFront;
        if (isInFront)
        {
            s_told.Clear();
        }

        if (isInFront && Manager is { } manager)
        {
            foreach (var shown in manager.GetActiveNotifications() ?? [])
            {
                if (shown.Tag?.StartsWith(MessageTag, StringComparison.Ordinal) == true)
                {
                    manager.Cancel(shown.Tag, shown.Id);
                }
            }
        }
    }

    /// <summary>Asks once in the life of the app, when there is something to be told about. Android keeps the answer.</summary>
    public static void AskPermission(Activity activity)
    {
        if (s_hasAsked)
        {
            return;
        }

        s_hasAsked = true;
        // Before Android 13 notifications need no permission
        if (OperatingSystem.IsAndroidVersionAtLeast(33) && activity.CheckSelfPermission(Manifest.Permission.PostNotifications) != Permission.Granted)
        {
            activity.RequestPermissions([Manifest.Permission.PostNotifications], PermissionRequest);
        }
    }

    public static PendingIntent? OpenApp(Context context, Guid? conversation, Guid? notice = null)
    {
        var intent = new Intent(context, typeof(MainActivity)).SetFlags(ActivityFlags.SingleTop | ActivityFlags.NewTask);
        if (conversation is { } id)
        {
            intent.PutExtra(ConversationExtra, id.ToString());
        }

        if (notice is { } entry)
        {
            intent.PutExtra(NoticeExtra, entry.ToString());
        }

        return PendingIntent.GetActivity(context, (conversation ?? notice)?.GetHashCode() ?? 0, intent, PendingIntentFlags.Immutable | PendingIntentFlags.UpdateCurrent);
    }

    /// <summary>One for each person or group. The card is already there when the app is opened.</summary>
    private static void TellRequest(MainViewModel viewModel, Guid about, string title, string text)
    {
        if (viewModel.IsDoNotDisturb == false)
        {
            Tell(OpenApp(Application.Context, null), title, text, RequestChannel, $"{MessageTag}-request-{about}");
        }
    }

    /// <summary>Rings until it is answered, declined or missed. With the app on the screen there is a card instead.</summary>
    private static void TellCall(MainViewModel viewModel)
    {
        if (viewModel.IncomingVoiceCall is not { } call)
        {
            Manager?.Cancel(CallTag, 0);
            return;
        }

        if (s_isInFront)
        {
            return;
        }

        if (call.P2P == false)
        {
            // Somebody began to talk in a group: nothing to ring about
            if (viewModel.IsGroupQuiet(call.SessionId) == false)
            {
                Post(OpenApp(Application.Context, null), "Voice call", viewModel.IncomingVoiceCallText, RequestChannel, CallTag);
            }

            return;
        }

        var context = Application.Context;
        var open = new Intent(context, typeof(MainActivity)).SetFlags(ActivityFlags.SingleTop | ActivityFlags.NewTask).PutExtra(AnswerExtra, true)!;
        // The microphone may be used only by an app that is on the screen, so answering brings it there
        var answer = PendingIntent.GetActivity(context, AnswerExtra.GetHashCode(), open, PendingIntentFlags.Immutable | PendingIntentFlags.UpdateCurrent);
        var decline = PendingIntent.GetBroadcast(context, 0, new Intent(context, typeof(NotificationAnswers)).SetAction(DeclineAction), PendingIntentFlags.Immutable);
        var notification = new Notification.Builder(context, CallChannel)
            .SetSmallIcon(StatusIcon)!
            .SetContentTitle(viewModel.VoiceNameOf(call.CallerId, call.CallerName))!
            .SetContentText("Voice call in Second Life")!
            .SetCategory(Notification.CategoryCall)!
            .SetContentIntent(OpenApp(context, null))!
            .SetOngoing(true)!
            .SetTimeoutAfter((long)MainViewModel.CallRings.TotalMilliseconds)!
            .AddAction(new Notification.Action.Builder(null, "Decline", decline).Build())!
            .AddAction(new Notification.Action.Builder(null, "Answer", answer).Build())!
            .Build()!;
        // The ringtone goes on until something is done
        notification.Flags |= NotificationFlags.Insistent;
        Manager?.Notify(CallTag, 0, notification);
        DiagnosticsHub.Record("phone-notification", "Told through Android.", new { tag = CallTag, channel = CallChannel });
    }

    /// <summary>"Reply", "Mark as read" or swiping away, in the notification of a chat, and "Decline" in that of a call.</summary>
    internal static void Answer(Intent? intent)
    {
        if (intent?.Action == DeclineAction)
        {
            _ = s_viewModel?.DeclineVoiceCallAsync();
            return;
        }

        if (Guid.TryParse(intent?.GetStringExtra(ConversationExtra), out var id) == false)
        {
            return;
        }

        var conversation = s_viewModel?.Conversations.FirstOrDefault(candidate => candidate.TargetId == id);
        if (intent?.Action == DismissedAction)
        {
            s_told.Remove(id);
            return;
        }

        if (intent?.Action == ReadAction)
        {
            conversation?.MarkRead();
            Forget(id);
            return;
        }

        var text = RemoteInput.GetResultsFromIntent(intent)?.GetCharSequence(ReplyKey)?.Trim() ?? string.Empty;
        if (text.Length == 0)
        {
            Forget(id);
        }
        else if (conversation is null || s_viewModel is not { IsConnected: true } viewModel)
        {
            NotSent(id, text);
        }
        else
        {
            _ = ReplyAsync(viewModel, conversation, text);
        }
    }

    /// <summary>
    /// For tests on a phone whose notifications are not ours to open: "notificationLines" tells what the one of a chat shows,
    /// "notificationReply" and "notificationRead" do what Android does when it is answered. The value is the id of the chat,
    /// and after a space the text.
    /// </summary>
    internal static object? Try(string name, string value)
    {
        var parts = value.Split(' ', 2);
        if (Guid.TryParse(parts[0], out var id) == false)
        {
            return null;
        }

        switch (name)
        {
            case "notificationLines":
                return s_told.TryGetValue(id, out var told) ? told.Lines.Select(static line => $"{line.Sender ?? "You"}: {line.Text}").ToArray() : [];
            case "notificationRead":
                Answer(Described(Application.Context, ReadAction, id));
                return true;
            case "notificationReply":
                var intent = Described(Application.Context, ReplyAction, id);
                var typed = new Android.OS.Bundle();
                typed.PutCharSequence(ReplyKey, parts.Length > 1 ? parts[1] : string.Empty);
                RemoteInput.AddResultsToIntent([new RemoteInput.Builder(ReplyKey).Build()], intent, typed);
                Answer(intent);
                return true;
            default:
                return null;
        }
    }

    private static async Task ReplyAsync(MainViewModel viewModel, ConversationViewModel conversation, string text)
    {
        var isSent = false;
        try
        {
            isSent = await viewModel.SendLineAsync(conversation, text);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            DiagnosticsHub.Record("phone-notification", "A reply could not be sent.", new { exception.Message });
        }

        DiagnosticsHub.Record("phone-notification", isSent ? "Replied from the notification." : "A reply was not sent.", new { conversation = conversation.TargetId });
        if (isSent == false)
        {
            NotSent(conversation.TargetId, text);
            return;
        }

        conversation.MarkRead();
        if (s_isInFront == false)
        {
            // Android waits for the notification to change, and shows the answer in it
            Remember(conversation, new Line(null, text, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()));
            Show(conversation.TargetId, isNew: false);
        }
    }

    /// <summary>The text is shown again: it may have been long, and it is nowhere else.</summary>
    private static void NotSent(Guid conversation, string text)
    {
        s_told.Remove(conversation);
        Post(OpenApp(Application.Context, conversation), "Your reply was not sent", text, MessageChannel, $"{MessageTag}-{conversation}");
    }

    private static void Forget(Guid conversation)
    {
        s_told.Remove(conversation);
        Manager?.Cancel($"{MessageTag}-{conversation}", 0);
    }

    private static void Remember(ConversationViewModel conversation, Line line)
    {
        if (s_told.TryGetValue(conversation.TargetId, out var told) == false)
        {
            s_told[conversation.TargetId] = told = new Told();
        }

        told.Title = conversation.ShownTitle;
        told.IsGroup = conversation.Kind != ConversationKind.Direct;
        told.Lines.Add(line);
        if (told.Lines.Count > MostLines)
        {
            told.Lines.RemoveAt(0);
        }
    }

    /// <summary>One for each chat, with what was said in it since the app was last looked at.</summary>
    private static void TellMessage(ConversationViewModel conversation, ChatMessage message)
    {
        if (s_isInFront)
        {
            return;
        }

        var sender = message.SenderLabel.Length > 0 ? message.SenderLabel : conversation.ShownTitle;
        var text = MessageParts.Text(message.MessageText, message.Links, s_viewModel?.ChatLinkNames);
        Remember(conversation, new Line(sender, text, message.Timestamp.ToUnixTimeMilliseconds()));
        Show(conversation.TargetId, isNew: true);
    }

    /// <summary>
    /// As Android wants a chat told: its last lines with who said them, an answer typed right there, and "Mark as read".
    /// Signed out it is the lines alone, as an answer could not be sent.
    /// </summary>
    private static void Show(Guid id, bool isNew)
    {
        var context = Application.Context;
        if (s_told.TryGetValue(id, out var told) == false || told.Lines.Count == 0)
        {
            return;
        }

        var lines = told.Lines;
        var style = new Notification.MessagingStyle(new Person.Builder().SetName("You")!.Build());
        if (told.IsGroup)
        {
            style.SetConversationTitle(told.Title);
            style.SetGroupConversation(true);
        }

        foreach (var line in lines)
        {
            style.AddMessage(new Notification.MessagingStyle.Message(line.Text, line.Time, line.Sender is null ? null : new Person.Builder().SetName(line.Sender)!.Build()));
        }

        var typed = new RemoteInput.Builder(ReplyKey).SetLabel($"Reply to {told.Title}")!.Build();
        var reply = new Notification.Action.Builder(null, "Reply", Answering(context, ReplyAction, id, takesText: true))
            .AddRemoteInput(typed)!
            .SetSemanticAction(SemanticAction.Reply)!
            .SetAllowGeneratedReplies(true)!
            .Build();
        var read = new Notification.Action.Builder(null, "Mark as read", Answering(context, ReadAction, id, takesText: false))
            .SetSemanticAction(SemanticAction.MarkAsRead)!
            .Build();
        var tag = $"{MessageTag}-{id}";
        var canAnswer = s_viewModel?.IsConnected == true;
        var notification = new Notification.Builder(context, MessageChannel)
            .SetSmallIcon(StatusIcon)!
            .SetContentTitle(told.Title)!
            .SetContentText(lines[^1].Text)!
            .SetStyle(style)!
            .SetCategory(Notification.CategoryMessage)!
            .SetWhen(lines[^1].Time)!
            .SetShowWhen(true)!
            .SetContentIntent(OpenApp(context, id))!
            .SetDeleteIntent(Answering(context, DismissedAction, id, takesText: false))!
            .SetAutoCancel(true)!
            // The answer the user gave here is no news to them
            .SetOnlyAlertOnce(isNew == false)!;
        if (canAnswer)
        {
            notification.AddAction(reply)!.AddAction(read);
        }

        Manager?.Notify(tag, 0, notification.Build());
        DiagnosticsHub.Record("phone-notification", "Told through Android.", new { tag, channel = MessageChannel, lines = lines.Count, isNew, canAnswer });
    }

    private static PendingIntent? Answering(Context context, string action, Guid conversation, bool takesText)
    {
        // Android writes the typed text into the intent
        var change = takesText && OperatingSystem.IsAndroidVersionAtLeast(31) ? PendingIntentFlags.Mutable : takesText ? 0 : PendingIntentFlags.Immutable;
        return PendingIntent.GetBroadcast(context, conversation.GetHashCode(), Described(context, action, conversation), PendingIntentFlags.UpdateCurrent | change);
    }

    private static Intent Described(Context context, string action, Guid conversation) =>
        new Intent(context, typeof(NotificationAnswers)).SetAction(action)!.PutExtra(ConversationExtra, conversation.ToString())!;

    private static void Tell(PendingIntent? tapped, string title, string text, string channel, string tag)
    {
        if (s_isInFront == false)
        {
            Post(tapped, title, text, channel, tag);
        }
    }

    private static void Post(PendingIntent? tapped, string title, string text, string channel, string tag)
    {
        var context = Application.Context;
        Manager?.Notify(tag, 0, new Notification.Builder(context, channel)
            .SetSmallIcon(StatusIcon)!
            .SetContentTitle(title)!
            .SetContentText(text)!
            .SetStyle(new Notification.BigTextStyle().BigText(text))!
            .SetContentIntent(tapped)!
            .SetAutoCancel(true)!
            .Build());
        DiagnosticsHub.Record("phone-notification", "Told through Android.", new { tag, channel });
    }
}

/// <summary>Receives what is tapped or typed in the notification of a chat; the app need not be on the screen for it.</summary>
[BroadcastReceiver(Name = "org.libfopslop.viewer.NotificationAnswers", Exported = false)]
public sealed class NotificationAnswers : BroadcastReceiver
{
    public override void OnReceive(Context? context, Intent? intent) => PhoneNotifications.Answer(intent);
}
