using System;
using System.Drawing;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace SkypeAssistant
{
    internal sealed class PreferencesForm : Form
    {
        private readonly CheckBox automatic = new CheckBox { Text = "Aktif sohbette otomatik yanıt öner", AutoSize = true };
        private readonly TextBox displayName = new TextBox { MaxLength = 180, Dock = DockStyle.Fill };
        private readonly TextBox assemblyPath = new TextBox { ReadOnly = true, Dock = DockStyle.Fill };
        private readonly CheckBox control = new CheckBox { Text = "Ctrl", AutoSize = true };
        private readonly CheckBox alt = new CheckBox { Text = "Alt", AutoSize = true };
        private readonly CheckBox shift = new CheckBox { Text = "Shift", AutoSize = true };
        private readonly ComboBox key = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 72 };
        private readonly ComboBox tone = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
        private readonly Label testStatus = new Label { AutoSize = true, MaximumSize = new Size(444, 0), UseMnemonic = false };
        private readonly Label saveStatus = new Label { AutoSize = true, MaximumSize = new Size(444, 0), UseMnemonic = false };

        internal bool AutomaticSuggestions { get { return automatic.Checked; } }
        internal string DisplayName { get { return displayName.Text.Trim(); } }
        internal string AssemblyPath { get { return assemblyPath.Text; } }
        internal ReplyTone Tone { get { return (ReplyTone)tone.SelectedIndex; } }

        internal PreferencesForm(string name, string path, bool automaticSuggestions, Keys shortcut, ReplyTone replyTone,
            Func<Keys, bool> setShortcut, Func<string> apiStatus = null, Func<WatchReading> activeApiChat = null, Func<bool> hasApiChats = null,
            Action openApiChat = null)
        {
            Text = "Skype Yanıt Asistanı – Tercihler";
            Font = SystemFonts.MessageBoxFont;
            AutoScaleMode = AutoScaleMode.Font;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterScreen;
            ShowInTaskbar = false;
            MinimizeBox = false;
            MaximizeBox = false;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;

            automatic.Checked = automaticSuggestions;
            displayName.Text = name;
            displayName.AccessibleName = "Skype görünen adım";
            assemblyPath.Text = path;
            assemblyPath.AccessibleName = "Outlook asistanı DLL dosyası";
            if (!ShortcutWindow.IsSupported(shortcut)) shortcut = ShortcutWindow.Default;
            control.Checked = (shortcut & Keys.Control) != 0;
            alt.Checked = (shortcut & Keys.Alt) != 0;
            shift.Checked = (shortcut & Keys.Shift) != 0;
            key.AccessibleName = "Kısayol tuşu";
            AddKeys(Keys.A, Keys.Z);
            AddKeys(Keys.D0, Keys.D9);
            AddKeys(Keys.F1, Keys.F24);
            key.SelectedItem = ShortcutWindow.KeyLabel(shortcut & Keys.KeyCode);
            tone.AccessibleName = "Yanıt tonu";
            tone.Items.AddRange(new object[] { "Sohbete uyumlu", "Resmî", "Samimi" });
            tone.SelectedIndex = (int)replyTone;

            var layout = new TableLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, ColumnCount = 2, Padding = new Padding(14) };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 135));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 325));
            Controls.Add(layout);

            var browse = new Button { Text = "Gözat…", AutoSize = true };
            browse.Click += delegate
            {
                string selection = PickAssembly(this);
                if (selection != null) assemblyPath.Text = selection;
            };
            var provider = new TableLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, ColumnCount = 2 };
            provider.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            provider.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            provider.Controls.Add(assemblyPath, 0, 0);
            provider.Controls.Add(browse, 1, 0);

            var test = new Button { Text = "Skype algılamasını test et", AutoSize = true };
            test.Click += async delegate
            {
                test.Enabled = false;
                testStatus.Text = "Birden fazla sohbet açıksa 3 saniye içinde test edeceğiniz sohbeti öne getirin.";
                try
                {
                    await Task.Delay(3000);
                    if (IsDisposed) return;
                    WatchReading apiChat = activeApiChat == null ? null : activeApiChat();
                    string sender = DisplayName;
                    if (apiChat != null && apiChat.Messages.Length > 0)
                    {
                        testStatus.Text = "Lync API etkin sohbete bağlandı (" + apiChat.Title + "). " +
                            "Bu oturumda okunabilen son ileti sayısı: " + apiChat.Messages.Length + ".";
                        return;
                    }
                    if (apiChat != null)
                    {
                        string resultText;
                        try
                        {
                            var history = await Task.Run(() => SkypeCapture.ReadHistory(apiChat.Window, sender, complete: false));
                            if (IsDisposed) return;
                            var after = activeApiChat();
                            resultText = after == null || after.ConversationKey != apiChat.ConversationKey || after.Window != apiChat.Window
                                ? "Test sırasında etkin sohbet değişti."
                                : history.NeedsReview ? "Penceredeki görünür metin önizlenebiliyor." : "Geçmiş okunabiliyor.";
                        }
                        catch (InvalidOperationException ex) { resultText = ex.Message; }
                        if (!IsDisposed) testStatus.Text = "Lync API bağlı. " + resultText;
                        return;
                    }
                    string fallback = hasApiChats != null && hasApiChats() ? LyncMessages.SelectChat : null;
                    string result = await Task.Run(() => SkypeCapture.Diagnose(sender, fallback));
                    if (!IsDisposed) testStatus.Text = result;
                }
                catch (Exception)
                {
                    if (!IsDisposed) testStatus.Text = "Skype algılaması test edilemedi. Sohbeti açıp yeniden deneyin.";
                }
                finally { if (!IsDisposed) test.Enabled = true; }
            };

            var save = new Button { Text = "Kaydet", AutoSize = true };
            var cancel = new Button { Text = "İptal", AutoSize = true, DialogResult = DialogResult.Cancel };
            save.Click += delegate
            {
                Keys selection = SelectedShortcut();
                if (!ShortcutWindow.IsSupported(selection))
                    saveStatus.Text = "Kısayol için Ctrl veya Alt ile birlikte bir tuş seçin.";
                else if (!setShortcut(selection))
                    saveStatus.Text = ShortcutWindow.Label(selection) + " kullanılamıyor. Başka bir kısayol seçin.";
                else
                    DialogResult = DialogResult.OK;
            };
            AcceptButton = save;
            CancelButton = cancel;

            AddRow(layout, "Skype görünen adım", displayName);
            AddRow(layout, "Outlook asistanı", provider);
            AddRow(layout, "Kısayol", Flow(control, alt, shift, key));
            AddRow(layout, "Yanıt tonu", tone);
            AddFullRow(layout, automatic);
            if (apiStatus != null)
            {
                var apiTest = new Button { Text = "Lync API bağlantısını test et", AutoSize = true };
                apiTest.Click += delegate { testStatus.Text = apiStatus(); };
                AddFullRow(layout, apiTest);
            }
            AddFullRow(layout, test);
            if (openApiChat != null)
            {
                var select = new Button { Text = "API sohbetinden yanıt hazırla", AutoSize = true };
                select.Click += delegate { openApiChat(); };
                AddFullRow(layout, select);
            }
            AddFullRow(layout, testStatus);
            AddFullRow(layout, saveStatus);
            var buttons = Flow(cancel, save);
            buttons.FlowDirection = FlowDirection.RightToLeft;
            AddFullRow(layout, buttons);
        }

        private void AddKeys(Keys first, Keys last)
        {
            for (Keys option = first; option <= last; option++)
                key.Items.Add(ShortcutWindow.KeyLabel(option));
        }

        private Keys SelectedShortcut()
        {
            string label = (string)key.SelectedItem;
            int digit;
            Keys selection = Int32.TryParse(label, out digit) ? Keys.D0 + digit : (Keys)Enum.Parse(typeof(Keys), label);
            if (control.Checked) selection |= Keys.Control;
            if (alt.Checked) selection |= Keys.Alt;
            if (shift.Checked) selection |= Keys.Shift;
            return selection;
        }

        private static FlowLayoutPanel Flow(params Control[] children)
        {
            var panel = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, WrapContents = false };
            panel.Controls.AddRange(children);
            return panel;
        }

        private static void AddRow(TableLayoutPanel layout, string label, Control field)
        {
            int row = layout.RowCount++;
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left }, 0, row);
            layout.Controls.Add(field, 1, row);
        }

        private static void AddFullRow(TableLayoutPanel layout, Control field)
        {
            int row = layout.RowCount++;
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.Controls.Add(field, 0, row);
            layout.SetColumnSpan(field, 2);
        }

        internal static string PickAssembly(IWin32Window owner)
        {
            using (var picker = new OpenFileDialog
            {
                Title = "Kurumunun Outlook asistanı klasöründeki Ask.ai.dll dosyasını seç",
                Filter = "Outlook asistanı (Ask.ai.dll)|Ask.ai.dll",
                RestoreDirectory = true
            })
                return picker.ShowDialog(owner) == DialogResult.OK ? picker.FileName : null;
        }
    }
}
