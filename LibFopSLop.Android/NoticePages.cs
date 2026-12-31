using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Phone;

/// <summary>What groups announce: the notices that came in, the older ones of one group, and one of them to read.</summary>
internal sealed class NoticePages(MainViewModel viewModel, PlacePages places, Action<Guid, string> openGroup, Action<Control> show, Action close)
{
    public void OpenReceived() => show(new ReceivedNoticesPanel(viewModel, Open, close));

    public void OpenOlder(Guid groupId, string groupName) => show(new OlderNoticesPanel(viewModel, groupId, notice => Open(groupId, groupName, notice), close));

    public void Open(NotificationHistoryEntry entry)
    {
        viewModel.Notifications.MarkNoticesRead(entry);
        show(new NoticePanel(viewModel, places, openGroup, close)
        {
            Subject = entry.Title,
            Group = (entry.GroupId, entry.GroupName),
            Sender = entry.Notice?.SenderName ?? string.Empty,
            SentAt = entry.ReceivedAt,
            Read = _ => Task.FromResult(entry.Notice),
            HasItem = _ => entry.HasAttachment,
            NoteTaken = () => viewModel.Notifications.NoteAttachmentTaken(entry),
        }.Load());
    }

    private void Open(Guid groupId, string groupName, GroupNoticeSummary summary)
    {
        var isTaken = false;
        show(new NoticePanel(viewModel, places, openGroup, close)
        {
            Subject = SubjectOf(summary.Subject),
            Group = (groupId, groupName),
            Sender = summary.SenderName,
            SentAt = summary.SentAt,
            Read = token => viewModel.ReadGroupNoticeAsync(summary, token),
            HasItem = notice => isTaken == false && notice.AttachmentTransactionId != Guid.Empty,
            NoteTaken = () => isTaken = true,
        }.Load());
    }

    public static string SubjectOf(string subject) => string.IsNullOrWhiteSpace(subject) ? "(no subject)" : subject.Trim();

    /// <summary>The time today, else the day.</summary>
    public static string When(DateTimeOffset time, ViewerSettings settings)
    {
        var local = time.ToLocalTime();
        return local.Date == DateTime.Now.Date ? ChatMessage.FormatTimestamp(time, settings) : local.ToString("d MMM", CultureInfo.CurrentCulture);
    }

    public static Button RowOf(string subject, string detail, string when, bool hasItem, bool isUnread, Action pressed)
    {
        var end = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        var time = PhoneStyle.Text(when, PhoneStyle.Quiet, 12);
        time.HorizontalAlignment = HorizontalAlignment.Right;
        end.Children.Add(time);
        if (isUnread)
        {
            end.Children.Add(new Border { Width = 10, Height = 10, CornerRadius = new CornerRadius(5), Background = PhoneStyle.Badge, HorizontalAlignment = HorizontalAlignment.Right });
        }

        var about = hasItem ? $"{detail} · with an item" : detail;
        var row = PhoneStyle.Row(PhoneIcons.Notice, subject, about, pressed, end).OnOneLine().InTwoLines();
        AutomationProperties.SetName(row, $"{subject}{(isUnread ? ", not read" : string.Empty)}, {about}, {when}");
        return row;
    }

    public static TextBlock Said(string text, bool isTrouble = false)
    {
        var line = PhoneStyle.Text(text, isTrouble ? PhoneStyle.Trouble : PhoneStyle.Quiet);
        line.Margin = new Thickness(16, 8);
        return line;
    }
}

/// <summary>The notices that came in, also while signed out. They stay until they are cleared.</summary>
internal sealed class ReceivedNoticesPanel : Decorator
{
    private const int RowsAtOnce = 60;

    private readonly MainViewModel _viewModel;
    private readonly Action<NotificationHistoryEntry> _open;
    private readonly StackPanel _list = new() { Margin = new Thickness(0, 0, 0, 24) };
    private int _shown = RowsAtOnce;

    public ReceivedNoticesPanel(MainViewModel viewModel, Action<NotificationHistoryEntry> open, Action close)
    {
        _viewModel = viewModel;
        _open = open;
        Child = PhoneStyle.PageOf("Notices", close, new PageScroller { Content = _list });
        AttachedToVisualTree += (_, _) =>
        {
            viewModel.Notifications.Changed += OnChanged;
            Fill();
        };
        DetachedFromVisualTree += (_, _) => viewModel.Notifications.Changed -= OnChanged;
    }

    private void OnChanged(object? sender, EventArgs e) => Fill();

    private void Fill()
    {
        _list.Children.Clear();
        var notices = _viewModel.Notifications.GroupNotices;
        if (notices.Count == 0)
        {
            _list.Children.Add(NoticePages.Said("No notices. What your groups announce appears here."));
            return;
        }

        if (_viewModel.Notifications.UnreadNotices > 1)
        {
            _list.Children.Add(PhoneStyle.Row(PhoneIcons.Eye, "Mark all as read", string.Empty, () => _viewModel.Notifications.MarkNoticesRead()));
        }

        foreach (var entry in notices.OrderByDescending(static entry => entry.ReceivedAt).Take(_shown))
        {
            _list.Children.Add(NoticePages.RowOf(entry.Title, entry.GroupName, NoticePages.When(entry.ReceivedAt, _viewModel.Settings), entry.HasAttachment, entry.IsUnread, () => _open(entry)));
        }

        if (notices.Count > _shown)
        {
            _list.Children.Add(PhoneStyle.Row(PhoneIcons.Down, "Show more", $"{_shown} of {notices.Count}", () =>
            {
                _shown += RowsAtOnce;
                Fill();
            }));
        }

        _list.Children.Add(PhoneStyle.Row(PhoneIcons.Close, "Clear this list", "Each group's page keeps its notices for two weeks", _viewModel.Notifications.GroupNotices.Clear));
    }
}

/// <summary>What one group sent in the last two weeks, asked of the grid.</summary>
internal sealed class OlderNoticesPanel : Decorator
{
    private readonly MainViewModel _viewModel;
    private readonly Guid _groupId;
    private readonly Action<GroupNoticeSummary> _open;
    private readonly StackPanel _list = new() { Margin = new Thickness(0, 0, 0, 24) };

    public OlderNoticesPanel(MainViewModel viewModel, Guid groupId, Action<GroupNoticeSummary> open, Action close)
    {
        _viewModel = viewModel;
        _groupId = groupId;
        _open = open;
        Child = PhoneStyle.PageOf("Notices", close, new PageScroller { Content = _list });
        _ = LoadAsync();
    }

    private async Task LoadAsync()
    {
        _list.Children.Clear();
        _list.Children.Add(NoticePages.Said("Loading…"));
        IReadOnlyList<GroupNoticeSummary>? notices = null;
        var trouble = "The group did not answer. It may show its notices only to some members.";
        try
        {
            notices = await _viewModel.ReadGroupNoticesAsync(_groupId, _viewModel.SessionToken).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception exception)
        {
            trouble = ErrorText.Describe(exception);
        }

        _list.Children.Clear();
        if (notices is null)
        {
            _list.Children.Add(NoticePages.Said(trouble, isTrouble: true));
            _list.Children.Add(PhoneStyle.Row(PhoneIcons.Notice, "Try again", string.Empty, () => _ = LoadAsync()));
            return;
        }

        if (notices.Count == 0)
        {
            _list.Children.Add(NoticePages.Said("The group has sent no notices in the last two weeks."));
        }

        foreach (var notice in notices)
        {
            _list.Children.Add(NoticePages.RowOf(NoticePages.SubjectOf(notice.Subject), notice.SenderName, NoticePages.When(notice.SentAt, _viewModel.Settings), notice.HasAttachment, isUnread: false, () => _open(notice)));
        }
    }
}

/// <summary>One notice: who sent it, its text with the places in it, and the item that came along.</summary>
internal sealed class NoticePanel : Decorator
{
    private readonly MainViewModel _viewModel;
    private readonly PlacePages _places;
    private readonly Action<Guid, string> _openGroup;
    private readonly StackPanel _list = new() { Margin = new Thickness(0, 0, 0, 24) };
    private bool _isTaken;

    public NoticePanel(MainViewModel viewModel, PlacePages places, Action<Guid, string> openGroup, Action close)
    {
        _viewModel = viewModel;
        _places = places;
        _openGroup = openGroup;
        Child = PhoneStyle.PageOf("Notice", close, new PageScroller { Content = _list });
    }

    public required string Subject { get; init; }

    public required (Guid Id, string Name) Group { get; init; }

    public required string Sender { get; init; }

    public required DateTimeOffset SentAt { get; init; }

    public required Func<CancellationToken, Task<GroupNoticeEvent?>> Read { get; init; }

    public required Func<GroupNoticeEvent, bool> HasItem { get; init; }

    public required Action NoteTaken { get; init; }

    public NoticePanel Load()
    {
        _ = LoadAsync();
        return this;
    }

    private async Task LoadAsync()
    {
        FillHead();
        _list.Children.Add(NoticePages.Said("Loading…"));
        GroupNoticeEvent? notice = null;
        var trouble = "The notice did not arrive.";
        try
        {
            notice = await Read(_viewModel.SessionToken).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception exception)
        {
            trouble = ErrorText.Describe(exception);
        }

        Fill(notice, trouble);
    }

    private void FillHead()
    {
        _list.Children.Clear();
        var subject = PhoneStyle.Text(Subject, size: 20, isBold: true);
        subject.Margin = new Thickness(16, 8, 16, 4);
        _list.Children.Add(subject);
        var local = SentAt.ToLocalTime();
        var about = PhoneStyle.Text($"{(Sender.Length > 0 ? $"{Sender} · " : string.Empty)}{local.ToString("d MMM", CultureInfo.CurrentCulture)}, {ChatMessage.FormatTimestamp(SentAt, _viewModel.Settings)}", PhoneStyle.Quiet, 14);
        about.Margin = new Thickness(16, 0, 16, 8);
        _list.Children.Add(about);
    }

    private void Fill(GroupNoticeEvent? notice, string trouble)
    {
        FillHead();
        if (notice is null)
        {
            _list.Children.Add(NoticePages.Said(trouble, isTrouble: true));
            _list.Children.Add(PhoneStyle.Row(PhoneIcons.Notice, "Try again", string.Empty, () => _ = LoadAsync()));
        }
        else
        {
            if (_isTaken)
            {
                _list.Children.Add(NoticePages.Said("The item is on its way to your things."));
            }
            else if (HasItem(notice))
            {
                var name = string.IsNullOrWhiteSpace(notice.AttachmentName) ? "The item that came along" : notice.AttachmentName;
                _list.Children.Add(PhoneStyle.Row(ThingsPanel.IconOf(notice.AttachmentAssetType), name, $"{InventoryText.AssetKind(notice.AttachmentAssetType, null)} · tap to {(OwnThings.CanOpen(notice.AttachmentAssetType) ? "take and open it" : "take it")}", () =>
                {
                    // Asked for by the tap itself, so there is no question on top
                    _isTaken = true;
                    NoteTaken();
                    _ = _viewModel.TakeNoticeItemAsync(notice, OwnThings.CanOpen(notice.AttachmentAssetType));
                    Fill(notice, trouble);
                }));
            }

            var body = notice.Text.Trim();
            if (body.Length > 0)
            {
                LinkedText.AddTo(_list, body, _viewModel, _places);
            }
            else
            {
                _list.Children.Add(NoticePages.Said("There is no text in it."));
            }
        }

        if (Group.Id != Guid.Empty)
        {
            _list.Children.Add(PhoneStyle.Heading("From the group"));
            _list.Children.Add(PhoneStyle.Row(PhoneIcons.People, Group.Name, string.Empty, () => _openGroup(Group.Id, Group.Name)));
        }
    }
}
