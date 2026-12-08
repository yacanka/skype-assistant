using System;

namespace SkypeAssistant
{
    internal sealed class WatchMessage
    {
        internal readonly string Id;
        internal readonly string Text;
        internal readonly bool Outgoing;

        internal WatchMessage(string id, string text, bool outgoing)
        {
            Id = id;
            Text = text;
            Outgoing = outgoing;
        }
    }

    internal sealed class WatchReading
    {
        internal static readonly WatchReading RetryObservation = new WatchReading(null, null, null, null);
        internal static readonly WatchReading InactiveConversation = new WatchReading(null, null, null, null);
        internal readonly string ConversationKey;
        internal readonly string Title;
        internal readonly string Transcript;
        internal readonly WatchMessage[] Messages;
        internal readonly IntPtr Window;

        internal WatchReading(string conversationKey, string title, string transcript, WatchMessage[] messages,
            IntPtr window = default(IntPtr))
        {
            ConversationKey = conversationKey;
            Title = title;
            Transcript = transcript;
            Messages = messages;
            Window = window;
        }
    }
}
