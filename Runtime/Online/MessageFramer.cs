using System;
using System.Collections.Generic;

namespace SimpleTools.Online
{
    // Messages of any size over a transport with a packet limit, on up to 128 channels (game, chat, ...). Each packet
    // starts with one byte: the channel in the upper 7 bits, 1 in the lowest if more packets of the same message
    // follow. Only for ReliableOrdered delivery: the pieces must arrive all and in order.
    public static class MessageFramer
    {
        public const int HeaderSize = 1;
        public const int MaxChannel = 127;

        // The packets to send, in order
        public static List<byte[]> Split(byte[] message, int maxPacketSize, byte channel = 0)
        {
            if (message == null) throw new ArgumentNullException(nameof(message));
            if (channel > MaxChannel) throw new ArgumentOutOfRangeException(nameof(channel));
            int payload = maxPacketSize - HeaderSize;
            if (payload <= 0) throw new ArgumentOutOfRangeException(nameof(maxPacketSize));

            var packets = new List<byte[]>();
            int offset = 0;
            do
            {
                int length = Math.Min(payload, message.Length - offset);
                var packet = new byte[length + HeaderSize];
                packet[0] = (byte)((channel << 1) | (offset + length < message.Length ? 1 : 0));
                Buffer.BlockCopy(message, offset, packet, HeaderSize, length);
                packets.Add(packet);
                offset += length;
            } while (offset < message.Length);

            return packets;
        }

        // Sends a whole message; false if a packet was refused (not connected, not a lobby member)
        public static bool Send(IPeerTransport transport, PeerId peer, byte[] message, byte channel = 0)
        {
            foreach (byte[] packet in Split(message, transport.MaxPacketSize, channel))
            {
                if (!transport.Send(peer, new ArraySegment<byte>(packet), Delivery.ReliableOrdered)) return false;
            }

            return true;
        }
    }

    // Joins the packets of MessageFramer back into messages, one buffer per peer and channel
    public sealed class MessageAssembler
    {
        private readonly Dictionary<(PeerId, byte), List<byte>> _partial = new Dictionary<(PeerId, byte), List<byte>>();

        // The whole message of channel 0 when this packet completes one, otherwise null (also for other channels)
        public byte[] Add(PeerId peer, byte[] packet)
        {
            byte[] message = Add(peer, packet, out byte channel);
            return channel == 0 ? message : null;
        }

        // The whole message and its channel when this packet completes one, otherwise null
        public byte[] Add(PeerId peer, byte[] packet, out byte channel)
        {
            channel = 0;
            if (packet == null || packet.Length < MessageFramer.HeaderSize) return null;
            channel = (byte)(packet[0] >> 1);
            bool more = (packet[0] & 1) != 0;
            var key = (peer, channel);
            _partial.TryGetValue(key, out List<byte> buffer);
            if (!more && buffer == null)
            {
                var single = new byte[packet.Length - MessageFramer.HeaderSize];
                Buffer.BlockCopy(packet, MessageFramer.HeaderSize, single, 0, single.Length);
                return single;
            }

            if (buffer == null)
            {
                buffer = new List<byte>(packet.Length * 2);
                _partial[key] = buffer;
            }

            for (int i = MessageFramer.HeaderSize; i < packet.Length; i++) buffer.Add(packet[i]);
            if (more) return null;
            _partial.Remove(key);
            return buffer.ToArray();
        }

        public void Clear(PeerId peer)
        {
            var keys = new List<(PeerId, byte)>();
            foreach (var key in _partial.Keys)
            {
                if (key.Item1 == peer) keys.Add(key);
            }

            foreach (var key in keys) _partial.Remove(key);
        }

        public void Clear() => _partial.Clear();
    }

    // Whole messages between lobby members on numbered channels, over the service's transport: the game, the waiting
    // room and the chat can share one connection without seeing each other's messages. One per service: it owns the
    // transport's Received event.
    //
    // Star topology: SendToAll from a member goes to the lobby owner, who hands it on to everyone else; the receivers
    // see the original sender. Members never need a connection between themselves (LocalNetworkOnline has none, and
    // on EOS it saves the NAT traversal between every pair). Messages from one sender keep their order.
    public sealed class PeerMessenger : IDisposable
    {
        // Envelope of a relayed message: the original sender, the channel, the message
        public const byte RelayChannel = MessageFramer.MaxChannel;

        private readonly IOnlineService _service;
        private readonly MessageAssembler _assembler = new MessageAssembler();
        private readonly Dictionary<byte, Action<PeerId, byte[]>> _handlers = new Dictionary<byte, Action<PeerId, byte[]>>();

        public PeerMessenger(IOnlineService service)
        {
            _service = service ?? throw new ArgumentNullException(nameof(service));
            _service.Transport.Received += OnReceived;
            _service.Transport.Disconnected += OnDisconnected;
        }

        public IOnlineService Service => _service;
        public PeerId LocalPeer => _service.LocalPeer;

        // The other members of the current lobby (empty outside a lobby)
        public IEnumerable<PeerId> Others
        {
            get
            {
                LobbyInfo lobby = _service.Lobbies.Current;
                if (lobby == null) yield break;
                foreach (PeerId member in lobby.Members)
                {
                    if (member != _service.LocalPeer) yield return member;
                }
            }
        }

        // One listener per channel: a new one replaces the old
        public void Listen(byte channel, Action<PeerId, byte[]> handler)
        {
            if (channel == RelayChannel) throw new ArgumentOutOfRangeException(nameof(channel));
            if (handler == null) _handlers.Remove(channel);
            else _handlers[channel] = handler;
        }

        // Directly to one peer (a member can only reach the owner, and the owner everyone)
        public bool Send(PeerId peer, byte channel, byte[] message) =>
            MessageFramer.Send(_service.Transport, peer, message, channel);

        // To every other member; false if one of them refused it
        public bool SendToAll(byte channel, byte[] message)
        {
            LobbyInfo lobby = _service.Lobbies.Current;
            if (lobby == null) return false;
            if (!_service.Lobbies.IsOwner)
            {
                return lobby.Owner.IsValid && Send(lobby.Owner, RelayChannel, Envelope(LocalPeer, channel, message));
            }

            bool all = true;
            foreach (PeerId peer in Others)
            {
                all &= Send(peer, channel, message);
            }

            return all;
        }

        public void Dispose()
        {
            _service.Transport.Received -= OnReceived;
            _service.Transport.Disconnected -= OnDisconnected;
            _handlers.Clear();
            _assembler.Clear();
        }

        private void OnReceived(PeerId peer, byte[] packet)
        {
            byte[] message = _assembler.Add(peer, packet, out byte channel);
            if (message == null) return;
            if (channel != RelayChannel)
            {
                Deliver(peer, channel, message);
                return;
            }

            if (!Open(message, out PeerId origin, out byte inner, out byte[] payload)) return;
            if (_service.Lobbies.IsOwner)
            {
                // Only from the member itself: nobody can speak for someone else
                if (origin != peer) return;
                foreach (PeerId other in Others)
                {
                    if (other != origin) Send(other, RelayChannel, message);
                }
            }

            Deliver(origin, inner, payload);
        }

        private void Deliver(PeerId from, byte channel, byte[] message)
        {
            if (_handlers.TryGetValue(channel, out Action<PeerId, byte[]> handler)) handler(from, message);
        }

        private void OnDisconnected(PeerId peer, DisconnectReason reason) => _assembler.Clear(peer);

        private static byte[] Envelope(PeerId origin, byte channel, byte[] message)
        {
            byte[] id = System.Text.Encoding.UTF8.GetBytes(origin.Value ?? "");
            var envelope = new byte[2 + id.Length + message.Length];
            envelope[0] = (byte)id.Length;
            Buffer.BlockCopy(id, 0, envelope, 1, id.Length);
            envelope[1 + id.Length] = channel;
            Buffer.BlockCopy(message, 0, envelope, 2 + id.Length, message.Length);
            return envelope;
        }

        private static bool Open(byte[] envelope, out PeerId origin, out byte channel, out byte[] message)
        {
            origin = default;
            channel = 0;
            message = null;
            if (envelope.Length < 2) return false;
            int idLength = envelope[0];
            if (envelope.Length < 2 + idLength) return false;
            origin = new PeerId(System.Text.Encoding.UTF8.GetString(envelope, 1, idLength));
            channel = envelope[1 + idLength];
            message = new byte[envelope.Length - 2 - idLength];
            Buffer.BlockCopy(envelope, 2 + idLength, message, 0, message.Length);
            return true;
        }
    }
}
