using System.Text;
using Avalonia.Controls;
using Avalonia.Threading;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Phone;

/// <summary>Puts to the user, as cards, what the grid, other residents and scripts ask. The desktop has a window for each.</summary>
internal sealed class PhoneQuestions(MainViewModel viewModel, PhoneVoice voice, CardStack cards, ItemPages items, Action<Guid, string> openProfile, Action showSelectedChat)
{
    private const int LongestAnswer = 250;
    private static readonly TimeSpan s_pageSpacing = TimeSpan.FromSeconds(10);
    private static readonly Uri s_terms = new("https://secondlife.com/app/tos/");

    // Gives up on each question whose asker waits for the answer
    private readonly List<Action> _open = [];
    private long? _lastPage;

    public void Attach()
    {
        viewModel.ConfirmAsync = ConfirmAsync;
        viewModel.ChooseAsync = ChooseAsync;
        viewModel.AskSignInQuestionAsync = AskAtSignInAsync;
        viewModel.TeleportOfferReceived += OnTeleportOffer;
        viewModel.FriendshipOfferReceived += OnFriendshipOffer;
        viewModel.GroupInvitationReceived += OnGroupInvitation;
        viewModel.InventoryOfferReceived += OnInventoryOffer;
        viewModel.AcceptedItemOpenRequested += OnAcceptedItem;
        viewModel.CallingCardOfferReceived += OnCallingCard;
        viewModel.ConferenceInvitationReceived += OnConference;
        viewModel.ScriptDialogReceived += OnScriptDialog;
        viewModel.ScriptDialogClosed += OnScriptClosed;
        viewModel.ScriptPermissionReceived += OnScriptPermission;
        viewModel.ScriptPermissionClosed += OnScriptClosed;
        viewModel.SimulatorAlertReceived += OnAlert;
        viewModel.DisconnectedNoticeRequested += OnDisconnected;
        viewModel.LoadUrlReceived += OnLoadUrl;
        viewModel.UrlFloaterReceived += OnUrlFloater;
        viewModel.PropertyChanged += OnViewModelChanged;
        AskAboutCall();
        // What was asked while there was no screen
        foreach (var dialog in viewModel.PendingScriptDialogs.ToArray())
        {
            OnScriptDialog(null, dialog);
        }

        foreach (var question in viewModel.PendingScriptPermissions.ToArray())
        {
            OnScriptPermission(null, question);
        }

        foreach (var offer in viewModel.PendingTeleportOffers)
        {
            OnTeleportOffer(null, offer);
        }

        foreach (var offer in viewModel.PendingFriendshipOffers)
        {
            OnFriendshipOffer(null, offer);
        }

        foreach (var offer in viewModel.PendingInventoryOffers)
        {
            OnInventoryOffer(null, offer);
        }
    }

    /// <summary>
    /// Offers that waited on the screen before this one. The view model remembers only some kinds; one it does remember is
    /// the same card twice, of which the stack keeps one.
    /// </summary>
    public void AskAgain(IEnumerable<object> offers)
    {
        foreach (var offer in offers)
        {
            switch (offer)
            {
                case TeleportMessageEvent teleport:
                    OnTeleportOffer(null, teleport);
                    break;
                case FriendshipOfferEvent friendship:
                    OnFriendshipOffer(null, friendship);
                    break;
                case GroupInvitationEvent invitation:
                    OnGroupInvitation(null, invitation);
                    break;
                case InventoryOfferEvent item:
                    OnInventoryOffer(null, item);
                    break;
                case CallingCardOfferedEvent callingCard:
                    OnCallingCard(null, callingCard);
                    break;
                case ConferenceInvitationEvent conference:
                    OnConference(null, conference);
                    break;
            }
        }
    }

    /// <summary>The screen goes; the view model stays and will have another.</summary>
    public void Detach()
    {
        // The next screen may be there already, with its own
        if (viewModel.ConfirmAsync == ConfirmAsync)
        {
            viewModel.ConfirmAsync = null;
        }

        if (viewModel.ChooseAsync == ChooseAsync)
        {
            viewModel.ChooseAsync = null;
        }

        if (viewModel.AskSignInQuestionAsync == AskAtSignInAsync)
        {
            viewModel.AskSignInQuestionAsync = null;
        }

        viewModel.TeleportOfferReceived -= OnTeleportOffer;
        viewModel.FriendshipOfferReceived -= OnFriendshipOffer;
        viewModel.GroupInvitationReceived -= OnGroupInvitation;
        viewModel.InventoryOfferReceived -= OnInventoryOffer;
        viewModel.AcceptedItemOpenRequested -= OnAcceptedItem;
        viewModel.CallingCardOfferReceived -= OnCallingCard;
        viewModel.ConferenceInvitationReceived -= OnConference;
        viewModel.ScriptDialogReceived -= OnScriptDialog;
        viewModel.ScriptDialogClosed -= OnScriptClosed;
        viewModel.ScriptPermissionReceived -= OnScriptPermission;
        viewModel.ScriptPermissionClosed -= OnScriptClosed;
        viewModel.SimulatorAlertReceived -= OnAlert;
        viewModel.DisconnectedNoticeRequested -= OnDisconnected;
        viewModel.LoadUrlReceived -= OnLoadUrl;
        viewModel.UrlFloaterReceived -= OnUrlFloater;
        viewModel.PropertyChanged -= OnViewModelChanged;
        // Nobody can answer them any more, and signing in would wait for ever
        foreach (var giveUp in _open.ToArray())
        {
            Post(giveUp);
        }
    }

    /// <summary>The answer, or <paramref name="none"/> when the screen goes before there is one.</summary>
    private async Task<T> AnswerOf<T>(TaskCompletionSource<T> answer, T none)
    {
        Action giveUp = () => answer.TrySetResult(none);
        _open.Add(giveUp);
        try
        {
            return await answer.Task.ConfigureAwait(true);
        }
        finally
        {
            _open.Remove(giveUp);
        }
    }

    private static void Post(Action show) => Dispatcher.UIThread.Post(show);

    private void Show(PhoneCard card) => Post(() => cards.Show(card));

    private Task<bool> ConfirmAsync(string title, string message)
    {
        var answer = new TaskCompletionSource<bool>();
        var verb = QuestionVerb.Of(title);
        cards.Show(new PhoneCard(new object(), title, message,
        [
            new CardChoice(verb ?? "Yes", () => answer.TrySetResult(true), isMain: true),
            new CardChoice(verb is null ? "No" : "Cancel", () => answer.TrySetResult(false)),
        ], () => answer.TrySetResult(false)) { GoesFirst = true });
        return AnswerOf(answer, false);
    }

    private Task<int> ChooseAsync(string title, string message, string yes, string alternative)
    {
        var answer = new TaskCompletionSource<int>();
        cards.Show(new PhoneCard(new object(), title, message,
        [
            new CardChoice(yes, () => answer.TrySetResult(0), isMain: true),
            new CardChoice(alternative, () => answer.TrySetResult(1)),
            new CardChoice("Cancel", () => answer.TrySetResult(-1)),
        ], () => answer.TrySetResult(-1)));
        return AnswerOf(answer, -1);
    }

    private Task<SignInAnswer?> AskAtSignInAsync(SignInQuestion question)
    {
        var answer = new TaskCompletionSource<SignInAnswer?>();
        var token = PhoneStyle.Box("Code");
        token.IsVisible = question.Kind == GridErrorCode.MfaRequired;
        global::Avalonia.Input.TextInput.TextInputOptions.SetContentType(token, global::Avalonia.Input.TextInput.TextInputContentType.Digits);
        var remember = PhoneStyle.Check("Remember this phone");
        remember.IsVisible = token.IsVisible && MainViewModel.CanRememberComputer && viewModel.Settings.RememberAccount;
        var extra = new StackPanel { Spacing = 8 };
        extra.Children.Add(token);
        extra.Children.Add(remember);
        var choices = new List<CardChoice>();
        if (question.Kind == GridErrorCode.TermsRequired)
        {
            choices.Add(new CardChoice("Read the terms", () =>
            {
                _ = TopLevel.GetTopLevel(cards)?.Launcher.LaunchUriAsync(s_terms);
                return false;
            }));
        }

        choices.Add(new CardChoice(question.Kind == GridErrorCode.TermsRequired ? "I agree to the terms" : "Continue", () =>
        {
            var code = string.Concat((token.Text ?? string.Empty).Where(static character => char.IsWhiteSpace(character) == false));
            return (token.IsVisible == false || code.Length > 0) && answer.TrySetResult(new SignInAnswer(code, remember.IsVisible && remember.IsChecked == true));
        }, IsMain: true));
        choices.Add(new CardChoice("Cancel", () => answer.TrySetResult(null)));
        var title = question.Kind switch
        {
            GridErrorCode.MfaRequired => "Enter the code from your authenticator app",
            GridErrorCode.TermsRequired => "Second Life has new terms",
            _ => "A message from Second Life",
        };
        cards.Show(new PhoneCard(new object(), title, question.Message, choices, () => answer.TrySetResult(null), extra) { TypeInto = token.IsVisible ? token : null });
        return AnswerOf(answer, null);
    }

    private void Offer(object key, string title, string text, string accept, Func<Task> accepted, Func<Task> declined, Guid sender = default, string senderName = "")
    {
        var choices = new List<CardChoice>();
        choices.Add(new CardChoice(accept, () => _ = accepted(), isMain: true));
        choices.Add(new CardChoice("Decline", () => _ = declined()));
        choices.Add(new CardChoice("Not now", () =>
        {
            // The same as the Back button
            cards.Dismiss();
            return false;
        }));
        if (sender != Guid.Empty)
        {
            choices.Add(new CardChoice("See their profile first", () =>
            {
                cards.Dismiss();
                openProfile(sender, senderName);
                return false;
            }));
            choices.Add(new CardChoice($"Block {senderName}", () => _ = BlockAsync()) { IsGrave = true });
        }

        Show(new PhoneCard(key, title, text, choices) { CanWait = true });

        async Task BlockAsync()
        {
            await declined().ConfigureAwait(true);
            await viewModel.BlockResidentAsync(sender, senderName).ConfigureAwait(true);
        }
    }

    private void OnTeleportOffer(object? sender, TeleportMessageEvent offer)
    {
        if (offer.Kind == TeleportMessageKind.Request)
        {
            Offer(offer, $"{offer.SenderName} wants to teleport to you", offer.Text, "Invite them",
                () => viewModel.OfferTeleportToAsync(offer.SenderId, offer.SenderName, "Here is the teleport you requested."),
                () =>
                {
                    viewModel.AddSystemNotice($"Teleport request from {offer.SenderName} declined.");
                    return Task.CompletedTask;
                },
                offer.SenderId, offer.SenderName);
            return;
        }

        var place = PlaceText.Readable(offer.Text);
        var text = offer.RequiresMaturityIncrease ? $"{place}\n\nThis destination requires raising your maturity preference." : place;
        Offer(offer, $"{offer.SenderName} offers you a teleport", text, "Teleport now",
            () => viewModel.AcceptTeleportOfferAsync(offer), () => viewModel.DeclineTeleportOfferAsync(offer), offer.SenderId, offer.SenderName);
    }

    private void OnFriendshipOffer(object? sender, FriendshipOfferEvent offer) =>
        Offer(offer, $"{offer.SenderName} wants to be your friend", offer.Text, "Accept",
            () => viewModel.RespondToFriendshipOfferAsync(offer, accept: true), () => viewModel.RespondToFriendshipOfferAsync(offer, accept: false), offer.SenderId, offer.SenderName);

    private void OnGroupInvitation(object? sender, GroupInvitationEvent invitation) =>
        Offer(invitation, $"{invitation.SenderName} invites you to a group",
            invitation.Fee > 0 ? $"{invitation.Text}\n\nJoining costs L${invitation.Fee:N0}." : $"{invitation.Text}\n\nJoining is free.",
            invitation.Fee > 0 ? $"Join for L${invitation.Fee:N0}" : "Join the group",
            () => JoinAsync(invitation), () => viewModel.RespondToGroupInvitationAsync(invitation, accept: false));

    private async Task JoinAsync(GroupInvitationEvent invitation)
    {
        // Not paid after all: the invitation can still be declined, or wait
        if (await viewModel.RespondToGroupInvitationAsync(invitation, accept: true).ConfigureAwait(true) == false && viewModel.IsConnected)
        {
            OnGroupInvitation(this, invitation);
        }
    }

    private void OnInventoryOffer(object? sender, InventoryOfferEvent offer) =>
        Offer(offer, $"{offer.SenderName} offers you an item", $"{offer.Text}\n{viewModel.DescribeOffered(offer)}", OwnThings.CanOpen(offer.AssetType) ? "Accept and open" : "Accept",
            () => viewModel.RespondToInventoryOfferAsync(offer, accept: true, open: OwnThings.CanOpen(offer.AssetType)), () => viewModel.RespondToInventoryOfferAsync(offer, accept: false),
            offer.Source == InventoryOfferSource.Resident ? offer.SenderId : Guid.Empty, offer.SenderName);

    private void OnAcceptedItem(object? sender, InventoryItemOpenRequest request) => Post(() => _ = items.OpenAsync(request));

    private void OnCallingCard(object? sender, CallingCardOfferedEvent offer) =>
        Offer(offer, $"{(string.IsNullOrWhiteSpace(offer.SourceName) ? "A resident" : offer.SourceName)} offers you a calling card", string.Empty, "Accept",
            () => viewModel.RespondToCallingCardAsync(offer, accept: true), () => viewModel.RespondToCallingCardAsync(offer, accept: false));

    private void OnConference(object? sender, ConferenceInvitationEvent invitation)
    {
        Offer(invitation, $"{invitation.SenderName} invites you to a conference", invitation.InitialText ?? string.Empty, "Join",
            JoinAsync, () => viewModel.DeclineConferenceInvitationAsync(invitation));

        async Task JoinAsync()
        {
            await viewModel.AcceptConferenceInvitationAsync(invitation).ConfigureAwait(true);
            showSelectedChat();
        }
    }

    private void OnScriptDialog(object? sender, ScriptDialogRequest request)
    {
        var owner = string.Join(' ', new[] { request.OwnerFirstName, request.OwnerLastName }.Where(static part => string.IsNullOrWhiteSpace(part) == false));
        TextBox? answer = null;
        var choices = new List<CardChoice>();
        var buttons = new List<CardChoice>();
        if (request.IsTextBox)
        {
            answer = PhoneStyle.Box("Answer");
            answer.TextWrapping = global::Avalonia.Media.TextWrapping.Wrap;
            choices.Add(new CardChoice("Send", () =>
            {
                var text = answer.Text ?? string.Empty;
                if (Encoding.UTF8.GetByteCount(text) > LongestAnswer)
                {
                    answer.PlaceholderText = $"No longer than {LongestAnswer} bytes";
                    answer.UseFloatingPlaceholder = true;
                    return false;
                }

                _ = viewModel.SubmitScriptDialogTextAsync(request, text);
                return true;
            }, IsMain: true));
        }

        for (var index = 0; index < request.Buttons.Count; index++)
        {
            var button = index;
            if (request.Buttons[index] != SimMessages.ScriptTextBoxMarker)
            {
                buttons.Add(new CardChoice(request.Buttons[index], () => _ = viewModel.ReplyScriptDialogAsync(request, button)));
            }
        }

        // Apart from the script's buttons, which may be called anything, these words too
        choices.Add(new CardChoice("Ignore", () => _ = viewModel.DismissScriptDialogAsync(request)) { Icon = PhoneIcons.Close, IsApart = true });
        choices.Add(new CardChoice("Block this object", () => _ = viewModel.MuteScriptDialogAsync(request)) { Icon = PhoneIcons.Block, IsGrave = true, IsApart = true });
        Show(new PhoneCard(request.Id, $"{(owner.Length > 0 ? owner : "An object")}'s \"{request.ObjectName}\"", request.Message, choices, () => _ = viewModel.DismissScriptDialogAsync(request), answer) { Buttons = buttons });
    }

    private void OnScriptPermission(object? sender, ScriptPermissionRequest request)
    {
        var wanted = request.Requested & ScriptsClient.SupportedPermissions;
        var asked = ScriptPermissionText.Enumerate(wanted).ToArray();
        // One thing is allowed or not; what costs money is always ticked by the user
        var isSimple = asked is [{ Permission: not ScriptPermissions.DebitMoney }];
        var checks = new StackPanel { Spacing = 4 };
        var boxes = new List<(ScriptPermissions Permission, CheckBox Box)>();
        foreach (var (permission, label, description) in isSimple ? [] : asked)
        {
            var box = PhoneStyle.Check($"{label}. {description}");
            box.IsChecked = permission != ScriptPermissions.DebitMoney;
            boxes.Add((permission, box));
            checks.Children.Add(box);
        }

        var nothing = PhoneStyle.Text("Tick what it may do, or choose Deny.", PhoneStyle.Trouble);
        nothing.IsVisible = false;
        checks.Children.Add(nothing);
        var text = $"It belongs to {request.OwnerName}.";
        if (ScriptPermissionText.BearsOwnName(request.ObjectName, request.OwnerName, viewModel.SelfName, viewModel.SelfUsername))
        {
            text = $"It is called like you, but it belongs to {request.OwnerName}. Be careful.";
        }

        text += isSimple ? $"\n\n{asked[0].Description}" : asked.Length == 0 ? "\n\nIt asks only for things this viewer cannot do." : string.Empty;
        var choices = new List<CardChoice>();
        if (asked.Length > 0)
        {
            choices.Add(new CardChoice("Allow", () =>
            {
                var granted = isSimple ? wanted : boxes.Where(static entry => entry.Box.IsChecked == true).Aggregate(ScriptPermissions.None, static (all, entry) => all | entry.Permission);
                if (granted == ScriptPermissions.None)
                {
                    nothing.IsVisible = true;
                    return false;
                }

                _ = viewModel.AnswerScriptPermissionsAsync(request, granted);
                return true;
            }));
        }

        choices.Add(new CardChoice("Deny", Deny, isMain: true));
        choices.Add(new CardChoice("Deny and block this object", () => _ = viewModel.MuteScriptPermissionAsync(request)) { IsGrave = true });
        Show(new PhoneCard(request.Id, isSimple ? $"\"{request.ObjectName}\" wants to: {asked[0].Label.ToLowerInvariant()}" : $"\"{request.ObjectName}\" asks for permissions", text, choices, Deny, checks));

        void Deny() => _ = viewModel.AnswerScriptPermissionsAsync(request, ScriptPermissions.None);
    }

    private void OnViewModelChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.HasIncomingVoiceCall))
        {
            Post(AskAboutCall);
        }
    }

    /// <summary>There is one at a time. Left with Back it goes on until it counts as missed.</summary>
    private void AskAboutCall()
    {
        if (viewModel.IncomingVoiceCall is not { } call)
        {
            cards.Remove(nameof(AskAboutCall));
            return;
        }

        if (call.P2P == false && viewModel.IsGroupQuiet(call.SessionId))
        {
            return;
        }

        var hint = voice.IsInCall ? "The call you are in ends when you answer." : string.Empty;
        cards.Show(new PhoneCard(nameof(AskAboutCall), viewModel.IncomingVoiceCallText, hint,
        [
            new CardChoice(call.P2P ? "Answer" : "Join", () => _ = voice.AnswerAsync(), isMain: true),
            new CardChoice(call.P2P ? "Decline" : "Not now", () => _ = viewModel.DeclineVoiceCallAsync()),
        ]));
    }

    private void OnScriptClosed(object? sender, Guid requestId) => Post(() => cards.Remove(requestId));

    private void OnAlert(object? sender, SimulatorAlertEvent alert) =>
        Show(new PhoneCard(alert, "The region says", alert.Message, [new CardChoice("OK", static () => { }, isMain: true)]));

    private void OnDisconnected(object? sender, string reason)
    {
        var choices = new List<CardChoice>();
        if (viewModel.CanReconnect)
        {
            choices.Add(new CardChoice("Sign in again", () =>
            {
                viewModel.KeepChatOpen();
                _ = viewModel.ReconnectAsync();
            }, isMain: true));
        }

        choices.Add(new CardChoice("Close", viewModel.SignInAgain));
        Show(new PhoneCard(nameof(OnDisconnected), "Signed out", reason, choices, viewModel.SignInAgain));
    }

    private void OnLoadUrl(object? sender, LoadUrlRequestedEvent request) =>
        AskForPage(request.Url, $"The object \"{request.ObjectName}\" wants to open a web page", request.Message);

    private void OnUrlFloater(object? sender, UrlFloaterRequestedEvent request) =>
        AskForPage(request.Url, "The region wants to open a web page", string.Empty);

    /// <summary>Whether a parcel's music may be played: its owner supplies the address and learns who listens.</summary>
    public Task<bool> AskForMusicAsync(UrlPermissionRequest request)
    {
        var answer = new TaskCompletionSource<bool>();
        void Settle(UrlPermissionChoice? choice) =>
            answer.TrySetResult(UrlPermissionAnswer.Settle(viewModel, request, choice is { } given ? UrlPermissionAnswer.Of(request, given) : null));

        var text = string.Join("\n\n", new[] { request.Reason, LinkSafety.TrueAddress(request.Address), string.Join('\n', LinkSafety.Describe(request.Safety)), request.Note }
            .Where(static part => part.Length > 0));
        cards.Show(new PhoneCard(new object(), request.Heading, text,
        [
            new CardChoice("Play", () => Settle(UrlPermissionChoice.Allow), isMain: true),
            new CardChoice($"Always play from {UrlRules.AllowDomain(request.Address)}", () => Settle(UrlPermissionChoice.AllowDomain)),
            new CardChoice("Do not play", () => Settle(UrlPermissionChoice.Block)),
            new CardChoice($"Never play from {UrlRules.BlockDomain(request.Address)}", () => Settle(UrlPermissionChoice.BlockDomain)) { IsGrave = true },
        ], () => Settle(null)));
        return AnswerOf(answer, false);
    }

    private void AskForPage(string url, string title, string message)
    {
        if (LinkSafety.ParseWebAddress(url) is not { } address || viewModel.EvaluateUrl(address, UrlUse.RequestedPage) == UrlVerdict.Block)
        {
            return;
        }

        // An object that asks again and again gets one card now and then
        if (_lastPage is { } last && Environment.TickCount64 - last < s_pageSpacing.TotalMilliseconds)
        {
            DiagnosticsHub.Record("url-rule", "Requested page ignored: too soon after another.");
            return;
        }

        _lastPage = Environment.TickCount64;
        var warnings = string.Join('\n', LinkSafety.Describe(LinkSafety.Check(address.AbsoluteUri)));
        var text = string.Join("\n\n", new[] { message, LinkSafety.TrueAddress(address), warnings }.Where(static part => part.Length > 0));
        Show(new PhoneCard(nameof(AskForPage), title, text,
        [
            new CardChoice("Open in the browser", () => _ = TopLevel.GetTopLevel(cards)?.Launcher.LaunchUriAsync(address)),
            new CardChoice("Do not open", static () => { }, isMain: true),
        ]));
    }
}
