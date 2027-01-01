using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>Hides what one person or their objects send while it is a flood (Preferences, Privacy).</summary>
    public sealed partial class MainViewModel
    {
        private readonly FloodGuard _floods = new();

        /// <summary>
        /// Whether to leave this out. The user's own objects are never held back. <paramref name="source"/> is the owner of an
        /// object when it is known, so many objects of one person count together.
        /// </summary>
        private bool IsFlood(FloodKind kind, Guid source, string name)
        {
            if (_settings.FloodProtection == false || source == _selfId)
            {
                return false;
            }

            var verdict = _floods.Check(TrueTime.UtcNow, source, name, kind);
            if (verdict == FloodGuard.Verdict.HideFirst)
            {
                AddSystemMessage($"\"{name}\" sends too {FloodWord(kind)}. Hidden until it stops.", ChatMessageKind.Notice);
                DiagnosticsHub.Record("flood", "Flood hidden.", new { kind = kind.ToString(), source, name });
            }

            return verdict != FloodGuard.Verdict.Show;
        }

        private static string FloodWord(FloodKind kind) => kind switch
        {
            FloodKind.ObjectChat => "much chat",
            FloodKind.Message => "many messages",
            _ => "many requests",
        };

        private void TickFloods()
        {
            foreach (var ended in _floods.TakeEnded(TrueTime.UtcNow))
            {
                AddSystemMessage($"\"{ended.Name}\" is shown again. {ended.Hidden} hidden.", ChatMessageKind.System);
                DiagnosticsHub.Record("flood", "Flood over.", new { kind = ended.Kind.ToString(), ended.Source, ended.Name, ended.Hidden });
            }
        }

        /// <summary>Diagnostics: a made-up object of a made-up owner says or asks something this many times, on this computer only.</summary>
        internal object ActOutFlood(FloodKind kind, int count, Guid owner, Guid sameObject, string text = "")
        {
            var before = _nearbyConversation.Messages.Count;
            // A single one is there to be looked at: as many buttons as a dialog can have, some with the longest words
            string[] buttons = count == 1 ? [.. Enumerable.Range(1, 12).Select(static number => number % 3 == 0 ? $"Twenty-four letters, {number}" : $"Choice {number}")] : ["OK"];
            for (var index = 0; index < count; index++)
            {
                if (kind == FloodKind.ObjectChat)
                {
                    HandleNearbyChat(new NearbyChatEvent("Flood probe", Guid.NewGuid(), owner, ChatSource.Object, NearbyChatKind.Normal, ChatAudibility.Fully, text.Length > 0 ? text : $"Line {index + 1}", default));
                }
                else
                {
                    var objectId = sameObject == Guid.Empty ? Guid.NewGuid() : sameObject;
                    HandleScriptDialog(new ScriptDialogRequestEvent(new ScriptDialogRequest(
                        Guid.NewGuid(), objectId, "Flood", "Probe", "Flood probe", text.Length > 0 ? text : $"Dialog {index + 1}", -1, Guid.Empty, buttons, [owner], TrueTime.UtcNow.AddMinutes(1))));
                }
            }

            return new { owner, lines = _nearbyConversation.Messages.Skip(before).Select(static message => message.Text).ToArray(), dialogs = _pendingScriptDialogs.Count };
        }

        /// <summary>The first owner, or the object when the grid names none.</summary>
        private static Guid FloodSourceOf(ScriptDialogRequest dialog)
        {
            return dialog.OwnerIds.FirstOrDefault(static id => id != Guid.Empty) is var owner && owner != Guid.Empty ? owner : dialog.ObjectId;
        }
    }
}
