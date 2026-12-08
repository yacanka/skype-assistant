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

        private static void TestSave(string previewPath)
        {
            const Keys modifiers = Keys.Control | Keys.Alt | Keys.Shift;
            const string path = @"C:\Outlook\Ask.ai.dll";
            using (var registration = new ShortcutWindow())
            using (var otherRegistration = new ShortcutWindow())
            {
                Check(registration.TrySet(modifiers | Keys.F23), "The starting shortcut must register: " + Marshal.GetLastWin32Error());
                Check(otherRegistration.TrySet(modifiers | Keys.F24), "Another window must reserve the conflicting shortcut");
                using (var dialog = new PreferencesForm("Deniz", path, true, registration.Current, ReplyTone.Formal, registration.TrySet))
                {
                    Exception failure = null;
                    dialog.Shown += delegate
                    {
                        try
                        {
                            var fields = ControlsIn(dialog).ToArray();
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
