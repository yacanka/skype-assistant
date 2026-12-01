using System;
using System.Collections.Generic;

namespace SkypeAssistant
{
    internal sealed class IncomingMessages
    {
        private string conversationKey;
        private WatchMessage[] previous;

        internal void Reset()
        {
            conversationKey = null;
            previous = null;
        }

        internal bool Observe(WatchReading current)
        {
            if (current == null || String.IsNullOrWhiteSpace(current.ConversationKey) ||
                !HasReliableRows(current.Messages))
            {
                Reset();
                return false;
            }

            WatchMessage[] rows = current.Messages;
            bool sameChat = conversationKey == current.ConversationKey;
            if (sameChat && previous.Length > 0)
            {
                if (rows.Length == 0)
                    return false;
                int oldPosition = IndexOf(previous, rows[rows.Length - 1].Id);
                if (oldPosition >= 0 && oldPosition < previous.Length - 1)
                    return false;
            }

            bool incoming = sameChat && rows.Length > 0 && !rows[rows.Length - 1].Outgoing &&
                (previous.Length == 0 || IsAppend(previous, rows));
            conversationKey = current.ConversationKey;
            previous = (WatchMessage[])rows.Clone();
            return incoming;
        }

        private static bool HasReliableRows(WatchMessage[] rows)
        {
            if (rows == null)
                return false;
            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (WatchMessage row in rows)
                if (row == null || String.IsNullOrWhiteSpace(row.Id) || String.IsNullOrWhiteSpace(row.Text) ||
                    !ids.Add(row.Id))
                    return false;
            return true;
        }

        private static int IndexOf(WatchMessage[] rows, string id)
        {
            return Array.FindIndex(rows, row => row.Id == id);
        }

        private static bool IsAppend(WatchMessage[] before, WatchMessage[] after)
        {
            int anchor = IndexOf(after, before[before.Length - 1].Id);
            if (anchor < 0 || anchor == after.Length - 1)
                return false;
            for (int i = before.Length - 1, j = anchor; i >= 0 && j >= 0; i--, j--)
            {
                WatchMessage left = before[i];
                WatchMessage right = after[j];
                if (left.Id != right.Id || left.Text != right.Text || left.Outgoing != right.Outgoing)
                    return false;
            }
            for (int i = anchor + 1; i < after.Length; i++)
                if (IndexOf(before, after[i].Id) >= 0)
                    return false;
            return true;
        }
    }
}
