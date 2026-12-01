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

        internal static WatchReading Observe(ref IntPtr watchedWindow, string selfDisplayName, ref string confirmedKey)
        {
            try
            {
                IntPtr foreground = ForegroundWindow();
                bool selected = IsConversationWindow(foreground);
                if (selected)
                {
                    if (watchedWindow != foreground)
                        confirmedKey = null;
                    watchedWindow = foreground;
                }
                else if (!IsConversationWindow(watchedWindow))
                {
                    watchedWindow = IntPtr.Zero;
                    confirmedKey = null;
                }

                bool discover = watchedWindow == IntPtr.Zero;
                IntPtr target = discover ? SingleOpenConversation() : watchedWindow;
                if (target == IntPtr.Zero || !IsWindowVisible(target))
                    return null;
                bool minimized = IsIconic(target);
                string previousKey = confirmedKey;
                if (minimized && (discover || previousKey == null))
                    return null;
                WatchReading reading = WithAccessibleWindow(delegate
                {
                    Source before = LocateObserved(target, discover, minimized);
                    if (before == null)
                        return WatchReading.RetryObservation;
                    string key = before.Key(target);
                    if (minimized && key != previousKey)
                        return null;
                    WatchReading result;
                    try
                    {
                        result = WithAccessibleWindow(delegate { return SkypeHistory.ReadForWatch(before.History,
                            selfDisplayName, before.Peer, key, before.Title, minimized); });
                    }
                    catch (InvalidOperationException ex)
                    {
                        if (!minimized || ex.InnerException == null)
                            throw;
                        result = WatchReading.RetryObservation;
                    }
                    Source after = LocateObserved(target, discover, minimized);
                    if (after == null)
                        return WatchReading.RetryObservation;
                    IntPtr current = ForegroundWindow();
                    if (!before.Matches(after) || IsIconic(target) != minimized || !IsWindowVisible(target) ||
                        (current != target && IsConversationWindow(current)) ||
                        (discover && current != target && SingleOpenConversation() != target))
                        return null;
                    return result;
                });
                if (reading != null && reading != WatchReading.RetryObservation)
                {
                    watchedWindow = target;
                    confirmedKey = reading.ConversationKey;
                }
                return reading;
            }
            catch (InvalidOperationException) { return null; }
            catch (NotSupportedException) { return null; }
        }

        private static Source LocateObserved(IntPtr target, bool discover, bool minimized)
        {
            try
            {
                return WithAccessibleWindow(delegate { return Locate(target, false, discover, minimized); });
            }
            catch (InvalidOperationException)
            {
                if (minimized && IsIconic(target) && IsConversationWindow(target))
                    return null;
                throw;
            }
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

        internal static Func<ChatSnapshot> Bind(IntPtr expectedWindow, string selfDisplayName)
        {
            Source bound = WithAccessibleWindow(delegate { return Locate(expectedWindow); });
            bound.History = null;
            return delegate
            {
                return WithAccessibleWindow(delegate
                {
                    Source before = Locate(expectedWindow);
                    if (!bound.Matches(before))
                        throw Changed();
                    string text = SkypeHistory.Read(before.History, selfDisplayName, before.Peer);
                    Source after = Locate(expectedWindow);
                    if (!before.Matches(after) || ForegroundWindow() != expectedWindow)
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

        private static Source Locate(IntPtr expected, bool requireForeground = true, bool singleTabOnly = false, bool minimized = false)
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
                AutomationElement tab = SelectedTab(root, singleTabOnly, minimized);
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
                    string tabTitle = TabTitle(tab, minimized);
                    if (!CaptionMatchesTab(title, tabTitle))
                        throw AmbiguousTab();
                    title = tabTitle;
                }
            }
            if (String.IsNullOrWhiteSpace(title) || title == "Skype for Business" || title == "Skype Kurumsal")
                throw AmbiguousTab();
            AutomationElement chat = frame == expected ? root : AutomationElement.FromHandle(frame);
            AutomationElement history = SkypeHistory.Locate(chat, pid, minimized);
            string peer = IdentifyPeer(chat, title, minimized);
            if (requireForeground && ForegroundWindow() != expected)
                throw AmbiguousTab();
            return new Source { Pid = pid, Frame = frame, History = history, Title = title, Peer = peer, TabId = tabId, HistoryId = Identity(history) };
        }

        private static string IdentifyPeer(AutomationElement chat, string title, bool minimized)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (AutomationElement label in chat.FindAll(TreeScope.Descendants, Marker("DisplayNameLabelID", "PrimaryContextualContactName")))
            {
                string name = label.Current.Name;
                if ((minimized || !label.Current.IsOffscreen) && !String.IsNullOrWhiteSpace(name))
                    names.Add(name.Trim());
            }
            if (names.Count != 1)
                return null;
            string peer = names.First();
            return CaptionMatchesTab(title, peer) ? peer : null;
        }

        private static AutomationElement SelectedTab(AutomationElement host, bool singleTabOnly, bool minimized)
        {
            AutomationElement selected = null;
            bool foundSelectionPattern = false;
            AutomationElementCollection tabs = host.FindAll(TreeScope.Descendants, Marker("idTablistViewItem", "TabListItem"));
            if (singleTabOnly && tabs.Count != 1)
                throw AmbiguousTab();
            foreach (AutomationElement tab in tabs)
            {
                if (!minimized && tab.Current.IsOffscreen)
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

        private static string TabTitle(AutomationElement tab, bool minimized)
        {
            foreach (AutomationElement label in tab.FindAll(TreeScope.Descendants, Marker("ExpandedViewTitleLabel", "CollapsedViewTitleLabel")))
                if ((minimized || !label.Current.IsOffscreen) && !String.IsNullOrWhiteSpace(label.Current.Name))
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
