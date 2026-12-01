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
                    active.Items.Add(Message("ChatListViewItem", "Ece", "Yanıt\nİkinci satır"));
                    pane.Children.Add(active);
                    other = History("Başka", "OTHER-TAB-SENTINEL");
                    other.Visibility = Visibility.Collapsed;
                    pane.Children.Add(other);
                    pane.Children.Add(new TextBox { Text = "DRAFT-SENTINEL" });
                    window = new Window { Content = pane, Title = "Capture fixture", Width = 360, Height = 200,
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
                Console.WriteLine("Windows UI Automation history, role, composer isolation, hidden tab, ambiguous histories and unsupported row passed.");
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
