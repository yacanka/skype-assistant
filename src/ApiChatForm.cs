using System;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace SkypeAssistant
{
    internal sealed class ApiChatOption
    {
        internal readonly WatchReading Reading;
        internal readonly int RemoteChannels;
        internal readonly int Received;

        internal ApiChatOption(WatchReading reading, int remoteChannels, int received)
        {
            Reading = reading;
            RemoteChannels = remoteChannels;
            Received = received;
        }

        public override string ToString() { return Reading.Title; }
    }

    internal sealed class ApiChatForm : Form
    {
        private readonly ComboBox chats = new ComboBox { Dock = DockStyle.Top, DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = "API sohbetleri" };
        private readonly Label status = new Label { AutoSize = true, MaximumSize = new Size(490, 0), UseMnemonic = false };
        private readonly TextBox preview = new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true,
            ScrollBars = ScrollBars.Vertical, AccessibleName = "Bu oturumda alınan iletiler" };
        private readonly Button prepare = new Button { AutoSize = true, Text = "Yanıt hazırla" };
        private readonly Button history = new Button { AutoSize = true, Text = "Geçmişten yanıt hazırla…" };
        private readonly Func<ApiChatOption[]> read;
        private readonly Func<string> connectionStatus;
        internal WatchReading SelectedChat { get; private set; }

        internal ApiChatForm(Func<ApiChatOption[]> read, Func<string> connectionStatus,
            Func<string, CancellationToken, Task<ChatSnapshot>> readHistory = null)
        {
            this.read = read;
            this.connectionStatus = connectionStatus;
            Text = "API sohbetinden yanıt hazırla";
            Font = SystemFonts.MessageBoxFont;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(520, 330);
            MinimumSize = new Size(440, 290);
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Padding = new Padding(12) };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            Controls.Add(layout);
            layout.Controls.Add(chats, 0, 0);
            layout.Controls.Add(status, 0, 1);
            layout.Controls.Add(preview, 0, 2);
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, FlowDirection = FlowDirection.RightToLeft };
            var close = new Button { AutoSize = true, Text = "Kapat", DialogResult = DialogResult.Cancel };
            var refresh = new Button { AutoSize = true, Text = "Yenile" };
            buttons.Controls.AddRange(new Control[] { close, prepare, history, refresh });
            layout.Controls.Add(buttons, 0, 3);
            CancelButton = close;
            chats.SelectedIndexChanged += delegate { ShowSelection(); };
            refresh.Click += delegate { Reload(); };
            history.Click += delegate
            {
                var selected = ((ApiChatOption)chats.SelectedItem).Reading;
                using (var dialog = new ConversationHistoryForm(selected.Title, cancellation => readHistory == null ?
                    Task.FromResult<ChatSnapshot>(null) : readHistory(selected.ConversationKey, cancellation)))
                {
                    if (dialog.ShowDialog(this) != DialogResult.OK) return;
                    Reload();
                    var current = chats.SelectedItem as ApiChatOption;
                    if (current == null || current.Reading.ConversationKey != selected.ConversationKey)
                    {
                        status.Text = "Seçtiğiniz sohbet kapandı. Başka bir sohbet seçin.";
                        return;
                    }
                    SelectedChat = new WatchReading(selected.ConversationKey, selected.Title, dialog.Transcript,
                        new WatchMessage[0], selected.Window);
                    DialogResult = DialogResult.OK;
                }
            };
            prepare.Click += delegate
            {
                var before = (ApiChatOption)chats.SelectedItem;
                Reload();
                var after = chats.SelectedItem as ApiChatOption;
                if (after == null || !prepare.Enabled) return;
                if (before.Reading.ConversationKey != after.Reading.ConversationKey ||
                    !before.Reading.Messages.Select(m => m.Id).SequenceEqual(after.Reading.Messages.Select(m => m.Id)))
                {
                    status.Text += " İletiler değişti. Güncel önizlemeyi kontrol edin.";
                    return;
                }
                SelectedChat = after.Reading;
                DialogResult = DialogResult.OK;
            };
            Reload();
        }

        private void Reload()
        {
            var previous = chats.SelectedItem as ApiChatOption;
            var options = read();
            chats.Items.Clear();
            chats.Items.AddRange(options);
            chats.SelectedIndex = previous == null ? (options.Length == 1 ? 0 : -1) :
                Array.FindIndex(options, c => c.Reading.ConversationKey == previous.Reading.ConversationKey);
            ShowSelection();
        }

        private void ShowSelection()
        {
            var choice = chats.SelectedItem as ApiChatOption;
            history.Enabled = choice != null;
            prepare.Enabled = choice != null && choice.Reading.Messages.Length > 0;
            preview.Text = choice == null ? "" : choice.Reading.Transcript;
            if (choice == null)
            {
                status.Text = chats.Items.Count == 0 ? connectionStatus() : "Önizlemek için bir sohbet seçin.";
                return;
            }
            status.Text = String.Format("Karşı tarafın ileti kanalı: {0}. Bu oturumda alınan gelen ileti: {1}. Okunabilir canlı ileti: {2}.",
                choice.RemoteChannels, choice.Received, choice.Reading.Messages.Length);
            if (prepare.Enabled) return;
            if (choice.RemoteChannels == 0)
                status.Text += " Karşı tarafın kanalı henüz dinlenemiyor.";
            else if (choice.Received > 0)
                status.Text += " İleti olayı alındı ancak önizlenebilen bir metin yok.";
            else
                status.Text += " Bu sohbete yeni bir test iletisi geldikten sonra Yenile’ye basın.";
        }
    }
}
