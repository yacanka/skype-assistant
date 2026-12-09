using System;
using System.Drawing;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace SkypeAssistant
{
    internal sealed class ConversationHistoryForm : Form
    {
        private readonly TextBox text = new TextBox { Multiline = true, Dock = DockStyle.Fill,
            ScrollBars = ScrollBars.Vertical, MaxLength = 0, AccessibleName = "Yanıtta kullanılacak sohbet geçmişi" };
        internal string Transcript { get { return text.Text.Trim(); } }

        internal ConversationHistoryForm(string title, Func<Task<string>> load)
        {
            Text = "Sohbet geçmişi – " + title;
            Font = SystemFonts.MessageBoxFont;
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(540, 350);
            MinimumSize = new Size(450, 290);
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Padding = new Padding(12) };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            Controls.Add(layout);
            var status = new Label { AutoSize = true, Dock = DockStyle.Fill, Text = "Skype penceresindeki iletiler okunuyor…" };
            var hint = new Label { AutoSize = true, Dock = DockStyle.Fill,
                Text = "Skype’taki iletileri adlarıyla birlikte kopyalayıp buraya yapıştırabilirsiniz. Yanıt aşağıdaki metinden hazırlanır." };
            layout.Controls.Add(status, 0, 0);
            layout.Controls.Add(hint, 0, 1);
            layout.Controls.Add(text, 0, 2);
            var buttons = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft };
            var close = new Button { AutoSize = true, Text = "Kapat", DialogResult = DialogResult.Cancel };
            var prepare = new Button { AutoSize = true, Text = "Yanıt hazırla", DialogResult = DialogResult.OK, Enabled = false };
            var count = new Label { AutoSize = true, Text = "0 / 8000" };
            buttons.Controls.AddRange(new Control[] { close, prepare, count });
            layout.Controls.Add(buttons, 0, 3);
            CancelButton = close;
            bool edited = false;
            text.TextChanged += delegate
            {
                edited = true;
                int length = Transcript.Length;
                prepare.Enabled = length > 0 && length <= TranscriptTail.CharacterLimit;
                count.Text = length + " / " + TranscriptTail.CharacterLimit;
                if (length > TranscriptTail.CharacterLimit) count.Text += " · Metni kısaltın";
            };
            Shown += async delegate
            {
                string result = null;
                string message = "Otomatik okuma yapılamadı.";
                try { result = await load(); }
                catch (InvalidOperationException ex) { message = ex.Message; }
                catch (Exception) { }
                if (IsDisposed || Disposing) return;
                if (edited) { status.Text = "Girdiğiniz sohbet geçmişi"; return; }
                if (String.IsNullOrWhiteSpace(result)) { status.Text = message; return; }
                text.Text = result;
                status.Text = "Skype penceresinden okunan geçmiş";
            };
        }
    }
}
