using System;
using System.Collections.Generic;

namespace SimpleTools.Online
{
    // A player of the online service, as the backend names it (EOS: the ProductUserId string). Opaque to the game:
    // compare it, store it, send it, never parse it.
    public readonly struct PeerId : IEquatable<PeerId>
    {
        public string Value { get; }

        public PeerId(string value)
        {
            Value = value;
        }

        public bool IsValid => !string.IsNullOrEmpty(Value);

        public bool Equals(PeerId other) => string.Equals(Value, other.Value, StringComparison.Ordinal);
        public override bool Equals(object obj) => obj is PeerId other && Equals(other);
        public override int GetHashCode() => Value == null ? 0 : StringComparer.Ordinal.GetHashCode(Value);
        public override string ToString() => Value ?? "(none)";

        public static bool operator ==(PeerId a, PeerId b) => a.Equals(b);
        public static bool operator !=(PeerId a, PeerId b) => !a.Equals(b);
    }

    public enum OnlineError
    {
        None,
        NotSignedIn,
        // The lobby no longer exists, or the code matched nothing
        NotFound,
        Full,
        WrongPassword,
        // The host did not admit us in time (gone, busy, or an older version of the game)
        NotAdmitted,
        Kicked,
        // The host closed the lobby
        Closed,
        AlreadyInLobby,
        NotOwner,
        Network,
        Timeout,
        Unknown
    }

    public readonly struct OnlineResult
    {
        public OnlineError Error { get; }
        // The backend's own code or message, for the log only
        public string Detail { get; }

        public OnlineResult(OnlineError error, string detail = null)
        {
            Error = error;
            Detail = detail;
        }

        public bool Success => Error == OnlineError.None;
        public static OnlineResult Ok => new OnlineResult(OnlineError.None);
        public override string ToString() => Detail == null ? Error.ToString() : Error + " (" + Detail + ")";
    }

    public readonly struct OnlineResult<T>
    {
        public OnlineError Error { get; }
        public string Detail { get; }
        public T Value { get; }

        public OnlineResult(T value)
        {
            Error = OnlineError.None;
            Detail = null;
            Value = value;
        }

        public OnlineResult(OnlineError error, string detail = null)
        {
            Error = error;
            Detail = detail;
            Value = default;
        }

        public bool Success => Error == OnlineError.None;
        public override string ToString() => Detail == null ? Error.ToString() : Error + " (" + Detail + ")";
    }

    // How to create a lobby. Attributes are public strings, visible in searches: the game puts there what the list
    // shows (specialty, points) and what it filters on (game version). Keys are short ASCII words.
    public sealed class LobbyOptions
    {
        public string Name = "";
        public int MaxMembers = 2;
        // Empty: anyone can join. Otherwise the host checks it before admitting a member (see ILobbyService.Join).
        public string Password = "";
        // False: not in searches, only reachable with the code (a private game among friends)
        public bool Listed = true;
        public Dictionary<string, string> Attributes = new Dictionary<string, string>();
    }

    // A lobby as seen in a search or from inside. A snapshot: Current is replaced when something changes.
    public sealed class LobbyInfo
    {
        public string Id { get; }
        // Short code to type or share to join without searching (the "invite" of anonymous accounts)
        public string Code { get; }
        public string Name { get; }
        public PeerId Owner { get; }
        public IReadOnlyList<PeerId> Members { get; }
        public int MemberCount { get; }
        public int MaxMembers { get; }
        public bool HasPassword { get; }
        public bool Listed { get; }
        public IReadOnlyDictionary<string, string> Attributes { get; }

        public LobbyInfo(string id, string code, string name, PeerId owner, IReadOnlyList<PeerId> members,
            int memberCount, int maxMembers, bool hasPassword, bool listed, IReadOnlyDictionary<string, string> attributes)
        {
            Id = id;
            Code = code;
            Name = name;
            Owner = owner;
            Members = members ?? Array.Empty<PeerId>();
            MemberCount = memberCount;
            MaxMembers = maxMembers;
            HasPassword = hasPassword;
            Listed = listed;
            Attributes = attributes ?? new Dictionary<string, string>();
        }

        public bool IsFull => MemberCount >= MaxMembers;

        public string Attribute(string key) => Attributes.TryGetValue(key, out string value) ? value : null;
    }

    // What to look for. Attributes must all match exactly; a non-empty Code finds that lobby even if not listed.
    public sealed class LobbyQuery
    {
        public Dictionary<string, string> Attributes = new Dictionary<string, string>();
        public string Code = "";
        public int MaxResults = 30;
        public bool IncludeFull;
    }

    public enum Delivery
    {
        // Arrives, once, in the order sent (moves, results, chat)
        ReliableOrdered,
        // May be lost or arrive out of order, but never late because of an earlier loss (aim updates)
        Unreliable
    }

    public enum DisconnectReason
    {
        Closed,
        TimedOut,
        Failed,
        Unknown
    }
}
