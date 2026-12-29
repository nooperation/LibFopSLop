using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>What makes a sound when it arrives: the official PlaySound* settings of the Chat preferences.</summary>
    [Flags]
    public enum MessageSounds
    {
        None = 0,
        FriendMessage = 1,
        OtherMessage = 2,
        GroupChat = 4,
        Conference = 8,
        NearbyChat = 16,
        ObjectChat = 32,
        ItemOffer = 64,
        TeleportOffer = 128,
        VoiceCall = 256,
        All = 511,
    }

    public static class MessageSoundRules
    {
        /// <summary>The setting a chat line belongs to (<c>on_new_message</c>, llimview.cpp:225-277).</summary>
        public static MessageSounds For(ConversationKind conversation, ChatSenderKind sender, bool isFriend) => (conversation, sender) switch
        {
            (_, ChatSenderKind.System) => MessageSounds.None,
            (ConversationKind.Nearby, ChatSenderKind.Object) => MessageSounds.ObjectChat,
            (ConversationKind.Nearby, _) => MessageSounds.NearbyChat,
            (ConversationKind.Direct, _) => isFriend ? MessageSounds.FriendMessage : MessageSounds.OtherMessage,
            (ConversationKind.Group, _) => MessageSounds.GroupChat,
            (ConversationKind.Conference, _) => MessageSounds.Conference,
            _ => MessageSounds.None,
        };
    }
}
