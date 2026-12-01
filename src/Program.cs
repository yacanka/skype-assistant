using System;
using System.Configuration;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace SkypeAssistant
{
    internal static class Program
    {
        [STAThread]
        private static void Main()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            try
            {
                using (var assistant = new AssistantContext()) Application.Run(assistant);
            }
            catch (InvalidOperationException ex)
            {
                MessageBox.Show(ex.Message, "Skype Yanıt Asistanı", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }
    }

    internal sealed class AssistantSettings : ApplicationSettingsBase
    {
        [UserScopedSetting, DefaultSettingValue("True")]
        public bool AutomaticSuggestions
        {
            get { return (bool)this["AutomaticSuggestions"]; }
            set { this["AutomaticSuggestions"] = value; }
        }

        [UserScopedSetting, DefaultSettingValue("")]
        public string OutlookAssembly
        {
            get { return (string)this["OutlookAssembly"]; }
            set { this["OutlookAssembly"] = value; }
        }

        [UserScopedSetting, DefaultSettingValue("")]
        public string SkypeDisplayName
        {
            get { return (string)this["SkypeDisplayName"]; }
            set { this["SkypeDisplayName"] = value; }
        }
    }

    internal sealed class ShortcutWindow : Form
    {
        private const int ShortcutId = 1;
        private const int HotkeyMessage = 0x0312;
        private IntPtr registeredWindow;
        internal event EventHandler Triggered;

        [DllImport("user32.dll")]
        private static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint key);

        [DllImport("user32.dll")]
        private static extern bool UnregisterHotKey(IntPtr window, int id);

        internal ShortcutWindow()
        {
            const uint controlAltNoRepeat = 0x4003;
            if (!RegisterHotKey(Handle, ShortcutId, controlAltNoRepeat, (uint)Keys.F8))
            {
                Dispose();
                throw new InvalidOperationException("Ctrl+Alt+F8 kullanılıyor. Asistanın zaten açık olup olmadığını bildirim alanından kontrol et.");
            }
            registeredWindow = Handle;
        }

        protected override void WndProc(ref Message message)
        {
            if (message.Msg == HotkeyMessage && message.WParam.ToInt32() == ShortcutId && Triggered != null)
                Triggered(this, EventArgs.Empty);
            base.WndProc(ref message);
        }

        protected override void OnHandleDestroyed(EventArgs args)
        {
            if (registeredWindow != IntPtr.Zero)
            {
                UnregisterHotKey(registeredWindow, ShortcutId);
                registeredWindow = IntPtr.Zero;
            }
            base.OnHandleDestroyed(args);
        }
    }

    internal sealed class AssistantContext : ApplicationContext
    {
        private readonly ShortcutWindow shortcut = new ShortcutWindow();
        private readonly ContextMenuStrip menu = new ContextMenuStrip();
        private readonly NotifyIcon tray;
        private readonly Icon appIcon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        private readonly AssistantSettings settings = new AssistantSettings();
        private readonly Timer pollTimer = new Timer { Interval = 2000 };
        private readonly ToolStripMenuItem automaticMode = new ToolStripMenuItem("Otomatik yanıt önerileri") { CheckOnClick = true };
        private readonly ToolStripMenuItem openSuggestion = new ToolStripMenuItem("Son otomatik öneriyi aç") { Enabled = false };
        private AutomaticReplies automatic;
        private WatchReading suggestedChat;
        private string suggestedReply;
        private string selfDisplayName;
        private bool busy;
        private bool stopping;
        private DraftForm preview;

        internal AssistantContext()
        {
            try
            {
                selfDisplayName = settings.SkypeDisplayName;
                automaticMode.Checked = settings.AutomaticSuggestions;
            }
            catch (ConfigurationErrorsException) { selfDisplayName = String.Empty; }
            menu.Items.Add(automaticMode);
            menu.Items.Add(openSuggestion);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Outlook asistanını seç…", null, delegate { if (!busy) ChooseAssembly(); });
            menu.Items.Add("Skype görünen adım…", null, delegate { if (!busy) EditDisplayName(); });
            menu.Items.Add("Çıkış", null, delegate { ExitThread(); });
            tray = new NotifyIcon
            {
                Icon = appIcon,
                Text = "Skype Yanıt Asistanı · Ctrl+Alt+F8",
                ContextMenuStrip = menu,
                Visible = true
            };
            tray.DoubleClick += delegate { if (!busy) ChooseAssembly(); };
            tray.BalloonTipClicked += delegate { OpenSuggestion(); };
            openSuggestion.Click += delegate { OpenSuggestion(); };
            automaticMode.CheckedChanged += delegate
            {
                RestartAutomatic();
                try
                {
                    settings.AutomaticSuggestions = automaticMode.Checked;
                    settings.Save();
                }
                catch (ConfigurationErrorsException) { Notify("Otomatik öneri tercihi bu oturumda uygulandı. Ayar kaydedilemedi."); }
            };
            pollTimer.Tick += async delegate
            {
                var monitor = automatic;
                if (monitor != null) await monitor.PollAsync();
            };
            shortcut.Triggered += OnShortcut;
            RestartAutomatic();
            string startMessage = automaticMode.Checked
                ? "Otomatik yanıt önerileri açık. Tercihini bu simgenin menüsünden değiştirebilirsin."
                : "Skype sohbetini açıp Ctrl+Alt+F8 tuşlarına bas.";
            tray.ShowBalloonTip(4000, "Skype Yanıt Asistanı", startMessage, ToolTipIcon.Info);
        }

        private void RestartAutomatic()
        {
            pollTimer.Stop();
            if (automatic != null) automatic.Dispose();
            automatic = null;
            ClearSuggestion();
            if (stopping || !automaticMode.Checked) return;

            IntPtr watchedWindow = IntPtr.Zero;
            string confirmedKey = null;
            string displayName = selfDisplayName;
            automatic = new AutomaticReplies(
                () => Task.Run(() => SkypeCapture.Observe(ref watchedWindow, displayName, ref confirmedKey)),
                (chat, token) =>
                {
                    string path = ConfiguredAssembly();
                    if (path == null)
                        throw new InvalidOperationException("Bildirim alanındaki menüden “Outlook asistanını seç…” ile Ask.ai.dll dosyasını seç.");
                    return ReplyService.GenerateAsync(path, chat.Transcript, null, null, token);
                },
                (chat, reply) =>
                {
                    suggestedChat = chat;
                    suggestedReply = reply;
                    openSuggestion.Enabled = true;
                    tray.ShowBalloonTip(5000, "Otomatik yanıt önerisi hazır", "Son öneriyi görüntülemek için tıkla.", ToolTipIcon.Info);
                },
                ClearSuggestion,
                message => tray.ShowBalloonTip(5000, "Otomatik öneri hazırlanamadı", message, ToolTipIcon.Warning));
            pollTimer.Start();
        }

        private void ClearSuggestion()
        {
            suggestedChat = null;
            suggestedReply = null;
            openSuggestion.Enabled = false;
        }

        private async void OpenSuggestion()
        {
            if (busy || stopping || suggestedChat == null) return;
            var monitor = automatic;
            var chat = suggestedChat;
            busy = true;
            try
            {
                if (!await monitor.ConfirmReadyAsync(chat) || stopping || chat != suggestedChat)
                {
                    if (!stopping && monitor == automatic)
                        tray.ShowBalloonTip(3500, "Öneri güncel değil", "Sohbetin son durumu değişti veya şu anda okunamıyor.", ToolTipIcon.Info);
                    return;
                }
                string path = ConfiguredAssembly();
                if (path == null) { Notify("Outlook asistanının dosyasını yeniden seç."); return; }
                ShowDraft(chat.Title, chat.Transcript, path, suggestedReply);
                ClearSuggestion();
            }
            finally { busy = false; }
        }

        private string ChooseAssembly()
        {
            using (var picker = new OpenFileDialog
            {
                Title = "Kurumunun Outlook asistanı klasöründeki Ask.ai.dll dosyasını seç",
                Filter = "Outlook asistanı (Ask.ai.dll)|Ask.ai.dll",
                RestoreDirectory = true
            })
            {
                if (picker.ShowDialog() != DialogResult.OK) return null;
                settings.OutlookAssembly = picker.FileName;
                try { settings.Save(); }
                catch (ConfigurationErrorsException) { Notify("Dosya yolu bu oturum için seçildi. Ayar kaydedilemedi."); }
                RestartAutomatic();
                return picker.FileName;
            }
        }

        private string ConfiguredAssembly()
        {
            string path = settings.OutlookAssembly;
            if (!String.IsNullOrEmpty(path) && File.Exists(path)) return path;
            path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Ask.ai.dll");
            return File.Exists(path) ? path : null;
        }

        private void EditDisplayName()
        {
            using (var dialog = new Form
            {
                Text = "Skype görünen adım",
                Icon = appIcon,
                FormBorderStyle = FormBorderStyle.FixedDialog,
                StartPosition = FormStartPosition.CenterScreen,
                MaximizeBox = false, MinimizeBox = false, ClientSize = new Size(395, 115)
            })
            {
                var label = new Label { Text = "Skype mesajlarında görünen kendi adın", AutoSize = true, Location = new Point(12, 12) };
                var name = new TextBox { Text = selfDisplayName, MaxLength = 180, Bounds = new Rectangle(12, 37, 370, 25) };
                var save = new Button { Text = "Kaydet", DialogResult = DialogResult.OK, Location = new Point(226, 75) };
                var cancel = new Button { Text = "İptal", DialogResult = DialogResult.Cancel, Location = new Point(307, 75) };
                dialog.Controls.AddRange(new Control[] { label, name, save, cancel });
                dialog.AcceptButton = save;
                dialog.CancelButton = cancel;
                if (dialog.ShowDialog() != DialogResult.OK) return;
                selfDisplayName = name.Text.Trim();
                settings.SkypeDisplayName = selfDisplayName;
                try { settings.Save(); }
                catch (ConfigurationErrorsException) { Notify("Görünen ad bu oturum için seçildi. Ayar kaydedilemedi."); }
                RestartAutomatic();
            }
        }

        private async void OnShortcut(object sender, EventArgs args)
        {
            if (preview != null && preview.ContainsFocus) return;
            if (busy || stopping) return;
            busy = true;
            try
            {
                IntPtr target = SkypeCapture.ForegroundWindow();
                Func<ChatSnapshot> read = SkypeCapture.Bind(target, selfDisplayName);
                var chat = await Task.Run(read);
                if (stopping) return;
                string path = ConfiguredAssembly() ?? ChooseAssembly();
                if (path == null || stopping) return;
                ShowDraft(chat.Title, chat.Transcript, path, null);
            }
            catch (InvalidOperationException ex) { if (!stopping) Notify(ex.Message); }
            catch (Exception) { if (!stopping) Notify("İşlem tamamlanamadı. Skype sohbetini ve Outlook asistanı ayarlarını kontrol et."); }
            finally { busy = false; }
        }

        private void ShowDraft(string title, string transcript, string path, string preparedReply)
        {
            if (preview != null) preview.Close();
            preview = new DraftForm(title, (previous, revision, token) =>
                ReplyService.GenerateAsync(path, transcript, previous, revision, token), preparedReply) { Icon = appIcon };
            preview.FormClosed += delegate { preview = null; };
            preview.Show();
            preview.Activate();
        }

        private static void Notify(string message)
        {
            MessageBox.Show(message, "Skype Yanıt Asistanı", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && !stopping)
            {
                stopping = true;
                RestartAutomatic();
                pollTimer.Dispose();
                if (preview != null) preview.Close();
                tray.Visible = false;
                tray.Dispose();
                appIcon.Dispose();
                menu.Dispose();
                shortcut.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
