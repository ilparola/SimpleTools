using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEngine;

namespace SimpleTools.Online
{
    public sealed class ChatMember
    {
        public PeerId Peer { get; internal set; }
        public string Name { get; internal set; } = "";
        public Color32 Color { get; internal set; } = new Color32(230, 230, 230, 255);
        // Small PNG or JPG (ChatService.MaxAvatarBytes), null if the member has none: show initials instead
        public byte[] Avatar { get; internal set; }
    }

    public sealed class ChatMessage
    {
        public ChatMember Sender { get; internal set; }
        public string Text { get; internal set; }
        public DateTime Time { get; internal set; }
        public bool IsLocal { get; internal set; }
        // From the game, not from a player (someone joined, left...): no sender
        public bool IsSystem => Sender == null;
    }

    // Text chat among the members of a lobby, on one PeerMessenger channel. Every member has a profile (name, text color
    // picked at random by its owner, optional avatar) that it sends to the others when they connect, so everyone
    // shows the same color for the same player. Keeps the last messages and counts the unread ones for a badge.
    public sealed class ChatService : IDisposable
    {
        public const int MaxTextLength = 200;
        public const int MaxAvatarBytes = 24 * 1024;

        private enum Kind : byte
        {
            Profile = 1,
            Text = 2
        }

        private readonly PeerMessenger _messenger;
        private readonly byte _channel;
        private readonly Dictionary<PeerId, ChatMember> _members = new Dictionary<PeerId, ChatMember>();
        private readonly List<ChatMessage> _history = new List<ChatMessage>();
        private readonly HashSet<PeerId> _profiled = new HashSet<PeerId>();

        public ChatMember Local { get; }
        public IReadOnlyList<ChatMessage> History => _history;
        public int MaxHistory { get; set; } = 100;
        public int Unread { get; private set; }

        public event Action<ChatMessage> MessageAdded;
        public event Action<ChatMember> MemberChanged;
        public event Action<int> UnreadChanged;

        public ChatService(PeerMessenger messenger, byte channel, string name, byte[] avatar = null, Color32? color = null)
        {
            _messenger = messenger ?? throw new ArgumentNullException(nameof(messenger));
            _channel = channel;
            Local = new ChatMember
            {
                Peer = messenger.LocalPeer,
                Name = name ?? "",
                Color = color ?? RandomColor(),
                Avatar = avatar != null && avatar.Length <= MaxAvatarBytes ? avatar : null
            };
            _members[Local.Peer] = Local;
            _messenger.Listen(_channel, OnMessage);
            _messenger.SendToAll(_channel, ProfileMessage(Local));
        }

        // A bright color with enough contrast on a dark panel
        public static Color32 RandomColor()
        {
            Color color = UnityEngine.Color.HSVToRGB(UnityEngine.Random.value, UnityEngine.Random.Range(0.45f, 0.8f), 1f);
            return color;
        }

        public ChatMember Member(PeerId peer) => _members.TryGetValue(peer, out ChatMember member) ? member : null;

        // False if empty after trimming. Longer texts are cut to MaxTextLength.
        public bool Send(string text)
        {
            text = Clean(text);
            if (text.Length == 0) return false;
            _messenger.SendToAll(_channel, Compose(Kind.Text, w => w.Write(text)));
            Add(new ChatMessage { Sender = Local, Text = text, Time = DateTime.Now, IsLocal = true });
            return true;
        }

        // A line from the game itself (a player joined, the match starts): only here, not sent
        public void AddSystem(string text)
        {
            Add(new ChatMessage { Text = text, Time = DateTime.Now });
        }

        public void MarkRead()
        {
            if (Unread == 0) return;
            Unread = 0;
            UnreadChanged?.Invoke(0);
        }

        public void Dispose()
        {
            _messenger.Listen(_channel, null);
        }

        private static string Clean(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            var builder = new StringBuilder(text.Length);
            foreach (char c in text)
            {
                // No control characters (new lines included) and no rich text tags
                if (char.IsControl(c)) builder.Append(' ');
                else if (c == '<') builder.Append('‹');
                else if (c == '>') builder.Append('›');
                else builder.Append(c);
            }

            string clean = builder.ToString().Trim();
            return clean.Length > MaxTextLength ? clean.Substring(0, MaxTextLength) : clean;
        }

        private void Add(ChatMessage message)
        {
            _history.Add(message);
            while (_history.Count > MaxHistory) _history.RemoveAt(0);
            if (!message.IsLocal && !message.IsSystem)
            {
                Unread++;
                UnreadChanged?.Invoke(Unread);
            }

            MessageAdded?.Invoke(message);
        }

        private void OnMessage(PeerId from, byte[] message)
        {
            try
            {
                var reader = new BinaryReader(new MemoryStream(message), Encoding.UTF8);
                var kind = (Kind)reader.ReadByte();
                if (kind == Kind.Profile)
                {
                    // The profile names its member: the lobby owner also hands on the profiles of the others
                    var peer = new PeerId(reader.ReadString());
                    bool fromOwner = _messenger.Service.Lobbies.Current?.Owner == from;
                    if (peer != from && !fromOwner) return;
                    if (peer == Local.Peer) return;
                    ChatMember profiled = Find(peer);
                    profiled.Name = reader.ReadString();
                    profiled.Color = new Color32(reader.ReadByte(), reader.ReadByte(), reader.ReadByte(), 255);
                    int length = reader.ReadInt32();
                    profiled.Avatar = length > 0 && length <= MaxAvatarBytes ? reader.ReadBytes(length) : null;
                    // Owner: a newcomer gets everybody's profile (ours and those of the members before him)
                    if (_messenger.Service.Lobbies.IsOwner && peer == from && _profiled.Add(peer))
                    {
                        foreach (ChatMember known in _members.Values)
                        {
                            if (known.Peer != peer) _messenger.Send(peer, _channel, ProfileMessage(known));
                        }
                    }

                    MemberChanged?.Invoke(profiled);
                    return;
                }

                ChatMember member = Find(from);
                switch (kind)
                {
                    case Kind.Text:
                        string text = Clean(reader.ReadString());
                        if (text.Length > 0) Add(new ChatMessage { Sender = member, Text = text, Time = DateTime.Now });
                        break;
                }
            }
            catch (EndOfStreamException)
            {
                Debug.LogWarning("ChatService: truncated message from " + from);
            }
        }

        private ChatMember Find(PeerId peer)
        {
            if (!_members.TryGetValue(peer, out ChatMember member))
            {
                member = new ChatMember { Peer = peer, Name = "" };
                _members[peer] = member;
            }

            return member;
        }

        private static byte[] ProfileMessage(ChatMember member)
        {
            return Compose(Kind.Profile, w =>
            {
                w.Write(member.Peer.Value ?? "");
                w.Write(member.Name ?? "");
                w.Write(member.Color.r);
                w.Write(member.Color.g);
                w.Write(member.Color.b);
                w.Write(member.Avatar?.Length ?? 0);
                if (member.Avatar != null) w.Write(member.Avatar);
            });
        }

        private static byte[] Compose(Kind kind, Action<BinaryWriter> body)
        {
            var stream = new MemoryStream();
            var writer = new BinaryWriter(stream, Encoding.UTF8);
            writer.Write((byte)kind);
            body(writer);
            writer.Flush();
            return stream.ToArray();
        }
    }
}
