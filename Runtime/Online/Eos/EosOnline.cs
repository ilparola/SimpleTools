using System;
using System.Collections.Generic;
using System.Linq;
using Epic.OnlineServices;
using Epic.OnlineServices.Connect;
using Epic.OnlineServices.Lobby;
using Epic.OnlineServices.P2P;
using PlayEveryWare.EpicOnlineServices;
using UnityEngine;

namespace SimpleTools.Online.Eos
{
    public sealed class EosOnlineSettings
    {
        // Lobbies of different games (or incompatible versions) sharing a deployment never see each other
        public string BucketId = "default";
        // P2P socket name: up to 32 letters and digits
        public string SocketName = "SIMPLETOOLS";
        // How long a member waits for the host to admit it
        public float AdmissionTimeout = 15f;
    }

    // Epic Online Services through the PlayEveryWare plugin. The game adds EOSManager first (its Awake starts the SDK).
    // Sign-in is anonymous with the Connect interface and a Device ID: no Epic account, the id stays on the device.
    //
    // Admission: a member joins the EOS lobby, then publishes a password proof as a member attribute; the host checks
    // it and lists the member in the lobby attribute st_admit, or names it in st_deny and kicks it. The proof is bound
    // to lobby and member (LobbySecrets.PasswordProof): good enough against strangers, not against a determined
    // attacker who can guess short passwords offline.
    //
    // The transport uses P2P with relay fallback; channel 0 carries the game's data, channel 1 the hello that opens
    // the connection as soon as a member is admitted.
    public sealed class EosOnline : IOnlineService, ILobbyService, IPeerTransport
    {
        private const string KeyName = "st_name";
        private const string KeyCode = "st_code";
        private const string KeyPassword = "st_pw";
        private const string KeyListed = "st_listed";
        private const string KeyAdmitted = "st_admit";
        private const string KeyDenied = "st_deny";
        private const string KeyProof = "st_proof";
        private const string ReservedPrefix = "st_";
        private const byte DataChannel = 0;
        private const byte ControlChannel = 1;

        private readonly EosOnlineSettings _settings;
        private readonly SocketId _socket;
        private readonly List<ulong> _lobbyNotifications = new List<ulong>();
        private readonly List<ulong> _p2pNotifications = new List<ulong>();
        private readonly Dictionary<string, LobbyDetails> _searchResults = new Dictionary<string, LobbyDetails>();
        private readonly HashSet<PeerId> _connected = new HashSet<PeerId>();
        private readonly HashSet<PeerId> _admitted = new HashSet<PeerId>();
        private readonly HashSet<PeerId> _denied = new HashSet<PeerId>();
        private ProductUserId _local;
        private bool _signingIn;
        private bool _disposed;

        private string _lobbyId;
        private bool _owner;
        private string _password = "";
        private Action<OnlineResult<LobbyInfo>> _joinDone;
        private float _joinDeadline;
        private PeerId _host;

        public EosOnline(EosOnlineSettings settings = null)
        {
            _settings = settings ?? new EosOnlineSettings();
            _socket = new SocketId { SocketName = _settings.SocketName };
        }

        private static ConnectInterface Connect => EOSManager.Instance.GetEOSConnectInterface();
        private static LobbyInterface Lobby => EOSManager.Instance.GetEOSLobbyInterface();
        private static P2PInterface P2P => EOSManager.Instance.GetEOSP2PInterface();
        private static bool PlatformReady => EOSManager.Instance.GetEOSPlatformInterface() != null;

        public bool IsSignedIn => _local != null;
        public PeerId LocalPeer => Peer(_local);
        public ILobbyService Lobbies => this;
        public IPeerTransport Transport => this;

        private static PeerId Peer(ProductUserId id) => id == null ? default : new PeerId(id.ToString());
        private static ProductUserId Puid(PeerId peer) => peer.IsValid ? ProductUserId.FromString(peer.Value) : null;

        private static void Log(string message) => Debug.Log("Online (EOS): " + message);

        // ---- Sign-in

        public void SignIn(string displayName, Action<OnlineResult> done)
        {
            if (IsSignedIn) { done?.Invoke(OnlineResult.Ok); return; }
            if (!PlatformReady) { done?.Invoke(new OnlineResult(OnlineError.Network, "EOS platform not initialized")); return; }
            if (_signingIn) { done?.Invoke(new OnlineResult(OnlineError.Unknown, "sign-in already running")); return; }
            _signingIn = true;

            var options = new CreateDeviceIdOptions { DeviceModel = SystemInfo.deviceModel };
            Connect.CreateDeviceId(ref options, null, (ref CreateDeviceIdCallbackInfo info) =>
            {
                if (info.ResultCode != Result.Success && info.ResultCode != Result.DuplicateNotAllowed)
                {
                    FinishSignIn(done, info.ResultCode);
                    return;
                }
                EOSManager.Instance.StartConnectLoginWithDeviceToken(displayName, login =>
                {
                    if (login.ResultCode != Result.InvalidUser)
                    {
                        FinishSignIn(done, login.ResultCode);
                        return;
                    }
                    // First time on this device: create the user
                    EOSManager.Instance.CreateConnectUserWithContinuanceToken(login.ContinuanceToken,
                        created => FinishSignIn(done, created.ResultCode));
                });
            });
        }

        private void FinishSignIn(Action<OnlineResult> done, Result result)
        {
            _signingIn = false;
            if (_disposed) return;
            if (result != Result.Success)
            {
                Log("sign-in failed: " + result);
                done?.Invoke(new OnlineResult(Map(result), result.ToString()));
                return;
            }
            _local = EOSManager.Instance.GetProductUserId();
            Log("signed in as " + _local);
            AddNotifications();
            done?.Invoke(OnlineResult.Ok);
        }

        private void AddNotifications()
        {
            var status = new AddNotifyLobbyMemberStatusReceivedOptions();
            _lobbyNotifications.Add(Lobby.AddNotifyLobbyMemberStatusReceived(ref status, null, OnMemberStatus));
            var update = new AddNotifyLobbyUpdateReceivedOptions();
            _lobbyNotifications.Add(Lobby.AddNotifyLobbyUpdateReceived(ref update, null, OnLobbyUpdate));
            var memberUpdate = new AddNotifyLobbyMemberUpdateReceivedOptions();
            _lobbyNotifications.Add(Lobby.AddNotifyLobbyMemberUpdateReceived(ref memberUpdate, null, OnMemberUpdate));

            var request = new AddNotifyPeerConnectionRequestOptions { LocalUserId = _local, SocketId = _socket };
            _p2pNotifications.Add(P2P.AddNotifyPeerConnectionRequest(ref request, null, OnConnectionRequest));
            var established = new AddNotifyPeerConnectionEstablishedOptions { LocalUserId = _local, SocketId = _socket };
            _p2pNotifications.Add(P2P.AddNotifyPeerConnectionEstablished(ref established, null, OnConnectionEstablished));
            var closed = new AddNotifyPeerConnectionClosedOptions { LocalUserId = _local, SocketId = _socket };
            _p2pNotifications.Add(P2P.AddNotifyPeerConnectionClosed(ref closed, null, OnConnectionClosed));
        }

        public void Tick()
        {
            if (_local == null || !PlatformReady) return;
            if (_joinDone != null && Time.realtimeSinceStartup > _joinDeadline)
            {
                Log("not admitted in time");
                FailJoin(OnlineError.NotAdmitted);
            }
            ReceivePackets();
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            ReleaseSearch();
            if (_local == null || EOSManager.Instance == null || !PlatformReady) return;
            if (_lobbyId != null) Leave();
            foreach (ulong id in _lobbyNotifications)
            {
                Lobby.RemoveNotifyLobbyMemberStatusReceived(id);
                Lobby.RemoveNotifyLobbyUpdateReceived(id);
                Lobby.RemoveNotifyLobbyMemberUpdateReceived(id);
            }
            foreach (ulong id in _p2pNotifications)
            {
                P2P.RemoveNotifyPeerConnectionRequest(id);
                P2P.RemoveNotifyPeerConnectionEstablished(id);
                P2P.RemoveNotifyPeerConnectionClosed(id);
            }
            _lobbyNotifications.Clear();
            _p2pNotifications.Clear();
        }

        // ---- Lobbies

        public LobbyInfo Current { get; private set; }
        public bool IsOwner => _lobbyId != null && _owner;

        public event Action<PeerId> MemberJoined;
        public event Action<PeerId> MemberLeft;
        public event Action<LobbyInfo> Updated;
        public event Action<OnlineError> Removed;

        public void Create(LobbyOptions options, Action<OnlineResult<LobbyInfo>> done)
        {
            if (_local == null) { done?.Invoke(new OnlineResult<LobbyInfo>(OnlineError.NotSignedIn)); return; }
            if (_lobbyId != null) { done?.Invoke(new OnlineResult<LobbyInfo>(OnlineError.AlreadyInLobby)); return; }
            var create = new CreateLobbyOptions
            {
                LocalUserId = _local,
                MaxLobbyMembers = (uint)Mathf.Max(2, options.MaxMembers),
                PermissionLevel = LobbyPermissionLevel.Publicadvertised,
                BucketId = _settings.BucketId,
                AllowInvites = false,
                PresenceEnabled = false,
                EnableRTCRoom = false,
                DisableHostMigration = true,
                RejoinAfterKickRequiresInvite = false,
            };
            Lobby.CreateLobby(ref create, null, (ref CreateLobbyCallbackInfo info) =>
            {
                if (info.ResultCode != Result.Success)
                {
                    Log("create failed: " + info.ResultCode);
                    done?.Invoke(new OnlineResult<LobbyInfo>(Map(info.ResultCode), info.ResultCode.ToString()));
                    return;
                }
                EnterLobby(info.LobbyId, true);
                _password = options.Password ?? "";
                var attributes = new Dictionary<string, string>(options.Attributes)
                {
                    [KeyName] = options.Name ?? "",
                    [KeyCode] = LobbySecrets.NewCode(),
                    [KeyPassword] = string.IsNullOrEmpty(_password) ? "0" : "1",
                    [KeyListed] = options.Listed ? "1" : "0",
                    [KeyAdmitted] = "",
                    [KeyDenied] = "",
                };
                UpdateLobby(attributes, result =>
                {
                    if (!result.Success)
                    {
                        Leave();
                        done?.Invoke(new OnlineResult<LobbyInfo>(result.Error, result.Detail));
                        return;
                    }
                    Refresh();
                    Log("lobby created: " + _lobbyId + " code " + Current?.Code);
                    done?.Invoke(new OnlineResult<LobbyInfo>(Current));
                });
            });
        }

        public void Search(LobbyQuery query, Action<OnlineResult<IReadOnlyList<LobbyInfo>>> done)
        {
            if (_local == null) { done?.Invoke(new OnlineResult<IReadOnlyList<LobbyInfo>>(OnlineError.NotSignedIn)); return; }
            ReleaseSearch();
            var create = new CreateLobbySearchOptions { MaxResults = (uint)Mathf.Clamp(query.MaxResults, 1, 200) };
            Result created = Lobby.CreateLobbySearch(ref create, out LobbySearch search);
            if (created != Result.Success)
            {
                done?.Invoke(new OnlineResult<IReadOnlyList<LobbyInfo>>(Map(created), created.ToString()));
                return;
            }
            string code = LobbySecrets.NormalizeCode(query.Code);
            if (code.Length > 0) SetParameter(search, KeyCode, code);
            else SetParameter(search, KeyListed, "1");
            foreach (var pair in query.Attributes) SetParameter(search, pair.Key, pair.Value);
            SetParameter(search, LobbyInterface.SEARCH_BUCKET_ID, _settings.BucketId);

            var find = new LobbySearchFindOptions { LocalUserId = _local };
            search.Find(ref find, null, (ref LobbySearchFindCallbackInfo info) =>
            {
                if (info.ResultCode != Result.Success && info.ResultCode != Result.NotFound)
                {
                    search.Release();
                    done?.Invoke(new OnlineResult<IReadOnlyList<LobbyInfo>>(Map(info.ResultCode), info.ResultCode.ToString()));
                    return;
                }
                var found = new List<LobbyInfo>();
                var count = new LobbySearchGetSearchResultCountOptions();
                uint total = info.ResultCode == Result.Success ? search.GetSearchResultCount(ref count) : 0;
                for (uint i = 0; i < total; i++)
                {
                    var copy = new LobbySearchCopySearchResultByIndexOptions { LobbyIndex = i };
                    if (search.CopySearchResultByIndex(ref copy, out LobbyDetails details) != Result.Success) continue;
                    LobbyInfo lobby = Describe(details);
                    if (lobby == null || (!query.IncludeFull && lobby.IsFull) || _searchResults.ContainsKey(lobby.Id))
                    {
                        details.Release();
                        continue;
                    }
                    _searchResults[lobby.Id] = details;
                    found.Add(lobby);
                }
                search.Release();
                done?.Invoke(new OnlineResult<IReadOnlyList<LobbyInfo>>(found));
            });
        }

        private static void SetParameter(LobbySearch search, string key, string value)
        {
            var parameter = new LobbySearchSetParameterOptions
            {
                ComparisonOp = ComparisonOp.Equal,
                Parameter = new AttributeData { Key = key, Value = new AttributeDataValue { AsUtf8 = value } },
            };
            search.SetParameter(ref parameter);
        }

        private void ReleaseSearch()
        {
            foreach (var details in _searchResults.Values) details.Release();
            _searchResults.Clear();
        }

        public void Join(LobbyInfo lobby, string password, Action<OnlineResult<LobbyInfo>> done)
        {
            if (lobby != null && _searchResults.TryGetValue(lobby.Id, out LobbyDetails details))
            {
                JoinDetails(details, password, done);
                return;
            }
            // Not from our last search: look it up by its code
            JoinByCode(lobby?.Code, password, done);
        }

        public void JoinByCode(string code, string password, Action<OnlineResult<LobbyInfo>> done)
        {
            if (string.IsNullOrEmpty(LobbySecrets.NormalizeCode(code))) { done?.Invoke(new OnlineResult<LobbyInfo>(OnlineError.NotFound)); return; }
            Search(new LobbyQuery { Code = code, MaxResults = 1, IncludeFull = true }, result =>
            {
                if (!result.Success) { done?.Invoke(new OnlineResult<LobbyInfo>(result.Error, result.Detail)); return; }
                if (result.Value.Count == 0) { done?.Invoke(new OnlineResult<LobbyInfo>(OnlineError.NotFound)); return; }
                LobbyInfo lobby = result.Value[0];
                if (lobby.IsFull) { done?.Invoke(new OnlineResult<LobbyInfo>(OnlineError.Full)); return; }
                JoinDetails(_searchResults[lobby.Id], password, done);
            });
        }

        private void JoinDetails(LobbyDetails details, string password, Action<OnlineResult<LobbyInfo>> done)
        {
            if (_local == null) { done?.Invoke(new OnlineResult<LobbyInfo>(OnlineError.NotSignedIn)); return; }
            if (_lobbyId != null) { done?.Invoke(new OnlineResult<LobbyInfo>(OnlineError.AlreadyInLobby)); return; }
            var ownerOptions = new LobbyDetailsGetLobbyOwnerOptions();
            PeerId host = Peer(details.GetLobbyOwner(ref ownerOptions));
            var join = new JoinLobbyOptions { LobbyDetailsHandle = details, LocalUserId = _local, PresenceEnabled = false };
            Lobby.JoinLobby(ref join, null, (ref JoinLobbyCallbackInfo info) =>
            {
                if (info.ResultCode != Result.Success)
                {
                    Log("join failed: " + info.ResultCode);
                    done?.Invoke(new OnlineResult<LobbyInfo>(Map(info.ResultCode), info.ResultCode.ToString()));
                    return;
                }
                EnterLobby(info.LobbyId, false);
                _host = host;
                _joinDone = done;
                _joinDeadline = Time.realtimeSinceStartup + _settings.AdmissionTimeout;
                string proof = LobbySecrets.PasswordProof(password, _lobbyId, LocalPeer);
                UpdateMember(KeyProof, proof);
                Log("joined " + _lobbyId + ", waiting for the host");
            });
        }

        private void EnterLobby(string lobbyId, bool owner)
        {
            _lobbyId = lobbyId;
            _owner = owner;
            _admitted.Clear();
            _denied.Clear();
            _connected.Clear();
            _host = owner ? LocalPeer : default;
            Refresh();
        }

        public void Leave(Action<OnlineResult> done = null)
        {
            string lobbyId = _lobbyId;
            if (lobbyId == null) { done?.Invoke(OnlineResult.Ok); return; }
            bool owner = _owner;
            ExitLobby();
            if (owner)
            {
                var destroy = new DestroyLobbyOptions { LobbyId = lobbyId, LocalUserId = _local };
                Lobby.DestroyLobby(ref destroy, null, (ref DestroyLobbyCallbackInfo info) =>
                    done?.Invoke(info.ResultCode == Result.Success ? OnlineResult.Ok : new OnlineResult(Map(info.ResultCode), info.ResultCode.ToString())));
            }
            else
            {
                var leave = new LeaveLobbyOptions { LobbyId = lobbyId, LocalUserId = _local };
                Lobby.LeaveLobby(ref leave, null, (ref LeaveLobbyCallbackInfo info) =>
                    done?.Invoke(info.ResultCode == Result.Success ? OnlineResult.Ok : new OnlineResult(Map(info.ResultCode), info.ResultCode.ToString())));
            }
        }

        // Local state only: the lobby is already gone or being left
        private void ExitLobby()
        {
            var close = new CloseConnectionsOptions { LocalUserId = _local, SocketId = _socket };
            if (PlatformReady) P2P.CloseConnections(ref close);
            var wereConnected = _connected.ToList();
            _connected.Clear();
            _lobbyId = null;
            _owner = false;
            _password = "";
            _host = default;
            _admitted.Clear();
            _denied.Clear();
            _reserved = new Dictionary<string, string>();
            Current = null;
            foreach (PeerId peer in wereConnected) Disconnected?.Invoke(peer, DisconnectReason.Closed);
        }

        public void SetAttributes(IReadOnlyDictionary<string, string> attributes, Action<OnlineResult> done = null)
        {
            if (!IsOwner) { done?.Invoke(new OnlineResult(OnlineError.NotOwner)); return; }
            if (attributes.Keys.Any(k => k.StartsWith(ReservedPrefix, StringComparison.Ordinal)))
            {
                done?.Invoke(new OnlineResult(OnlineError.Unknown, "keys starting with " + ReservedPrefix + " are reserved"));
                return;
            }
            UpdateLobby(attributes, done);
        }

        public void Kick(PeerId member, Action<OnlineResult> done = null)
        {
            if (!IsOwner) { done?.Invoke(new OnlineResult(OnlineError.NotOwner)); return; }
            var kick = new KickMemberOptions { LobbyId = _lobbyId, LocalUserId = _local, TargetUserId = Puid(member) };
            Lobby.KickMember(ref kick, null, (ref KickMemberCallbackInfo info) =>
                done?.Invoke(info.ResultCode == Result.Success ? OnlineResult.Ok : new OnlineResult(Map(info.ResultCode), info.ResultCode.ToString())));
        }

        private void UpdateLobby(IReadOnlyDictionary<string, string> attributes, Action<OnlineResult> done)
        {
            var modification = new UpdateLobbyModificationOptions { LobbyId = _lobbyId, LocalUserId = _local };
            Result result = Lobby.UpdateLobbyModification(ref modification, out LobbyModification handle);
            if (result != Result.Success)
            {
                done?.Invoke(new OnlineResult(Map(result), result.ToString()));
                return;
            }
            foreach (var pair in attributes)
            {
                var add = new LobbyModificationAddAttributeOptions
                {
                    Attribute = new AttributeData { Key = pair.Key, Value = new AttributeDataValue { AsUtf8 = pair.Value ?? "" } },
                    Visibility = LobbyAttributeVisibility.Public,
                };
                handle.AddAttribute(ref add);
            }
            var update = new UpdateLobbyOptions { LobbyModificationHandle = handle };
            Lobby.UpdateLobby(ref update, null, (ref UpdateLobbyCallbackInfo info) =>
            {
                handle.Release();
                if (info.ResultCode == Result.Success) Refresh();
                done?.Invoke(info.ResultCode == Result.Success ? OnlineResult.Ok : new OnlineResult(Map(info.ResultCode), info.ResultCode.ToString()));
            });
        }

        private void UpdateMember(string key, string value)
        {
            var modification = new UpdateLobbyModificationOptions { LobbyId = _lobbyId, LocalUserId = _local };
            if (Lobby.UpdateLobbyModification(ref modification, out LobbyModification handle) != Result.Success) return;
            var add = new LobbyModificationAddMemberAttributeOptions
            {
                Attribute = new AttributeData { Key = key, Value = new AttributeDataValue { AsUtf8 = value } },
                Visibility = LobbyAttributeVisibility.Public,
            };
            handle.AddMemberAttribute(ref add);
            var update = new UpdateLobbyOptions { LobbyModificationHandle = handle };
            Lobby.UpdateLobby(ref update, null, (ref UpdateLobbyCallbackInfo info) =>
            {
                handle.Release();
                if (info.ResultCode != Result.Success) Log("member update failed: " + info.ResultCode);
            });
        }

        // ---- Lobby notifications

        private void OnLobbyUpdate(ref LobbyUpdateReceivedCallbackInfo info)
        {
            if (_lobbyId == null || info.LobbyId != _lobbyId) return;
            Refresh();
            if (Current == null) return;
            if (_joinDone != null) CheckAdmission();
            else Updated?.Invoke(Current);
        }

        private void CheckAdmission()
        {
            string me = LocalPeer.Value;
            if (Split(KeyDenied).Contains(me)) FailJoin(OnlineError.WrongPassword);
            else if (Split(KeyAdmitted).Contains(me))
            {
                var done = _joinDone;
                _joinDone = null;
                Log("admitted by " + _host);
                OpenConnection(_host);
                done?.Invoke(new OnlineResult<LobbyInfo>(Current));
            }
        }

        private void FailJoin(OnlineError error)
        {
            var done = _joinDone;
            _joinDone = null;
            if (_lobbyId != null) Leave();
            done?.Invoke(new OnlineResult<LobbyInfo>(error));
        }

        private void OnMemberUpdate(ref LobbyMemberUpdateReceivedCallbackInfo info)
        {
            if (!IsOwner || info.LobbyId != _lobbyId) return;
            ConsiderMember(Peer(info.TargetUserId));
        }

        // Host: admit or refuse a member that published its proof
        private void ConsiderMember(PeerId member)
        {
            if (member == LocalPeer || _admitted.Contains(member) || _denied.Contains(member)) return;
            string proof = MemberAttribute(member, KeyProof);
            if (proof == null) return;
            bool ok = proof == LobbySecrets.PasswordProof(_password, _lobbyId, member);
            Log((ok ? "admitting " : "refusing ") + member);
            if (ok)
            {
                _admitted.Add(member);
                UpdateLobby(new Dictionary<string, string> { [KeyAdmitted] = string.Join(",", _admitted.Select(p => p.Value)) }, null);
                OpenConnection(member);
                MemberJoined?.Invoke(member);
            }
            else
            {
                _denied.Add(member);
                UpdateLobby(new Dictionary<string, string> { [KeyDenied] = string.Join(",", _denied.Select(p => p.Value)) },
                    _ => Kick(member));
            }
        }

        private void OnMemberStatus(ref LobbyMemberStatusReceivedCallbackInfo info)
        {
            if (_lobbyId == null || info.LobbyId != _lobbyId) return;
            PeerId target = Peer(info.TargetUserId);
            LobbyMemberStatus status = info.CurrentStatus;

            if (target == LocalPeer || status == LobbyMemberStatus.Closed)
            {
                if (status == LobbyMemberStatus.Joined || status == LobbyMemberStatus.Promoted) return;
                OnlineError reason = status == LobbyMemberStatus.Kicked ? OnlineError.Kicked
                    : status == LobbyMemberStatus.Closed ? OnlineError.Closed : OnlineError.Network;
                Log("removed from the lobby: " + status);
                if (_joinDone != null)
                {
                    var done = _joinDone;
                    _joinDone = null;
                    bool denied = Split(KeyDenied).Contains(LocalPeer.Value);
                    ExitLobby();
                    done.Invoke(new OnlineResult<LobbyInfo>(denied ? OnlineError.WrongPassword : OnlineError.NotAdmitted));
                    return;
                }
                ExitLobby();
                Removed?.Invoke(reason);
                return;
            }

            Refresh();
            if (status == LobbyMemberStatus.Joined)
            {
                if (IsOwner) ConsiderMember(target);
            }
            else if (status == LobbyMemberStatus.Left || status == LobbyMemberStatus.Disconnected || status == LobbyMemberStatus.Kicked)
            {
                bool wasAdmitted = _admitted.Remove(target) || target == _host;
                if (IsOwner && wasAdmitted)
                {
                    UpdateLobby(new Dictionary<string, string> { [KeyAdmitted] = string.Join(",", _admitted.Select(p => p.Value)) }, null);
                }
                CloseConnection(target);
                if (wasAdmitted) MemberLeft?.Invoke(target);
            }
            if (Current != null && _joinDone == null) Updated?.Invoke(Current);
        }

        private void Refresh()
        {
            if (_lobbyId == null) { Current = null; return; }
            var copy = new CopyLobbyDetailsHandleOptions { LobbyId = _lobbyId, LocalUserId = _local };
            if (Lobby.CopyLobbyDetailsHandle(ref copy, out LobbyDetails details) != Result.Success) return;
            Current = Describe(details, out _reserved);
            details.Release();
        }

        private string MemberAttribute(PeerId member, string key)
        {
            var copy = new CopyLobbyDetailsHandleOptions { LobbyId = _lobbyId, LocalUserId = _local };
            if (Lobby.CopyLobbyDetailsHandle(ref copy, out LobbyDetails details) != Result.Success) return null;
            var options = new LobbyDetailsCopyMemberAttributeByKeyOptions { TargetUserId = Puid(member), AttrKey = key };
            string value = details.CopyMemberAttributeByKey(ref options, out Epic.OnlineServices.Lobby.Attribute? attribute) == Result.Success
                ? attribute?.Data?.Value.AsUtf8
                : null;
            details.Release();
            return value;
        }

        // The reserved attributes of the current lobby (LobbyInfo has only the game's)
        private Dictionary<string, string> _reserved = new Dictionary<string, string>();

        private IEnumerable<string> Split(string key)
        {
            if (!_reserved.TryGetValue(key, out string value) || string.IsNullOrEmpty(value)) return Array.Empty<string>();
            return value.Split(',');
        }

        private static LobbyInfo Describe(LobbyDetails details) => Describe(details, out _);

        private static LobbyInfo Describe(LobbyDetails details, out Dictionary<string, string> reserved)
        {
            reserved = new Dictionary<string, string>();
            var infoOptions = new LobbyDetailsCopyInfoOptions();
            if (details.CopyInfo(ref infoOptions, out LobbyDetailsInfo? maybeInfo) != Result.Success || maybeInfo == null) return null;
            LobbyDetailsInfo info = maybeInfo.Value;

            var game = new Dictionary<string, string>();
            var countOptions = new LobbyDetailsGetAttributeCountOptions();
            uint attributes = details.GetAttributeCount(ref countOptions);
            for (uint i = 0; i < attributes; i++)
            {
                var copy = new LobbyDetailsCopyAttributeByIndexOptions { AttrIndex = i };
                if (details.CopyAttributeByIndex(ref copy, out Epic.OnlineServices.Lobby.Attribute? attribute) != Result.Success) continue;
                AttributeData? data = attribute?.Data;
                if (data == null) continue;
                string key = data.Value.Key;
                string value = data.Value.Value.AsUtf8;
                if (key == null) continue;
                // EOS returns keys in upper case
                string lower = key.ToLowerInvariant();
                if (lower.StartsWith(ReservedPrefix, StringComparison.Ordinal)) reserved[lower] = value;
                else game[lower] = value;
            }

            var members = new List<PeerId>();
            var memberCountOptions = new LobbyDetailsGetMemberCountOptions();
            uint memberCount = details.GetMemberCount(ref memberCountOptions);
            for (uint i = 0; i < memberCount; i++)
            {
                var byIndex = new LobbyDetailsGetMemberByIndexOptions { MemberIndex = i };
                members.Add(Peer(details.GetMemberByIndex(ref byIndex)));
            }

            reserved.TryGetValue(KeyCode, out string code);
            reserved.TryGetValue(KeyName, out string name);
            reserved.TryGetValue(KeyPassword, out string password);
            reserved.TryGetValue(KeyListed, out string listed);
            int max = (int)info.MaxMembers;
            var lobby = new LobbyInfo(info.LobbyId, code ?? "", name ?? "", Peer(info.LobbyOwnerUserId), members,
                max - (int)info.AvailableSlots, max, password == "1", listed != "0", game);
            return lobby;
        }

        // ---- Transport

        public int MaxPacketSize => P2PInterface.MAX_PACKET_SIZE;

        public event Action<PeerId, byte[]> Received;
        public event Action<PeerId> Connected;
        public event Action<PeerId, DisconnectReason> Disconnected;

        public bool IsConnected(PeerId peer) => _connected.Contains(peer);

        private bool IsPartner(PeerId peer)
        {
            if (_lobbyId == null || _joinDone != null || peer == LocalPeer) return false;
            return _owner ? _admitted.Contains(peer) : peer == _host || (Current != null && Current.Members.Contains(peer));
        }

        public bool Send(PeerId peer, ArraySegment<byte> data, Delivery delivery = Delivery.ReliableOrdered) =>
            IsPartner(peer) && data.Count <= MaxPacketSize && SendPacket(peer, data, DataChannel, delivery);

        private bool SendPacket(PeerId peer, ArraySegment<byte> data, byte channel, Delivery delivery)
        {
            var send = new SendPacketOptions
            {
                LocalUserId = _local,
                RemoteUserId = Puid(peer),
                SocketId = _socket,
                Channel = channel,
                AllowDelayedDelivery = true,
                Reliability = delivery == Delivery.ReliableOrdered ? PacketReliability.ReliableOrdered : PacketReliability.UnreliableUnordered,
                Data = data,
            };
            Result result = P2P.SendPacket(ref send);
            if (result != Result.Success) Log("send to " + peer + " failed: " + result);
            return result == Result.Success;
        }

        // Both sides accept and say hello: the connection opens now, not at the first game message
        private void OpenConnection(PeerId peer)
        {
            var accept = new AcceptConnectionOptions { LocalUserId = _local, RemoteUserId = Puid(peer), SocketId = _socket };
            P2P.AcceptConnection(ref accept);
            SendPacket(peer, new ArraySegment<byte>(new byte[] { 1 }), ControlChannel, Delivery.ReliableOrdered);
        }

        private void CloseConnection(PeerId peer)
        {
            var close = new CloseConnectionOptions { LocalUserId = _local, RemoteUserId = Puid(peer), SocketId = _socket };
            P2P.CloseConnection(ref close);
            if (_connected.Remove(peer)) Disconnected?.Invoke(peer, DisconnectReason.Closed);
        }

        private void OnConnectionRequest(ref OnIncomingConnectionRequestInfo info)
        {
            PeerId peer = Peer(info.RemoteUserId);
            if (!IsPartner(peer))
            {
                // The host's request can arrive before our lobby update says we are admitted: OpenConnection accepts later
                Log("connection request from " + peer + " not accepted yet");
                return;
            }
            var accept = new AcceptConnectionOptions { LocalUserId = _local, RemoteUserId = info.RemoteUserId, SocketId = _socket };
            P2P.AcceptConnection(ref accept);
        }

        private void OnConnectionEstablished(ref OnPeerConnectionEstablishedInfo info)
        {
            PeerId peer = Peer(info.RemoteUserId);
            Log("connected to " + peer + ": " + info.NetworkType + " (" + info.ConnectionType + ")");
            if (_connected.Add(peer)) Connected?.Invoke(peer);
        }

        private void OnConnectionClosed(ref OnRemoteConnectionClosedInfo info)
        {
            PeerId peer = Peer(info.RemoteUserId);
            Log("connection to " + peer + " closed: " + info.Reason);
            if (!_connected.Remove(peer)) return;
            DisconnectReason reason;
            switch (info.Reason)
            {
                case ConnectionClosedReason.ClosedByLocalUser:
                case ConnectionClosedReason.ClosedByPeer:
                case ConnectionClosedReason.ConnectionClosed:
                    reason = DisconnectReason.Closed;
                    break;
                case ConnectionClosedReason.TimedOut:
                    reason = DisconnectReason.TimedOut;
                    break;
                case ConnectionClosedReason.ConnectionFailed:
                case ConnectionClosedReason.NegotiationFailed:
                    reason = DisconnectReason.Failed;
                    break;
                default:
                    reason = DisconnectReason.Unknown;
                    break;
            }
            Disconnected?.Invoke(peer, reason);
        }

        private void ReceivePackets()
        {
            var size = new GetNextReceivedPacketSizeOptions { LocalUserId = _local, RequestedChannel = null };
            while (P2P.GetNextReceivedPacketSize(ref size, out uint bytes) == Result.Success)
            {
                var data = new byte[bytes];
                var receive = new ReceivePacketOptions { LocalUserId = _local, MaxDataSizeBytes = bytes, RequestedChannel = null };
                ProductUserId sender = null;
                SocketId socket = default;
                if (P2P.ReceivePacket(ref receive, ref sender, ref socket, out byte channel, new ArraySegment<byte>(data), out uint written) != Result.Success) break;
                PeerId peer = Peer(sender);
                if (channel != DataChannel || !IsPartner(peer)) continue;
                if (written != bytes) Array.Resize(ref data, (int)written);
                Received?.Invoke(peer, data);
            }
        }

        private static OnlineError Map(Result result)
        {
            switch (result)
            {
                case Result.Success: return OnlineError.None;
                case Result.NotFound: return OnlineError.NotFound;
                case Result.LobbyTooManyPlayers: return OnlineError.Full;
                case Result.LobbyNotOwner: return OnlineError.NotOwner;
                case Result.TimedOut: return OnlineError.Timeout;
                case Result.NoConnection: return OnlineError.Network;
                default: return OnlineError.Unknown;
            }
        }
    }
}
