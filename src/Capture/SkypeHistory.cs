using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Automation;

namespace SkypeAssistant
{
    internal sealed class HistoryNotFoundException : InvalidOperationException
    {
        internal HistoryNotFoundException(string detail) : base("Skype'ın etkin sohbet geçmişi tanınmadı." + detail) { }
    }

    internal sealed class VisibleTextUnavailableException : InvalidOperationException
    {
        internal VisibleTextUnavailableException(string rootClass, int visited)
            : base(String.Format("Skype görünür sohbet metni sunmadı. İncelenen öğe: {0}. Kök denetim: {1}.", visited, rootClass)) { }
    }

    internal static class SkypeHistory
    {
        private static readonly string[] Rows = { "ChatDisplayRow", "ChatListViewItem", "TextItemSent", "TextItemReceived" };
        private static readonly string[] Dividers = { "DateHeaderItem", "DateHeaderDisplayLabel", "UnreadSeparatorItem", "GetMoreHistory" };
        private static readonly Condition History = SkypeCapture.Marker("ChatHistoryListViewId", "ChatDisplayListId", "ChatHistoryDisplayVirtualListView");
        private static readonly Condition Row = new OrCondition(
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ListItem),
            SkypeCapture.Marker(Rows), SkypeCapture.Marker(Dividers));
        private static readonly string[] Author = { "idAuthorName_Automation", "idAuthorName" };
        private static readonly string[] Body = { "idMessage-MessageItem", "idMessage-StoryItem" };
        private static readonly string[] Unsent = { "idSendingIcon", "SendFailedIcon", "ErrorLabel", "idReadMoreLink-Original" };
        private static readonly Condition Details = SkypeCapture.Marker(Author.Concat(Body).Concat(Unsent)
            .Concat(Dividers).Concat(new[] { "TextItemSent", "TextItemReceived" }).ToArray());
        private static readonly TreeWalker RowParents = new TreeWalker(new OrCondition(History, Row));
        private static readonly Condition Containers = new OrCondition(
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.List),
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Document),
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.DataGrid));
        private static readonly TreeWalker MessageParents = new TreeWalker(new OrCondition(Containers, Row, History));
        private static readonly Condition MessageBody = SkypeCapture.Marker(Body);

        internal static AutomationElement Locate(AutomationElement root, int pid, bool minimized = false, bool diagnosing = false)
        {
            AutomationElement leaf = null;
            foreach (AutomationElement candidate in root.FindAll(TreeScope.Descendants, History))
            {
                if (candidate.Current.ProcessId != pid || (!minimized && !Visible(candidate)))
                    continue;
                if (leaf == null || DescendsFrom(candidate, leaf))
                    leaf = candidate;
                else if (!DescendsFrom(leaf, candidate))
                    throw new InvalidOperationException("Bu pencerede birden fazla sohbet geçmişi görünüyor. İstenen sohbeti ayrı pencerede açın.");
            }
            if (leaf != null)
                return leaf;

            var controls = new SortedSet<string>();
            foreach (AutomationElement candidate in root.FindAll(TreeScope.Element | TreeScope.Descendants, Containers))
            {
                if (candidate.Current.ProcessId != pid || (!minimized && !Visible(candidate)))
                    continue;
                if (diagnosing)
                    controls.Add(candidate.Current.ControlType.ProgrammaticName.Replace("ControlType.", "") + "/" + candidate.Current.ClassName);
                if (candidate.FindFirst(TreeScope.Descendants, MessageBody) == null)
                    continue;
                // A generic list can also contain contacts or tabs. Require a Skype
                // message body inside a row belonging to this specific container.
                for (var row = MessageParents.GetLastChild(candidate); row != null; row = MessageParents.GetPreviousSibling(row))
                {
                    if (row.FindFirst(TreeScope.Element, Row) == null ||
                        row.Current.ProcessId != pid || (!minimized && !Visible(row)))
                        continue;
                    var body = row.FindFirst(TreeScope.Descendants, MessageBody);
                    if (body == null || body.Current.ProcessId != pid || (!minimized && !Visible(body)) ||
                        !Automation.Compare(MessageParents.GetParent(body), row))
                        continue;
                    if (leaf != null)
                        throw new InvalidOperationException("Bu pencerede birden fazla sohbet geçmişi görünüyor. İstenen sohbeti ayrı pencerede açın.");
                    leaf = candidate;
                    break;
                }
            }
            if (leaf != null)
                return leaf;
            if (diagnosing && controls.Count == 0)
            {
                var panes = new OrCondition(
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Pane),
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Custom),
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit));
                foreach (AutomationElement pane in root.FindAll(TreeScope.Descendants, panes))
                    if (pane.Current.ProcessId == pid && Visible(pane))
                        controls.Add(pane.Current.ControlType.ProgrammaticName.Replace("ControlType.", "") + "/" + pane.Current.ClassName);
            }
            string detail = diagnosing ? " Görünür denetimler: " +
                (controls.Count == 0 ? "yok" : String.Join(", ", controls.Take(10))) + "." : "";
            throw new HistoryNotFoundException(detail);
        }

        internal static string Read(AutomationElement history, string selfDisplayName, string peer)
        {
            return ReadTail(history, selfDisplayName, peer, null, false);
        }

        // Used only for the explicitly requested, editable history preview.
        internal static string VisibleText(AutomationElement root)
        {
            var lines = new List<string>();
            int visited = 0;
            CollectText(root, root.Current.ProcessId, lines, false, ref visited);
            if (lines.Count == 0) throw new VisibleTextUnavailableException(root.Current.ClassName, visited);
            return String.Join("\r\n", lines);
        }

        private static void CollectText(AutomationElement node, int pid, List<string> lines, bool inNetList, ref int visited)
        {
            visited++;
            var info = node.Current;
            var type = info.ControlType;
            inNetList |= info.ClassName == "NetUIListView";
            if (info.ProcessId != pid || info.IsOffscreen || info.IsPassword ||
                type == ControlType.Button || type == ControlType.ToolBar ||
                type == ControlType.Menu || info.AutomationId == "idTablistViewItem" || info.ClassName == "TabListItem") return;
            object raw;
            if (type == ControlType.TabItem && (!node.TryGetCurrentPattern(SelectionItemPattern.Pattern, out raw) ||
                !((SelectionItemPattern)raw).Current.IsSelected)) return;
            if (type == ControlType.Edit && (!node.TryGetCurrentPattern(ValuePattern.Pattern, out raw) ||
                !((ValuePattern)raw).Current.IsReadOnly)) return;
            if ((type == ControlType.Document || type == ControlType.Edit) && node.TryGetCurrentPattern(TextPattern.Pattern, out raw))
            {
                var doc = (TextPattern)raw;
                if (type == ControlType.Document && !Object.Equals(doc.DocumentRange.GetAttributeValue(TextPattern.IsReadOnlyAttribute), true)) return;
                foreach (var range in doc.GetVisibleRanges())
                {
                    string value = range.GetText(-1);
                    if (!String.IsNullOrWhiteSpace(value)) lines.Add(value);
                }
                return;
            }
            if (type == ControlType.Text && Visible(node) && !String.IsNullOrWhiteSpace(info.Name))
            {
                lines.Add(info.Name);
                return;
            }
            int count = lines.Count;
            // Office providers can expose text leaves only in the raw accessibility tree.
            var walker = TreeWalker.RawViewWalker;
            for (var child = walker.GetFirstChild(node); child != null; child = walker.GetNextSibling(child))
                CollectText(child, pid, lines, inNetList, ref visited);
            if (count == lines.Count && (type == ControlType.ListItem || (inNetList && type == ControlType.DataItem)) &&
                Visible(node) && !String.IsNullOrWhiteSpace(info.Name))
                lines.Add(info.Name);
        }

        internal static WatchReading ReadForWatch(AutomationElement history, string selfDisplayName, string peer, string key,
            string title, bool minimized = false, IntPtr window = default(IntPtr))
        {
            var messages = new List<WatchMessage>();
            string text = ReadTail(history, selfDisplayName, peer, messages, minimized);
            if (text == null || !StillLatest(history, selfDisplayName, peer, messages.FirstOrDefault(), minimized))
                return WatchReading.RetryObservation;
            messages.Reverse();
            return new WatchReading(key, title, text, messages.ToArray(), window);
        }

        internal static bool StillLatest(AutomationElement history, string selfDisplayName, string peer, WatchMessage expected, bool minimized)
        {
            var newest = new List<WatchMessage>(1);
            string verified = ReadTail(history, selfDisplayName, peer, newest, minimized, true);
            if (verified == null || newest.Count == 0)
                return verified != null && expected == null;
            return expected != null && newest[0].Id == expected.Id;
        }

        private static IEnumerable<AutomationElement> LatestRows(AutomationElement history, bool newestOnly)
        {
            var parents = history.FindFirst(TreeScope.Element, History) != null ? RowParents : MessageParents;
            if (newestOnly)
            {
                for (var row = parents.GetLastChild(history); row != null; row = parents.GetPreviousSibling(row))
                {
                    if ((parents == MessageParents && row.FindFirst(TreeScope.Element, Row) == null) ||
                        NestedRow(row, history, parents))
                        throw UnsupportedRow();
                    yield return row;
                }
            }
            else
            {
                AutomationElementCollection rows = history.FindAll(TreeScope.Descendants, Row);
                for (int i = rows.Count - 1; i >= 0; i--)
                    if (!NestedRow(rows[i], history, parents))
                        yield return rows[i];
            }
        }

        private static string ReadTail(AutomationElement history, string selfDisplayName, string peer, List<WatchMessage> messages,
            bool minimized, bool newestOnly = false)
        {
            bool watch = messages != null;
            bool scrollKnown = newestOnly || RequireLatest(history, watch, minimized);
            var transcript = new TranscriptTail(peer);
            var cache = new CacheRequest();
            cache.Add(AutomationElement.AutomationIdProperty);
            cache.Add(AutomationElement.ClassNameProperty);
            cache.Add(AutomationElement.NameProperty);
            cache.Add(AutomationElement.IsOffscreenProperty);
            cache.Add(AutomationElement.BoundingRectangleProperty);
            AutomationElement lastRow = null;
            var rowIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (AutomationElement row in LatestRows(history, newestOnly))
            {
                if (lastRow == null)
                    lastRow = row;
                AutomationElementCollection details;
                using (cache.Activate())
                    details = row.FindAll(TreeScope.Element | TreeScope.Descendants, Details);
                AutomationElement bodyElement = null;
                string speaker = null;
                bool divider = false, sent = false, received = false, unfinished = false;
                foreach (AutomationElement element in details)
                {
                    var info = element.Cached;
                    string id = info.AutomationId, kind = info.ClassName;
                    if (Body.Contains(id) || Body.Contains(kind))
                    {
                        if (bodyElement != null)
                            throw UnsupportedRow();
                        bodyElement = element;
                    }
                    if ((Author.Contains(id) || Author.Contains(kind)) && !String.IsNullOrWhiteSpace(info.Name))
                    {
                        string name = info.Name.Trim();
                        if (speaker != null && speaker != name)
                            throw TranscriptTail.UnknownAuthor();
                        speaker = name;
                    }
                    if (Unsent.Contains(id) || Unsent.Contains(kind))
                    {
                        var rect = info.BoundingRectangle;
                        unfinished |= minimized || (!info.IsOffscreen && !rect.IsEmpty && rect.Width > 0 && rect.Height > 0);
                    }
                    divider |= Dividers.Contains(id) || Dividers.Contains(kind);
                    sent |= id == "TextItemSent" || kind == "TextItemSent";
                    received |= id == "TextItemReceived" || kind == "TextItemReceived";
                }
                if (bodyElement == null && divider)
                    continue;
                if (bodyElement == null && minimized)
                    return null;
                if (bodyElement == null)
                    throw UnsupportedRow();
                if (unfinished && minimized)
                    return null;
                if (unfinished)
                    throw new InvalidOperationException("Konuşmada tamamlanmamış bir ileti var. Uzun iletiyi genişletin veya gönderimin bitmesini bekleyin.");
                if (sent && received)
                    throw TranscriptTail.UnknownAuthor();
                bool? outgoing = sent || received ? (bool?)sent : null;
                string body = ReadBody(bodyElement);
                bool self;
                int previousCount = transcript.Count;
                bool more = transcript.AddEarlier(body, speaker, outgoing, selfDisplayName, out self);
                if (watch && previousCount != transcript.Count)
                {
                    string rowId = SkypeCapture.RuntimeKey(row);
                    if (!rowIds.Add(rowId))
                        throw UnsupportedRow();
                    string name = speaker ?? "";
                    string id = rowId + "|" + (self ? "1" : "0") + "|" + name.Length + "|" + name + body;
                    messages.Add(new WatchMessage(id, body, self));
                }
                if (!more || newestOnly)
                    break;
            }
            bool stillKnown = RequireLatest(history, watch, minimized);
            if (watch && transcript.Count == 0)
            {
                if (!ConfirmedEmpty(history))
                {
                    if (minimized && lastRow == null)
                        return null;
                    throw UnsupportedRow();
                }
                return "";
            }
            if (watch && (!scrollKnown || !stillKnown))
            {
                object raw;
                if (lastRow == null || (!minimized && !Visible(lastRow)) ||
                    !history.TryGetCurrentPattern(ItemContainerPattern.Pattern, out raw))
                {
                    if (minimized)
                        return null;
                    throw ScrollToEnd();
                }
                if (((ItemContainerPattern)raw).FindItemByProperty(lastRow, null, null) != null)
                    throw ScrollToEnd();
            }
            return transcript.Finish();
        }

        private static bool ConfirmedEmpty(AutomationElement history)
        {
            object raw;
            if (history.TryGetCurrentPattern(ItemContainerPattern.Pattern, out raw))
                return ((ItemContainerPattern)raw).FindItemByProperty(null, null, null) == null;
            if (history.TryGetCurrentPattern(GridPattern.Pattern, out raw))
                return ((GridPattern)raw).Current.RowCount == 0;
            return false;
        }

        private static InvalidOperationException UnsupportedRow()
        {
            return new InvalidOperationException("Skype bir iletiyi tek bir tam metin olarak sunmadı. Bu konuşmadaki öğe türü desteklenmiyor.");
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

        private static bool RequireLatest(AutomationElement history, bool watch, bool minimized)
        {
            object raw;
            bool hasScroll = history.TryGetCurrentPattern(ScrollPattern.Pattern, out raw);
            bool known = hasScroll;
            if (hasScroll)
            {
                ScrollPattern.ScrollPatternInformation scroll = ((ScrollPattern)raw).Current;
                if (scroll.VerticallyScrollable)
                {
                    double percent = scroll.VerticalScrollPercent;
                    if (minimized && (Double.IsNaN(percent) || percent < 0))
                        known = false;
                    else if (!(percent >= (watch ? 100 : 99.999)))
                        throw ScrollToEnd();
                }
                if (minimized && !scroll.VerticallyScrollable)
                    known = false;
            }
            foreach (AutomationElement bar in history.FindAll(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ScrollBar)))
            {
                if (bar.Current.Orientation != OrientationType.Vertical || !Visible(bar))
                    continue;
                if (!bar.TryGetCurrentPattern(RangeValuePattern.Pattern, out raw))
                {
                    if (!hasScroll)
                        throw ScrollToEnd();
                    continue;
                }
                RangeValuePattern.RangeValuePatternInformation value = ((RangeValuePattern)raw).Current;
                if (!(value.Value >= value.Maximum - (watch ? 0 : 0.001)))
                    throw ScrollToEnd();
                known = true;
            }
            return known;
        }

        private static InvalidOperationException ScrollToEnd()
        {
            return new InvalidOperationException("Son ileti görünmüyor. Skype konuşmasını en alta kaydırıp yeniden deneyin.");
        }

        private static bool NestedRow(AutomationElement row, AutomationElement history, TreeWalker parents)
        {
            AutomationElement parent = parents.GetParent(row);
            if (parent == null)
                throw new InvalidOperationException("Skype sohbet geçmişi okuma sırasında değişti.");
            return !Automation.Compare(parent, history);
        }

        private static bool DescendsFrom(AutomationElement child, AutomationElement ancestor)
        {
            var walker = TreeWalker.RawViewWalker;
            for (AutomationElement item = walker.GetParent(child); item != null; item = walker.GetParent(item))
                if (Automation.Compare(item, ancestor))
                    return true;
            return false;
        }

        private static bool Visible(AutomationElement element)
        {
            var info = element.Current;
            var rect = info.BoundingRectangle;
            return !info.IsOffscreen && !rect.IsEmpty && rect.Width > 0 && rect.Height > 0;
        }
    }
}
