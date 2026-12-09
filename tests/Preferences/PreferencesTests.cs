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
                using (var dialog = new PreferencesForm("Deniz", path, true, registration.Current, ReplyTone.Formal, registration.TrySet,
                    () => "Lync API: test bağlantısı"))
                {
                    Exception failure = null;
                    dialog.Shown += delegate
                    {
                        try
                        {
                            var fields = ControlsIn(dialog).ToArray();
                            fields.OfType<Button>().Single(b => b.Text == "Lync API bağlantısını test et").PerformClick();
                            Check(fields.OfType<Label>().Any(l => l.Text == "Lync API: test bağlantısı"), "API diagnostic status is visible");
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
