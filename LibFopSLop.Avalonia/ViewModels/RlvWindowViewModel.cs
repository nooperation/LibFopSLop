using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;
using LibFopSLop.Rlv;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>One line of the RLV window: what is in force, and which object asked for it.</summary>
    public sealed record RlvWindowRow(string Text, string Source, Guid SourceId)
    {
        public override string ToString() => Source.Length == 0 ? Text : $"{Text}, {Source}";
    }

    /// <summary>
    /// The RLV window: restrictions, exceptions, locks and limits in force, and a console that runs commands as if one
    /// of the user's objects had sent them.
    /// </summary>
    public sealed class RlvWindowViewModel : ObservableObject
    {
        private const int ConsoleLineLimit = 500;
        private const int HistoryLimit = 50;
        private const string ConsoleSenderName = "RLV console";
        private readonly MainViewModel _owner;
        private readonly List<string> _history = [];
        private int _historyIndex;
        private int _refreshVersion;
        private string _input = string.Empty;
        private string _summary = string.Empty;

        public RlvWindowViewModel(MainViewModel owner)
        {
            _owner = owner;
            Refresh();
        }

        public ObservableCollection<RlvWindowRow> Restrictions { get; } = [];

        public ObservableCollection<RlvWindowRow> Exceptions { get; } = [];

        public ObservableCollection<RlvWindowRow> Locks { get; } = [];

        public ObservableCollection<RlvWindowRow> Limits { get; } = [];

        public ObservableCollection<string> ConsoleLines { get; } = [];

        public string Input
        {
            get => _input;
            set => SetProperty(ref _input, value);
        }

        public string Summary
        {
            get => _summary;
            private set => SetProperty(ref _summary, value);
        }

        /// <summary>Everything listed, as text for the clipboard.</summary>
        public string CopyText()
        {
            var lines = new List<string> { Summary };
            foreach (var (title, rows) in new[] { ("Restrictions", Restrictions), ("Exceptions", Exceptions), ("Locks", Locks), ("Limits", Limits) })
            {
                if (rows.Count == 0)
                {
                    continue;
                }

                lines.Add(string.Empty);
                lines.Add(title);
                lines.AddRange(rows.Select(row => row.Source.Length == 0 ? $"  {row.Text}" : $"  {row.Text}  ({row.Source})"));
            }

            return string.Join(Environment.NewLine, lines);
        }

        /// <summary>Reads the state again. Called when restrictions change and when the window opens.</summary>
        public void Refresh()
        {
            var version = ++_refreshVersion;
            if (_owner.RlvClientOrNull is not { Enabled: true } rlv)
            {
                Replace(Restrictions, []);
                Replace(Exceptions, []);
                Replace(Locks, []);
                Replace(Limits, []);
                Summary = _owner.RlvPreferenceEnabled
                    ? "Not connected."
                    : "RLV is off. Turn it on in Preferences, Privacy.";
                return;
            }

            var all = rlv.Restrictions.FindRestrictions();
            Replace(Restrictions, all.Where(restriction => restriction.IsException == false).Select(Row));
            Replace(Exceptions, all.Where(restriction => restriction.IsException).Select(Row));
            Replace(Limits, LimitRows(rlv));
            Replace(Locks, FolderRows(rlv));
            var objects = all.Select(restriction => restriction.Sender).Distinct().Count();
            Summary = all.Count == 0
                ? "No restrictions."
                : $"{Count(Restrictions.Count, "restriction")} and {Count(Exceptions.Count, "exception")} from {Count(objects, "object")}.";
            if (rlv.HasOutfitRestrictions)
            {
                _ = AddWornLocksAsync(rlv, version);
            }
        }

        /// <summary>Runs the typed line; the leading @ is optional.</summary>
        public async Task RunAsync()
        {
            var line = Input.Trim();
            if (line.Length == 0)
            {
                return;
            }

            if (line[0] != '@')
            {
                line = "@" + line;
            }

            _history.Remove(line);
            _history.Add(line);
            if (_history.Count > HistoryLimit)
            {
                _history.RemoveAt(0);
            }

            _historyIndex = _history.Count;
            Input = string.Empty;
            Write("> " + line);
            try
            {
                await _owner.RunRlvCommandAsync(line, _owner.SelfId, ConsoleSenderName, _owner.SessionToken).ConfigureAwait(true);
            }
            catch (Exception exception)
            {
                Write("  " + exception.Message);
            }
        }

        /// <summary>Up and Down in the input box: an earlier or later line.</summary>
        public void MoveHistory(int step)
        {
            if (_history.Count == 0)
            {
                return;
            }

            _historyIndex = Math.Clamp(_historyIndex + step, 0, _history.Count);
            Input = _historyIndex == _history.Count ? string.Empty : _history[_historyIndex];
        }

        public void ClearConsole()
        {
            ConsoleLines.Clear();
        }

        internal void CommandProcessed(RlvCommandResult result)
        {
            var outcome = result.Succeeded ? "executed" : "failed";
            var command = "@" + result.Command.TrimStart('@');
            var reason = result.Error is { } error ? $" ({error.Message})" : string.Empty;
            Write(result.SenderId == _owner.SelfId
                ? $"  {command}: {outcome}{reason}"
                : $"{result.SenderName}: {command}: {outcome}{reason}");
        }

        internal void ReplySent(int channel, string text)
        {
            Write($"  answer on channel {channel}: {text}");
        }

        private void Write(string line)
        {
            ConsoleLines.Add(line);
            while (ConsoleLines.Count > ConsoleLineLimit)
            {
                ConsoleLines.RemoveAt(0);
            }
        }

        private RlvWindowRow Row(RlvRestriction restriction)
        {
            var text = restriction.ToCommandString();
            foreach (var id in restriction.Args.OfType<Guid>())
            {
                if (_owner.RlvNameOfId(id) is { Length: > 0 } name)
                {
                    text = $"{text}  [{name}]";
                }
            }

            return new RlvWindowRow(text, restriction.SenderName, restriction.Sender);
        }

        private static IEnumerable<RlvWindowRow> FolderRows(RlvClient rlv)
        {
            foreach (var folder in rlv.Restrictions.GetLockedFolders().Values.OrderBy(folder => folder.Name, StringComparer.OrdinalIgnoreCase))
            {
                var sources = folder.AttachRestrictions.Concat(folder.DetachRestrictions).Select(restriction => restriction.SenderName).Distinct();
                var blocked = (folder.CanAttach, folder.CanDetach) switch
                {
                    (false, false) => "can be neither worn nor taken off",
                    (false, true) => "cannot be worn",
                    (true, false) => "cannot be taken off",
                    _ => null,
                };
                if (blocked is not null)
                {
                    yield return new RlvWindowRow($"Folder {folder.Name}: {blocked}", string.Join(", ", sources), Guid.Empty);
                }
            }
        }

        private async Task AddWornLocksAsync(RlvClient rlv, int version)
        {
            try
            {
                foreach (var (itemId, name) in await _owner.WornItemNamesAsync().ConfigureAwait(true))
                {
                    if (await rlv.CanRemoveItemAsync(itemId, _owner.SessionToken).ConfigureAwait(true))
                    {
                        continue;
                    }

                    if (version != _refreshVersion)
                    {
                        return;
                    }

                    var row = new RlvWindowRow($"{name}: cannot be taken off", string.Empty, itemId);
                    if (Locks.Contains(row) == false)
                    {
                        Locks.Add(row);
                    }
                }
            }
            catch (Exception exception) when (exception is OperationCanceledException or InvalidOperationException)
            {
                // The session ended while the inventory was read
            }
        }

        private static IEnumerable<RlvWindowRow> LimitRows(RlvClient rlv)
        {
            var camera = rlv.Permissions.GetCameraRestrictions();
            foreach (var (name, value) in new (string, float?)[]
            {
                ("Camera at least this far from you (m)", camera.AvDistMin),
                ("Camera at most this far from you (m)", camera.AvDistMax),
                ("Camera at least this far from its default place (m)", camera.OriginDistMin),
                ("Camera at most this far from its default place (m)", camera.OriginDistMax),
                ("Smallest field of view (radians)", camera.FieldOfViewMin),
                ("Largest field of view (radians)", camera.FieldOfViewMax),
                ("Avatars are silhouettes beyond (m)", camera.AvDist),
                ("Camera eye offset scale", camera.Offsets.EyeScale),
                ("Far touch distance (m)", rlv.Permissions.TryGetMaxFarTouchDistance(out var touch) ? touch : null),
            })
            {
                if (value is { } number)
                {
                    yield return new RlvWindowRow($"{name}: {number.ToString("0.###", CultureInfo.CurrentCulture)}", string.Empty, Guid.Empty);
                }
            }

            if (camera.Offsets.Eye is { } eye)
            {
                yield return new RlvWindowRow($"Camera eye offset: {eye}", string.Empty, Guid.Empty);
            }

            if (camera.Offsets.Focus is { } focus)
            {
                yield return new RlvWindowRow($"Camera focus offset: {focus}", string.Empty, Guid.Empty);
            }

            var effects = rlv.Service.Effects.Current;
            if (effects.Overlay is { } overlay)
            {
                yield return new RlvWindowRow($"Screen overlay: {overlay.Texture?.ToString() ?? "no picture"}", string.Empty, overlay.Sender);
            }

            foreach (var sphere in effects.Spheres)
            {
                yield return new RlvWindowRow($"Sphere effect: {sphere.Mode} around the {(sphere.Origin == RlvSphereOrigin.Camera ? "camera" : "avatar")}", string.Empty, sphere.Sender);
            }
        }

        private static string Count(int count, string noun)
        {
            return count == 1 ? $"1 {noun}" : $"{count} {noun}s";
        }

        private static void Replace(ObservableCollection<RlvWindowRow> target, IEnumerable<RlvWindowRow> rows)
        {
            var next = rows.ToList();
            if (target.SequenceEqual(next))
            {
                return;
            }

            target.Clear();
            foreach (var row in next)
            {
                target.Add(row);
            }
        }
    }
}
