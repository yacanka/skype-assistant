using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace SkypeAssistant
{
    internal static class AutomaticFlowTests
    {
        private static int checks;

        private static void Check(bool condition, string name)
        {
            if (!condition) throw new Exception(name);
            checks++;
        }

        private static WatchReading Chat(string key, params string[] ids)
        {
            var rows = ids.Select(id => new WatchMessage(id, id, id.StartsWith("self"))).ToArray();
            return new WatchReading(key, key, String.Join("\r\n", ids), rows);
        }

        private sealed class Fixture : IDisposable
        {
            internal readonly AutomaticReplies Monitor;
            internal readonly List<WatchReading> Requests = new List<WatchReading>();
            internal readonly List<string> Published = new List<string>();
            internal readonly List<string> Errors = new List<string>();
            internal int Clears;
            internal int Reads;
            internal Task<WatchReading> Reading;
            internal TaskCompletionSource<string> Result;
            internal CancellationToken Token;

            internal Fixture()
            {
                Monitor = new AutomaticReplies(() => { Reads++; return Reading; },
                    (chat, token) => {
                        Requests.Add(chat);
                        Token = token;
                        Result = new TaskCompletionSource<string>();
                        return Result.Task;
                    },
                    (chat, reply) => Published.Add(chat.ConversationKey + "/" + reply),
                    () => Clears++, Errors.Add, expected => { Reads++; return Reading; });
            }

            internal Task Poll(WatchReading reading)
            {
                Reading = Task.FromResult(reading);
                return Monitor.PollAsync();
            }

            internal async Task StartRequest()
            {
                await Poll(Chat("A", "1"));
                await Poll(Chat("A", "1", "2"));
                Check(Requests.Count == 1 && Requests[0].Messages.Length == 2, "Only the new incoming message starts a request");
            }

            internal async Task<WatchReading> Publish()
            {
                await StartRequest();
                Result.SetResult("draft");
                await Poll(Chat("A", "1", "2"));
                Check(Published.Count == 1, "The expected snapshot has a published draft");
                return Requests[0];
            }

            public void Dispose() { Monitor.Dispose(); }
        }

        private static async Task PublishedDraft()
        {
            using (var f = new Fixture())
            {
                await f.StartRequest();
                var scan = new TaskCompletionSource<WatchReading>();
                f.Reading = scan.Task;
                var poll = f.Monitor.PollAsync();
                await f.Monitor.PollAsync();
                Check(f.Reads == 3, "Overlapping ticks start only one scan");
                f.Result.SetResult("draft");
                Check(f.Published.Count == 0, "Completion waits for a fresh scan");
                scan.SetResult(Chat("A", "1", "2", "self3"));
                await poll;
                Check(f.Published.Count == 0 && f.Requests.Count == 1, "An outgoing message invalidates the unconfirmed draft");
                await f.Poll(Chat("A", "1", "2", "self3", "4"));
                f.Result.SetResult("latest");
                await f.Poll(Chat("A", "1", "2", "self3", "4"));
                await f.Poll(Chat("A", "1", "2", "self3", "4"));
                Check(f.Published.SequenceEqual(new[] { "A/latest" }) && f.Clears == 0, "Stable draft stays available with one notification");
                await f.Poll(Chat("B", "a"));
                await f.Poll(Chat("B", "a"));
                Check(f.Clears == 1 && f.Requests.Count == 2, "Switch clears the ready draft once and starts a baseline");
            }
        }

        private static async Task SupersededRequests()
        {
            using (var f = new Fixture())
            {
                await f.StartRequest();
                var original = f.Result;
                await f.Poll(Chat("A", "1", "2", "3"));
                Check(f.Token.IsCancellationRequested, "New incoming message cancels generation");
                await f.Poll(Chat("A", "1", "2", "3", "4"));
                Check(f.Requests.Count == 1, "An uncooperative request does not allow concurrent replacements");
                original.SetException(new Exception("private"));
                await f.Poll(Chat("A", "1", "2", "3", "4"));
                Check(f.Requests.Count == 2 && f.Requests[1].Messages.Last().Id == "4", "Only the latest queued request starts");
                Check(f.Errors.Count == 0 && f.Published.Count == 0, "Superseded faults are silent");
                await f.Poll(null);
                Check(f.Token.IsCancellationRequested, "Capture gap cancels the request");
                f.Result.SetResult("stale");
                await f.Poll(Chat("A", "1", "2", "3", "4", "5"));
                Check(f.Requests.Count == 2 && f.Published.Count == 0, "Recovery establishes a new baseline");
            }
        }

        private static async Task ErrorsAndShutdown()
        {
            using (var f = new Fixture())
            {
                await f.StartRequest();
                f.Result.SetException(new Exception("private-path"));
                await f.Poll(Chat("A", "1", "2"));
                await f.Poll(Chat("A", "1", "2"));
                Check(f.Errors.Count == 1 && !f.Errors[0].Contains("private-path"), "Unexpected generation errors are sanitized and reported once");
                await f.Poll(Chat("A", "1", "2", "3"));
                var failure = new TaskCompletionSource<WatchReading>();
                failure.SetException(new InvalidOperationException("capture unavailable"));
                f.Reading = failure.Task;
                await f.Monitor.PollAsync();
                Check(f.Token.IsCancellationRequested && f.Errors.Count == 1, "Capture failure silently cancels the pending reply");
                f.Result.SetResult("obsolete");
                await f.Poll(Chat("B", "1"));
                await f.Poll(Chat("B", "1", "2"));
                var scan = new TaskCompletionSource<WatchReading>();
                f.Reading = scan.Task;
                var oldPoll = f.Monitor.PollAsync();
                f.Dispose();
                Check(f.Token.IsCancellationRequested, "Stopping cancels the active request");
                f.Result.SetResult("old");
                scan.SetResult(Chat("B", "1", "2", "3"));
                await oldPoll;
                var reads = f.Reads;
                await f.Monitor.PollAsync();
                Check(f.Reads == reads && f.Published.Count == 0 && f.Requests.Count == 3, "Late read and generation cannot publish or restart work after shutdown");
            }
        }

        private static async Task MinimizedConversation()
        {
            using (var f = new Fixture())
            {
                await f.StartRequest();
                await f.Poll(WatchReading.RetryObservation);
                Check(f.Token.IsCancellationRequested, "Minimizing invalidates the active draft");
                f.Result.SetResult("obsolete");
                await f.Poll(WatchReading.RetryObservation);
                Check(f.Published.Count == 0 && f.Requests.Count == 1, "Minimized polls stay silent");
                await f.Poll(Chat("A", "1", "2", "3"));
                Check(f.Requests.Count == 2 && f.Requests[1].Messages.Last().Id == "3", "Restoring the same chat recognizes the incoming append");
                f.Result.SetResult("current");
                await f.Poll(Chat("A", "1", "2", "3"));
                await f.Poll(WatchReading.RetryObservation);
                await f.Poll(WatchReading.RetryObservation);
                Check(f.Clears == 1 && f.Published.SequenceEqual(new[] { "A/current" }), "Minimizing clears the ready draft once");
                await f.Poll(Chat("B", "1", "2", "3", "4"));
                Check(f.Requests.Count == 2, "Restoring a different chat with matching history only establishes a baseline");
            }
        }

        private static async Task PendingOnRestore()
        {
            using (var f = new Fixture())
            {
                await f.StartRequest();
                await f.Poll(WatchReading.RetryObservation);
                f.Result.SetResult("obsolete");
                await f.Poll(Chat("A", "1", "2"));
                Check(f.Requests.Count == 2 && f.Published.Count == 0, "The pending incoming message resumes after restoring identical history");
                f.Result.SetResult("restored");
                await f.Poll(Chat("A", "1", "2"));
                Check(f.Published.SequenceEqual(new[] { "A/restored" }), "The resumed draft is published once after confirmation");
                f.Reading = Task.FromResult(WatchReading.RetryObservation);
                Check(!await f.Monitor.ConfirmReadyAsync(f.Requests[1]), "A minimized source cannot confirm a tray click");
            }
        }

        private static async Task ConfirmTrayDraft()
        {
            using (var f = new Fixture())
            {
                WatchReading expected = await f.Publish();
                int before = f.Reads;
                Check(await f.Monitor.ConfirmReadyAsync(expected) && f.Reads == before + 1, "A stable tray draft is verified with a new read");
                Check(!await f.Monitor.ConfirmReadyAsync(Chat("A", "1", "2")), "A matching snapshot owned by another request cannot open this draft");
                await f.Poll(WatchReading.InactiveConversation);
                Check(f.Clears == 0, "Leaving Skype keeps the already published draft available for explicit verification");
                await f.Poll(Chat("A", "1", "2"));
                f.Reading = Task.FromResult(Chat("A", "1", "2", "3"));
                Check(!await f.Monitor.ConfirmReadyAsync(expected) && f.Clears == 1 && f.Requests.Count == 1, "Clicking a stale draft invalidates it without generating another draft");
                await f.Poll(Chat("A", "1", "2", "3"));
                Check(f.Requests.Count == 2, "An active scan handles the incoming message");
                f.Result.SetResult("replacement");
                await f.Poll(Chat("A", "1", "2", "3"));
                Check(!await f.Monitor.ConfirmReadyAsync(expected), "A click for the previous draft cannot open its replacement");
            }
            using (var f = new Fixture())
            {
                WatchReading expected = await f.Publish();
                var older = new TaskCompletionSource<WatchReading>();
                f.Reading = older.Task;
                Task oldPoll = f.Monitor.PollAsync();
                int before = f.Reads;
                f.Reading = Task.FromResult(Chat("A", "1", "2", "self3"));
                Task<bool> click = f.Monitor.ConfirmReadyAsync(expected);
                Check(!click.IsCompleted && f.Reads == before, "A click waits for the older scan without duplicating it");
                older.SetResult(Chat("A", "1", "2"));
                await oldPoll;
                Check(!await click && f.Reads == before + 1 && f.Clears == 1, "A pre-click scan cannot approve a stale tray draft");
            }
            using (var f = new Fixture())
            {
                WatchReading expected = await f.Publish();
                var clickScan = new TaskCompletionSource<WatchReading>();
                f.Reading = clickScan.Task;
                Task<bool> click = f.Monitor.ConfirmReadyAsync(expected);
                int before = f.Reads;
                await f.Monitor.PollAsync();
                Check(f.Reads == before, "A timer tick skips a click scan in progress");
                f.Dispose();
                clickScan.SetResult(Chat("A", "1", "2"));
                Check(!await click && !await f.Monitor.ConfirmReadyAsync(expected), "Disabling the watcher revokes both pending and later clicks");
            }
        }

        private static async Task LeaveActiveChat()
        {
            using (var f = new Fixture())
            {
                await f.StartRequest();
                await f.Poll(WatchReading.InactiveConversation);
                Check(f.Token.IsCancellationRequested, "Leaving Skype cancels the pending request");
                f.Result.SetResult("old draft");
                await f.Poll(WatchReading.InactiveConversation);
                await f.Poll(Chat("A", "1", "2", "3"));
                Check(f.Published.Count == 0 && f.Requests.Count == 1, "Returning to a chat establishes a fresh baseline");
                await f.Poll(Chat("A", "1", "2", "3", "4"));
                Check(f.Requests.Count == 2, "A message appended while the chat is active starts a request");
            }
        }

        internal static void Main()
        {
            PublishedDraft().GetAwaiter().GetResult();
            SupersededRequests().GetAwaiter().GetResult();
            ErrorsAndShutdown().GetAwaiter().GetResult();
            MinimizedConversation().GetAwaiter().GetResult();
            PendingOnRestore().GetAwaiter().GetResult();
            ConfirmTrayDraft().GetAwaiter().GetResult();
            LeaveActiveChat().GetAwaiter().GetResult();
            Console.WriteLine("{0} automatic flow checks passed.", checks);
        }
    }
}
