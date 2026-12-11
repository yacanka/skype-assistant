using System;
using System.Collections.Generic;

namespace SkypeAssistant
{
    internal sealed class ChatSnapshot
    {
        internal readonly string Title;
        internal readonly string Transcript;
        internal readonly bool NeedsReview;
        internal readonly bool HistoryIncomplete;

        internal ChatSnapshot(string title, string transcript, bool needsReview = false, bool historyIncomplete = false)
        {
            Title = title;
            Transcript = transcript;
            NeedsReview = needsReview;
            HistoryIncomplete = historyIncomplete;
        }
    }

    internal sealed class TranscriptTail
    {
        internal const int MessageLimit = 20;
        internal const int CharacterLimit = 8000;
        private readonly List<string> latestFirst = new List<string>();
        private readonly string peer;
        private int length;

        internal TranscriptTail(string peer = null)
        {
            this.peer = peer;
        }

        internal bool AddEarlier(string body, string author, bool? outgoing, string selfDisplayName)
        {
            bool self;
            return AddEarlier(body, author, outgoing, selfDisplayName, out self);
        }

        internal int Count { get { return latestFirst.Count; } }

        internal bool AddEarlier(string body, string author, bool? outgoing, string selfDisplayName, out bool self)
        {
            string line = FormatLine(body, author, outgoing, selfDisplayName, peer, out self);
            int addition = line.Length + (latestFirst.Count == 0 ? 0 : 2);
            if (addition > CharacterLimit - length)
            {
                if (latestFirst.Count == 0)
                    throw new InvalidOperationException("Son ileti 8.000 karakterlik bağlama tam olarak sığmıyor.");
                return false;
            }
            latestFirst.Add(line);
            length += addition;
            return latestFirst.Count < MessageLimit && length < CharacterLimit;
        }

        internal static string FormatLine(string body, string author, bool? outgoing, string selfDisplayName, string peer,
            out bool self)
        {
            if (String.IsNullOrWhiteSpace(body))
                throw new InvalidOperationException("Skype bir iletinin tam metnini sunmadı.");

            author = (author ?? "").Trim();
            selfDisplayName = (selfDisplayName ?? "").Trim();
            if (author.Length > 256 || author.IndexOfAny(new[] { '\r', '\n' }) >= 0)
                throw UnknownAuthor();
            bool nameMatches = String.Equals(author, selfDisplayName, StringComparison.Ordinal);
            if (!outgoing.HasValue)
            {
                if (String.IsNullOrWhiteSpace(peer) || selfDisplayName.Length == 0 || selfDisplayName == peer ||
                    author.Length == 0 || (!nameMatches && author != peer))
                    throw UnknownAuthor();
            }
            self = outgoing ?? nameMatches;
            if (!self && author.Length == 0 && !String.IsNullOrWhiteSpace(peer))
                author = peer;
            if (!self && author.Length == 0)
                throw UnknownAuthor();

            string speaker = self ? "Ben" : "Karşı taraf";
            if (author.Length > 0)
                speaker += " (" + author + ")";
            return speaker + ": " + body;
        }

        internal string Finish()
        {
            if (latestFirst.Count == 0)
                throw new InvalidOperationException("Seçili konuşmada okunabilir bir yazılı ileti bulunamadı.");
            string[] lines = latestFirst.ToArray();
            Array.Reverse(lines);
            return String.Join("\r\n", lines);
        }

        internal static InvalidOperationException UnknownAuthor()
        {
            return new InvalidOperationException("Skype iletinin gönderenini güvenilir biçimde belirtmedi. Skype görünen adınızı Tercihler'den ayarlayıp yeniden deneyin.");
        }
    }
}
