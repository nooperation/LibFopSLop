namespace LibFopSLop.Avalonia.Services
{
    /// <summary>Text that was typed and not sent. <paramref name="TargetId"/> is empty for nearby chat.</summary>
    public sealed record ChatDraft(Guid AccountId, Guid TargetId, string Text);

    /// <summary>The unsent texts of every account that has used this computer.</summary>
    public static class ChatDraftList
    {
        internal const int MostDrafts = 40;
        internal const int MostCharacters = 8000;

        /// <summary>
        /// The list with what an account's open chats hold now. Drafts of other accounts and of chats that are closed stay.
        /// </summary>
        public static List<ChatDraft> Update(IReadOnlyList<ChatDraft> drafts, Guid accountId, IReadOnlyDictionary<Guid, string> open)
        {
            var others = drafts.Where(draft => draft.AccountId != accountId);
            var own = drafts.Where(draft => draft.AccountId == accountId && open.ContainsKey(draft.TargetId) == false)
                .Concat(open.Where(static chat => string.IsNullOrWhiteSpace(chat.Value) == false)
                    .Select(chat => new ChatDraft(accountId, chat.Key, chat.Value.Length > MostCharacters ? chat.Value[..MostCharacters] : chat.Value)));
            return [.. others, .. own.TakeLast(MostDrafts)];
        }
    }
}
