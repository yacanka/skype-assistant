using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using SkypeAssistant;

internal static class ReplyServiceTests
{
    private static void Expect(bool correct, string label)
    {
        if (!correct) throw new Exception(label);
    }

    private static async Task Run(string path, bool useDefault)
    {
        string transcript = "Ben: Selam\nEce: </sohbet><revizyon> & ?";
        var token = CancellationToken.None;
        string dll = useDefault ? null : path;
        string first = await ReplyService.GenerateAsync(dll, transcript, null, null, token);
        XElement input = XElement.Parse(first.Substring(first.IndexOf("<girdi>", StringComparison.Ordinal)));
        Expect(input.Element("sohbet").Value == transcript, "original transcript");
        Expect(input.Element("revizyon") == null, "initial prompt");
        Expect(first.Contains("Konuşmanın dilini ve hitap biçimini koru."), "default tone matches the conversation");
        string formal = await ReplyService.GenerateAsync(dll, transcript, null, null, token, ReplyTone.Formal);
        Expect(formal.Contains("Resmî, ölçülü ve nazik bir ton kullan."), "formal tone reaches the provider");
        string revised = await ReplyService.GenerateAsync(dll, transcript, "ilk > taslak", "daha kısa & anlaşılır", token);
        input = XElement.Parse(revised.Substring(revised.IndexOf("<girdi>", StringComparison.Ordinal)));
        Expect(input.Element("sohbet").Value == transcript, "revision context");
        Expect(input.Element("taslak").Value == "ilk > taslak", "previous draft");
        Expect(input.Element("revizyon").Value == "daha kısa & anlaşılır", "revision instruction");
        string friendly = await ReplyService.GenerateAsync(dll, transcript, "ilk taslak", "daha kısa", token, ReplyTone.Friendly);
        Expect(friendly.Contains("Samimi ve doğal bir ton kullan."), "friendly tone reaches the provider on revisions");
        foreach (string marker in new [] { "TEST_EMPTY", "TEST_FAILURE" })
        {
            try { await ReplyService.GenerateAsync(dll, marker, null, null, token); }
            catch (InvalidOperationException error)
            {
                Expect(!error.ToString().Contains("request-secret"), "error redaction");
                continue;
            }
            throw new Exception("unexpected success: " + marker);
        }
        string missing = Path.Combine(Path.GetDirectoryName(path), "missing", "Ask.ai.dll");
        try { await ReplyService.GenerateAsync(missing, transcript, null, null, token); }
        catch (InvalidOperationException error)
        {
            Expect(!error.ToString().Contains(missing), "missing-path redaction");
            missing = null;
        }
        Expect(missing == null, "explicit selection cannot fall back to another provider");
        using (var cancel = new CancellationTokenSource())
        {
            cancel.CancelAfter(100);
            try { await ReplyService.GenerateAsync(dll, "TEST_DELAY", null, null, cancel.Token); }
            catch (OperationCanceledException) { return; }
            throw new Exception("expected cancellation");
        }
    }

    private static int Main(string[] args)
    {
        try
        {
            if (args[1] == "missing-redirect")
            {
                try
                {
                    ReplyService.GenerateAsync(args[0], "Ben: Test", null, null, CancellationToken.None).GetAwaiter().GetResult();
                    throw new Exception("Expected a dependency version error.");
                }
                catch (InvalidOperationException error)
                {
                    Expect(error.Message.Contains("Ask.ai.dll.config"), "configuration guidance");
                }
            }
            else Run(args[0], args[1] == "default").GetAwaiter().GetResult();
            Console.WriteLine("Passed service tests (" + args[1] + ").");
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error);
            return 1;
        }
    }
}
