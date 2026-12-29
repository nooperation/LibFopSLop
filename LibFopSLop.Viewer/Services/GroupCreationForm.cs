namespace LibFopSLop.Avalonia.Services
{
    /// <summary>What the form for a new group checks and says (LLPanelGroupCreate, llpanelgroupcreate.cpp).</summary>
    public static class GroupCreationForm
    {
        public const int ShortestName = 4;
        public const int LongestName = 35;
        public const int LongestCharter = 1023;

        /// <summary>What is wrong with the form, or null.</summary>
        public static string? Check(string name, string charter, bool? isModerate, int groups, int? mostGroups, int? cost = null, int? balance = null)
        {
            var trimmed = name.Trim();
            if (mostGroups is { } most && groups >= most)
            {
                return $"You are in {groups} groups, and your membership allows {most}. Leave one first.";
            }

            if (cost > balance)
            {
                return $"Creating a group costs L${cost}, and you have L${balance}.";
            }

            if (trimmed.Length is < ShortestName or > LongestName)
            {
                return $"A group name has {ShortestName} to {LongestName} characters. This one has {trimmed.Length}.";
            }

            if (trimmed.Any(static character => character is < ' ' or > '~'))
            {
                return "A group name takes only plain letters, digits and signs, no accents or emoji.";
            }

            if (System.Text.Encoding.UTF8.GetByteCount(charter.ReplaceLineEndings("\n")) > LongestCharter)
            {
                return $"The charter may have {LongestCharter} characters. Accented letters and emoji count for more.";
            }

            return isModerate is null ? "Choose whether the group has general or moderate content." : null;
        }

        /// <summary>The question before the fee is paid (CreateGroupCost, notifications.xml).</summary>
        public static string Question(string name, int? cost, int? balance)
        {
            var price = cost is { } known ? $"Creating “{name.Trim()}” costs L${known}." : $"Creating “{name.Trim()}” costs a fee. The grid did not say how much.";
            var have = balance is { } amount ? $" You have L${amount}." : string.Empty;
            return $"{price}{have}\n\nA group needs more than one member, or it is deleted. Invite somebody within 48 hours. The name cannot be changed later.";
        }
    }
}
