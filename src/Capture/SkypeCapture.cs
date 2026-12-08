using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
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
                return Pid == other.Pid && Frame == other.Frame && Title == other.Title && Peer == other.Peer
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

        private static bool CanObserve(IntPtr window, bool verifyingSuggestion)
        {
            IntPtr foreground = ForegroundWindow();
            return IsWindowVisible(window) && !IsIconic(window) &&
                (foreground == window || (verifyingSuggestion && !IsConversationWindow(foreground)));
        }

        private static bool IsConversationWindow(IntPtr hwnd)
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

        private static IntPtr SingleOpenConversation()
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

        internal static ChatSnapshot Read(IntPtr expectedWindow)
        {
            return Read(expectedWindow, null);
        }

        internal static ChatSnapshot Read(IntPtr expectedWindow, string selfDisplayName)
        {
            return Bind(expectedWindow, selfDisplayName)();
        }

        internal static string Diagnose(string selfDisplayName)
        {
            string window = null;
            try
            {
                ChatSnapshot chat = Bind(ForegroundWindow(), selfDisplayName, title => window = title)();
                return "Skype sohbeti bulundu (" + chat.Title + "). Geçmiş okunabiliyor.";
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

        internal static Func<ChatSnapshot> Bind(IntPtr expectedWindow, string selfDisplayName, Action<string> foundWindow = null)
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
                return Locate(target, !discover, discover);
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
                    string text = SkypeHistory.Read(before.History, selfDisplayName, before.Peer);
                    Source after = locate();
                    if (!before.Matches(after) || !stillSelected())
                        throw Changed();
                    return new ChatSnapshot(before.Title, text);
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

        private static Source Locate(IntPtr expected, bool requireForeground, bool singleTabOnly = false)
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
                    throw AmbiguousTab();
                AutomationElement tab = SelectedTab(root, singleTabOnly);
                if (frames.Count == 1)
                {
                    frame = frames[0];
                    string frameTitle = Caption(frame);
                    if (!String.IsNullOrWhiteSpace(frameTitle))
                        title = frameTitle;
                }
                else if (tab == null)
                    throw AmbiguousTab();

                if (tab != null)
                {
                    tabId = Identity(tab);
                    string tabTitle = TabTitle(tab);
                    if (!CaptionMatchesTab(title, tabTitle))
                        throw AmbiguousTab();
                    title = tabTitle;
                }
            }
            if (String.IsNullOrWhiteSpace(title) || title == "Skype for Business" || title == "Skype Kurumsal")
                throw AmbiguousTab();
            AutomationElement chat = frame == expected ? root : AutomationElement.FromHandle(frame);
            AutomationElement history = SkypeHistory.Locate(chat, pid);
            string peer = IdentifyPeer(chat, title);
            if (requireForeground && ForegroundWindow() != expected)
                throw AmbiguousTab();
            return new Source { Pid = pid, Frame = frame, History = history, Title = title, Peer = peer, TabId = tabId, HistoryId = Identity(history) };
        }

        private static string IdentifyPeer(AutomationElement chat, string title)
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
            return CaptionMatchesTab(title, peer) ? peer : null;
        }

        private static AutomationElement SelectedTab(AutomationElement host, bool singleTabOnly)
        {
            AutomationElement selected = null;
            bool foundSelectionPattern = false;
            AutomationElementCollection tabs = host.FindAll(TreeScope.Descendants, Marker("idTablistViewItem", "TabListItem"));
            if (singleTabOnly && tabs.Count != 1)
                throw AmbiguousTab();
            foreach (AutomationElement tab in tabs)
            {
                if (tab.Current.IsOffscreen)
                    continue;
                object raw;
                if (!tab.TryGetCurrentPattern(SelectionItemPattern.Pattern, out raw))
                    continue;
                foundSelectionPattern = true;
                if (((SelectionItemPattern)raw).Current.IsSelected)
                {
                    if (selected != null)
                        throw AmbiguousTab();
                    selected = tab;
                }
            }
            if (foundSelectionPattern && selected == null)
                throw AmbiguousTab();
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

        internal static bool CaptionMatchesTab(string caption, string tab)
        {
            if (String.IsNullOrWhiteSpace(tab))
                return false;
            return caption == tab || caption == tab + " - Skype for Business" || caption == tab + " - Skype Kurumsal";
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

        private static string Caption(IntPtr hwnd)
        {
            var value = new StringBuilder(512);
            int length = GetWindowText(hwnd, value, value.Capacity);
            return length == value.Capacity - 1 ? "" : value.ToString().Trim();
        }
    }
}
