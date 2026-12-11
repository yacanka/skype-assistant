using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Automation;

namespace SkypeAssistant
{
    internal static class SkypeCapture
    {
        private const string ConversationClass = "LyncConversationWindowClass";
        private const string TabHostClass = "LyncTabFrameHostWindowClass";

        private delegate bool EnumWindow(IntPtr hwnd, IntPtr parameter);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out int pid);
        [DllImport("user32.dll")] private static extern bool EnumChildWindows(IntPtr hwnd, EnumWindow callback, IntPtr parameter);
        [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindow callback, IntPtr parameter);
        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hwnd, StringBuilder name, int size);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr hwnd, StringBuilder title, int size);

        private sealed class Source
        {
            internal bool PreviewText;
            internal int Pid;
            internal IntPtr Frame;
            internal AutomationElement History;
            internal int[] HistoryId;
            internal int[] TabId;
            internal string Title;
            internal string Peer;

            internal string Key(IntPtr window)
            {
                return Pid + "|" + window.ToInt64() + "|" + Frame.ToInt64() + "|" + String.Join(".", TabId) +
                    "|" + String.Join(".", HistoryId) + "|" + Title.Length + "|" + Title + Peer;
            }

            internal bool Matches(Source other)
            {
                return Pid == other.Pid && Frame == other.Frame && Title == other.Title && Peer == other.Peer && PreviewText == other.PreviewText
                    && HistoryId.SequenceEqual(other.HistoryId) && TabId.SequenceEqual(other.TabId);
            }
        }

        internal static IntPtr ForegroundWindow()
        {
            return GetForegroundWindow();
        }

        internal static WatchReading Observe(string selfDisplayName)
        {
            IntPtr window = ForegroundWindow();
            return IsConversationWindow(window)
                ? ObserveWindow(window, selfDisplayName, null)
                : WatchReading.InactiveConversation;
        }

        internal static WatchReading VerifySuggestion(WatchReading expected, string selfDisplayName)
        {
            return ObserveWindow(expected.Window, selfDisplayName, expected.ConversationKey);
        }

        private static WatchReading ObserveWindow(IntPtr window, string selfDisplayName, string expectedKey)
        {
            try
            {
                if (!IsConversationWindow(window) || !CanObserve(window, expectedKey != null))
                    return null;
                return WithAccessibleWindow(delegate
                {
                    bool requireForeground = expectedKey == null;
                    Source before = Locate(window, requireForeground);
                    string key = before.Key(window);
                    if ((expectedKey != null && key != expectedKey) || !CanObserve(window, !requireForeground))
                        return null;
                    WatchReading result = SkypeHistory.ReadForWatch(before.History, selfDisplayName, before.Peer,
                        key, before.Title, window: window);
                    Source after = Locate(window, requireForeground);
                    return before.Matches(after) && CanObserve(window, !requireForeground) ? result : null;
                });
            }
            catch (InvalidOperationException) { return null; }
            catch (NotSupportedException) { return null; }
        }

        internal static bool CanObserve(IntPtr window, bool verifyingSuggestion)
        {
            IntPtr foreground = ForegroundWindow();
            return IsWindowVisible(window) && !IsIconic(window) &&
                (foreground == window || (verifyingSuggestion && !IsConversationWindow(foreground)));
        }

        internal static bool IsConversationWindow(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero)
                return false;
            string kind = ClassName(hwnd);
            if (kind != ConversationClass && kind != TabHostClass)
                return false;
            int pid;
            if (GetWindowThreadProcessId(hwnd, out pid) == 0 || pid <= 0)
                return false;
            try
            {
                using (Process process = Process.GetProcessById(pid))
                    return String.Equals(process.ProcessName, "lync", StringComparison.OrdinalIgnoreCase);
            }
            catch (ArgumentException) { return false; }
            catch (InvalidOperationException) { return false; }
            catch (Win32Exception) { return false; }
        }

        internal static IntPtr SingleOpenConversation()
        {
            IntPtr found = IntPtr.Zero;
            bool complete = EnumWindows(delegate(IntPtr hwnd, IntPtr unused)
            {
                if (IsWindowVisible(hwnd) && !IsIconic(hwnd) && IsConversationWindow(hwnd))
                {
                    if (found != IntPtr.Zero)
                        return false;
                    found = hwnd;
                }
                return true;
            }, IntPtr.Zero);
            return complete ? found : IntPtr.Zero;
        }

        internal static bool VisibleConversation(IntPtr window)
        {
            return IsConversationWindow(window) && IsWindowVisible(window) && !IsIconic(window);
        }

        internal static List<IntPtr> VisibleConversationWindows()
        {
            var windows = new List<IntPtr>();
            EnumWindows(delegate(IntPtr hwnd, IntPtr unused)
            {
                if (VisibleConversation(hwnd)) windows.Add(hwnd);
                return true;
            }, IntPtr.Zero);
            return windows;
        }

        internal static IntPtr FindHistoryWindow(IntPtr sdkHandle, string uniquePeer, bool selectTab)
        {
            // Keep a conversation frame supplied by the SDK, even when hosted in a tab.
            if (VisibleConversation(sdkHandle) && ClassName(sdkHandle) == ConversationClass) return sdkHandle;
            if (String.IsNullOrWhiteSpace(uniquePeer)) return IntPtr.Zero;
            var matches = new List<IntPtr>();
            var tabs = new List<KeyValuePair<IntPtr, AutomationElement>>();
            foreach (var window in VisibleConversationWindows())
            {
                if (ClassName(window) == ConversationClass)
                {
                    if (CaptionMatchesTab(Caption(window), uniquePeer)) matches.Add(window);
                    continue;
                }
                var items = ConversationTabs(AutomationElement.FromHandle(window));
                if (items.Count == 0 && CaptionMatchesTab(Caption(window), uniquePeer)) matches.Add(window);
                foreach (AutomationElement item in items)
                {
                    if (item.Current.IsOffscreen) continue;
                    string label;
                    try { label = TabTitle(item); } catch (InvalidOperationException) { continue; }
                    if (!CaptionMatchesTab(label, uniquePeer)) continue;
                    object pattern;
                    if (!item.TryGetCurrentPattern(SelectionItemPattern.Pattern, out pattern))
                    {
                        if (CaptionMatchesTab(Caption(window), label)) matches.Add(window);
                        continue;
                    }
                    if (((SelectionItemPattern)pattern).Current.IsSelected) matches.Add(window);
                    else tabs.Add(new KeyValuePair<IntPtr, AutomationElement>(window, item));
                }
            }
            if (matches.Count + tabs.Count != 1) return IntPtr.Zero;
            if (matches.Count == 1) return matches[0];
            if (!selectTab) return IntPtr.Zero;
            var selection = (SelectionItemPattern)tabs[0].Value.GetCurrentPattern(SelectionItemPattern.Pattern);
            selection.Select();
            return selection.Current.IsSelected ? tabs[0].Key : IntPtr.Zero;
        }

        internal static ChatSnapshot Read(IntPtr expectedWindow)
        {
            return Read(expectedWindow, null);
        }

        internal static ChatSnapshot Read(IntPtr expectedWindow, string selfDisplayName)
        {
            return Bind(expectedWindow, selfDisplayName)();
        }

        // The caller verifies the SDK conversation key on both sides of this read.
        internal static ChatSnapshot ReadHistory(IntPtr window, string selfDisplayName, bool complete = true,
            CancellationToken cancellation = default(CancellationToken))
        {
            return WithAccessibleWindow(delegate
            {
                cancellation.ThrowIfCancellationRequested();
                if (!VisibleConversation(window)) throw Changed();
                Source before = Locate(window, false, preview: true);
                Action verify = delegate
                {
                    if (!VisibleConversation(window) || !before.Matches(Locate(window, false, preview: true))) throw Changed();
                };
                ChatSnapshot result = ReadSnapshot(before, selfDisplayName, allowIncompleteRows: true,
                    verifyConversation: complete ? verify : null, cancellation: cancellation);
                verify();
                return result;
            });
        }

        private static ChatSnapshot ReadSnapshot(Source source, string selfDisplayName, bool allowIncompleteRows = false,
            Action verifyConversation = null, CancellationToken cancellation = default(CancellationToken))
        {
            try
            {
                if (!source.PreviewText)
                {
                    try
                    {
                        string text = verifyConversation == null ? SkypeHistory.Read(source.History, selfDisplayName, source.Peer) :
                            SkypeHistory.ReadComplete(source.History, selfDisplayName, source.Peer, verifyConversation, cancellation);
                        return new ChatSnapshot(source.Title, text);
                    }
                    catch (InvalidOperationException ex)
                    {
                        if (!allowIncompleteRows || ex is HistoryScrollIncompleteException) throw;
                        if (verifyConversation != null) verifyConversation();
                    }
                }
                return new ChatSnapshot(source.Title,
                    SkypeHistory.VisibleText(source.History, verifyConversation, !source.PreviewText, cancellation), needsReview: true);
            }
            catch (HistoryScrollIncompleteException)
            {
                cancellation.ThrowIfCancellationRequested();
                verifyConversation();
                return new ChatSnapshot(source.Title, SkypeHistory.VisibleText(source.History, knownHistory: !source.PreviewText),
                    needsReview: true, historyIncomplete: true);
            }
        }

        internal static string Diagnose(string selfDisplayName, string apiFallback = null)
        {
            string window = null;
            try
            {
                ChatSnapshot chat = Bind(ForegroundWindow(), selfDisplayName, title => window = title, diagnosing: true)();
                return "Skype sohbeti bulundu (" + chat.Title + "). " +
                    (chat.NeedsReview ? "Penceredeki görünür metin önizlenebiliyor." : "Geçmiş okunabiliyor.");
            }
            catch (VisibleTextUnavailableException ex)
            {
                return ex.Message + (apiFallback == null ? "" : " " + apiFallback);
            }
            catch (InvalidOperationException ex)
            {
                return window == null ? ex.Message : "Skype penceresi bulundu (" + window + "). " + ex.Message;
            }
            catch (NotSupportedException)
            {
                return "Skype sohbet geçmişi bu pencereden okunamadı.";
            }
        }

        internal static Func<ChatSnapshot> Bind(IntPtr expectedWindow, string selfDisplayName, Action<string> foundWindow = null, bool diagnosing = false)
        {
            if (expectedWindow == IntPtr.Zero)
                throw new InvalidOperationException("Kısayola, okumak istediğiniz Skype konuşması ön plandayken basın.");
            if (ForegroundWindow() != expectedWindow)
                throw Changed();

            bool discover = !IsConversationWindow(expectedWindow);
            IntPtr target = discover ? SingleOpenConversation() : expectedWindow;
            if (target == IntPtr.Zero)
                throw new InvalidOperationException("Açık tek bir Skype Kurumsal sohbeti belirlenemedi. İstediğiniz sohbeti öne getirip yeniden deneyin.");
            if (foundWindow != null)
            {
                string title = Caption(target);
                foundWindow(String.IsNullOrWhiteSpace(title) ? "Skype Kurumsal" : title);
            }

            Func<bool> stillSelected = delegate
            {
                return ForegroundWindow() == expectedWindow && (!discover || SingleOpenConversation() == target);
            };
            Func<Source> locate = delegate
            {
                if (!stillSelected())
                    throw Changed();
                return Locate(target, !discover, discover && !diagnosing, diagnosing, allowVisibleText: true);
            };
            Source bound = WithAccessibleWindow(locate);
            bound.History = null;
            return delegate
            {
                return WithAccessibleWindow(delegate
                {
                    Source before = locate();
                    if (!bound.Matches(before))
                        throw Changed();
                    Action verify = null;
                    if (before.PreviewText && !diagnosing)
                        verify = delegate { if (!before.Matches(locate())) throw Changed(); };
                    var result = ReadSnapshot(before, selfDisplayName, verifyConversation: verify);
                    Source after = locate();
                    if (!before.Matches(after) || !stillSelected())
                        throw Changed();
                    return result;
                });
            };
        }

        private static InvalidOperationException Changed()
        {
            return new InvalidOperationException("Okuma sırasında etkin konuşma değişti. İstediğiniz sohbeti seçip yeniden deneyin.");
        }

        private static T WithAccessibleWindow<T>(Func<T> action)
        {
            try
            {
                return action();
            }
            catch (Exception ex)
            {
                if (ex is ElementNotAvailableException || ex is ElementNotEnabledException ||
                    ex is COMException || ex is Win32Exception || ex is UnauthorizedAccessException ||
                    ex is ArgumentException || ex is TimeoutException)
                    throw new InvalidOperationException("Skype sohbet öğesi okunamadı. Konuşmayı öne getirip yeniden deneyin.", ex);
                throw;
            }
        }

        private static Source Locate(IntPtr expected, bool requireForeground, bool singleTabOnly = false, bool diagnosing = false,
            bool preview = false, bool allowVisibleText = false)
        {
            if (expected == IntPtr.Zero || (requireForeground && ForegroundWindow() != expected))
                throw new InvalidOperationException("Kısayola, okumak istediğiniz Skype konuşması ön plandayken basın.");
            int pid;
            GetWindowThreadProcessId(expected, out pid);
            if (pid <= 0)
                throw new InvalidOperationException("Skype penceresi artık açık değil.");
            using (Process process = Process.GetProcessById(pid))
            {
                if (!String.Equals(process.ProcessName, "lync", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Kısayola, Skype Kurumsal konuşma penceresi ön plandayken basın.");
            }
            string windowClass = ClassName(expected);
            if (windowClass != ConversationClass && windowClass != TabHostClass)
                throw new InvalidOperationException("Skype'ta bir yazışma açıp konuşma penceresini öne getirin.");

            AutomationElement root = AutomationElement.FromHandle(expected);
            IntPtr frame = expected;
            int[] tabId = new int[0];
            string title = Caption(expected);
            if (windowClass == TabHostClass)
            {
                List<IntPtr> frames = new List<IntPtr>();
                EnumChildWindows(expected, delegate(IntPtr child, IntPtr unused)
                {
                    int owner;
                    GetWindowThreadProcessId(child, out owner);
                    if (owner == pid && IsWindowVisible(child) && ClassName(child) == ConversationClass)
                        frames.Add(child);
                    return true;
                }, IntPtr.Zero);
                if (frames.Count > 1)
                    throw new InvalidOperationException("Skype birden fazla görünür konuşma bölmesi bildiriyor. İstediğiniz sohbeti ayrı pencerede açın.");
                if (frames.Count == 1)
                {
                    frame = frames[0];
                    string frameTitle = Caption(frame);
                    if (HasConversationTitle(frameTitle))
                        title = frameTitle;
                }

                AutomationElement tab = SelectedTab(root, singleTabOnly, title);
                if (tab != null)
                {
                    tabId = Identity(tab);
                    string tabTitle = TabTitle(tab);
                    if (HasConversationTitle(title) && !CaptionMatchesTab(title, tabTitle) && !(preview && frame == expected))
                        throw new InvalidOperationException("Skype pencere başlığı ile seçili sekmenin adı uyuşmuyor. İstediğiniz sekmeyi öne getirip yeniden deneyin.");
                    title = tabTitle;
                }
            }
            if (!HasConversationTitle(title) && !preview)
                throw new InvalidOperationException("Skype, açık konuşma için bir ad bildirmedi. İstediğiniz konuşmayı öne getirip yeniden deneyin.");
            AutomationElement chat = frame == expected ? root : AutomationElement.FromHandle(frame);
            AutomationElement history;
            try { history = SkypeHistory.Locate(chat, pid, diagnosing: diagnosing); }
            catch (HistoryNotFoundException) { if (!preview && !allowVisibleText) throw; history = chat; }
            string peer = IdentifyPeer(chat, title, windowClass == TabHostClass && tabId.Length == 0 && frame == expected);
            if (requireForeground && ForegroundWindow() != expected)
                throw AmbiguousTab();
            return new Source { Pid = pid, Frame = frame, History = history, PreviewText = Object.ReferenceEquals(history, chat),
                Title = title, Peer = peer, TabId = tabId, HistoryId = Identity(history) };
        }

        private static string IdentifyPeer(AutomationElement chat, string title, bool relyingOnHostCaption)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (AutomationElement label in chat.FindAll(TreeScope.Descendants, Marker("DisplayNameLabelID", "PrimaryContextualContactName")))
            {
                string name = label.Current.Name;
                if (!label.Current.IsOffscreen && !String.IsNullOrWhiteSpace(name))
                    names.Add(name.Trim());
            }
            if (names.Count != 1)
                return null;
            string peer = names.First();
            if (relyingOnHostCaption && !CaptionMatchesTab(title, peer))
                throw new InvalidOperationException("Skype pencere başlığı ile görüşmedeki kişi adı uyuşmuyor. İstediğiniz konuşmayı öne getirip yeniden deneyin.");
            return CaptionMatchesTab(title, peer) ? peer : null;
        }

        private static AutomationElementCollection ConversationTabs(AutomationElement host)
        {
            AutomationElementCollection tabs = host.FindAll(TreeScope.Descendants, Marker("idTablistViewItem", "TabListItem"));
            if (tabs.Count == 0)
                tabs = host.FindAll(TreeScope.Descendants,
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.TabItem));
            return tabs;
        }

        private static AutomationElement SelectedTab(AutomationElement host, bool singleTabOnly, string caption)
        {
            AutomationElement selected = null;
            var tabs = ConversationTabs(host);
            if (singleTabOnly && tabs.Count > 1)
                throw new InvalidOperationException("Skype penceresinde birden fazla sekme var. İstediğiniz konuşmayı öne getirip kısayola basın.");
            // Some providers expose the active history directly under the host.
            // Locate still requires a conversation title and exactly one visible history.
            if (tabs.Count == 0)
                return null;
            var unconfirmed = new List<AutomationElement>();
            foreach (AutomationElement tab in tabs)
            {
                if (tab.Current.IsOffscreen)
                    continue;
                object raw;
                if (!tab.TryGetCurrentPattern(SelectionItemPattern.Pattern, out raw))
                {
                    unconfirmed.Add(tab);
                    continue;
                }
                if (((SelectionItemPattern)raw).Current.IsSelected)
                {
                    if (selected != null)
                        throw AmbiguousTab();
                    selected = tab;
                }
            }
            if (selected != null)
                return selected;
            foreach (AutomationElement tab in unconfirmed)
            {
                if (!CaptionMatchesTab(caption, TabTitle(tab)))
                    continue;
                if (selected != null)
                    throw AmbiguousTab();
                selected = tab;
            }
            if (selected == null)
                throw new InvalidOperationException("Skype hangi sohbet sekmesinin seçili olduğunu bildirmedi. İstediğiniz sohbeti ayrı pencerede açın.");
            return selected;
        }

        private static string TabTitle(AutomationElement tab)
        {
            foreach (AutomationElement label in tab.FindAll(TreeScope.Descendants, Marker("ExpandedViewTitleLabel", "CollapsedViewTitleLabel")))
                if (!label.Current.IsOffscreen && !String.IsNullOrWhiteSpace(label.Current.Name))
                    return label.Current.Name.Trim();
            string title = tab.Current.Name;
            if (String.IsNullOrWhiteSpace(title))
                throw AmbiguousTab();
            return title.Trim();
        }

        private static readonly string[] ProductTitles = { "Skype for Business", "Skype for Business Basic", "Skype Kurumsal", "Skype Kurumsal Basic", "Skype Kurumsal Temel" };

        private static bool HasConversationTitle(string title)
        {
            return !String.IsNullOrWhiteSpace(title) && !ProductTitles.Contains(title, StringComparer.OrdinalIgnoreCase);
        }

        internal static bool CaptionMatchesTab(string caption, string tab)
        {
            if (String.IsNullOrWhiteSpace(tab))
                return false;
            return caption == tab || ProductTitles.Any(product => caption == tab + " - " + product);
        }

        internal static Condition Marker(params string[] names)
        {
            var properties = new List<Condition>();
            foreach (string name in names)
            {
                properties.Add(new PropertyCondition(AutomationElement.AutomationIdProperty, name));
                properties.Add(new PropertyCondition(AutomationElement.ClassNameProperty, name));
            }
            return new OrCondition(properties.ToArray());
        }

        private static int[] Identity(AutomationElement element)
        {
            int[] id = element.GetRuntimeId();
            if (id == null || id.Length == 0)
                throw AmbiguousTab();
            return id;
        }

        internal static string RuntimeKey(AutomationElement element)
        {
            return String.Join(".", Identity(element));
        }

        private static InvalidOperationException AmbiguousTab()
        {
            return new InvalidOperationException("Etkin Skype konuşması ayırt edilemedi. Sohbeti ayrı pencerede açıp yeniden deneyin.");
        }

        private static string ClassName(IntPtr hwnd)
        {
            var value = new StringBuilder(128);
            GetClassName(hwnd, value, value.Capacity);
            return value.ToString();
        }

        internal static string Caption(IntPtr hwnd)
        {
            var value = new StringBuilder(512);
            int length = GetWindowText(hwnd, value, value.Capacity);
            return length == value.Capacity - 1 ? "" : value.ToString().Trim();
        }
    }
}
