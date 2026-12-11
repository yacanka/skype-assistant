using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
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
        private const string PreviewSender = @"[^:\n,]{1,256}?";
        private const string PreviewSeparator = @"[ \t]*,[ \t]*,[ \t]*";
        private const string PreviewTime = @"(?:[01]?\d|2[0-3]):[0-5]\d(?:[ \t]+(?:AM|PM))?";
        private const string NewMessagePrefix = "New message from ";
        // This Skype provider combines sender, body and time in one accessibility label.
        private static readonly Regex PreviewMessage = new Regex(
            @"^(?<sender>" + PreviewSender + "):" + PreviewSeparator +
            @"(?<body>(?:[^\n]|\n(?!" + PreviewSender + ":" + PreviewSeparator + @"))*?)" +
            PreviewSeparator + @"(?<time>" + PreviewTime + @")(?:[ \t]*,)?(?:[ \t]*\.)?[ \t]*$" +
            @"(?:\n[ \t]*\k<time>[ \t]*$)?",
            RegexOptions.Multiline | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex PreviewNotice = new Regex(
            @"^[ \t]*Güvenliğiniz için mesajlarınız kayıt altına alınmaktadır\.[ \t]*$(?:\n[ \t]*" + PreviewTime + @"[ \t]*$)?",
            RegexOptions.Multiline);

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

        internal static string ReadComplete(AutomationElement history, string selfDisplayName, string peer, Action verifyConversation,
            CancellationToken cancellation)
        {
            AutomationElement scrollScope;
            HistoryScroll scroll = FindHistoryScroll(history, true, out scrollScope);
            var cache = RowCache();
            Func<List<HistoryLine>> readPage = delegate
            {
                var page = new List<HistoryLine>();
                foreach (AutomationElement row in LatestRows(history, false).Reverse())
                {
                    cancellation.ThrowIfCancellationRequested();
                    if (scroll != null && !Visible(row))
                        continue;
                    Message message;
                    if (TryReadRow(row, cache, false, -1, out message) && message != null)
                    {
                        bool outgoing;
                        string line = TranscriptTail.FormatLine(message.Body, message.Speaker, message.Outgoing, selfDisplayName, peer, out outgoing);
                        page.Add(new HistoryLine(row, line));
                    }
                }
                return page;
            };
            List<HistoryLine> lines = scroll == null ? readPage() : scroll.Read(readPage, verifyConversation, cancellation);
            if (lines.Count == 0)
                throw new InvalidOperationException("Seçili konuşmada okunabilir bir yazılı ileti bulunamadı.");
            return String.Join("\r\n", lines.Select(line => line.Text));
        }

        // Used only for the explicitly requested, editable history preview.
        internal static string VisibleText(AutomationElement root, Action verifyConversation = null, bool knownHistory = false,
            CancellationToken cancellation = default(CancellationToken))
        {
            List<HistoryLine> lines;
            bool scoped = knownHistory;
            int visited = 0;
            if (verifyConversation == null)
                lines = TextPage(root, false, out visited);
            else
            {
                AutomationElement scope;
                HistoryScroll scroll = FindHistoryScroll(root, knownHistory, out scope);
                scoped |= scroll != null;
                lines = scroll == null ? TextPage(root, true, out visited) :
                    scroll.Read(() => TextPage(scope, true, out visited), verifyConversation, cancellation);
            }
            if (lines.Count == 0) throw new VisibleTextUnavailableException(root.Current.ClassName, visited);
            return FormatVisibleText(String.Join("\r\n", lines.Select(line => line.Text)), scoped);
        }

        private static HistoryScroll FindHistoryScroll(AutomationElement root, bool knownHistory, out AutomationElement scope)
        {
            scope = root;
            if (knownHistory)
            {
                HistoryScroll direct = HistoryScroll.Find(root, true);
                if (direct != null)
                    return direct;
            }

            var scrollControls = new OrCondition(Containers, SkypeCapture.Marker("NetUIListView"),
                new PropertyCondition(AutomationElement.IsScrollPatternAvailableProperty, true));
            int pid = root.Current.ProcessId;
            HistoryScroll found = null;
            foreach (AutomationElement item in root.FindAll(TreeScope.Element | TreeScope.Descendants, scrollControls))
            {
                var info = item.Current;
                if (info.ProcessId != pid || !Visible(item) || info.ControlType == ControlType.Edit)
                    continue;
                bool nativeList = info.ClassName == "NetUIListView";
                HistoryScroll scroll = HistoryScroll.Find(item, nativeList || item.FindFirst(TreeScope.Element, Containers) != null);
                if (scroll == null)
                    continue;
                int ignored;
                if (!knownHistory && !nativeList && !TextPage(item, false, out ignored).Any(line => HasMessageLabel(line.Text)))
                    continue;

                if (found != null && !DescendsFrom(item, scope))
                {
                    if (DescendsFrom(scope, item))
                        continue;
                    throw new HistoryScrollIncompleteException();
                }
                scope = item;
                found = scroll;
            }
            return found;
        }

        private static List<HistoryLine> TextPage(AutomationElement root, bool fullDocuments, out int visited)
        {
            visited = 0;
            var lines = new List<HistoryLine>();
            CollectText(root, root.Current.ProcessId, lines, false, fullDocuments, ref visited);
            return lines;
        }

        private static bool HasMessageLabel(string value)
        {
            return !String.IsNullOrEmpty(value) && PreviewMessage.IsMatch(NormalizeNewlines(value));
        }

        private static string NormalizeNewlines(string value)
        {
            return value.Replace("\r\n", "\n").Replace('\r', '\n');
        }

        private static string FormatVisibleText(string raw, bool scoped)
        {
            string text = NormalizeNewlines(raw);
            Match message = PreviewMessage.Match(text);
            if (!message.Success)
                return raw;

            var blocks = new List<string>();
            // Only the window-wide fallback can include the profile header before the first message.
            int end = scoped ? 0 : message.Index;
            while (message.Success)
            {
                AppendUnwrappedText(blocks, text.Substring(end, message.Index - end));
                string sender = message.Groups["sender"].Value.Trim();
                if (sender.StartsWith(NewMessagePrefix, StringComparison.OrdinalIgnoreCase))
                    sender = sender.Substring(NewMessagePrefix.Length).TrimStart();
                blocks.Add("[" + message.Groups["time"].Value + "] " + sender + ": " + message.Groups["body"].Value.Trim());

                end = message.Index + message.Length;
                message = message.NextMatch();
            }
            AppendUnwrappedText(blocks, text.Substring(end));
            return String.Join("\n\n", blocks).Replace("\n", "\r\n");
        }

        private static void AppendUnwrappedText(List<string> blocks, string unwrapped)
        {
            string remainder = PreviewNotice.Replace(unwrapped, "").Trim();
            if (remainder.Length > 0)
                blocks.Add(remainder);
        }

        private static void CollectText(AutomationElement node, int pid, List<HistoryLine> lines, bool inNetList,
            bool fullDocuments, ref int visited)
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
                var ranges = fullDocuments ? new[] { doc.DocumentRange } : doc.GetVisibleRanges();
                foreach (var range in ranges)
                {
                    string value = range.GetText(-1);
                    if (!String.IsNullOrWhiteSpace(value)) lines.Add(new HistoryLine(node, value));
                }
                return;
            }
            if (type == ControlType.Text && Visible(node) && !String.IsNullOrWhiteSpace(info.Name))
            {
                lines.Add(new HistoryLine(node, info.Name));
                return;
            }
            bool listRow = type == ControlType.ListItem || (inNetList && type == ControlType.DataItem);
            if (listRow && HasMessageLabel(info.Name) && Visible(node))
            {
                lines.Add(new HistoryLine(node, info.Name));
                return;
            }
            int count = lines.Count;
            // Office providers can expose text leaves only in the raw accessibility tree.
            var walker = TreeWalker.RawViewWalker;
            for (var child = walker.GetFirstChild(node); child != null; child = walker.GetNextSibling(child))
                CollectText(child, pid, lines, inNetList, fullDocuments, ref visited);
            if (count == lines.Count && listRow && Visible(node) && !String.IsNullOrWhiteSpace(info.Name))
                lines.Add(new HistoryLine(node, info.Name));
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
            var cache = RowCache();
            AutomationElement lastRow = null;
            var rowIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (AutomationElement row in LatestRows(history, newestOnly))
            {
                if (lastRow == null)
                    lastRow = row;
                Message message;
                if (!TryReadRow(row, cache, minimized, TranscriptTail.CharacterLimit + 1, out message))
                    return null;
                if (message == null)
                    continue;
                bool self;
                int previousCount = transcript.Count;
                bool more = transcript.AddEarlier(message.Body, message.Speaker, message.Outgoing, selfDisplayName, out self);
                if (watch && previousCount != transcript.Count)
                {
                    string rowId = SkypeCapture.RuntimeKey(row);
                    if (!rowIds.Add(rowId))
                        throw UnsupportedRow();
                    string name = message.Speaker ?? "";
                    string id = rowId + "|" + (self ? "1" : "0") + "|" + name.Length + "|" + name + message.Body;
                    messages.Add(new WatchMessage(id, message.Body, self));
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

        private sealed class Message
        {
            internal readonly string Body;
            internal readonly string Speaker;
            internal readonly bool? Outgoing;

            internal Message(string body, string speaker, bool? outgoing)
            {
                Body = body;
                Speaker = speaker;
                Outgoing = outgoing;
            }
        }

        private static CacheRequest RowCache()
        {
            var cache = new CacheRequest();
            cache.Add(AutomationElement.AutomationIdProperty);
            cache.Add(AutomationElement.ClassNameProperty);
            cache.Add(AutomationElement.NameProperty);
            cache.Add(AutomationElement.IsOffscreenProperty);
            cache.Add(AutomationElement.BoundingRectangleProperty);
            return cache;
        }

        private static bool TryReadRow(AutomationElement row, CacheRequest cache, bool minimized, int maxBody, out Message message)
        {
            message = null;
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
                return true;
            if (minimized && (bodyElement == null || unfinished))
                return false;
            if (bodyElement == null)
                throw UnsupportedRow();
            if (unfinished)
                throw new InvalidOperationException("Konuşmada tamamlanmamış bir ileti var. Uzun iletiyi genişletin veya gönderimin bitmesini bekleyin.");
            if (sent && received)
                throw TranscriptTail.UnknownAuthor();
            message = new Message(ReadBody(bodyElement, maxBody), speaker, sent || received ? (bool?)sent : null);
            return true;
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

        private static string ReadBody(AutomationElement element, int maxBody)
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
                return ((TextPattern)pattern).DocumentRange.GetText(maxBody);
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
