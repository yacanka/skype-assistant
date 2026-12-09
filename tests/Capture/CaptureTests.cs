using System;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;

namespace SkypeAssistant
{
    internal static class CaptureTests
    {
        private static void Check(bool condition, string message)
        {
            if (!condition)
                throw new Exception(message);
        }

        private static void Reject(Action action, string reason)
        {
            try { action(); }
            catch (InvalidOperationException e)
            {
                Check(e.Message.Contains(reason), "Unexpected rejection: " + e.Message);
                return;
            }
            throw new Exception("Expected rejection: " + reason);
        }

        private static void TestTail()
        {
            var tail = new TranscriptTail();
            for (int n = 21; n >= 1; --n)
                if (!tail.AddEarlier("Line " + n, "Deniz", false, null))
                    break;
            var lines = tail.Finish().Split(new[] { "\r\n" }, StringSplitOptions.None);
            Check(lines.Length == 20 && lines[0].EndsWith("Line 2") && lines[19].EndsWith("Line 21"), "Newest 20, chronological order");
            tail = new TranscriptTail();
            string exact = new string('x', TranscriptTail.CharacterLimit - "Ben: ".Length);
            Check(!tail.AddEarlier(exact, null, true, null) && tail.Finish().Length == 8000, "Exact 8,000-character fit");
            tail = new TranscriptTail("Ozan");
            Reject(delegate { tail.AddEarlier(exact + "x", null, true, null); }, "8.000");
            Check(tail.AddEarlier("a\r\nb", "Ece", null, "Ece"), "Multiline message");
            Check(!tail.AddEarlier(exact, "Ozan", false, "Ece"), "Drop whole earlier message");
            Check(tail.Finish() == "Ben (Ece): a\r\nb", "Retain complete multiline message");
            Reject(delegate { new TranscriptTail("Ece").AddEarlier("x", "Ece", null, "Ece"); }, "gönderenini");
            Check(new TranscriptTail("Ece").AddEarlier("x", "Ece", false, "Ece"), "Identical names with structural direction");
            Reject(delegate { new TranscriptTail().AddEarlier("x", "Ece", null, "Ece"); }, "gönderenini");
            Reject(delegate { new TranscriptTail("Deniz").AddEarlier("x", "Unknown", null, "Ece"); }, "gönderenini");
            Reject(delegate { new TranscriptTail().AddEarlier("x", null, false, null); }, "gönderenini");
            Reject(delegate { new TranscriptTail().AddEarlier("x", "Deniz", null, null); }, "gönderenini");
            Reject(delegate { new TranscriptTail().AddEarlier("x", "Deniz\nBen", false, null); }, "gönderenini");
            Reject(delegate { new TranscriptTail().Finish(); }, "bulunamadı");
            Check(SkypeCapture.CaptionMatchesTab("Ozan - Skype Kurumsal", "Ozan"), "Matching tab");
            Check(SkypeCapture.CaptionMatchesTab("Ozan - Skype for Business Basic", "Ozan"), "Basic edition caption");
            Check(!SkypeCapture.CaptionMatchesTab("Ozan - Skype Kurumsal", "Ece"), "Cross-tab title mismatch");
            Check(!SkypeCapture.CaptionMatchesTab("Ecehan", "Ece"), "Partial title mismatch");
            Reject(delegate { SkypeCapture.Read(IntPtr.Zero); }, "ön planda");
            Console.WriteLine("Transcript limits, attribution, tab titles and foreground failure passed.");
        }

        private static TextBlock Label(string id, string text)
        {
            var label = new TextBlock { Text = text };
            AutomationProperties.SetAutomationId(label, id);
            return label;
        }

        private static ListBoxItem Message(string kind, string author, string body)
        {
            var content = new StackPanel();
            content.Children.Add(Label("idAuthorName_Automation", author));
            content.Children.Add(Label("idMessage-MessageItem", body));
            var item = new ListBoxItem { Content = content };
            AutomationProperties.SetAutomationId(item, kind);
            return item;
        }

        private static ListBox History(string author, string body)
        {
            var list = new ListBox();
            AutomationProperties.SetAutomationId(list, "ChatHistoryListViewId");
            list.Items.Add(Message("TextItemReceived", author, body));
            return list;
        }

        private static void TestAutomation()
        {
            var ready = new ManualResetEvent(false);
            Dispatcher dispatcher = null;
            Exception uiError = null;
            IntPtr handle = IntPtr.Zero;
            Window window = null;
            ListBox other = null;
            ListBox active = null;
            var ui = new Thread(delegate()
            {
                try
                {
                    dispatcher = Dispatcher.CurrentDispatcher;
                    var pane = new StackPanel();
                    pane.Children.Add(Label("Contacts", "CONTACT-SENTINEL"));
                    active = History("Deniz", "Merhaba");
                    active.Height = 125;
                    VirtualizingStackPanel.SetIsVirtualizing(active, false);
                    active.Items.Add(Message("ChatListViewItem", "Ece", "Yanıt\nİkinci satır"));
                    pane.Children.Add(active);
                    other = History("Başka", "OTHER-TAB-SENTINEL");
                    other.Visibility = Visibility.Collapsed;
                    pane.Children.Add(other);
                    pane.Children.Add(new TextBox { Text = "DRAFT-SENTINEL" });
                    window = new Window { Content = pane, Title = "Capture fixture", Width = 360, Height = 340,
                        ShowActivated = false, ShowInTaskbar = false, WindowStyle = WindowStyle.ToolWindow };
                    window.Show();
                    window.UpdateLayout();
                    handle = new WindowInteropHelper(window).Handle;
                    ready.Set();
                    Dispatcher.Run();
                }
                catch (Exception ex) { uiError = ex; ready.Set(); }
            });
            ui.IsBackground = true;
            ui.SetApartmentState(ApartmentState.STA);
            ui.Start();
            try
            {
                Check(ready.WaitOne(10000), "Fixture startup timed out");
                if (uiError != null)
                    throw uiError;
                AutomationElement root = AutomationElement.FromHandle(handle);
                AutomationElement history = SkypeHistory.Locate(root, root.Current.ProcessId);
                string text = SkypeHistory.Read(history, "Ece", "Deniz");
                Check(text == "Karşı taraf (Deniz): Merhaba\r\nBen (Ece): Yanıt\nİkinci satır", "History scope, message order or role: " + text);
                WatchReading watched = SkypeHistory.ReadForWatch(history, "Ece", "Deniz", "fixture", "Deniz");
                Check(watched.Transcript == text && watched.Messages.Length == 2 &&
                    !watched.Messages[0].Outgoing && watched.Messages[1].Outgoing &&
                    watched.Messages[1].Text == "Yanıt\nİkinci satır", "Observed order, attribution or message body");
                dispatcher.Invoke(new Action(delegate
                {
                    AutomationProperties.SetAutomationId(active, "UnrecognizedContainer");
                    AutomationProperties.SetAutomationId(other, "AnotherContainer");
                    window.UpdateLayout();
                }));
                var inferred = SkypeHistory.Locate(root, root.Current.ProcessId);
                Check(Automation.Compare(inferred, history) && SkypeHistory.Read(inferred, "Ece", "Deniz") == text,
                    "Recognize unmarked history from its own message rows");
                Check(SkypeHistory.ReadForWatch(inferred, "Ece", "Deniz", "fixture", "Deniz").Transcript == text,
                    "Observe unmarked history and verify its latest row");
                dispatcher.Invoke(new Action(delegate { other.Visibility = Visibility.Visible; window.UpdateLayout(); }));
                Reject(delegate { SkypeHistory.Locate(root, root.Current.ProcessId); }, "birden fazla");
                dispatcher.Invoke(new Action(delegate
                {
                    other.Visibility = Visibility.Collapsed;
                    AutomationProperties.SetAutomationId(active, "ChatHistoryListViewId");
                    AutomationProperties.SetAutomationId(other, "ChatHistoryListViewId");
                    window.UpdateLayout();
                }));
                WatchReading repeated = SkypeHistory.ReadForWatch(history, "Ece", "Deniz", "fixture", "Deniz");
                Check(watched.Messages[0].Id == repeated.Messages[0].Id && watched.Messages[1].Id == repeated.Messages[1].Id,
                    "Row identity changed between observations");
                dispatcher.Invoke(new Action(delegate
                {
                    var content = (StackPanel)((ListBoxItem)active.Items[1]).Content;
                    ((TextBlock)content.Children[1]).Text = "Değişti";
                    window.UpdateLayout();
                }));
                Check(!SkypeHistory.StillLatest(history, "Ece", "Deniz", watched.Messages[1], false), "Tail edited in place during observation");
                dispatcher.Invoke(new Action(delegate
                {
                    var content = (StackPanel)((ListBoxItem)active.Items[1]).Content;
                    ((TextBlock)content.Children[1]).Text = "Yanıt\nİkinci satır";
                    window.UpdateLayout();
                }));
                var unknown = root.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.AutomationIdProperty, "Contacts"));
                Reject(delegate { SkypeHistory.ReadForWatch(unknown, "Ece", "Deniz", "fixture", "Deniz"); }, "öğe türü");
                dispatcher.Invoke(new Action(delegate { window.WindowState = WindowState.Minimized; window.UpdateLayout(); }));
                WatchReading minimized = SkypeHistory.ReadForWatch(history, "Ece", "Deniz", "fixture", "Deniz", true);
                Check(minimized == WatchReading.RetryObservation || (minimized.Transcript == text &&
                    minimized.Messages.Length == 2 && minimized.Messages[1].Id == watched.Messages[1].Id),
                    "Minimized view must remain anchored or pause");
                dispatcher.Invoke(new Action(delegate { window.WindowState = WindowState.Normal; window.UpdateLayout(); }));
                Console.WriteLine("Minimized WPF provider: " + (minimized == WatchReading.RetryObservation ? "paused" : "same confirmed rows"));
                Reject(delegate { SkypeHistory.Read(history, null, "Deniz"); }, "gönderenini");
                dispatcher.Invoke(new Action(delegate { other.Visibility = Visibility.Visible; window.UpdateLayout(); }));
                Reject(delegate { SkypeHistory.Locate(root, root.Current.ProcessId); }, "birden fazla");
                dispatcher.Invoke(new Action(delegate
                {
                    other.Visibility = Visibility.Collapsed;
                    active.Items.Add(new ListBoxItem { Content = "UNSUPPORTED" });
                    window.UpdateLayout();
                }));
                Reject(delegate { SkypeHistory.Read(history, "Ece", "Deniz"); }, "öğe türü");
                Reject(delegate { SkypeHistory.ReadForWatch(history, "Ece", "Deniz", "fixture", "Deniz"); }, "öğe türü");
                dispatcher.Invoke(new Action(delegate { active.Items.Clear(); window.UpdateLayout(); }));
                dispatcher.Invoke(new Action(delegate { AutomationProperties.SetAutomationId(active, "UnrecognizedContainer"); }));
                Reject(delegate { SkypeHistory.Locate(root, root.Current.ProcessId, diagnosing: true); }, "Görünür denetimler: List/ListBox");
                dispatcher.Invoke(new Action(delegate { AutomationProperties.SetAutomationId(active, "ChatHistoryListViewId"); }));
                watched = SkypeHistory.ReadForWatch(history, "Ece", "Deniz", "fixture", "Deniz");
                Check(watched.Transcript == "" && watched.Messages.Length == 0, "Confirmed empty conversation");
                Reject(delegate { SkypeHistory.Read(history, "Ece", "Deniz"); }, "bulunamadı");
                dispatcher.Invoke(new Action(delegate
                {
                    for (int n = 0; n < 24; ++n)
                        active.Items.Add(Message("TextItemReceived", "Deniz", "Aynı"));
                    window.UpdateLayout();
                }));
                Reject(delegate { SkypeHistory.ReadForWatch(history, "Ece", "Deniz", "fixture", "Deniz"); }, "en alta");
                dispatcher.Invoke(new Action(delegate { active.ScrollIntoView(active.Items[23]); window.UpdateLayout(); }));
                watched = SkypeHistory.ReadForWatch(history, "Ece", "Deniz", "fixture", "Deniz");
                Check(watched.Messages.Length == 20 && watched.Messages[18].Id != watched.Messages[19].Id,
                    "Newest 20 repeated messages must have distinct identities");
                Console.WriteLine("UI Automation history, direction, stable IDs, empty/unsupported histories, scroll position and 20-row limit passed.");
            }
            finally
            {
                if (dispatcher != null && handle != IntPtr.Zero)
                    dispatcher.BeginInvoke(new Action(delegate { window.Close(); dispatcher.InvokeShutdown(); }));
                ui.Join(3000);
                ready.Dispose();
            }
        }

        [MTAThread]
        public static int Main(string[] args)
        {
            try
            {
                TestTail();
                if (args.Length > 0 && args[0] == "--ui")
                    TestAutomation();
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex);
                return 1;
            }
        }
    }
}
