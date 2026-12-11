using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace SimpleTools.Online
{
    public sealed class LocalNetworkSettings
    {
        // The host listens here; members connect to Host:Port
        public int Port = 47820;
        public string Host = "127.0.0.1";
        // How long Join waits for the host to answer, in seconds
        public float JoinTimeout = 5f;
    }

    // An online backend over one TCP connection per member, with no server and no NAT traversal: two copies of the
    // game on the same computer (an Editor and a build, which on EOS would be the same account) or on the same
    // network. The host's lobby is the only lobby: Search returns it if something answers at Host:Port, and the code
    // and password are checked by the host. Sockets are non-blocking and polled in Tick, on the main thread.
    public sealed class LocalNetworkOnline : IOnlineService, ILobbyService, IPeerTransport
    {
        private enum Kind : byte
        {
            Hello = 1,      // member -> host: peer, name, code, password
            Welcome = 2,    // host -> member: lobby
            Deny = 3,       // host -> member: OnlineError
            Data = 4,
            Bye = 5
        }

        private sealed class Link
        {
            public Socket Socket;
            public PeerId Peer;
            public readonly List<byte> Incoming = new List<byte>();
            public readonly List<byte> Outgoing = new List<byte>();
            public bool Admitted;
            public bool Closing;
        }

        private readonly LocalNetworkSettings _settings;
        private readonly Queue<Action> _inbox = new Queue<Action>();
        private readonly List<Link> _links = new List<Link>();
        private readonly byte[] _readBuffer = new byte[16384];
        private Socket _listener;
        private LobbyOptions _options;
        private string _code;
        private Action<OnlineResult<LobbyInfo>> _pendingJoin;
        private DateTime _joinDeadline;

        public LocalNetworkOnline(LocalNetworkSettings settings = null)
        {
            _settings = settings ?? new LocalNetworkSettings();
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
                LocalPeer = new PeerId("lan-" + Guid.NewGuid().ToString("N").Substring(0, 12));
                DisplayName = displayName ?? "";
                IsSignedIn = true;
            }
            Post(() => done?.Invoke(OnlineResult.Ok));
        }

        public void Tick()
        {
            AcceptMembers();
            foreach (Link link in _links.ToArray())
            {
                if (!link.Closing) Pump(link);
            }
            if (_pendingJoin != null && DateTime.UtcNow > _joinDeadline) FailJoin(OnlineError.Timeout, "no answer from the host");
            for (int n = _inbox.Count; n > 0 && _inbox.Count > 0; n--) _inbox.Dequeue()();
        }

        public void Dispose()
        {
            if (Current != null) Leave();
            foreach (Link link in _links.ToArray()) Close(link, false);
            _listener?.Close();
            _listener = null;
            _inbox.Clear();
        }

        private void Post(Action action) => _inbox.Enqueue(action);

        // ---- Lobbies

        public LobbyInfo Current { get; private set; }
        public bool IsOwner => _listener != null;

        public event Action<PeerId> MemberJoined;
        public event Action<PeerId> MemberLeft;
        public event Action<LobbyInfo> Updated;
        public event Action<OnlineError> Removed;

        public void Create(LobbyOptions options, Action<OnlineResult<LobbyInfo>> done)
        {
            if (!IsSignedIn) { Post(() => done?.Invoke(new OnlineResult<LobbyInfo>(OnlineError.NotSignedIn))); return; }
            if (Current != null || _pendingJoin != null) { Post(() => done?.Invoke(new OnlineResult<LobbyInfo>(OnlineError.AlreadyInLobby))); return; }
            try
            {
                _listener = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
                _listener.Bind(new IPEndPoint(IPAddress.Any, _settings.Port));
                _listener.Listen(4);
                _listener.Blocking = false;
            }
            catch (SocketException e)
            {
                _listener?.Close();
                _listener = null;
                Post(() => done?.Invoke(new OnlineResult<LobbyInfo>(OnlineError.Network, e.Message)));
                return;
            }

            _options = options;
            _code = LobbySecrets.NewCode();
            Current = Snapshot();
            LobbyInfo info = Current;
            Post(() => done?.Invoke(new OnlineResult<LobbyInfo>(info)));
        }

        // Without asking the host: the lobby at Host:Port, whatever it is. Join tells whether it is really there.
        public void Search(LobbyQuery query, Action<OnlineResult<IReadOnlyList<LobbyInfo>>> done)
        {
            if (!IsSignedIn) { Post(() => done?.Invoke(new OnlineResult<IReadOnlyList<LobbyInfo>>(OnlineError.NotSignedIn))); return; }
            var found = new List<LobbyInfo>
            {
                new LobbyInfo(_settings.Host + ":" + _settings.Port, LobbySecrets.NormalizeCode(query.Code), _settings.Host,
                    default, null, 1, 2, false, true, null)
            };
            Post(() => done?.Invoke(new OnlineResult<IReadOnlyList<LobbyInfo>>(found)));
        }

        public void Join(LobbyInfo lobby, string password, Action<OnlineResult<LobbyInfo>> done) =>
            JoinByCode(lobby?.Code ?? "", password, done);

        public void JoinByCode(string code, string password, Action<OnlineResult<LobbyInfo>> done)
        {
            if (!IsSignedIn) { Post(() => done?.Invoke(new OnlineResult<LobbyInfo>(OnlineError.NotSignedIn))); return; }
            if (Current != null || _pendingJoin != null) { Post(() => done?.Invoke(new OnlineResult<LobbyInfo>(OnlineError.AlreadyInLobby))); return; }
            Socket socket;
            try
            {
                socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                IAsyncResult attempt = socket.BeginConnect(_settings.Host, _settings.Port, null, null);
                if (!attempt.AsyncWaitHandle.WaitOne(TimeSpan.FromSeconds(Math.Min(_settings.JoinTimeout, 2f))))
                {
                    socket.Close();
                    Post(() => done?.Invoke(new OnlineResult<LobbyInfo>(OnlineError.NotFound, "no host at " + _settings.Host)));
                    return;
                }
                socket.EndConnect(attempt);
                socket.Blocking = false;
            }
            catch (SocketException e)
            {
                Post(() => done?.Invoke(new OnlineResult<LobbyInfo>(OnlineError.NotFound, e.Message)));
                return;
            }

            var link = new Link { Socket = socket };
            _links.Add(link);
            _pendingJoin = done;
            _joinDeadline = DateTime.UtcNow.AddSeconds(_settings.JoinTimeout);
            Write(link, Kind.Hello, w =>
            {
                w.Write(LocalPeer.Value);
                w.Write(DisplayName);
                w.Write(LobbySecrets.NormalizeCode(code));
                w.Write(password ?? "");
            });
        }

        public void Leave(Action<OnlineResult> done = null)
        {
            bool owner = IsOwner;
            foreach (Link link in _links.ToArray())
            {
                PeerId peer = link.Peer;
                bool admitted = link.Admitted;
                Write(link, Kind.Bye, null);
                Close(link, true);
                if (admitted) Post(() => Disconnected?.Invoke(peer, DisconnectReason.Closed));
            }

            if (owner)
            {
                _listener.Close();
                _listener = null;
            }

            Current = null;
            Post(() => done?.Invoke(OnlineResult.Ok));
        }

        public void SetAttributes(IReadOnlyDictionary<string, string> attributes, Action<OnlineResult> done = null)
        {
            if (!IsOwner) { Post(() => done?.Invoke(new OnlineResult(OnlineError.NotOwner))); return; }
            foreach (var pair in attributes) _options.Attributes[pair.Key] = pair.Value;
            Current = Snapshot();
            LobbyInfo info = Current;
            Post(() =>
            {
                done?.Invoke(OnlineResult.Ok);
                Updated?.Invoke(info);
            });
        }

        public void Kick(PeerId member, Action<OnlineResult> done = null)
        {
            if (!IsOwner) { Post(() => done?.Invoke(new OnlineResult(OnlineError.NotOwner))); return; }
            Link link = _links.Find(l => l.Admitted && l.Peer == member);
            if (link == null) { Post(() => done?.Invoke(new OnlineResult(OnlineError.NotFound))); return; }
            Write(link, Kind.Deny, w => w.Write((byte)OnlineError.Kicked));
            Close(link, true);
            Current = Snapshot();
            LobbyInfo info = Current;
            Post(() =>
            {
                done?.Invoke(OnlineResult.Ok);
                Disconnected?.Invoke(member, DisconnectReason.Closed);
                MemberLeft?.Invoke(member);
                Updated?.Invoke(info);
            });
        }

        private LobbyInfo Snapshot()
        {
            var members = new List<PeerId> { LocalPeer };
            foreach (Link link in _links)
            {
                if (link.Admitted && !link.Closing) members.Add(link.Peer);
            }

            return new LobbyInfo(_settings.Host + ":" + _settings.Port, _code, _options.Name, LocalPeer, members, members.Count,
                _options.MaxMembers, !string.IsNullOrEmpty(_options.Password), _options.Listed,
                new Dictionary<string, string>(_options.Attributes));
        }

        // ---- Transport

        public int MaxPacketSize => 1170;

        public event Action<PeerId, byte[]> Received;
        public event Action<PeerId> Connected;
        public event Action<PeerId, DisconnectReason> Disconnected;

        public bool IsConnected(PeerId peer) => _links.Exists(l => l.Admitted && !l.Closing && l.Peer == peer);

        // TCP delivers everything in order: Unreliable is sent the same way
        public bool Send(PeerId peer, ArraySegment<byte> data, Delivery delivery = Delivery.ReliableOrdered)
        {
            if (data.Count > MaxPacketSize) return false;
            Link link = _links.Find(l => l.Admitted && !l.Closing && l.Peer == peer);
            if (link == null) return false;
            Write(link, Kind.Data, w => w.Write(data.Array, data.Offset, data.Count));
            return true;
        }

        // ---- Sockets

        private void AcceptMembers()
        {
            if (_listener == null) return;
            try
            {
                while (_listener.Poll(0, SelectMode.SelectRead))
                {
                    Socket socket = _listener.Accept();
                    socket.Blocking = false;
                    socket.NoDelay = true;
                    _links.Add(new Link { Socket = socket });
                }
            }
            catch (SocketException)
            {
                // Nothing to accept
            }
        }

        private void Pump(Link link)
        {
            bool lost = false;
            try
            {
                while (link.Socket.Available > 0)
                {
                    int read = link.Socket.Receive(_readBuffer);
                    if (read <= 0) { lost = true; break; }
                    for (int i = 0; i < read; i++) link.Incoming.Add(_readBuffer[i]);
                }

                // Available is 0 also when the other side closed: a readable socket with nothing to read is closed
                if (!lost && link.Socket.Poll(0, SelectMode.SelectRead) && link.Socket.Available == 0) lost = true;
                Flush(link);
            }
            catch (SocketException)
            {
                lost = true;
            }
            catch (ObjectDisposedException)
            {
                lost = true;
            }

            while (!link.Closing && TryReadFrame(link, out Kind kind, out byte[] body)) Handle(link, kind, body);
            if (lost && !link.Closing) Lost(link);
        }

        private static bool TryReadFrame(Link link, out Kind kind, out byte[] body)
        {
            kind = 0;
            body = null;
            if (link.Incoming.Count < 3) return false;
            int length = link.Incoming[0] | (link.Incoming[1] << 8);
            if (link.Incoming.Count < 2 + length) return false;
            kind = (Kind)link.Incoming[2];
            body = link.Incoming.GetRange(3, length - 1).ToArray();
            link.Incoming.RemoveRange(0, 2 + length);
            return true;
        }

        private void Handle(Link link, Kind kind, byte[] body)
        {
            var reader = new BinaryReader(new MemoryStream(body), Encoding.UTF8);
            switch (kind)
            {
                case Kind.Hello when IsOwner && !link.Admitted:
                    Admit(link, new PeerId(reader.ReadString()), reader.ReadString(), reader.ReadString(), reader.ReadString());
                    break;
                case Kind.Welcome when _pendingJoin != null:
                    link.Peer = new PeerId(reader.ReadString());
                    link.Admitted = true;
                    string code = reader.ReadString();
                    string name = reader.ReadString();
                    int max = reader.ReadInt32();
                    bool hasPassword = reader.ReadBoolean();
                    int count = reader.ReadInt32();
                    var members = new List<PeerId>();
                    for (int i = 0; i < count; i++) members.Add(new PeerId(reader.ReadString()));
                    Current = new LobbyInfo(_settings.Host + ":" + _settings.Port, code, name, link.Peer, members, members.Count, max,
                        hasPassword, true, null);
                    Action<OnlineResult<LobbyInfo>> done = _pendingJoin;
                    _pendingJoin = null;
                    LobbyInfo info = Current;
                    PeerId owner = link.Peer;
                    Post(() =>
                    {
                        done?.Invoke(new OnlineResult<LobbyInfo>(info));
                        Connected?.Invoke(owner);
                    });
                    break;
                case Kind.Deny:
                    var error = (OnlineError)reader.ReadByte();
                    if (_pendingJoin != null)
                    {
                        Close(link, false);
                        FailJoin(error, null);
                    }
                    else
                    {
                        Dropped(link, error);
                    }
                    break;
                case Kind.Data when link.Admitted:
                    PeerId from = link.Peer;
                    Post(() => Received?.Invoke(from, body));
                    break;
                case Kind.Bye:
                    Lost(link);
                    break;
            }
        }

        private void Admit(Link link, PeerId peer, string name, string code, string password)
        {
            OnlineError error = OnlineError.None;
            int members = _links.FindAll(l => l.Admitted && !l.Closing).Count + 1;
            if (code.Length > 0 && code != _code) error = OnlineError.NotFound;
            else if (members >= _options.MaxMembers) error = OnlineError.Full;
            else if (!string.IsNullOrEmpty(_options.Password) && _options.Password != password) error = OnlineError.WrongPassword;
            if (error != OnlineError.None)
            {
                Write(link, Kind.Deny, w => w.Write((byte)error));
                Close(link, true);
                return;
            }

            link.Peer = peer;
            link.Admitted = true;
            Current = Snapshot();
            LobbyInfo info = Current;
            Write(link, Kind.Welcome, w =>
            {
                w.Write(LocalPeer.Value);
                w.Write(_code);
                w.Write(_options.Name ?? "");
                w.Write(_options.MaxMembers);
                w.Write(!string.IsNullOrEmpty(_options.Password));
                w.Write(info.Members.Count);
                foreach (PeerId member in info.Members) w.Write(member.Value);
            });
            Post(() =>
            {
                MemberJoined?.Invoke(peer);
                Connected?.Invoke(peer);
                Updated?.Invoke(info);
            });
        }

        // The other side is gone without a Bye (or with it)
        private void Lost(Link link)
        {
            if (_pendingJoin != null)
            {
                Close(link, false);
                FailJoin(OnlineError.NotAdmitted, "connection closed");
                return;
            }

            Dropped(link, IsOwner ? OnlineError.None : OnlineError.Closed);
        }

        private void Dropped(Link link, OnlineError reasonForMember)
        {
            bool admitted = link.Admitted;
            PeerId peer = link.Peer;
            Close(link, false);
            if (!admitted) return;
            if (IsOwner)
            {
                Current = Snapshot();
                LobbyInfo info = Current;
                Post(() =>
                {
                    Disconnected?.Invoke(peer, DisconnectReason.Closed);
                    MemberLeft?.Invoke(peer);
                    Updated?.Invoke(info);
                });
            }
            else
            {
                Current = null;
                Post(() =>
                {
                    Disconnected?.Invoke(peer, DisconnectReason.Closed);
                    Removed?.Invoke(reasonForMember);
                });
            }
        }

        private void FailJoin(OnlineError error, string detail)
        {
            Action<OnlineResult<LobbyInfo>> done = _pendingJoin;
            _pendingJoin = null;
            foreach (Link link in _links.ToArray()) Close(link, false);
            Post(() => done?.Invoke(new OnlineResult<LobbyInfo>(error, detail)));
        }

        private void Write(Link link, Kind kind, Action<BinaryWriter> body)
        {
            var stream = new MemoryStream();
            var writer = new BinaryWriter(stream, Encoding.UTF8);
            writer.Write((ushort)0);
            writer.Write((byte)kind);
            body?.Invoke(writer);
            writer.Flush();
            byte[] frame = stream.ToArray();
            int length = frame.Length - 2;
            frame[0] = (byte)(length & 0xFF);
            frame[1] = (byte)(length >> 8);
            link.Outgoing.AddRange(frame);
            Flush(link);
        }

        private static void Flush(Link link)
        {
            if (link.Outgoing.Count == 0) return;
            try
            {
                byte[] data = link.Outgoing.ToArray();
                int sent = link.Socket.Send(data, 0, data.Length, SocketFlags.None, out SocketError error);
                if (error != SocketError.Success && error != SocketError.WouldBlock) return;
                if (sent > 0) link.Outgoing.RemoveRange(0, sent);
            }
            catch (SocketException)
            {
                // Seen as lost on the next read
            }
            catch (ObjectDisposedException)
            {
            }
        }

        // flush: try to send what is queued (a Bye, a Deny) before closing
        private void Close(Link link, bool flush)
        {
            link.Closing = true;
            if (flush) Flush(link);
            try
            {
                link.Socket.Shutdown(SocketShutdown.Both);
            }
            catch (SocketException)
            {
            }
            catch (ObjectDisposedException)
            {
            }

            link.Socket.Close();
            _links.Remove(link);
        }
    }
}
