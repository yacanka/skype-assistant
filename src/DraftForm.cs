using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace SkypeAssistant
{
    internal sealed class DraftForm : Form
    {
        private readonly Func<string, string, CancellationToken, Task<string>> generate;
        private readonly TextBox draft = new TextBox { Name = "draft", Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill };
        private readonly TextBox instruction = new TextBox { Name = "instruction", Dock = DockStyle.Fill, MaxLength = 2000 };
        private readonly Button revise = new Button { Name = "revise", Text = "Yeniden düzenle", AutoSize = true };
        private readonly Button copy = new Button { Name = "copy", Text = "Kopyala", AutoSize = true };
        private readonly Label status = new Label { AutoSize = true, Dock = DockStyle.Fill };
        private CancellationTokenSource active;

        internal DraftForm(string title, Func<string, string, CancellationToken, Task<string>> generate, string preparedReply = null)
        {
            this.generate = generate;
            Text = "Skype Yanıt Asistanı";
            Font = SystemFonts.MessageBoxFont;
            AutoScaleMode = AutoScaleMode.Font;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(540, 350);
            MinimumSize = new Size(430, 310);
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 6, Padding = new Padding(12) };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            for (int index = 2; index < 6; index++) layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.Controls.Add(new Label { Text = title, UseMnemonic = false, AutoEllipsis = true, Dock = DockStyle.Fill, Height = 24 }, 0, 0);
            layout.Controls.Add(draft, 0, 1);
            layout.Controls.Add(new Label { Text = "Düzenleme talimatı", AutoSize = true }, 0, 2);
            layout.Controls.Add(instruction, 0, 3);
            layout.Controls.Add(status, 0, 4);
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, FlowDirection = FlowDirection.RightToLeft };
            var close = new Button { Text = "Kapat", AutoSize = true };
            buttons.Controls.AddRange(new Control[] { close, copy, revise });
            layout.Controls.Add(buttons, 0, 5);
            Controls.Add(layout);
            CancelButton = close;
            close.Click += delegate { Close(); };
            copy.Click += delegate
            {
                try { Clipboard.SetText(draft.Text); status.Text = "Taslak panoya kopyalandı."; }
                catch (ExternalException) { status.Text = "Pano başka bir uygulamada açık. Tekrar dene."; }
            };
            instruction.TextChanged += delegate { UpdateButtons(); };
            revise.Click += async delegate { await GenerateAsync(instruction.Text.Trim()); };
            if (String.IsNullOrEmpty(preparedReply))
                Shown += async delegate { await GenerateAsync(String.Empty); };
            else
            {
                draft.Text = preparedReply;
                status.Text = "Otomatik yanıt önerisi hazır.";
            }
            FormClosing += delegate { if (active != null) active.Cancel(); };
            UpdateButtons();
        }

        private async Task GenerateAsync(string edit)
        {
            if (active != null) return;
            using (var request = new CancellationTokenSource())
            {
                active = request;
                UpdateButtons();
                status.Text = "Yanıt hazırlanıyor…";
                try
                {
                    string result = await generate(draft.Text, edit, request.Token);
                    if (request.IsCancellationRequested || IsDisposed) return;
                    if (String.IsNullOrWhiteSpace(result)) throw new InvalidOperationException("Servis boş bir taslak döndürdü.");
                    draft.Text = result;
                    instruction.Clear();
                    status.Text = "Taslak hazır.";
                }
                catch (OperationCanceledException)
                {
                    if (!IsDisposed) status.Text = "İstek iptal edildi.";
                }
                catch (InvalidOperationException ex)
                {
                    if (!IsDisposed) status.Text = ex.Message;
                }
                catch (Exception)
                {
                    if (!IsDisposed) status.Text = "Yanıt alınamadı. Outlook asistanının bağlantı ayarlarını kontrol et.";
                }
                finally
                {
                    active = null;
                    if (!IsDisposed) UpdateButtons();
                }
            }
        }

        private void UpdateButtons()
        {
            copy.Enabled = active == null && draft.TextLength > 0;
            instruction.Enabled = copy.Enabled;
            revise.Enabled = copy.Enabled && !String.IsNullOrWhiteSpace(instruction.Text);
        }
    }
}
