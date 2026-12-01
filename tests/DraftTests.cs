using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using SkypeAssistant;

internal static class DraftTests
{
    [STAThread]
    private static int Main()
    {
        var first = new TaskCompletionSource<string>();
        var second = new TaskCompletionSource<string>();
        int requests = 0;
        string previous = null;
        string revision = null;
        CancellationToken pending = CancellationToken.None;
        using (var form = new DraftForm("Deneme sohbeti", (draft, edit, token) =>
        {
            previous = draft;
            revision = edit;
            pending = token;
            return ++requests == 1 ? first.Task : second.Task;
        }))
        {
            form.ShowInTaskbar = false;
            form.Opacity = 0;
            form.Show();
            PumpUntil(() => requests == 1);
            var copy = (Button)form.Controls.Find("copy", true).Single();
            var revise = (Button)form.Controls.Find("revise", true).Single();
            var input = (TextBox)form.Controls.Find("instruction", true).Single();
            var result = (TextBox)form.Controls.Find("draft", true).Single();
            Require(!copy.Enabled && !revise.Enabled, "Pending draft can be copied");
            first.SetResult("İlk taslak");
            PumpUntil(() => copy.Enabled);
            Require(result.Text == "İlk taslak", "Initial draft mismatch");
            input.Text = "Kısalt";
            revise.PerformClick();
            Require(requests == 2 && previous == "İlk taslak" && revision == "Kısalt", "Revision lost its context");
            Require(!copy.Enabled, "Partial revision can be copied");
            second.SetResult("Kısa taslak");
            PumpUntil(() => copy.Enabled);
            Require(result.Text == "Kısa taslak", "Revision was not selected");
            form.Close();
        }
        int automaticRequests = 0;
        using (var form = new DraftForm("Otomatik sohbet", (draft, edit, token) =>
        {
            automaticRequests++;
            Require(draft == "Hazır öneri" && edit == "Kısalt", "Automatic revision lost its draft");
            return Task.FromResult("Kısa öneri");
        }, "Hazır öneri"))
        {
            form.ShowInTaskbar = false;
            form.Opacity = 0;
            form.Show();
            Application.DoEvents();
            var copy = (Button)form.Controls.Find("copy", true).Single();
            var result = (TextBox)form.Controls.Find("draft", true).Single();
            Require(automaticRequests == 0 && copy.Enabled && result.Text == "Hazır öneri", "Opening a prepared reply must reuse it");
            form.Controls.Find("instruction", true).Single().Text = "Kısalt";
            ((Button)form.Controls.Find("revise", true).Single()).PerformClick();
            PumpUntil(() => result.Text == "Kısa öneri");
            Require(automaticRequests == 1, "A revision should make one request");
            form.Close();
        }
        var late = new TaskCompletionSource<string>();
        using (var form = new DraftForm("İptal", (draft, edit, token) =>
        {
            pending = token;
            return late.Task;
        }))
        {
            form.ShowInTaskbar = false;
            form.Opacity = 0;
            form.Show();
            Application.DoEvents();
            form.Close();
            Require(pending.IsCancellationRequested, "Closing did not cancel the request");
            late.SetResult("Geç sonuç");
            Application.DoEvents();
        }
        Console.WriteLine("Draft tests passed");
        return 0;
    }

    private static void PumpUntil(Func<bool> condition)
    {
        var limit = DateTime.UtcNow.AddSeconds(5);
        while (!condition() && DateTime.UtcNow < limit)
        {
            Application.DoEvents();
            Thread.Sleep(10);
        }
        Require(condition(), "UI timed out");
    }

    private static void Require(bool value, string message)
    {
        if (!value) throw new Exception(message);
    }
}
