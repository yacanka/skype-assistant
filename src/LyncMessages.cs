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
        [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr window, uint flag);

        private sealed class Chat
        {
            internal string Title;
            internal readonly string Key = "sdk/" + Guid.NewGuid().ToString("N");
            internal readonly Dictionary<InstantMessageModality, EventHandler<MessageSentEventArgs>> Listeners =
                new Dictionary<InstantMessageModality, EventHandler<MessageSentEventArgs>>();
            internal readonly LiveTranscript Transcript = new LiveTranscript();
            internal int RemoteChannels;
            internal int Received;
        }

        private readonly Dictionary<Conversation, Chat> chats = new Dictionary<Conversation, Chat>();
        private ConversationManager manager;
        private LyncClient client;
        private SynchronizationContext ui;
        private int received;
        private bool disposed;
        private string state = "Bağlantı bekleniyor.";
        internal string Status { get { return "Lync API: " + state; } }
        internal bool HasOpenChats { get { return chats.Count > 0; } }
        internal const string Waiting = "Lync API bu konuşmayı dinliyor. Asistan açıldıktan sonra bu sohbete yeni bir yazılı ileti geldiğinde yeniden deneyin.";
        internal const string SelectChat = "‘API sohbetinden yanıt hazırla’ ile görüşmeyi listeden seçebilirsiniz.";

        internal ApiChatOption[] Choices()
        {
            Refresh();
            return chats.Values.Select(c => new ApiChatOption(c.Transcript.Read(c.Key,
                String.IsNullOrWhiteSpace(c.Title) ? "Adsız sohbet" : c.Title, IntPtr.Zero), c.RemoteChannels, c.Received))
                .OrderBy(c => c.Reading.Title).ThenBy(c => c.Reading.ConversationKey).ToArray();
        }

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
            var names = new List<string>();
            int remoteChannels = 0;
            foreach (var participant in conversation.Participants)
            {
                bool self = participant.IsSelf;
                string name = self ? null : DisplayName(participant);
                if (!self) names.Add(name);
                string author = self ? null : (name ?? "Katılımcı");
                Modality channel;
                if (!participant.Modalities.TryGetValue(ModalityTypes.InstantMessage, out channel)) continue;
                var instant = (InstantMessageModality)channel;
                current.Add(instant);
                if (!self) remoteChannels++;
                if (chat.Listeners.ContainsKey(instant)) continue;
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
                        if (!self) { received++; chat.Received++; }
                        chat.Transcript.Append(body, author, self);
                    }, null);
                };
                instant.InstantMessageReceived += handler;
                chat.Listeners.Add(instant, handler);
            }
            chat.Title = names.Any(String.IsNullOrWhiteSpace) ? null : String.Join(", ", names);
            chat.RemoteChannels = remoteChannels;
            foreach (var old in chat.Listeners.Keys.Except(current).ToArray())
            {
                old.InstantMessageReceived -= chat.Listeners[old];
                chat.Listeners.Remove(old);
            }
        }

        private static string DisplayName(Participant participant)
        {
            try
            {
                var contact = participant.Contact;
                string name = contact.GetContactInformation(ContactInformationType.DisplayName) as string;
                return String.IsNullOrWhiteSpace(name) ? contact.Uri : name;
            }
            catch (LyncClientException) { return null; }
            catch (COMException) { return null; }
        }

        internal WatchReading ReadSelected(IntPtr foreground)
        {
            if (SkypeCapture.IsConversationWindow(foreground)) return Read(foreground, false);
            if (manager == null || chats.Count != 1 || foreground == IntPtr.Zero) return null;
            IntPtr window = SkypeCapture.SingleOpenConversation();
            if (window == IntPtr.Zero) return null;
            WatchReading result = Read(window, true);
            return SkypeCapture.ForegroundWindow() == foreground && SkypeCapture.SingleOpenConversation() == window ? result : null;
        }

        internal IntPtr HistoryWindow(string key, bool selectTab = false)
        {
            var entry = chats.FirstOrDefault(pair => pair.Value.Key == key);
            if (entry.Key == null) return IntPtr.Zero;
            IntPtr window = ApiConversationFrame(entry.Key);
            bool shared = window != IntPtr.Zero && manager.Conversations.Any(c => !c.Equals(entry.Key) && ApiConversationFrame(c) == window);
            string peer = entry.Value.Title;
            if (chats.Values.Count(chat => chat.Title == peer) != 1) peer = null;
            IntPtr matched = SkypeCapture.FindHistoryWindow(shared ? IntPtr.Zero : window, peer, selectTab);
            if (matched != IntPtr.Zero) return matched;
            if (window != IntPtr.Zero) window = GetAncestor(window, 2);
            var single = SkypeCapture.SingleOpenConversation();
            return chats.Count == 1 && single != IntPtr.Zero && (window == IntPtr.Zero || window == single)
                ? single : IntPtr.Zero;
        }

        private static IntPtr ApiConversationFrame(Conversation conversation)
        {
            try
            {
                var handle = LyncClient.GetAutomation().GetConversationWindow(conversation).Handle;
                while (handle != IntPtr.Zero && !SkypeCapture.IsConversationWindow(handle))
                    handle = GetAncestor(handle, 1); // GA_PARENT
                return handle;
            }
            catch (LyncClientException) { return IntPtr.Zero; }
            catch (COMException) { return IntPtr.Zero; }
        }

        internal WatchReading Read(IntPtr window, bool verifying, bool requireListener = true)
        {
            if (manager == null || !SkypeCapture.IsConversationWindow(window) || !SkypeCapture.CanObserve(window, verifying))
                return null;
            try
            {
                string title = SkypeCapture.Caption(window);
                var candidates = new List<Conversation>();
                var unresolved = new List<Conversation>();
                foreach (var conversation in manager.Conversations)
                {
                    IntPtr handle;
                    try { handle = LyncClient.GetAutomation().GetConversationWindow(conversation).Handle; }
                    catch (Exception) { handle = IntPtr.Zero; }
                    if (handle == window || (IsChild(window, handle) && IsWindowVisible(handle)))
                        candidates.Add(conversation);
                    else if (!IsChild(window, handle) && (!IsWindowVisible(handle) || !SkypeCapture.IsConversationWindow(handle)))
                        unresolved.Add(conversation);
                }
                if (unresolved.Count > 0 || candidates.Count > 1)
                {
                    candidates.AddRange(unresolved);
                    string[] names = candidates.Select(c => chats.ContainsKey(c) ? chats[c].Title : null).ToArray();
                    int selected = MatchTitle(title, names);
                    if (selected < 0) return null;
                    candidates = new List<Conversation> { candidates[selected] };
                }
                Chat match;
                if (candidates.Count != 1 || !chats.TryGetValue(candidates[0], out match) || (requireListener && match.Listeners.Count == 0) ||
                    !SkypeCapture.CanObserve(window, verifying) || title != SkypeCapture.Caption(window)) return null;
                return match.Transcript.Read(match.Key, title, window);
            }
            catch (Exception) { return null; }
        }

        internal static int MatchTitle(string title, string[] names)
        {
            int selected = -1;
            for (int i = 0; i < names.Length; i++)
            {
                if (String.IsNullOrWhiteSpace(names[i])) return -1;
                if (!SkypeCapture.CaptionMatchesTab(title, names[i])) continue;
                if (selected >= 0) return -1;
                selected = i;
            }
            return selected;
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
