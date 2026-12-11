using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace SkypeAssistant
{
    internal static class PreferencesTests
    {
        [STAThread]
        public static int Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            try
            {
                AppDomain.CurrentDomain.AssemblyResolve += LyncAssemblies.Resolve;
                TestLiveMessages();
                TestApiPicker();
                TestHistoryDraft();
                TestSave(args.Length > 0 ? args[0] : null);
                Console.WriteLine("Preferences open with current settings, preserve the old shortcut on a Windows conflict and apply a valid replacement.");
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex);
                return 1;
            }
        }

        private static void TestHistoryDraft()
        {
            var empty = new LiveTranscript().Read("history-key", "Deniz", IntPtr.Zero);
            const string recent = "Deniz: Son ileti";
            string fullHistory = "Deniz: İlk ileti\r\n" + new string('x', 8000) + "\r\n" + recent;
            foreach (bool readable in new[] { true, false })
            {
                var pending = new System.Threading.Tasks.TaskCompletionSource<ChatSnapshot>();
                Action inspect = null;
                using (var picker = new ApiChatForm(() => new[] { new ApiChatOption(empty, 1, 0) }, () => "",
                    (key, cancellation) =>
                    {
                        Application.OpenForms.OfType<ConversationHistoryForm>().Single().BeginInvoke(inspect);
                        return readable ? System.Threading.Tasks.Task.FromResult(new ChatSnapshot("Deniz", fullHistory)) : pending.Task;
                    }))
                {
                    Exception failure = null;
                    picker.Shown += delegate
                    {
                        inspect = delegate
                        {
                            var history = Application.OpenForms.OfType<ConversationHistoryForm>().Single();
                            try
                            {
                                var fields = ControlsIn(history).ToArray();
                                var input = fields.OfType<TextBox>().Single();
                                var send = fields.OfType<Button>().Single(b => b.Text == "Yanıt hazırla");
                                if (readable) Check(input.Text == fullHistory && send.Enabled,
                                    "Display the entire captured history and allow a reply from recent context");
                                else
                                {
                                    Check(!send.Enabled, "Empty history cannot generate");
                                    input.Text = new string('x', 8001);
                                    Check(!send.Enabled, "Oversize history must be edited");
                                    input.Text = "Deniz: Eski ileti";
                                    pending.SetResult(new ChatSnapshot("Deniz", "Late result"));
                                    Application.DoEvents();
                                    Check(input.Text == "Deniz: Eski ileti", "Preserve pasted history during asynchronous loading");
                                }
                                send.PerformClick();
                            }
                            catch (Exception ex) { failure = ex; history.Close(); }
                        };
                        ControlsIn(picker).OfType<Button>().Single(b => b.Text.StartsWith("Geçmişten")).PerformClick();
                        if (failure != null) picker.Close();
                    };
                    var result = picker.ShowDialog();
                    if (failure != null) throw failure;
                    Check(result == DialogResult.OK && picker.SelectedChat.Transcript == (readable ? recent : "Deniz: Eski ileti") &&
                        picker.SelectedChat.ConversationKey == "history-key" && empty.Messages.Length == 0,
                        "Use existing history for selected conversation with zero live events");
                }
            }
            Console.WriteLine("Automatic and pasted history, length limit and zero live events passed.");
        }

        private static void TestApiPicker()
        {
            var live = new LiveTranscript();
            var other = new LiveTranscript();
            other.Append("Başka konuşma", "Ada", false);
            var choices = new ApiChatOption[0];
            Func<ApiChatOption[]> read = () => choices;
            using (var picker = new ApiChatForm(read, () => "Açık sohbet: 0."))
            {
                Exception failure = null;
                picker.Shown += delegate
                {
                    try
                    {
                        var fields = ControlsIn(picker).ToArray();
                        var list = fields.OfType<ComboBox>().Single();
                        var status = fields.OfType<Label>().Single();
                        var prepare = fields.OfType<Button>().Single(b => b.Text == "Yanıt hazırla");
                        var refresh = fields.OfType<Button>().Single(b => b.Text == "Yenile");
                        Check(status.Text.Contains("Açık sohbet: 0") && !prepare.Enabled, "Empty API selection explains connection status");
                        choices = new[] { new ApiChatOption(live.Read("first", "Adsız sohbet", IntPtr.Zero), 0, 0) };
                        refresh.PerformClick();
                        Check(list.SelectedIndex == 0 && !prepare.Enabled && status.Text.Contains("henüz dinlenemiyor"),
                            "Unnamed conversation without a remote channel is listed");
                        choices[0] = new ApiChatOption(live.Read("first", "Adsız sohbet", IntPtr.Zero), 1, 1);
                        refresh.PerformClick();
                        Check(!prepare.Enabled && status.Text.Contains("önizlenebilen bir metin yok"), "Event received without usable text");
                        live.Append("Deneme", "Deniz", false);
                        choices = new[] { new ApiChatOption(other.Read("second", "Adsız sohbet", IntPtr.Zero), 1, 1),
                            new ApiChatOption(live.Read("first", "Adsız sohbet", IntPtr.Zero), 1, 1) };
                        refresh.PerformClick();
                        Check(list.SelectedIndex == 1 && prepare.Enabled && fields.OfType<TextBox>().Single().Text.Contains("Deneme"),
                            "Preserve conversation identity when duplicate titles reorder");
                        live.Append("Yeni", "Deniz", false);
                        choices[1] = new ApiChatOption(live.Read("first", "Adsız sohbet", IntPtr.Zero), 1, 2);
                        prepare.PerformClick();
                        Check(picker.SelectedChat == null && status.Text.Contains("değişti"), "Review new messages before generating");
                        prepare.PerformClick();
                    }
                    catch (Exception ex) { failure = ex; picker.DialogResult = DialogResult.Cancel; }
                };
                var result = picker.ShowDialog();
                if (failure != null) throw failure;
                Check(result == DialogResult.OK && picker.SelectedChat.ConversationKey == "first", "Use explicitly selected API chat");
                Console.WriteLine("API picker: empty, unnamed, unreadable, duplicate titles, refresh and explicit selection passed.");
            }
        }

        private static void TestLiveMessages()
        {
            Check(LyncMessages.MatchTitle("Deniz - Skype for Business Basic", new[] { "Ada", "Deniz" }) == 1,
                "Match a peer without an SDK window handle");
            Check(LyncMessages.MatchTitle("Deniz", new[] { "Deniz", "Deniz" }) < 0 &&
                LyncMessages.MatchTitle("Deniz", new[] { "Deniz", (string)null }) < 0 &&
                LyncMessages.MatchTitle("Deniz", new[] { "Denizhan" }) < 0, "Reject ambiguous or partial caption matches");
            var model = System.Reflection.Assembly.Load("Microsoft.Lync.Model, Version=15.0.0.0, Culture=neutral, PublicKeyToken=71e9bce111e9429c");
            Check(model.GetTypes().Any(t => t.FullName == "Microsoft.Lync.Model.LyncClient"), "Embedded Lync SDK and interop load");
            var live = new LiveTranscript();
            var detector = new IncomingMessages();
            Func<WatchReading> read = () => live.Read("sdk/test", "Deniz", new IntPtr(1));
            Check(!detector.Observe(read()), "Baseline empty API session");
            live.Append("Merhaba", "Deniz", false);
            Check(detector.Observe(read()) && read().Transcript == "Karşı taraf (Deniz): Merhaba", "Incoming API message");
            live.Append("Yanıt", null, true);
            Check(!detector.Observe(read()) && read().Transcript.EndsWith("Ben: Yanıt"), "Own reply");
            for (int i = 0; i < 24; i++) live.Append("Merhaba", "Deniz", false);
            Check(read().Messages.Select(m => m.Id).Distinct().Count() == 20, "Repeated API messages remain distinct");
            live.Append(new string('a', 7900), "Deniz", false);
            Check(read().Transcript.Length <= 8000 && read().Messages.Length < 20, "Whole-message API context limit");
            live.Append(new string('a', 8001), "Deniz", false);
            Check(read().Messages.Length == 0, "Unreadable latest event invalidates older context");
            Console.WriteLine("Embedded SDK loading, live incoming/outgoing messages and transcript bounds passed.");
        }

        private static void TestSave(string previewPath)
        {
            const Keys modifiers = Keys.Control | Keys.Alt | Keys.Shift;
            const string path = @"C:\Outlook\Ask.ai.dll";
            using (var registration = new ShortcutWindow())
            using (var otherRegistration = new ShortcutWindow())
            {
                Check(registration.TrySet(modifiers | Keys.F23), "The starting shortcut must register: " + Marshal.GetLastWin32Error());
                Check(otherRegistration.TrySet(modifiers | Keys.F24), "Another window must reserve the conflicting shortcut");
                bool opened = false;
                using (var dialog = new PreferencesForm("Deniz", path, true, registration.Current, ReplyTone.Formal, registration.TrySet,
                    () => "Lync API: test bağlantısı", openApiChat: () => opened = true))
                {
                    Exception failure = null;
                    dialog.Shown += delegate
                    {
                        try
                        {
                            var fields = ControlsIn(dialog).ToArray();
                            fields.OfType<Button>().Single(b => b.Text == "Lync API bağlantısını test et").PerformClick();
                            Check(fields.OfType<Label>().Any(l => l.Text == "Lync API: test bağlantısı"), "API diagnostic status is visible");
                            fields.OfType<Button>().Single(b => b.Text == "API sohbetinden yanıt hazırla").PerformClick();
                            Check(opened, "Select an API chat while preferences are open");
                            var key = fields.OfType<ComboBox>().Single(c => c.AccessibleName == "Kısayol tuşu");
                            var tone = fields.OfType<ComboBox>().Single(c => c.AccessibleName == "Yanıt tonu");
                            Check(dialog.DisplayName == "Deniz" && dialog.AssemblyPath == path &&
                                dialog.AutomaticSuggestions && dialog.Tone == ReplyTone.Formal && (string)key.SelectedItem == "F23",
                                "The form presents the current preferences");

                            if (!String.IsNullOrEmpty(previewPath))
                            {
                                using (var bitmap = new Bitmap(dialog.Width, dialog.Height))
                                {
                                    dialog.DrawToBitmap(bitmap, new Rectangle(Point.Empty, dialog.Size));
                                    bitmap.Save(previewPath);
                                }
                            }

                            key.SelectedItem = "F24";
                            ((Button)dialog.AcceptButton).PerformClick();
                            Check(dialog.DialogResult == DialogResult.None && registration.Current == (modifiers | Keys.F23) &&
                                fields.OfType<Label>().Any(c => c.Text.Contains("F24 kullanılamıyor")),
                                "A conflicting selection keeps the dialog open and the existing registration active");

                            key.SelectedItem = "F22";
                            tone.SelectedItem = "Samimi";
                            ((Button)dialog.AcceptButton).PerformClick();
                        }
                        catch (Exception ex)
                        {
                            failure = ex;
                            dialog.DialogResult = DialogResult.Cancel;
                        }
                    };
                    DialogResult result = dialog.ShowDialog();
                    if (failure != null) throw failure;
                    Check(result == DialogResult.OK && dialog.Tone == ReplyTone.Friendly &&
                        registration.Current == (modifiers | Keys.F22), "Save applies the new shortcut and selected tone");
                    Check(otherRegistration.TrySet(modifiers | Keys.F23), "The previous shortcut is released after a successful change");
                }
            }
        }

        private static IEnumerable<Control> ControlsIn(Control control)
        {
            foreach (Control child in control.Controls)
            {
                yield return child;
                foreach (Control descendant in ControlsIn(child)) yield return descendant;
            }
        }

        private static void Check(bool condition, string message)
        {
            if (!condition) throw new Exception(message);
        }
    }
}
