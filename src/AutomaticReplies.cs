using System;
using System.Threading;
using System.Threading.Tasks;

namespace SkypeAssistant
{
    internal sealed class AutomaticReplies : IDisposable
    {
        private readonly Func<Task<WatchReading>> read;
        private readonly Func<WatchReading, Task<WatchReading>> verify;
        private readonly Func<WatchReading, CancellationToken, Task<string>> generate;
        private readonly Action<WatchReading, string> ready;
        private readonly Action clear;
        private readonly Action<string> problem;
        private readonly IncomingMessages incoming = new IncomingMessages();
        private readonly SemaphoreSlim scan = new SemaphoreSlim(1, 1);
        private Generation active;
        private WatchReading target;
        private bool published;
        private bool disposed;

        internal AutomaticReplies(Func<Task<WatchReading>> read,
            Func<WatchReading, CancellationToken, Task<string>> generate,
            Action<WatchReading, string> ready, Action clear, Action<string> problem,
            Func<WatchReading, Task<WatchReading>> verify)
        {
            this.read = read;
            this.generate = generate;
            this.ready = ready;
            this.clear = clear;
            this.problem = problem;
            this.verify = verify;
        }

        internal Task PollAsync()
        {
            return ScanAsync();
        }

        internal async Task<bool> ConfirmReadyAsync(WatchReading expected)
        {
            if (!IsReady(expected)) return false;
            await scan.WaitAsync();
            try
            {
                if (!IsReady(expected)) return false;
                WatchReading current;
                try { current = await verify(expected); }
                catch (Exception) { current = null; }
                if (!IsReady(expected)) return false;
                if (SameSnapshot(expected, current)) return true;
                Invalidate();
                return false;
            }
            finally { scan.Release(); }
        }

        private bool IsReady(WatchReading expected)
        {
            return !disposed && published && Object.ReferenceEquals(target, expected);
        }

        private async Task ScanAsync()
        {
            if (disposed || !scan.Wait(0)) return;
            try
            {
                bool finishedBeforeRead = active != null && active.Work.IsCompleted;
                WatchReading current;
                try { current = await read(); }
                catch (Exception) { current = null; }
                if (disposed) return;
                if (Object.ReferenceEquals(current, WatchReading.InactiveConversation))
                {
                    incoming.Reset();
                    if (!published) Invalidate();
                    return;
                }
                if (Object.ReferenceEquals(current, WatchReading.RetryObservation))
                {
                    if (published) Invalidate();
                    else if (active != null) active.Cancel();
                    return;
                }

                bool appended = incoming.Observe(current);
                if (target != null && !SameSnapshot(target, current)) Invalidate();
                if (disposed) return;
                if (appended) target = current;

                if (active != null)
                {
                    if (!active.Work.IsCompleted || (!active.Obsolete && !finishedBeforeRead)) return;
                    Generation done = active;
                    active = null;
                    done.Dispose();
                    if (!done.Obsolete)
                    {
                        if (done.Error != null)
                        {
                            target = null;
                            problem(done.Error);
                        }
                        else
                        {
                            published = true;
                            ready(target, done.Reply);
                        }
                        return;
                    }
                }
                if (target != null && !published) active = new Generation(generate, target);
            }
            finally { scan.Release(); }
        }

        private static bool SameSnapshot(WatchReading previous, WatchReading current)
        {
            if (current == null || previous.ConversationKey != current.ConversationKey ||
                previous.Transcript != current.Transcript || current.Messages == null ||
                previous.Messages.Length != current.Messages.Length) return false;
            for (int i = 0; i < previous.Messages.Length; i++)
            {
                WatchMessage a = previous.Messages[i], b = current.Messages[i];
                if (b == null || a.Id != b.Id || a.Text != b.Text || a.Outgoing != b.Outgoing)
                    return false;
            }
            return true;
        }

        private void Invalidate()
        {
            target = null;
            if (active != null) active.Cancel();
            if (!published) return;
            published = false;
            clear();
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            Invalidate();
            incoming.Reset();
            if (active != null) active.Dispose();
            active = null;
        }

        private sealed class Generation : IDisposable
        {
            private readonly CancellationTokenSource stop = new CancellationTokenSource();
            internal readonly Task Work;
            internal bool Obsolete;
            internal string Reply;
            internal string Error;

            internal Generation(Func<WatchReading, CancellationToken, Task<string>> generate, WatchReading chat)
            {
                Work = RunAsync(generate, chat);
            }

            private async Task RunAsync(Func<WatchReading, CancellationToken, Task<string>> generate, WatchReading chat)
            {
                try
                {
                    Reply = await generate(chat, stop.Token).ConfigureAwait(false);
                    if (String.IsNullOrWhiteSpace(Reply)) Error = "AI servisi boş yanıt döndürdü.";
                }
                catch (OperationCanceledException) { Obsolete = true; }
                catch (InvalidOperationException ex) { Error = ex.Message; }
                catch (Exception) { Error = "Otomatik yanıt hazırlanamadı. Outlook asistanı ayarlarını kontrol et."; }
            }

            internal void Cancel()
            {
                if (Obsolete) return;
                Obsolete = true;
                if (Work.IsCompleted) return;
                try { stop.Cancel(); }
                catch (AggregateException) { }
            }

            public void Dispose()
            {
                if (Work.IsCompleted) stop.Dispose();
                else Work.ContinueWith(task => stop.Dispose(), CancellationToken.None,
                    TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            }
        }
    }
}
