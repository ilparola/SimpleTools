using System;
using System.Collections.Generic;

namespace SimpleTools.Online
{
    // Messages of any size over a transport with a packet limit. Each packet starts with one byte: 1 if more
    // packets of the same message follow, 0 on the last one. Only for ReliableOrdered delivery: the pieces must
    // arrive all and in order.
    public static class MessageFramer
    {
        public const int HeaderSize = 1;

        // The packets to send, in order
        public static List<byte[]> Split(byte[] message, int maxPacketSize)
        {
            if (message == null) throw new ArgumentNullException(nameof(message));
            int payload = maxPacketSize - HeaderSize;
            if (payload <= 0) throw new ArgumentOutOfRangeException(nameof(maxPacketSize));

            var packets = new List<byte[]>();
            int offset = 0;
            do
            {
                int length = Math.Min(payload, message.Length - offset);
                var packet = new byte[length + HeaderSize];
                packet[0] = (byte)(offset + length < message.Length ? 1 : 0);
                Buffer.BlockCopy(message, offset, packet, HeaderSize, length);
                packets.Add(packet);
                offset += length;
            } while (offset < message.Length);

            return packets;
        }

        // Sends a whole message; false if a packet was refused (not connected, not a lobby member)
        public static bool Send(IPeerTransport transport, PeerId peer, byte[] message)
        {
            foreach (byte[] packet in Split(message, transport.MaxPacketSize))
            {
                if (!transport.Send(peer, new ArraySegment<byte>(packet), Delivery.ReliableOrdered)) return false;
            }

            return true;
        }
    }

    // Joins the packets of MessageFramer back into messages, one buffer per peer
    public sealed class MessageAssembler
    {
        private readonly Dictionary<PeerId, List<byte>> _partial = new Dictionary<PeerId, List<byte>>();

        // The whole message when this packet completes one, otherwise null
        public byte[] Add(PeerId peer, byte[] packet)
        {
            // Not one of ours (a header is 0 or 1): ignored, so stray packets do not corrupt the next message
            if (packet == null || packet.Length < MessageFramer.HeaderSize || packet[0] > 1) return null;
            bool more = packet[0] != 0;
            _partial.TryGetValue(peer, out List<byte> buffer);
            if (!more && buffer == null)
            {
                var single = new byte[packet.Length - MessageFramer.HeaderSize];
                Buffer.BlockCopy(packet, MessageFramer.HeaderSize, single, 0, single.Length);
                return single;
            }

            if (buffer == null)
            {
                buffer = new List<byte>(packet.Length * 2);
                _partial[peer] = buffer;
            }

            for (int i = MessageFramer.HeaderSize; i < packet.Length; i++) buffer.Add(packet[i]);
            if (more) return null;
            _partial.Remove(peer);
            return buffer.ToArray();
        }

        public void Clear(PeerId peer) => _partial.Remove(peer);
        public void Clear() => _partial.Clear();
    }
}
