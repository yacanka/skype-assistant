using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;

namespace SkypeAssistant
{
    internal static class ShortcutWindowTests
    {
        private static readonly WindowProcedure DefaultProcedure = DefWindowProc;

        private sealed class MessageLabel
        {
            private readonly string value;
            internal MessageLabel(string value) { this.value = value; }
            public override string ToString() { return value; }
        }

        private delegate IntPtr WindowProcedure(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WindowClass
        {
            internal uint Style;
            internal WindowProcedure Procedure;
            internal int ClassExtra, WindowExtra;
            internal IntPtr Instance, Icon, Cursor, Background;
            internal string MenuName, ClassName;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr GetModuleHandle(string moduleName);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern ushort RegisterClass(ref WindowClass windowClass);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr CreateWindowEx(int extendedStyle, string className, string title, int style,
            int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr parameter);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr DefWindowProc(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool DestroyWindow(IntPtr window);

        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr window, int command);

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr window);

        private static IntPtr CreateConversation(string windowClass, string title, IntPtr instance)
        {
            const int noActivate = 0x08000000;
            const int overlappedWindow = 0x00CF0000;
            IntPtr window = CreateWindowEx(noActivate, windowClass, title, overlappedWindow,
                30, 30, 350, 240, IntPtr.Zero, IntPtr.Zero, instance, IntPtr.Zero);
            if (window == IntPtr.Zero)
                throw new Exception("Could not open the Win32 conversation fixture.");
            return window;
        }

        [STAThread]
        public static int Main(string[] args)
        {
            IntPtr instance = GetModuleHandle(null);
            bool tabHost = args.Length > 0 && args[0] == "--tab-host";
            string kind = tabHost ? "LyncTabFrameHostWindowClass" : "LyncConversationWindowClass";
            var windowClass = new WindowClass { Instance = instance, ClassName = kind, Procedure = DefaultProcedure };
            if (RegisterClass(ref windowClass) == 0)
                throw new Exception("Could not register the Win32 conversation class.");

            IntPtr chat = CreateConversation(kind, "Deniz", instance);
            const int showWithoutActivation = 4;
            ShowWindow(chat, showWithoutActivation);
            var foregroundWindow = new Window { Title = "Foreground fixture", Width = 180, Height = 120 };
            foregroundWindow.Show();
            foregroundWindow.Activate();
            IntPtr secondChat = CreateConversation(kind, "Ece", instance);
            try
            {
                var parameters = new HwndSourceParameters("Conversation content", 300, 170)
                {
                    ParentWindow = chat,
                    WindowStyle = 0x50000000
                };
                using (var content = new HwndSource(parameters))
                {
                    var history = new ListBox();
                    AutomationProperties.SetAutomationId(history, "ChatHistoryListViewId");
                    var label = new TextBlock { Text = "Merhaba" };
                    AutomationProperties.SetAutomationId(label, "idMessage-MessageItem");
                    var row = new ListBoxItem { Content = label };
                    AutomationProperties.SetAutomationId(row, "TextItemSent");
                    history.Items.Add(row);
                    content.RootVisual = history;
                    history.UpdateLayout();

                    var dispatcher = Dispatcher.CurrentDispatcher;
                    Exception failure = null;
                    var reader = new Thread(delegate()
                    {
                        try
                        {
                            IntPtr foreground = SkypeCapture.ForegroundWindow();
                            if (foreground == IntPtr.Zero || foreground == chat)
                                throw new Exception("The Skype fixture must be behind the foreground window.");

                            var read = SkypeCapture.Bind(foreground, null);
                            ChatSnapshot snapshot = read();
                            if (snapshot.Title != "Deniz" || snapshot.Transcript != "Ben: Merhaba")
                                throw new Exception("The shortcut did not read the single visible background conversation.");
                            ChatSnapshot existing = SkypeCapture.ReadHistory(chat, null);
                            if (existing.Title != snapshot.Title || existing.Transcript != snapshot.Transcript)
                                throw new Exception("Read the selected window's existing messages without any live SDK events.");

                            if (SkypeCapture.Observe(null) != WatchReading.InactiveConversation)
                                throw new Exception("Automatic suggestions must ignore a background conversation.");
                            string diagnosis = SkypeCapture.Diagnose(null);
                            if (!diagnosis.Contains("Deniz") || !diagnosis.Contains("Geçmiş okunabiliyor") || diagnosis.Contains("Merhaba"))
                                throw new Exception("Diagnosis should show the detected title and result only: " + diagnosis);

                            if (tabHost)
                            {
                                dispatcher.Invoke(new Action(delegate { ShowWindow(secondChat, showWithoutActivation); }));
                                var choices = SkypeCapture.VisibleConversationWindows();
                                if (!choices.Contains(chat) || !choices.Contains(secondChat) || choices.Contains(foreground))
                                    throw new Exception("The manual history picker must offer both background Skype windows.");
                                dispatcher.Invoke(new Action(delegate { ShowWindow(secondChat, 0); }));
                                dispatcher.Invoke(new Action(delegate
                                {
                                    var plainPane = new StackPanel();
                                    plainPane.Children.Add(new TextBlock { Text = "Önceki görüşme" });
                                    plainPane.Children.Add(new TextBox { Text = "DRAFT-SENTINEL" });
                                    content.RootVisual = plainPane;
                                    plainPane.UpdateLayout();
                                }));
                                var shortcutPreview = SkypeCapture.Bind(foreground, null)();
                                if (!shortcutPreview.NeedsReview || !shortcutPreview.Transcript.Contains("Önceki görüşme") ||
                                    shortcutPreview.Transcript.Contains("DRAFT-SENTINEL"))
                                    throw new Exception("Shortcut must preview unmarked history and exclude the draft editor.");
                                string plainDiagnosis = SkypeCapture.Diagnose(null);
                                if (!plainDiagnosis.Contains("görünür metin") || plainDiagnosis.Contains("Önceki görüşme"))
                                    throw new Exception("Diagnostics must exercise the same visible-text fallback.");
                                dispatcher.Invoke(new Action(delegate { content.RootVisual = history; history.UpdateLayout(); }));
                                dispatcher.Invoke(new Action(delegate { history.Items.Clear(); history.UpdateLayout(); }));
                                Reject(delegate { SkypeCapture.Read(foreground); }, "okunabilir bir yazılı ileti bulunamadı");
                                TabControl tabs = null;
                                dispatcher.Invoke(new Action(delegate
                                {
                                    history.Items.Add(row);
                                    content.RootVisual = null;
                                    tabs = new TabControl();
                                    tabs.Items.Add(new TabItem { Header = "Deniz", Content = history });
                                    tabs.SelectedIndex = 0;
                                    content.RootVisual = tabs;
                                    tabs.UpdateLayout();
                                }));
                                if (SkypeCapture.Read(foreground).Transcript != "Ben: Merhaba")
                                    throw new Exception("The selected standard tab should identify the conversation.");
                                dispatcher.Invoke(new Action(delegate { tabs.Items.Add(new TabItem { Header = "Ece", Content = new TextBlock { Text = "Ece geçmişi" } }); tabs.UpdateLayout(); }));
                                Reject(delegate { SkypeCapture.Read(foreground); }, "birden fazla sekme");
                                if (!SkypeCapture.Diagnose(null).Contains("Geçmiş okunabiliyor"))
                                    throw new Exception("Diagnostics should recognize the selected tab with another tab open.");
                                if (SkypeCapture.FindHistoryWindow(IntPtr.Zero, "Ece", true) != chat ||
                                    SkypeCapture.FindHistoryWindow(IntPtr.Zero, "Ece", false) != chat)
                                    throw new Exception("Select a specific background Skype tab for history.");
                                var plain = SkypeCapture.ReadHistory(chat, null);
                                if (!plain.Transcript.Contains("Ece geçmişi") || plain.Transcript.Contains("Merhaba"))
                                    throw new Exception("Read visible text only from the selected background tab.");
                                dispatcher.Invoke(new Action(delegate
                                {
                                    var pane = new StackPanel();
                                    foreach (string entry in new[]
                                    {
                                        "Ece", "Uçuş Ekibi", ".", "Away 14 hours",
                                        "Deniz : , , Selam Ece\nNasılsın?, , 11:30, .", "11:30",
                                        "New message from Ece: , , İyiyim, teşekkürler :)\r\n\r\nToplantı 12:25'te, uygun musun?, , 12:25,", "12:25",
                                        "Güvenliğiniz için mesajlarınız kayıt altına alınmaktadır.", "08:32"
                                    })
                                        pane.Children.Add(new TextBlock { Text = entry });
                                    ((TabItem)tabs.SelectedItem).Content = pane;
                                    tabs.UpdateLayout();
                                }));
                                var formatted = SkypeCapture.ReadHistory(chat, null);
                                const string expected = "[11:30] Deniz: Selam Ece\r\nNasılsın?\r\n\r\n" +
                                    "[12:25] Ece: İyiyim, teşekkürler :)\r\n\r\nToplantı 12:25'te, uygun musun?";
                                if (!formatted.NeedsReview || formatted.Transcript != expected)
                                    throw new Exception("Visible messages must keep their authors, times and paragraphs without Skype chrome: " + formatted.Transcript);
                                var bodies = Enumerable.Range(1, 30).Select(n => n == 13 || n == 14 ? "Aynı ileti" : "İleti " + n).ToArray();
                                dispatcher.Invoke(new Action(delegate
                                {
                                    var list = new ListBox { Height = 105 };
                                    AutomationProperties.SetAutomationId(list, "UnmarkedConversation");
                                    list.Items.Add(new MessageLabel("Ece: Önceki biçimde kaydedilen ileti"));
                                    foreach (string body in bodies)
                                        list.Items.Add(new MessageLabel("New message from Ece: , , " + body + ", , 12:25,"));
                                    ((TabItem)tabs.SelectedItem).Content = list;
                                    tabs.UpdateLayout();
                                    list.ScrollIntoView(list.Items[19]);
                                    tabs.UpdateLayout();
                                }));
                                var listElement = AutomationElement.FromHandle(chat).FindFirst(TreeScope.Descendants,
                                    new PropertyCondition(AutomationElement.AutomationIdProperty, "UnmarkedConversation"));
                                var scroller = (ScrollPattern)listElement.GetCurrentPattern(ScrollPattern.Pattern);
                                double initialPosition = scroller.Current.VerticalScrollPercent;
                                var complete = SkypeCapture.ReadHistory(chat, null);
                                if (complete.Transcript != "Ece: Önceki biçimde kaydedilen ileti\r\n\r\n" +
                                    String.Join("\r\n\r\n", bodies.Select(body => "[12:25] Ece: " + body)))
                                    throw new Exception("Read all pages in order, including identical messages: " + complete.Transcript);
                                if (Math.Abs(scroller.Current.VerticalScrollPercent - initialPosition) > 0.01)
                                    throw new Exception("Restore the original chat scroll position after the history read.");
                                dispatcher.Invoke(new Action(delegate
                                {
                                    var list = new ListBox { Height = 105 };
                                    AutomationProperties.SetAutomationId(list, "ChatHistoryListViewId");
                                    foreach (string body in bodies)
                                    {
                                        var bodyLabel = new TextBlock { Text = body };
                                        AutomationProperties.SetAutomationId(bodyLabel, "idMessage-MessageItem");
                                        var item = new ListBoxItem { Content = bodyLabel };
                                        AutomationProperties.SetAutomationId(item, "TextItemSent");
                                        list.Items.Add(item);
                                    }
                                    ((TabItem)tabs.SelectedItem).Content = list;
                                    tabs.UpdateLayout();
                                    list.ScrollIntoView(list.Items[bodies.Length - 1]);
                                    tabs.UpdateLayout();
                                }));
                                var structured = SkypeCapture.ReadHistory(chat, null);
                                if (structured.Transcript != String.Join("\r\n", bodies.Select(body => "Ben: " + body)))
                                    throw new Exception("Read the structured history beyond the latest-message limit: " + structured.Transcript);
                                return;
                            }

                            dispatcher.Invoke(new Action(delegate { ShowWindow(secondChat, showWithoutActivation); }));
                            Reject(delegate { read(); }, "konuşma değişti");
                            Reject(delegate { SkypeCapture.Read(foreground); }, "tek bir");

                            dispatcher.Invoke(new Action(delegate { SetForegroundWindow(chat); }));
                            if (SkypeCapture.ForegroundWindow() != chat)
                                throw new Exception("Windows did not activate the conversation fixture.");
                            WatchReading active = SkypeCapture.Observe(null);
                            if (active == null || active.Window != chat || active.Transcript != "Ben: Merhaba")
                                throw new Exception("Automatic capture must read the foreground conversation with another chat open.");

                            dispatcher.Invoke(new Action(delegate { foregroundWindow.Activate(); }));
                            if (SkypeCapture.Observe(null) != WatchReading.InactiveConversation)
                                throw new Exception("Automatic capture must stop when focus leaves Skype.");
                            WatchReading verified = SkypeCapture.VerifySuggestion(active, null);
                            if (verified == null || verified.ConversationKey != active.ConversationKey)
                                throw new Exception("An explicit click can verify the previously published conversation.");

                        }
                        catch (Exception ex) { failure = ex; }
                        finally { dispatcher.BeginInvokeShutdown(DispatcherPriority.Normal); }
                    });
                    dispatcher.BeginInvoke(new Action(reader.Start));
                    Dispatcher.Run();
                    reader.Join();
                    if (failure != null)
                    {
                        Console.Error.WriteLine(failure);
                        return 1;
                    }
                }
                Console.WriteLine(tabHost ? "Tab host, message formatting, full scrollback, duplicate messages and scroll restoration passed." :
                    "Shortcut discovery, diagnostics, foreground-only capture and explicit verification passed.");
                return 0;
            }
            finally
            {
                DestroyWindow(secondChat);
                DestroyWindow(chat);
                foregroundWindow.Close();
            }
        }

        private static void Reject(Action action, string reason)
        {
            try { action(); }
            catch (InvalidOperationException ex)
            {
                if (!ex.Message.Contains(reason))
                    throw;
                return;
            }
            throw new Exception("The shortcut accepted an ambiguous conversation.");
        }
    }
}
