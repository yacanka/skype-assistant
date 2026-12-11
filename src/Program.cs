using System;
using System.Configuration;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace SkypeAssistant
{
    internal static class Program
    {
        [STAThread]
        private static void Main()
        {
            AppDomain.CurrentDomain.AssemblyResolve += LyncAssemblies.Resolve;
            RunAssistant();
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private static void RunAssistant()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            try
            {
                bool firstInstance;
                using (var instance = new Mutex(false, @"Local\SkypeReplyAssistant", out firstInstance))
                {
                    if (!firstInstance)
                        throw new InvalidOperationException("Skype Yanıt Asistanı zaten açık. Bildirim alanındaki simgesini kullan.");
                    using (var assistant = new AssistantContext()) Application.Run(assistant);
                }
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
        [UserScopedSetting, DefaultSettingValue("0")]
        public int Hotkey
        {
            get { return (int)this["Hotkey"]; }
            set { this["Hotkey"] = value; }
        }

        [UserScopedSetting, DefaultSettingValue("MatchConversation")]
        public ReplyTone Tone
        {
            get { return (ReplyTone)this["Tone"]; }
            set { this["Tone"] = value; }
        }
    }

    internal sealed class AssistantContext : ApplicationContext
    {
        private readonly ShortcutWindow shortcut = new ShortcutWindow();
        private readonly ContextMenuStrip menu = new ContextMenuStrip();
        private readonly NotifyIcon tray;
        private readonly Icon appIcon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        private readonly AssistantSettings settings = new AssistantSettings();
        private readonly System.Windows.Forms.Timer pollTimer = new System.Windows.Forms.Timer { Interval = 2000 };
        private readonly ToolStripMenuItem openSuggestion = new ToolStripMenuItem("Son otomatik öneriyi aç") { Enabled = false };
        private AutomaticReplies automatic;
        private readonly LyncMessages lync = new LyncMessages();
        private WatchReading suggestedChat;
        private string suggestedReply;
        private string selfDisplayName = String.Empty;
        private string outlookAssembly = String.Empty;
        private ReplyTone tone;
        private bool automaticSuggestions = true;
        private bool busy;
        private bool stopping;
        private DraftForm preview;
        private PreferencesForm preferences;

        internal AssistantContext()
        {
            Keys requestedShortcut = ShortcutWindow.Default;
            try
            {
                selfDisplayName = settings.SkypeDisplayName;
                outlookAssembly = settings.OutlookAssembly;
                automaticSuggestions = settings.AutomaticSuggestions;
                if (Enum.IsDefined(typeof(ReplyTone), settings.Tone)) tone = settings.Tone;
                if (ShortcutWindow.IsSupported((Keys)settings.Hotkey)) requestedShortcut = (Keys)settings.Hotkey;
            }
            catch (ConfigurationErrorsException) { }
            bool registered = shortcut.TrySet(requestedShortcut);
            if (!registered && requestedShortcut != ShortcutWindow.Default)
                shortcut.TrySet(ShortcutWindow.Default);

            menu.Items.Add(openSuggestion);
            var apiChats = new ToolStripMenuItem("API sohbetinden yanıt hazırla");
            menu.Items.Add(apiChats);
            menu.Opening += delegate { apiChats.Enabled = !busy && !stopping; };
            apiChats.Click += delegate { OpenApiChat(); };
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Tercihler…", null, delegate { OpenPreferences(); });
            menu.Items.Add("Çıkış", null, delegate { ExitThread(); });
            tray = new NotifyIcon
            {
                Icon = appIcon,
                Text = TrayText(),
                ContextMenuStrip = menu,
                Visible = true
            };
            tray.DoubleClick += delegate { OpenPreferences(); };
            tray.BalloonTipClicked += delegate { OpenSuggestion(); };
            openSuggestion.Click += delegate { OpenSuggestion(); };
            pollTimer.Tick += async delegate
            {
                lync.Refresh();
                var monitor = automatic;
                if (monitor != null) await monitor.PollAsync();
            };
            shortcut.Triggered += OnShortcut;
            RestartAutomatic();
            pollTimer.Start();
            string startMessage = automaticSuggestions
                ? "Otomatik öneriler yalnızca aktif Skype sohbetinde çalışır."
                : "Skype sohbetini açıp " + ShortcutWindow.Label(shortcut.Current) + " tuşlarına bas.";
            if (!registered)
                startMessage = shortcut.Current == Keys.None
                    ? "Kısayol kullanılamıyor. Tercihler'den başka bir kısayol seç."
                    : ShortcutWindow.Label(requestedShortcut) + " kullanılamıyor. " + ShortcutWindow.Label(shortcut.Current) + " etkin.";
            tray.ShowBalloonTip(4000, "Skype Yanıt Asistanı", startMessage, ToolTipIcon.Info);
        }

        private void RestartAutomatic()
        {
            if (automatic != null) automatic.Dispose();
            automatic = null;
            ClearSuggestion();
            if (stopping || !automaticSuggestions) return;

            string displayName = selfDisplayName;
            ReplyTone requestTone = tone;
            automatic = new AutomaticReplies(
                () => ReadActive(displayName),
                (chat, token) =>
                {
                    if (SkypeCapture.ForegroundWindow() != chat.Window)
                        return Task.FromCanceled<string>(new CancellationToken(true));
                    string path = ConfiguredAssembly();
                    if (path == null)
                        throw new InvalidOperationException("Tercihler'den Outlook asistanının Ask.ai.dll dosyasını seç.");
                    return ReplyService.GenerateAsync(path, chat.Transcript, null, null, token, requestTone);
                },
                (chat, reply) =>
                {
                    suggestedChat = chat;
                    suggestedReply = reply;
                    openSuggestion.Enabled = true;
                    tray.ShowBalloonTip(5000, "Otomatik yanıt önerisi hazır", "Son öneriyi görüntülemek için tıkla.", ToolTipIcon.Info);
                },
                ClearSuggestion,
                message => tray.ShowBalloonTip(5000, "Otomatik öneri hazırlanamadı", message, ToolTipIcon.Warning),
                expected => expected.ConversationKey.StartsWith("sdk/", StringComparison.Ordinal)
                    ? Task.FromResult(lync.Read(expected.Window, true))
                    : Task.Run(() => SkypeCapture.VerifySuggestion(expected, displayName)));
        }

        private Task<WatchReading> ReadActive(string displayName)
        {
            WatchReading chat = lync.Read(SkypeCapture.ForegroundWindow(), false);
            return chat == null ? Task.Run(() => SkypeCapture.Observe(displayName)) : Task.FromResult(chat);
        }

        private void ClearSuggestion()
        {
            suggestedChat = null;
            suggestedReply = null;
            openSuggestion.Enabled = false;
        }

        private async void OpenSuggestion()
        {
            if (busy || stopping || preferences != null || suggestedChat == null) return;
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
            string path = PreferencesForm.PickAssembly(null);
            if (path == null) return null;
            outlookAssembly = path;
            SaveSettings();
            RestartAutomatic();
            return path;
        }

        private string ConfiguredAssembly()
        {
            string path = outlookAssembly;
            if (!String.IsNullOrEmpty(path) && File.Exists(path)) return path;
            path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Ask.ai.dll");
            return File.Exists(path) ? path : null;
        }

        private void OpenPreferences()
        {
            if (busy || stopping || preferences != null) return;
            try
            {
                using (var dialog = new PreferencesForm(selfDisplayName, outlookAssembly, automaticSuggestions,
                    shortcut.Current, tone, shortcut.TrySet, () => { lync.Refresh(); return lync.Status; },
                    () => lync.ReadSelected(SkypeCapture.ForegroundWindow()), () => lync.HasOpenChats, OpenApiChat) { Icon = appIcon })
                {
                    preferences = dialog;
                    if (dialog.ShowDialog() != DialogResult.OK) return;
                    bool restart = selfDisplayName != dialog.DisplayName || outlookAssembly != dialog.AssemblyPath ||
                        automaticSuggestions != dialog.AutomaticSuggestions || tone != dialog.Tone;
                    selfDisplayName = dialog.DisplayName;
                    outlookAssembly = dialog.AssemblyPath;
                    automaticSuggestions = dialog.AutomaticSuggestions;
                    tone = dialog.Tone;
                    tray.Text = TrayText();
                    if (restart) RestartAutomatic();
                    SaveSettings();
                }
            }
            finally { preferences = null; }
        }

        private string TrayText()
        {
            return "Skype Yanıt Asistanı · " + ShortcutWindow.Label(shortcut.Current);
        }

        private void SaveSettings()
        {
            try
            {
                settings.SkypeDisplayName = selfDisplayName;
                settings.OutlookAssembly = outlookAssembly;
                settings.AutomaticSuggestions = automaticSuggestions;
                settings.Tone = tone;
                if (shortcut.Current != Keys.None) settings.Hotkey = (int)shortcut.Current;
                settings.Save();
            }
            catch (ConfigurationErrorsException) { Notify("Tercihler bu oturumda uygulandı. Ayarlar kaydedilemedi."); }
        }

        private async void OnShortcut(object sender, EventArgs args)
        {
            if (preview != null && preview.ContainsFocus) return;
            if (busy || stopping || preferences != null) return;
            busy = true;
            try
            {
                IntPtr target = SkypeCapture.ForegroundWindow();
                WatchReading observed = lync.ReadSelected(target);
                ChatSnapshot chat;
                if (observed != null && observed.Messages.Length > 0)
                    chat = new ChatSnapshot(observed.Title, observed.Transcript);
                else
                {
                    try { chat = await Task.Run(SkypeCapture.Bind(target, selfDisplayName)); }
                    catch (VisibleTextUnavailableException ex)
                    {
                        string hint = observed != null ? LyncMessages.Waiting : lync.HasOpenChats ? LyncMessages.SelectChat : "";
                        throw new InvalidOperationException((ex.Message + " " + hint).TrimEnd(), ex);
                    }
                }
                if (stopping) return;
                if (chat.NeedsReview)
                {
                    using (var review = new ConversationHistoryForm(chat.Title, _ => Task.FromResult(chat)))
                    {
                        if (review.ShowDialog() != DialogResult.OK || stopping) return;
                        chat = new ChatSnapshot(chat.Title, review.Transcript);
                    }
                }
                string path = ConfiguredAssembly() ?? ChooseAssembly();
                if (path == null || stopping) return;
                ShowDraft(chat.Title, chat.Transcript, path, null);
            }
            catch (InvalidOperationException ex) { if (!stopping) Notify(ex.Message); }
            catch (Exception) { if (!stopping) Notify("İşlem tamamlanamadı. Skype sohbetini ve Outlook asistanı ayarlarını kontrol et."); }
            finally { busy = false; }
        }

        private void OpenApiChat()
        {
            if (busy || stopping) return;
            busy = true;
            try
            {
                using (var dialog = new ApiChatForm(lync.Choices, () => lync.Status, ReadHistoryAsync) { Icon = appIcon })
                {
                    if (dialog.ShowDialog(preferences) != DialogResult.OK || stopping) return;
                    var chat = dialog.SelectedChat;
                    string path = preferences != null && File.Exists(preferences.AssemblyPath) ? preferences.AssemblyPath : ConfiguredAssembly();
                    if (path == null) path = preferences == null ? ChooseAssembly() : PreferencesForm.PickAssembly(preferences);
                    if (path != null && !stopping) ShowDraft(chat.Title, chat.Transcript, path, null, preferences);
                }
            }
            finally { busy = false; }
        }

        private async Task<ChatSnapshot> ReadHistoryAsync(string key, CancellationToken cancellation)
        {
            IntPtr window = lync.HistoryWindow(key, selectTab: true);
            bool manual = window == IntPtr.Zero;
            if (manual)
                window = ConversationHistoryForm.ChooseWindow(Form.ActiveForm);
            if (window == IntPtr.Zero)
                throw new InvalidOperationException("Geçmişi okumak için bir Skype penceresi seçin.");
            string caption = SkypeCapture.Caption(window);
            string name = selfDisplayName;
            var history = await Task.Run(() => SkypeCapture.ReadHistory(window, name, cancellation: cancellation), cancellation);
            if (stopping || (manual ? !SkypeCapture.VisibleConversation(window) || SkypeCapture.Caption(window) != caption
                                    : lync.HistoryWindow(key) != window))
                throw new InvalidOperationException("Geçmiş okunurken Skype konuşması değişti.");
            return history;
        }

        private void ShowDraft(string title, string transcript, string path, string preparedReply, Form owner = null)
        {
            if (preview != null) preview.Close();
            preview = new DraftForm(title, (previous, revision, token) =>
                ReplyService.GenerateAsync(path, transcript, previous, revision, token, tone), preparedReply) { Icon = appIcon };
            preview.FormClosed += delegate { preview = null; };
            if (owner != null)
            {
                using (var modal = preview) modal.ShowDialog(owner);
            }
            else
            {
                preview.Show();
                preview.Activate();
            }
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
                lync.Dispose();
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
