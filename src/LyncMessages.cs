using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Lync.Model;
using Microsoft.Lync.Model.Conversation;

namespace SkypeAssistant
{
    // Session state belongs to the tray UI thread. SDK callbacks queue updates there.
    internal sealed class LyncMessages : IDisposable
    {
        [DllImport("user32.dll")] private static extern bool IsChild(IntPtr parent, IntPtr child);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);

        private sealed class Chat
        {
            internal readonly string Key = "sdk/" + Guid.NewGuid().ToString("N");
            internal readonly Dictionary<InstantMessageModality, EventHandler<MessageSentEventArgs>> Listeners =
                new Dictionary<InstantMessageModality, EventHandler<MessageSentEventArgs>>();
            internal readonly LiveTranscript Transcript = new LiveTranscript();
        }

        private readonly Dictionary<Conversation, Chat> chats = new Dictionary<Conversation, Chat>();
        private ConversationManager manager;
        private LyncClient client;
        private SynchronizationContext ui;
        private int received;
        private bool disposed;
        private string state = "Bağlantı bekleniyor.";
        internal string Status { get { return "Lync API: " + state; } }

        internal void Refresh()
        {
            if (disposed) return;
            if (ui == null) ui = SynchronizationContext.Current;
            if (ui == null) return;
            try
            {
                if (client == null)
                {
                    var processes = Process.GetProcessesByName("lync");
                    foreach (var process in processes) process.Dispose();
                    if (processes.Length == 0) { state = "Skype çalışmıyor."; return; }
                    client = LyncClient.GetClient();
                }
                if (client.State != ClientState.SignedIn)
                {
                    state = "Skype oturumu hazır değil (" + client.State + ").";
                    Disconnect();
                    return;
                }
                if (manager == null)
                {
                    manager = client.ConversationManager;
                    manager.ConversationAdded += ConversationsChanged;
                    manager.ConversationRemoved += ConversationsChanged;
                }
                var open = manager.Conversations.ToArray();
                foreach (var old in chats.Keys.Except(open).ToArray()) Remove(old);
                foreach (var conversation in open)
                {
                    Chat chat;
                    if (!chats.TryGetValue(conversation, out chat))
                    {
                        chat = new Chat();
                        chats.Add(conversation, chat);
                        conversation.ParticipantAdded += ParticipantsChanged;
                        conversation.ParticipantRemoved += ParticipantsChanged;
                    }
                    Subscribe(conversation, chat);
                }
                state = String.Format("Bağlı. Açık sohbet: {0}. Dinlenen ileti kanalı: {1}. Alınan gelen ileti: {2}.",
                    open.Length, chats.Values.Sum(c => c.Listeners.Count), received);
            }
            catch (Exception ex)
            {
                state = "Bağlantı kurulamadı (" + ex.GetType().Name + ", 0x" + ex.HResult.ToString("X8") + ").";
                Disconnect();
            }
        }

        private void ConversationsChanged(object sender, ConversationManagerEventArgs e) { ui.Post(_ => Refresh(), null); }
        private void ParticipantsChanged(object sender, ParticipantCollectionChangedEventArgs e) { ui.Post(_ => Refresh(), null); }

        private void Subscribe(Conversation conversation, Chat chat)
        {
            var current = new HashSet<InstantMessageModality>();
            foreach (var participant in conversation.Participants)
            {
                Modality channel;
                if (!participant.Modalities.TryGetValue(ModalityTypes.InstantMessage, out channel)) continue;
                var instant = (InstantMessageModality)channel;
                current.Add(instant);
                if (chat.Listeners.ContainsKey(instant)) continue;
                bool self = participant.IsSelf;
                string author = self ? null : (DisplayName(participant) ?? "Katılımcı");
                EventHandler<MessageSentEventArgs> handler = delegate(object sender, MessageSentEventArgs args)
                {
                    string body;
                    try { body = args.Text; }
                    catch (Exception) { body = null; }
                    ui.Post(delegate
                    {
                        Chat active;
                        if (disposed || !chats.TryGetValue(conversation, out active) || active != chat ||
                            !chat.Listeners.ContainsKey(instant)) return;
                        if (!self) received++;
                        chat.Transcript.Append(body, author, self);
                    }, null);
                };
                instant.InstantMessageReceived += handler;
                chat.Listeners.Add(instant, handler);
            }
            foreach (var old in chat.Listeners.Keys.Except(current).ToArray())
            {
                old.InstantMessageReceived -= chat.Listeners[old];
                chat.Listeners.Remove(old);
            }
        }

        private static string DisplayName(Participant participant)
        {
            try { return participant.Contact.GetContactInformation(ContactInformationType.DisplayName) as string; }
            catch (LyncClientException) { return null; }
        }

        internal WatchReading Read(IntPtr window, bool verifying)
        {
            if (manager == null || !SkypeCapture.IsConversationWindow(window) || !SkypeCapture.CanObserve(window, verifying))
                return null;
            try
            {
                string title = SkypeCapture.Caption(window);
                var automation = LyncClient.GetAutomation();
                var candidates = new List<Conversation>();
                foreach (var conversation in manager.Conversations)
                {
                    var handle = automation.GetConversationWindow(conversation).Handle;
                    if (handle != window && !(IsChild(window, handle) && IsWindowVisible(handle))) continue;
                    candidates.Add(conversation);
                }
                if (candidates.Count > 1)
                {
                    // Some clients give every tab the same HWND. A group chat or
                    // duplicate display name cannot uniquely identify a selected tab.
                    var named = new List<Conversation>();
                    foreach (var candidate in candidates)
                    {
                        var peers = candidate.Participants.Where(p => !p.IsSelf).ToArray();
                        if (peers.Length != 1) return null;
                        string name = DisplayName(peers[0]);
                        if (String.IsNullOrWhiteSpace(name)) return null;
                        if (SkypeCapture.CaptionMatchesTab(title, name)) named.Add(candidate);
                    }
                    candidates = named;
                }
                Chat match;
                if (candidates.Count != 1 || !chats.TryGetValue(candidates[0], out match) || match.Listeners.Count == 0 ||
                    !SkypeCapture.CanObserve(window, verifying) || title != SkypeCapture.Caption(window)) return null;
                return match.Transcript.Read(match.Key, title, window);
            }
            catch (Exception) { return null; }
        }

        private void Remove(Conversation conversation)
        {
            Chat chat = chats[conversation];
            chats.Remove(conversation);
            try { conversation.ParticipantAdded -= ParticipantsChanged; } catch (Exception) { }
            try { conversation.ParticipantRemoved -= ParticipantsChanged; } catch (Exception) { }
            foreach (var pair in chat.Listeners)
                try { pair.Key.InstantMessageReceived -= pair.Value; } catch (Exception) { }
        }

        private void Disconnect()
        {
            if (manager != null)
            {
                try { manager.ConversationAdded -= ConversationsChanged; } catch (Exception) { }
                try { manager.ConversationRemoved -= ConversationsChanged; } catch (Exception) { }
                manager = null;
            }
            foreach (var conversation in chats.Keys.ToArray()) Remove(conversation);
            client = null;
            received = 0;
        }

        public void Dispose() { disposed = true; Disconnect(); }
    }

    internal sealed class LiveTranscript
    {
        private readonly List<WatchMessage> rows = new List<WatchMessage>();
        private readonly List<string> lines = new List<string>();

        internal void Append(string body, string author, bool outgoing)
        {
            var line = new TranscriptTail();
            try { line.AddEarlier(body, author, outgoing, null); }
            catch (InvalidOperationException)
            {
                rows.Clear();
                lines.Clear();
                return;
            }
            rows.Add(new WatchMessage(Guid.NewGuid().ToString("N"), body, outgoing));
            lines.Add(line.Finish());
            while (rows.Count > TranscriptTail.MessageLimit || lines.Sum(s => s.Length) + 2 * (lines.Count - 1) > TranscriptTail.CharacterLimit)
            {
                rows.RemoveAt(0);
                lines.RemoveAt(0);
            }
        }

        internal WatchReading Read(string key, string title, IntPtr window)
        {
            return new WatchReading(key, title, String.Join("\r\n", lines), rows.ToArray(), window);
        }
    }
}
