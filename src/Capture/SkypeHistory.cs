using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Automation;

namespace SkypeAssistant
{
    internal static class SkypeHistory
    {
        private static readonly string[] Rows = { "ChatDisplayRow", "ChatListViewItem", "TextItemSent", "TextItemReceived" };
        private static readonly string[] Dividers = { "DateHeaderItem", "DateHeaderDisplayLabel", "UnreadSeparatorItem", "GetMoreHistory" };
        private static readonly Condition History = SkypeCapture.Marker("ChatHistoryListViewId", "ChatDisplayListId", "ChatHistoryDisplayVirtualListView");
        private static readonly Condition Row = new OrCondition(
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ListItem),
            SkypeCapture.Marker(Rows), SkypeCapture.Marker(Dividers));
        private static readonly Condition Author = SkypeCapture.Marker("idAuthorName_Automation", "idAuthorName");
        private static readonly Condition Body = SkypeCapture.Marker("idMessage-MessageItem", "idMessage-StoryItem");
        private static readonly Condition Sent = SkypeCapture.Marker("TextItemSent");
        private static readonly Condition Received = SkypeCapture.Marker("TextItemReceived");
        private static readonly Condition Divider = SkypeCapture.Marker(Dividers);
        private static readonly Condition Unsent = SkypeCapture.Marker("idSendingIcon", "SendFailedIcon", "ErrorLabel", "idReadMoreLink-Original");

        internal static AutomationElement Locate(AutomationElement root, int pid)
        {
            AutomationElement leaf = null;
            foreach (AutomationElement candidate in root.FindAll(TreeScope.Descendants, History))
            {
                if (candidate.Current.ProcessId != pid || !Visible(candidate))
                    continue;
                if (leaf == null || DescendsFrom(candidate, leaf))
                    leaf = candidate;
                else if (!DescendsFrom(leaf, candidate))
                    throw new InvalidOperationException("Bu pencerede birden fazla sohbet geçmişi görünüyor. İstenen sohbeti ayrı pencerede açın.");
            }
            if (leaf == null)
                throw new InvalidOperationException("Skype'ın etkin sohbet geçmişi tanınmadı. Yazışma bölümünü açıp yeniden deneyin.");
            return leaf;
        }

        internal static string Read(AutomationElement history, string selfDisplayName, string peer)
        {
            RequireLatest(history);
            AutomationElementCollection rows = history.FindAll(TreeScope.Descendants, Row);
            var transcript = new TranscriptTail(peer);
            for (int i = rows.Count - 1; i >= 0; i--)
            {
                AutomationElement row = rows[i];
                if (NestedRow(row, history))
                    continue;
                AutomationElementCollection bodies = row.FindAll(TreeScope.Element | TreeScope.Descendants, Body);
                if (bodies.Count == 0 && Contains(row, Divider))
                    continue;
                if (bodies.Count != 1)
                    throw new InvalidOperationException("Skype bir iletiyi tek bir tam metin olarak sunmadı. Bu konuşmadaki öğe türü desteklenmiyor.");

                foreach (AutomationElement state in row.FindAll(TreeScope.Descendants, Unsent))
                {
                    if (Visible(state))
                        throw new InvalidOperationException("Konuşmada tamamlanmamış bir ileti var. Uzun iletiyi genişletin veya gönderimin bitmesini bekleyin.");
                }
                bool sent = Contains(row, Sent);
                bool received = Contains(row, Received);
                if (sent && received)
                    throw TranscriptTail.UnknownAuthor();
                bool? outgoing = sent || received ? (bool?)sent : null;
                string body = ReadBody(bodies[0]);
                string speaker = ReadAuthor(row);
                if (!transcript.AddEarlier(body, speaker, outgoing, selfDisplayName))
                    break;
            }
            RequireLatest(history);
            return transcript.Finish();
        }

        private static string ReadAuthor(AutomationElement row)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (AutomationElement label in row.FindAll(TreeScope.Descendants, Author))
            {
                string name = label.Current.Name;
                if (!String.IsNullOrWhiteSpace(name))
                    names.Add(name.Trim());
            }
            if (names.Count > 1)
                throw TranscriptTail.UnknownAuthor();
            return names.FirstOrDefault();
        }

        private static string ReadBody(AutomationElement element)
        {
            if (element.Current.IsPassword || element.Current.ControlType == ControlType.Edit)
                throw new InvalidOperationException("Skype ileti metnini salt okunur olarak ayırt etmedi.");
            object pattern;
            if (element.TryGetCurrentPattern(ValuePattern.Pattern, out pattern))
            {
                ValuePattern.ValuePatternInformation value = ((ValuePattern)pattern).Current;
                if (!value.IsReadOnly)
                    throw new InvalidOperationException("Skype ileti metnini salt okunur olarak ayırt etmedi.");
                if (!String.IsNullOrWhiteSpace(value.Value))
                    return value.Value;
            }
            if (element.TryGetCurrentPattern(TextPattern.Pattern, out pattern))
                return ((TextPattern)pattern).DocumentRange.GetText(TranscriptTail.CharacterLimit + 1);
            if (element.Current.ControlType == ControlType.Text)
                return element.Current.Name;
            throw new InvalidOperationException("Skype bir iletinin tam metnini erişilebilirlik arayüzüne sunmadı.");
        }

        private static void RequireLatest(AutomationElement history)
        {
            object raw;
            if (history.TryGetCurrentPattern(ScrollPattern.Pattern, out raw))
            {
                ScrollPattern.ScrollPatternInformation scroll = ((ScrollPattern)raw).Current;
                if (scroll.VerticallyScrollable && scroll.VerticalScrollPercent < 99.999)
                    throw ScrollToEnd();
            }
            foreach (AutomationElement bar in history.FindAll(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ScrollBar)))
            {
                if (bar.Current.Orientation != OrientationType.Vertical || !Visible(bar))
                    continue;
                if (!bar.TryGetCurrentPattern(RangeValuePattern.Pattern, out raw))
                {
                    if (!history.TryGetCurrentPattern(ScrollPattern.Pattern, out raw))
                        throw ScrollToEnd();
                    continue;
                }
                RangeValuePattern.RangeValuePatternInformation value = ((RangeValuePattern)raw).Current;
                if (value.Value < value.Maximum - 0.001)
                    throw ScrollToEnd();
            }
        }

        private static InvalidOperationException ScrollToEnd()
        {
            return new InvalidOperationException("Son ileti görünmüyor. Skype konuşmasını en alta kaydırıp yeniden deneyin.");
        }

        private static bool NestedRow(AutomationElement row, AutomationElement history)
        {
            var walker = TreeWalker.RawViewWalker;
            for (AutomationElement parent = walker.GetParent(row); parent != null; parent = walker.GetParent(parent))
            {
                if (Automation.Compare(parent, history))
                    return false;
                var info = parent.Current;
                if (info.ControlType == ControlType.ListItem || Rows.Contains(info.AutomationId) ||
                    Rows.Contains(info.ClassName) || Dividers.Contains(info.AutomationId) || Dividers.Contains(info.ClassName))
                    return true;
            }
            throw new InvalidOperationException("Skype sohbet geçmişi okuma sırasında değişti.");
        }

        private static bool DescendsFrom(AutomationElement child, AutomationElement ancestor)
        {
            var walker = TreeWalker.RawViewWalker;
            for (AutomationElement item = walker.GetParent(child); item != null; item = walker.GetParent(item))
                if (Automation.Compare(item, ancestor))
                    return true;
            return false;
        }

        private static bool Contains(AutomationElement root, Condition condition)
        {
            return root.FindFirst(TreeScope.Element | TreeScope.Descendants, condition) != null;
        }

        private static bool Visible(AutomationElement element)
        {
            var info = element.Current;
            var rect = info.BoundingRectangle;
            return !info.IsOffscreen && !rect.IsEmpty && rect.Width > 0 && rect.Height > 0;
        }
    }
}
