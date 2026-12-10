using System;
using System.Collections.Generic;
using System.Linq;

namespace SimpleTools.Online
{
    // An online "world" in memory: every LoopbackOnline made from the same hub sees the same lobbies and can send
    // to the others. Nothing leaves the process. For tests (tick the services by hand) and for trying the game
    // protocol in one Editor with two players.
    public sealed class LoopbackHub
    {
        internal readonly List<LoopbackOnline> Services = new List<LoopbackOnline>();
        internal readonly List<Lobby> Lobbies = new List<Lobby>();
        private int _nextPeer;
        private int _nextLobby;

        // Fraction of Unreliable packets dropped, to test that the game copes
        public float UnreliableLoss;
        private readonly Random _random = new Random(1);

        public LoopbackOnline CreateService() => new LoopbackOnline(this);

        internal PeerId NewPeer() => new PeerId("loop-" + ++_nextPeer);
        internal string NewLobbyId() => "lobby-" + ++_nextLobby;
        internal bool Drop() => UnreliableLoss > 0f && _random.NextDouble() < UnreliableLoss;

        internal LoopbackOnline Find(PeerId peer) => Services.FirstOrDefault(s => s.LocalPeer == peer);

        internal sealed class Lobby
        {
            public string Id;
            public string Code;
            public LobbyOptions Options;
            public PeerId Owner;
            public readonly List<PeerId> Members = new List<PeerId>();
            public readonly Dictionary<string, string> Attributes = new Dictionary<string, string>();

            public LobbyInfo Snapshot() => new LobbyInfo(Id, Code, Options.Name, Owner, Members.ToArray(), Members.Count,
                Options.MaxMembers, !string.IsNullOrEmpty(Options.Password), Options.Listed,
                new Dictionary<string, string>(Attributes));
        }
    }

    public sealed class LoopbackOnline : IOnlineService, ILobbyService, IPeerTransport
    {
        private readonly LoopbackHub _hub;
        private readonly Queue<Action> _inbox = new Queue<Action>();
        private LoopbackHub.Lobby _lobby;

        internal LoopbackOnline(LoopbackHub hub)
        {
            _hub = hub;
            hub.Services.Add(this);
        }

        public bool IsSignedIn { get; private set; }
        public PeerId LocalPeer { get; private set; }
        public string DisplayName { get; private set; }
        public ILobbyService Lobbies => this;
        public IPeerTransport Transport => this;

        public void SignIn(string displayName, Action<OnlineResult> done)
        {
            if (!IsSignedIn)
            {
                LocalPeer = _hub.NewPeer();
                DisplayName = displayName;
                IsSignedIn = true;
            }
            Post(() => done?.Invoke(OnlineResult.Ok));
        }

        public void Tick()
        {
            // Only what was queued before this tick: callbacks that post again run next tick, like a real backend
            for (int n = _inbox.Count; n > 0 && _inbox.Count > 0; n--) _inbox.Dequeue()();
        }

        public void Dispose()
        {
            if (_lobby != null) Leave();
            _hub.Services.Remove(this);
            _inbox.Clear();
        }

        private void Post(Action action) => _inbox.Enqueue(action);

        // ---- Lobbies

        public LobbyInfo Current { get; private set; }
        public bool IsOwner => _lobby != null && _lobby.Owner == LocalPeer;

        public event Action<PeerId> MemberJoined;
        public event Action<PeerId> MemberLeft;
        public event Action<LobbyInfo> Updated;
        public event Action<OnlineError> Removed;

        public void Create(LobbyOptions options, Action<OnlineResult<LobbyInfo>> done)
        {
            if (!IsSignedIn) { Post(() => done?.Invoke(new OnlineResult<LobbyInfo>(OnlineError.NotSignedIn))); return; }
            if (_lobby != null) { Post(() => done?.Invoke(new OnlineResult<LobbyInfo>(OnlineError.AlreadyInLobby))); return; }
            var lobby = new LoopbackHub.Lobby
            {
                Id = _hub.NewLobbyId(),
                Code = LobbySecrets.NewCode(),
                Options = options,
                Owner = LocalPeer,
            };
            foreach (var pair in options.Attributes) lobby.Attributes[pair.Key] = pair.Value;
            lobby.Members.Add(LocalPeer);
            _hub.Lobbies.Add(lobby);
            _lobby = lobby;
            Current = lobby.Snapshot();
            var info = Current;
            Post(() => done?.Invoke(new OnlineResult<LobbyInfo>(info)));
        }

        public void Search(LobbyQuery query, Action<OnlineResult<IReadOnlyList<LobbyInfo>>> done)
        {
            if (!IsSignedIn) { Post(() => done?.Invoke(new OnlineResult<IReadOnlyList<LobbyInfo>>(OnlineError.NotSignedIn))); return; }
            string code = LobbySecrets.NormalizeCode(query.Code);
            var found = _hub.Lobbies
                .Where(l => code.Length > 0 ? l.Code == code : l.Options.Listed)
                .Where(l => query.IncludeFull || l.Members.Count < l.Options.MaxMembers)
                .Where(l => query.Attributes.All(a => l.Attributes.TryGetValue(a.Key, out string v) && v == a.Value))
                .Take(query.MaxResults)
                .Select(l => l.Snapshot())
                .ToList();
            Post(() => done?.Invoke(new OnlineResult<IReadOnlyList<LobbyInfo>>(found)));
        }

        public void Join(LobbyInfo lobby, string password, Action<OnlineResult<LobbyInfo>> done) =>
            JoinLobby(_hub.Lobbies.FirstOrDefault(l => l.Id == lobby?.Id), password, done);

        public void JoinByCode(string code, string password, Action<OnlineResult<LobbyInfo>> done)
        {
            string normalized = LobbySecrets.NormalizeCode(code);
            JoinLobby(_hub.Lobbies.FirstOrDefault(l => l.Code == normalized), password, done);
        }

        private void JoinLobby(LoopbackHub.Lobby lobby, string password, Action<OnlineResult<LobbyInfo>> done)
        {
            OnlineError error = OnlineError.None;
            if (!IsSignedIn) error = OnlineError.NotSignedIn;
            else if (_lobby != null) error = OnlineError.AlreadyInLobby;
            else if (lobby == null) error = OnlineError.NotFound;
            else if (lobby.Members.Count >= lobby.Options.MaxMembers) error = OnlineError.Full;
            else if (!string.IsNullOrEmpty(lobby.Options.Password) && lobby.Options.Password != (password ?? "")) error = OnlineError.WrongPassword;
            if (error != OnlineError.None)
            {
                Post(() => done?.Invoke(new OnlineResult<LobbyInfo>(error)));
                return;
            }

            var others = lobby.Members.ToList();
            lobby.Members.Add(LocalPeer);
            _lobby = lobby;
            Current = lobby.Snapshot();
            var info = Current;
            Post(() => done?.Invoke(new OnlineResult<LobbyInfo>(info)));
            foreach (PeerId other in others) Post(() => Connected?.Invoke(other));
            PeerId me = LocalPeer;
            foreach (PeerId other in others)
            {
                _hub.Find(other)?.OnMemberJoined(lobby, me);
            }
        }

        private void OnMemberJoined(LoopbackHub.Lobby lobby, PeerId member)
        {
            Post(() =>
            {
                if (_lobby != lobby) return;
                Current = lobby.Snapshot();
                MemberJoined?.Invoke(member);
                Connected?.Invoke(member);
                Updated?.Invoke(Current);
            });
        }

        public void Leave(Action<OnlineResult> done = null)
        {
            var lobby = _lobby;
            if (lobby == null) { Post(() => done?.Invoke(OnlineResult.Ok)); return; }
            PeerId me = LocalPeer;
            var others = lobby.Members.Where(m => m != me).ToList();
            _lobby = null;
            Current = null;
            if (lobby.Owner == me)
            {
                _hub.Lobbies.Remove(lobby);
                foreach (PeerId other in others) _hub.Find(other)?.OnRemoved(lobby, OnlineError.Closed, me);
            }
            else
            {
                lobby.Members.Remove(me);
                foreach (PeerId other in others) _hub.Find(other)?.OnMemberLeft(lobby, me);
            }
            foreach (PeerId other in others) Post(() => Disconnected?.Invoke(other, DisconnectReason.Closed));
            Post(() => done?.Invoke(OnlineResult.Ok));
        }

        private void OnMemberLeft(LoopbackHub.Lobby lobby, PeerId member)
        {
            Post(() =>
            {
                if (_lobby != lobby) return;
                Current = lobby.Snapshot();
                Disconnected?.Invoke(member, DisconnectReason.Closed);
                MemberLeft?.Invoke(member);
                Updated?.Invoke(Current);
            });
        }

        private void OnRemoved(LoopbackHub.Lobby lobby, OnlineError reason, PeerId by)
        {
            if (_lobby != lobby) return;
            _lobby = null;
            Current = null;
            if (reason == OnlineError.Kicked) lobby.Members.Remove(LocalPeer);
            Post(() =>
            {
                Disconnected?.Invoke(by, DisconnectReason.Closed);
                Removed?.Invoke(reason);
            });
        }

        public void SetAttributes(IReadOnlyDictionary<string, string> attributes, Action<OnlineResult> done = null)
        {
            if (!IsOwner) { Post(() => done?.Invoke(new OnlineResult(OnlineError.NotOwner))); return; }
            foreach (var pair in attributes) _lobby.Attributes[pair.Key] = pair.Value;
            Current = _lobby.Snapshot();
            var info = Current;
            var lobby = _lobby;
            Post(() =>
            {
                done?.Invoke(OnlineResult.Ok);
                Updated?.Invoke(info);
            });
            foreach (PeerId other in lobby.Members.Where(m => m != LocalPeer)) _hub.Find(other)?.OnLobbyUpdated(lobby);
        }

        private void OnLobbyUpdated(LoopbackHub.Lobby lobby)
        {
            Post(() =>
            {
                if (_lobby != lobby) return;
                Current = lobby.Snapshot();
                Updated?.Invoke(Current);
            });
        }

        public void Kick(PeerId member, Action<OnlineResult> done = null)
        {
            if (!IsOwner) { Post(() => done?.Invoke(new OnlineResult(OnlineError.NotOwner))); return; }
            var lobby = _lobby;
            if (!lobby.Members.Contains(member) || member == LocalPeer) { Post(() => done?.Invoke(new OnlineResult(OnlineError.NotFound))); return; }
            _hub.Find(member)?.OnRemoved(lobby, OnlineError.Kicked, LocalPeer);
            lobby.Members.Remove(member);
            Current = lobby.Snapshot();
            var info = Current;
            Post(() =>
            {
                done?.Invoke(OnlineResult.Ok);
                Disconnected?.Invoke(member, DisconnectReason.Closed);
                MemberLeft?.Invoke(member);
                Updated?.Invoke(info);
            });
        }

        // ---- Transport

        public int MaxPacketSize => 1170;

        public event Action<PeerId, byte[]> Received;
        public event Action<PeerId> Connected;
        public event Action<PeerId, DisconnectReason> Disconnected;

        public bool IsConnected(PeerId peer) => _lobby != null && peer != LocalPeer && _lobby.Members.Contains(peer);

        public bool Send(PeerId peer, ArraySegment<byte> data, Delivery delivery = Delivery.ReliableOrdered)
        {
            if (!IsConnected(peer) || data.Count > MaxPacketSize) return false;
            if (delivery == Delivery.Unreliable && _hub.Drop()) return true;
            var target = _hub.Find(peer);
            if (target == null) return false;
            var copy = data.ToArray();
            PeerId from = LocalPeer;
            var lobby = _lobby;
            target.Post(() =>
            {
                if (target._lobby == lobby) target.Received?.Invoke(from, copy);
            });
            return true;
        }
    }
}
