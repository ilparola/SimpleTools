using System;
using System.Security.Cryptography;
using System.Text;
using UnityEngine;

namespace SimpleTools.Online
{
    // Holds the online service the game uses and ticks it every frame from a hidden object that survives scene loads.
    public static class OnlineManager
    {
        public static IOnlineService Service { get; private set; }

        public static void Use(IOnlineService service)
        {
            if (ReferenceEquals(Service, service)) return;
            Service?.Dispose();
            Service = service;
            if (service != null) OnlineRunner.Ensure();
        }

        public static void Shutdown()
        {
            Service?.Dispose();
            Service = null;
        }

#if UNITY_EDITOR
        // With domain reload disabled, statics survive Play mode
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics() => Service = null;
#endif
    }

    internal sealed class OnlineRunner : MonoBehaviour
    {
        private static OnlineRunner _instance;

        public static void Ensure()
        {
            if (_instance != null) return;
            var go = new GameObject("SimpleTools.Online") { hideFlags = HideFlags.HideInHierarchy };
            DontDestroyOnLoad(go);
            _instance = go.AddComponent<OnlineRunner>();
        }

        private void Update()
        {
            OnlineManager.Service?.Tick();
        }

        private void OnApplicationQuit()
        {
            OnlineManager.Shutdown();
        }
    }

    // Helpers the backends share
    public static class LobbySecrets
    {
        // No 0/O, 1/I/L: codes are read aloud and typed on phones
        private const string CodeAlphabet = "ABCDEFGHJKMNPQRSTUVWXYZ23456789";

        public static string NewCode(int length = 6)
        {
            var bytes = new byte[length];
            using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(bytes);
            var chars = new char[length];
            for (int i = 0; i < length; i++) chars[i] = CodeAlphabet[bytes[i] % CodeAlphabet.Length];
            return new string(chars);
        }

        public static string NormalizeCode(string code)
        {
            if (string.IsNullOrEmpty(code)) return "";
            var sb = new StringBuilder(code.Length);
            foreach (char c in code.ToUpperInvariant())
            {
                if (char.IsLetterOrDigit(c)) sb.Append(c);
            }
            return sb.ToString();
        }

        // What a member proves to the host: bound to the lobby and to the member, so it cannot be replayed elsewhere
        public static string PasswordProof(string password, string lobbyId, PeerId member)
        {
            using (var sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(lobbyId + "\n" + member.Value + "\n" + (password ?? "")));
                return Convert.ToBase64String(hash);
            }
        }
    }
}
