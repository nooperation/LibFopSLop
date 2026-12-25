using Avalonia.Media;
using Avalonia.Media.Immutable;
using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.ViewModels
{
    public sealed partial class MainViewModel
    {
        private const int MaximumLabelLength = 63;
        private readonly Dictionary<uint, IBrush> _labelBrushes = [];

        /// <summary>The user's own label for a resident; null when there is none or RLV hides that resident's name.</summary>
        public PersonLabel? LabelFor(Guid agentId)
        {
            return _settings.PersonLabels.TryGetValue(agentId, out var label)
                && RlvHidesName(agentId) == false
                    ? label
                    : null;
        }

        /// <summary>The colour of a resident, 0xRRGGBB: their own, else that of a list they are on. Null when RLV hides that resident's name.</summary>
        public uint? ColorFor(Guid agentId)
        {
            if (_settings.PersonLabels.Count == 0 && _listColors.Count == 0)
            {
                return null;
            }

            if (LabelFor(agentId)?.Rgb is { } own)
            {
                return own;
            }

            return _listColors.TryGetValue(agentId, out var rgb) && RlvHidesName(agentId) == false ? rgb : null;
        }

        private void RefreshPersonColors()
        {
            RefreshNameFormatting();
            RefreshNameTagDirectory();
            if (State == SessionState.Connected)
            {
                UpdateMapProjection();
            }
        }

        public IBrush? LabelBrushFor(Guid agentId)
        {
            if (ColorFor(agentId) is not { } rgb)
            {
                return null;
            }

            if (_labelBrushes.TryGetValue(rgb, out var brush) == false)
            {
                _labelBrushes[rgb] = brush = new ImmutableSolidColorBrush(Color.FromUInt32(0xFF000000 | rgb));
            }

            return brush;
        }

        /// <summary>Stores a label, or removes it when the name and the colour are both empty.</summary>
        public void SetPersonLabel(Guid agentId, string name, string color)
        {
            if (agentId == Guid.Empty || agentId == _selfId)
            {
                return;
            }

            var clean = string.Concat(name.Where(character => char.IsControl(character) == false)).Trim();
            var label = new PersonLabel(clean.Length > MaximumLabelLength ? clean[..MaximumLabelLength] : clean, color);
            if (label.IsEmpty)
            {
                _settings.PersonLabels.Remove(agentId);
            }
            else
            {
                _settings.PersonLabels[agentId] = label;
            }

            _settings.Save();
            RefreshConversationLabels();
            RefreshPersonColors();
            DiagnosticsHub.Record("person-label", "Resident label changed.", new { agentId, label.Name, label.Color });
        }

        /// <summary>Conversation titles stay as they were, since they name the saved transcripts; the label shows beside them.</summary>
        private void RefreshConversationLabels()
        {
            foreach (var conversation in Conversations)
            {
                if (conversation.Kind == ConversationKind.Direct)
                {
                    conversation.Label = LabelFor(conversation.TargetId)?.Name ?? string.Empty;
                }
            }

            OnPropertyChanged(nameof(ConversationHeader));
        }

        private string NameWithoutLabel(Guid agentId, string name)
        {
            if (_settings.PersonLabels.Count == 0 || LabelFor(agentId) is not { Name.Length: > 0 } label
                || name.StartsWith(label.Name + " (", StringComparison.Ordinal) == false || name.EndsWith(')') == false)
            {
                return name;
            }

            return _friendMap.TryGetValue(agentId, out var friend) && friend.Name.Length > 0 ? friend.UnlabelledName
                : _avatarMap.TryGetValue(agentId, out var avatar) && avatar.Name.Length > 0 ? avatar.UnlabelledName
                : name[(label.Name.Length + 2)..^1];
        }

        private string LabelledName(Guid agentId, string formattedName, string? username, string legacyName)
        {
            return _settings.PersonLabels.Count > 0 && LabelFor(agentId) is { } label
                ? label.Decorate(formattedName, username, legacyName)
                : formattedName;
        }

        /// <summary>A resident's formatted name behind the user's own label for them.</summary>
        public string FormatResidentName(Guid agentId, string legacyName, string? username, string? displayName)
        {
            return LabelledName(agentId, FormatResidentName(legacyName, username, displayName), username, legacyName);
        }
    }
}
