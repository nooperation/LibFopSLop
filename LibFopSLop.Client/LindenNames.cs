namespace LibFopSLop.Client
{
    /// <summary>Tells the staff of Linden Lab by their last name, which nobody else can have.</summary>
    public static class LindenNames
    {
        /// <summary>LLMuteList::isLinden (llmutelist.cpp:215-230).</summary>
        public static bool IsLinden(string name)
        {
            ArgumentNullException.ThrowIfNull(name);
            var parts = name.Replace('.', ' ').Split(' ', StringSplitOptions.RemoveEmptyEntries);
            return parts.Length >= 2 && string.Equals(parts[1], "linden", StringComparison.OrdinalIgnoreCase);
        }
    }
}
