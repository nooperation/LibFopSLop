namespace LibFopSLop.Avalonia.Services
{
    public static class OpenChatList
    {
        /// <summary>
        /// Notes an open chat. A known one keeps its place and takes the new title. Each account keeps its latest
        /// <paramref name="most"/>. False when nothing changed.
        /// </summary>
        public static bool Add(List<PinnedChat> chats, PinnedChat chat, int most)
        {
            var known = chats.FindIndex(other => other.AccountId == chat.AccountId && other.TargetId == chat.TargetId && other.IsGroup == chat.IsGroup);
            if (known >= 0)
            {
                if (chats[known] == chat)
                {
                    return false;
                }

                chats[known] = chat;
                return true;
            }

            chats.Add(chat);
            if (chats.Count(other => other.AccountId == chat.AccountId) > most)
            {
                chats.RemoveAt(chats.FindIndex(other => other.AccountId == chat.AccountId));
            }

            return true;
        }
    }
}
