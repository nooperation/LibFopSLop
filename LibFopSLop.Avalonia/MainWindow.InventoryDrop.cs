using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Avalonia.Views;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia;

/// <summary>
/// Inventory rows dropped on something other than the world view: a chat, a person in a list or a profile gives them
/// (LLToolDragAndDrop::handleGiveDragAndDrop, lltooldraganddrop.cpp:2240), the build window's Content tab and the contents window
/// put them into the object, and a texture field takes the texture.
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>Lets a window take inventory rows wherever they mean something there.</summary>
    internal void TakeInventoryDrops(Window window)
    {
        DragDrop.SetAllowDrop(window, true);
        window.AddHandler(DragDrop.DragOverEvent, (_, e) =>
        {
            if (e.Handled == false)
            {
                e.DragEffects = PlanPanelDrop(window, e.Source as Visual) is null ? DragDropEffects.None : DragDropEffects.Copy;
                e.Handled = true;
            }
        });
        window.AddHandler(DragDrop.DropEvent, (_, e) =>
        {
            if (e.Handled == false && PlanPanelDrop(window, e.Source as Visual) is { } drop)
            {
                e.Handled = true;
                RunInBackground(drop);
            }
        });
    }

    /// <summary>What letting go here would do; null when nothing.</summary>
    internal Func<Task>? PlanPanelDrop(Window window, Visual? at)
    {
        if (at is null || DraggedInventory is not { ActiveDragRows: { Count: > 0 } dragged } inventory)
        {
            return null;
        }

        var rows = dragged.ToArray();
        switch (window)
        {
            case ObjectEditWindow editor:
                if (editor.TextureBoxAt(at) is { } box)
                {
                    return rows is [{ Item: { AssetType: 0, AssetId: { } texture } } row] && texture != Guid.Empty
                        ? () => editor.TakeTextureAsync(box, texture, row.Name)
                        : null;
                }

                return editor.IsShowingContents ? PlanContentsDrop(inventory, rows, editor.ObjectId, editor.NoteContentsDropAsync) : null;
            case ObjectContentsWindow contents:
                return PlanContentsDrop(inventory, rows, contents.ObjectId, contents.NoteDropAsync);
            case GroupWindow group:
                return group.IsNoticeDrop(at) && rows is [{ IsFolder: false, IsFolderLink: false, Source: InventorySource.Personal, Item: { } item }]
                    && group.ViewModel is { } notice && notice.RefusesNoticeItem(item) is null
                    ? () =>
                    {
                        notice.AttachToNotice(item);
                        return Task.CompletedTask;
                    }
                    : null;
            default:
                return PersonAt(at) is { } person ? PlanGift(inventory, rows, person.Id, person.Name) : null;
        }
    }

    private Func<Task>? PlanGift(InventoryViewModel inventory, InventoryTreeNodeViewModel[] rows, Guid agentId, string name)
    {
        if (agentId == Guid.Empty || agentId == _viewModel?.SelfId || rows.Length > InventoryViewModel.MostGiftsAtOnce)
        {
            return null;
        }

        var target = new WorldDropTarget(WorldDropTargetKind.Avatar, agentId, null);
        if (rows.All(row => inventory.PlanWorldDrop([row], target, default).CanDrop) == false)
        {
            return null;
        }

        // It asks first: a slip of the mouse should not give anything away
        return () => inventory.GiveAsync(rows, [(agentId, name)]);
    }

    private static Func<Task>? PlanContentsDrop(InventoryViewModel inventory, InventoryTreeNodeViewModel[] rows, Guid objectId, Func<string, Task> done)
    {
        var target = inventory.ResolveWorldDropTarget(objectId, 0, isHud: false, isLand: false);
        if (target.Kind != WorldDropTargetKind.Object)
        {
            return null;
        }

        // Ctrl means "into the contents" for what would otherwise be rezzed or applied, but "not running" for a script
        static WorldDropModifiers Keys(InventoryTreeNodeViewModel row) => new(row.Item?.AssetType != 10, false, false);
        if (rows.All(row => inventory.PlanWorldDrop([row], target, Keys(row)).CanDrop) == false)
        {
            return null;
        }

        return async () =>
        {
            var outcome = await DropEachAsync(inventory, rows, target, Keys);
            DiagnosticsHub.Record("panel-drop", "Items put into an object.", new { objectId, items = rows.Select(static row => row.Name).ToArray(), outcome });
            await done(outcome);
        };
    }

    /// <summary>One after the other; what became of each, so that a refusal in the middle is not lost.</summary>
    private static async Task<string> DropEachAsync(InventoryViewModel inventory, InventoryTreeNodeViewModel[] rows, WorldDropTarget target, Func<InventoryTreeNodeViewModel, WorldDropModifiers> keys)
    {
        var outcomes = new List<string>(rows.Length);
        foreach (var row in rows)
        {
            await inventory.DropOnWorldAsync([row], target, default, default, keys(row));
            outcomes.Add(inventory.Status);
        }

        return string.Join(" ", outcomes.Distinct());
    }

    /// <summary>The resident shown under the pointer: a row in a list, a chat with one person, or a profile.</summary>
    private (Guid Id, string Name)? PersonAt(Visual at)
    {
        foreach (var visual in at.GetSelfAndVisualAncestors())
        {
            var shown = visual is ChatTranscriptView transcript ? transcript.Conversation : (visual as Control)?.DataContext;
            switch (shown)
            {
                case ConversationViewModel conversation:
                    return conversation.Kind == ConversationKind.Direct ? (conversation.TargetId, conversation.ShownTitle) : null;
                case FriendViewModel friend:
                    return (friend.AgentId, friend.FormattedName);
                case RadarAvatarViewModel avatar:
                    return (avatar.AgentId, avatar.FormattedName);
                case ChatParticipantViewModel participant:
                    return (participant.AgentId, participant.Name);
                case ProfileViewModel profile:
                    return (profile.AgentId, profile.DisplayName);
            }

            if (ReferenceEquals(visual, Composer) && _viewModel?.SelectedConversation is { Kind: ConversationKind.Direct } open)
            {
                return (open.TargetId, open.ShownTitle);
            }
        }

        return null;
    }
}
