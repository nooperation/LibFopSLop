using Android;
using Android.App;
using Android.Content;
using Android.Content.PM;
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
    private const string MessageChannel = "messages";
    private const string RequestChannel = "requests";
    private const string NoticeChannel = "group-notices";
    private const string MessageTag = "message";
    private const int PermissionRequest = 1;

    private static bool s_isInFront = true;
    private static bool s_hasAsked;

    public static NotificationManager? Manager => Application.Context.GetSystemService(Context.NotificationService) as NotificationManager;

    public static void Follow(MainViewModel viewModel)
    {
        Manager?.CreateNotificationChannel(new NotificationChannel(SessionChannel, "Signed in", NotificationImportance.Low));
        Manager?.CreateNotificationChannel(new NotificationChannel(MessageChannel, "Messages", NotificationImportance.High));
        Manager?.CreateNotificationChannel(new NotificationChannel(RequestChannel, "Requests and offers", NotificationImportance.High));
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
        viewModel.MessagePopupRequested += static (_, request) =>
            Tell(request.Conversation.TargetId, request.Conversation.ShownTitle, request.Conversation.Kind == ConversationKind.Direct
                ? request.Message.MessageText
                : $"{request.Message.SenderLabel}: {request.Message.MessageText}");
        viewModel.DisconnectedNoticeRequested += static (_, reason) => Tell(Guid.Empty, "Signed out", reason);
    }

    public static void SetInFront(bool isInFront)
    {
        s_isInFront = isInFront;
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

    /// <summary>One for each chat, with its last line.</summary>
    private static void Tell(Guid conversation, string title, string text) => Tell(OpenApp(Application.Context, conversation), title, text, MessageChannel, $"{MessageTag}-{conversation}");

    private static void Tell(PendingIntent? tapped, string title, string text, string channel, string tag)
    {
        if (s_isInFront)
        {
            return;
        }

        var context = Application.Context;
        Manager?.Notify(tag, 0, new Notification.Builder(context, channel)
            .SetSmallIcon(Android.Resource.Drawable.StatNotifyChat)!
            .SetContentTitle(title)!
            .SetContentText(text)!
            .SetStyle(new Notification.BigTextStyle().BigText(text))!
            .SetContentIntent(tapped)!
            .SetAutoCancel(true)!
            .Build());
        DiagnosticsHub.Record("phone-notification", "Told through Android.", new { tag, channel });
    }
}
