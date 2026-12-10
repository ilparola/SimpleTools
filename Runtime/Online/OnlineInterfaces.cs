using System;
using System.Collections.Generic;

namespace SimpleTools.Online
{
    // An online backend: account, lobbies and the transport between lobby members. EOS is in SimpleTools.Online.Eos;
    // LoopbackOnline connects services in the same process, for tests and for trying the game protocol offline.
    // All callbacks and events run on the main thread, inside Tick (OnlineManager calls it every frame).
    public interface IOnlineService : IDisposable
    {
        bool IsSignedIn { get; }
        PeerId LocalPeer { get; }
        ILobbyService Lobbies { get; }
        IPeerTransport Transport { get; }

        // Anonymous sign-in tied to this device where the backend allows it. displayName is shown to other players.
        void SignIn(string displayName, Action<OnlineResult> done);

        void Tick();
    }

    // At most one lobby at a time. The owner (host) creates it and admits members; a member joins one found by
    // Search or by code. While in a lobby the transport to the other members opens by itself (it can take seconds:
    // do it in the waiting room, not when the game starts).
    public interface ILobbyService
    {
        // Null when not in a lobby
        LobbyInfo Current { get; }
        bool IsOwner { get; }

        void Create(LobbyOptions options, Action<OnlineResult<LobbyInfo>> done);
        void Search(LobbyQuery query, Action<OnlineResult<IReadOnlyList<LobbyInfo>>> done);

        // Completes only when the host has admitted us (password checked, room still free), or fails with
        // WrongPassword, Full, NotAdmitted. A lobby found in a search may be gone: NotFound.
        void Join(LobbyInfo lobby, string password, Action<OnlineResult<LobbyInfo>> done);
        void JoinByCode(string code, string password, Action<OnlineResult<LobbyInfo>> done);

        // The owner closes the lobby for everyone; a member leaves it
        void Leave(Action<OnlineResult> done = null);

        // Owner only: change public attributes (for example "playing" so that searches skip it)
        void SetAttributes(IReadOnlyDictionary<string, string> attributes, Action<OnlineResult> done = null);
        void Kick(PeerId member, Action<OnlineResult> done = null);

        // A member was admitted (for the owner, after the password check) or left
        event Action<PeerId> MemberJoined;
        event Action<PeerId> MemberLeft;
        // Current changed (attributes, owner, members)
        event Action<LobbyInfo> Updated;
        // We are out of the lobby without asking: Closed by the host, Kicked, Network
        event Action<OnlineError> Removed;
    }

    // Messages between lobby members. Payloads are small (MaxPacketSize): the game splits larger data itself.
    public interface IPeerTransport
    {
        int MaxPacketSize { get; }
        bool IsConnected(PeerId peer);

        // Queued if the connection is still opening. False if the peer is not a lobby member or the data is too large.
        bool Send(PeerId peer, ArraySegment<byte> data, Delivery delivery = Delivery.ReliableOrdered);

        // The data array belongs to the receiver
        event Action<PeerId, byte[]> Received;
        event Action<PeerId> Connected;
        event Action<PeerId, DisconnectReason> Disconnected;
    }
}
