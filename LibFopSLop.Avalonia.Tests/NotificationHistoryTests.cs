using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Tests;

public sealed class NotificationHistoryTests
{
    private static readonly Guid s_self = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001");
    private static readonly Guid s_other = Guid.Parse("bbbbbbbb-0000-0000-0000-000000000002");

    [Theory]
    [InlineData(5001, "Payment", true, "You paid Bob L$10.")]
    [InlineData(5001, "thanks", true, "You paid Bob L$10: thanks")]
    [InlineData(5000, "Chair", true, "You paid Bob L$10 for Chair.")]
    [InlineData(5008, "", true, "You paid Bob L$10.")]
    [InlineData(5001, "thanks", false, "You failed to pay Bob L$10: thanks")]
    [InlineData(5002, "", false, "You failed to pay Bob L$10 for a parcel of land.")]
    public void OutgoingPaymentsUseTheOfficialWording(int type, string description, bool success, string expected)
    {
        var transaction = new MoneyTransaction(type, s_self, false, s_other, false, 10, description);

        var payment = NotificationHistoryViewModel.DescribePayment(transaction, success, s_self, "Bob", sourceMuted: false);

        Assert.NotNull(payment);
        Assert.Equal(expected, payment.Value.Message);
        Assert.Equal(success ? "PaymentSent" : "PaymentFailure", payment.Value.NotificationName);
        Assert.Equal(s_other, payment.Value.PartyId);
    }

    [Fact]
    public void GivingAnItemIsNotAPayment()
    {
        var gift = new MoneyTransaction(5009, s_self, false, s_other, false, 0, string.Empty);
        var free = new MoneyTransaction(5000, s_self, false, s_other, false, 0, "Chair");

        Assert.Null(NotificationHistoryViewModel.DescribePayment(gift, true, s_self, "Bob", false));
        Assert.Null(NotificationHistoryViewModel.DescribePayment(gift, true, s_other, "Bob", false));
        Assert.Equal("You paid Bob L$0 for Chair.", NotificationHistoryViewModel.DescribePayment(free, true, s_self, "Bob", false)!.Value.Message);
    }

    [Fact]
    public void SystemChargesHaveNoName()
    {
        var upload = new MoneyTransaction(1101, s_self, false, Guid.Empty, false, 10, string.Empty);
        var plain = new MoneyTransaction(9999, s_self, false, Guid.Empty, false, 3, string.Empty);

        Assert.Equal("You paid L$10 to upload.", NotificationHistoryViewModel.DescribePayment(upload, true, s_self, "x", false)!.Value.Message);
        Assert.Equal("You paid L$3.", NotificationHistoryViewModel.DescribePayment(plain, true, s_self, "x", false)!.Value.Message);
    }

    [Theory]
    [InlineData(5001, "hello", false, "Bob paid you L$25: hello")]
    [InlineData(5000, "Chair", false, "Bob paid you L$25 for Chair.")]
    [InlineData(5001, "hello", true, "Bob paid you L$25.")]
    [InlineData(5001, "Payment", false, "Bob paid you L$25.")]
    public void IncomingPaymentsHideTheReasonFromMutedPayers(int type, string description, bool muted, string expected)
    {
        var transaction = new MoneyTransaction(type, s_other, false, s_self, false, 25, description);

        var payment = NotificationHistoryViewModel.DescribePayment(transaction, true, s_self, "Bob", muted);

        Assert.Equal(("PaymentReceived", expected, s_other), (payment!.Value.NotificationName, payment.Value.Message, payment.Value.PartyId));
    }

    [Fact]
    public void PureBalanceUpdatesAreNotNotifications()
    {
        var transaction = new MoneyTransaction(0, Guid.Empty, false, Guid.Empty, false, 0, string.Empty);

        Assert.Null(NotificationHistoryViewModel.DescribePayment(transaction, true, s_self, "x", false));
    }

    [Fact]
    public void ListsAreNewestFirstCappedAndCounted()
    {
        var history = new NotificationHistoryViewModel(null!);
        for (var index = 0; index < NotificationHistoryViewModel.MaximumPerTab + 5; index++)
        {
            history.Add(new NotificationHistoryEntry(NotificationHistoryTab.System, "SystemMessage", $"n{index}", "m", string.Empty, DateTimeOffset.UtcNow));
        }

        Assert.Equal(NotificationHistoryViewModel.MaximumPerTab, history.System.Count);
        Assert.Equal($"n{NotificationHistoryViewModel.MaximumPerTab + 4}", history.System[0].Title);
        Assert.Equal($"System ({NotificationHistoryViewModel.MaximumPerTab})", history.SystemTitle);
        Assert.Equal("Transactions (0)", history.TransactionsTitle);
    }

    [Fact]
    public void DeleteAndCollapseActOnTheCurrentTabOnly()
    {
        var history = new NotificationHistoryViewModel(null!);
        var system = new NotificationHistoryEntry(NotificationHistoryTab.System, "SystemMessage", "s", "m", string.Empty, DateTimeOffset.UtcNow) { IsExpanded = true };
        var notice = new NotificationHistoryEntry(NotificationHistoryTab.GroupNotices, "GroupNotice", "g", "m", string.Empty, DateTimeOffset.UtcNow) { IsExpanded = true };
        history.Add(system);
        history.Add(notice);

        history.SelectedTabIndex = (int)NotificationHistoryTab.GroupNotices;
        history.CollapseAllOnCurrentTab();
        Assert.True(system.IsExpanded);
        Assert.False(notice.IsExpanded);

        history.DeleteAllOnCurrentTab();
        Assert.Empty(history.GroupNotices);
        Assert.Single(history.System);
    }

    [Fact]
    public void AnsweredInvitationsLeaveTheList()
    {
        var history = new NotificationHistoryViewModel(null!);
        var invitation = new GroupInvitationEvent(Guid.NewGuid(), Guid.NewGuid(), Guid.Empty, "Bob", "Join us", 0);
        var paid = new GroupInvitationEvent(Guid.NewGuid(), Guid.NewGuid(), Guid.Empty, "Bob", "Join us", 50);
        history.Add(new NotificationHistoryEntry(NotificationHistoryTab.GroupInvitations, "JoinGroup", "G", "m", "Bob", DateTimeOffset.UtcNow) { Invitation = invitation });
        history.Add(new NotificationHistoryEntry(NotificationHistoryTab.GroupInvitations, "JoinGroup", "P", "m", "Bob", DateTimeOffset.UtcNow) { Invitation = paid });

        Assert.True(history.IsInvitationPending(invitation));
        Assert.Equal("Joining costs L$50.", history.GroupInvitations.Single(entry => entry.Invitation == paid).FeeText);

        history.RemoveInvitation(invitation);

        Assert.False(history.IsInvitationPending(invitation));
        Assert.True(history.IsInvitationPending(paid));
    }

    [Theory]
    [InlineData(57, "The group charges a fee for joining. You will have L$7 left.")]
    [InlineData(null, "The group charges a fee for joining.")]
    public void TheQuestionAboutAFeeTellsWhatIsLeft(int? balance, string expected)
    {
        Assert.Equal(expected, MainViewModel.InvitationFeeQuestion(50, balance));
    }

    [Fact]
    public void AClosedOfferWaitsInTheSystemListUntilAnsweredOnce()
    {
        var history = new NotificationHistoryViewModel(null!);
        var answers = new List<OfferChoice>();
        var offer = new PendingOffer("UserGiveItem", "Inventory offer", "Bob offers you an item", "A hat", "Asset type 6.", choice =>
        {
            answers.Add(choice);
            return Task.CompletedTask;
        }) { ShowBlock = true };

        var entry = history.AddPendingOffer(offer);

        Assert.NotNull(entry);
        Assert.True(entry!.IsOffer);
        Assert.True(entry.CanBlockOffer);
        Assert.Contains("Asset type 6.", entry.Message);
        Assert.Single(history.System);

        history.AcceptOfferCommand.Execute(entry);

        Assert.Empty(history.System);
        Assert.Equal([OfferChoice.Accept], answers);
        Assert.False(offer.RespondAsync(OfferChoice.Decline).Result);
        Assert.Equal([OfferChoice.Accept], answers);
        Assert.Null(history.AddPendingOffer(offer));
    }

    [Fact]
    public void DeletingAnUnansweredOfferDeclinesIt()
    {
        var history = new NotificationHistoryViewModel(null!);
        OfferChoice? answer = null;
        var offer = new PendingOffer("OfferFriendship", "Friendship offer", "Bob wants to be your friend", "Hi", string.Empty, choice =>
        {
            answer = choice;
            return Task.CompletedTask;
        });
        var entry = history.AddPendingOffer(offer);

        history.Remove(entry);

        Assert.Equal(OfferChoice.Decline, answer);
        Assert.Empty(history.System);
    }

    [Fact]
    public void TheStoreRoundTripsEveryKindButOffers()
    {
        var group = Guid.NewGuid();
        var time = new DateTimeOffset(2026, 12, 18, 10, 0, 0, TimeSpan.Zero);
        var invitation = new GroupInvitationEvent(group, Guid.NewGuid(), Guid.NewGuid(), "Bob", "Join us", 0) { PendingId = Guid.NewGuid(), IsOffline = true };
        var notice = new GroupNoticeEvent(group, "Bob", "Subject", "Body", true)
        {
            AttachmentTransactionId = Guid.NewGuid(),
            AttachmentAssetType = 7,
            AttachmentName = "Notecard",
        };
        var taken = new NotificationHistoryEntry(NotificationHistoryTab.GroupNotices, "GroupNotice", "Subject", "Body", "Bob, G", time.AddMinutes(3))
        {
            Notice = notice,
            GroupId = group,
            GroupName = "G",
        };
        taken.MarkAttachmentTaken();
        taken.IsUnread = true;
        var rows = new List<NotificationHistoryEntry>
        {
            new(NotificationHistoryTab.System, "UserGiveItem", "Offer", "m", "Bob", time.AddMinutes(4))
            {
                Offer = new PendingOffer("UserGiveItem", "t", "h", "m", "d", _ => Task.CompletedTask),
            },
            taken,
            new(NotificationHistoryTab.GroupInvitations, "JoinGroup", "G", "Join us", "Bob", time.AddMinutes(2)) { Invitation = invitation, GroupId = group },
            new(NotificationHistoryTab.Transactions, "PaymentReceived", "Payment received", "Bob paid you L$5.", "Bob", time.AddMinutes(1)) { PartyId = s_other },
            new(NotificationHistoryTab.System, "SystemMessage", "Second Life", "Restart", string.Empty, time, isCaution: true),
        };

        var restored = Services.NotificationHistoryStore.Deserialize(Services.NotificationHistoryStore.Serialize(rows));

        Assert.Equal(4, restored.Count);
        Assert.All(restored, entry => Assert.True(entry.IsRestored));
        Assert.Equal("GroupNotice", restored[0].NotificationName);
        Assert.Equal(notice, restored[0].Notice);
        Assert.False(restored[0].HasAttachment);
        Assert.True(restored[0].IsUnread);
        Assert.False(restored[1].IsUnread);
        Assert.Equal("G", restored[0].GroupName);
        Assert.Equal(invitation, restored[1].Invitation);
        Assert.True(restored[1].CanJoin);
        Assert.Equal(s_other, restored[2].PartyId);
        Assert.Equal(time.AddMinutes(1), restored[2].ReceivedAt);
        Assert.True(restored[3].IsCaution);
        Assert.Equal(NotificationHistoryTab.System, restored[3].Tab);
    }

    [Fact]
    public void NoticesStayUnreadUntilOpened()
    {
        var history = new NotificationHistoryViewModel(null!);
        var changes = 0;
        var entries = Enumerable.Range(0, 3)
            .Select(index => new NotificationHistoryEntry(NotificationHistoryTab.GroupNotices, "GroupNotice", $"n{index}", "m", string.Empty, DateTimeOffset.UtcNow) { IsUnread = true })
            .ToArray();
        foreach (var entry in entries)
        {
            history.Add(entry);
        }

        history.Changed += (_, _) => changes++;
        history.MarkNoticesRead(entries[1]);
        history.MarkNoticesRead(entries[1]);
        Assert.Equal((2, 1), (history.UnreadNotices, changes));
        entries[0].IsExpanded = true;
        Assert.Equal(1, history.UnreadNotices);
        history.MarkNoticesRead();
        Assert.Equal((0, 2), (history.UnreadNotices, changes));
    }

    [Fact]
    public void TheStoreKeepsTheNewestRowsAndIgnoresDamage()
    {
        var time = DateTimeOffset.UtcNow;
        var rows = Enumerable.Range(0, Services.NotificationHistoryStore.MaximumNotifications + 20)
            .Select(index => new NotificationHistoryEntry(NotificationHistoryTab.System, "SystemMessage", $"n{index}", "m", string.Empty, time.AddSeconds(-index)))
            .ToList();

        var restored = Services.NotificationHistoryStore.Deserialize(Services.NotificationHistoryStore.Serialize(rows));

        Assert.Equal(Services.NotificationHistoryStore.MaximumNotifications, restored.Count);
        Assert.Equal("n0", restored[0].Title);
        Assert.Empty(Services.NotificationHistoryStore.Deserialize("{ not json"));
        Assert.Empty(Services.NotificationHistoryStore.Deserialize("{\"Data\":[{\"Tab\":9,\"Name\":\"X\"}]}"));
    }

    [Fact]
    public void RestoredRowsGoBehindThisSessionsRows()
    {
        var history = new NotificationHistoryViewModel(null!);
        var now = DateTimeOffset.UtcNow;
        history.Add(new NotificationHistoryEntry(NotificationHistoryTab.System, "SystemMessage", "new", "m", string.Empty, now));

        history.AddRestored([new NotificationHistoryEntry(NotificationHistoryTab.System, "SystemMessage", "old", "m", string.Empty, now.AddDays(-1)) { IsRestored = true }]);

        Assert.Equal(["new", "old"], history.System.Select(entry => entry.Title));
        Assert.Equal("✉ 2", history.ChicletText);
    }
}
