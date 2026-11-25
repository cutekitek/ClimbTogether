using System;

namespace ClimbTogether.Networking
{
    public enum SessionState { Offline, Starting, Hosting, Connecting, Connected, Disconnecting }

    /// <summary>Session control surface used by the UI. Implemented by the session layer (Net/Session).</summary>
    public interface ISessionControl
    {
        SessionState State { get; }
        /// <summary>Human-readable reason for the last failure/disconnect (null if none).</summary>
        string LastError { get; }
        /// <summary>What another player needs to join: Steam lobby id / "ip:port".</summary>
        string JoinCode { get; }
        string TransportName { get; }
        void Host();
        /// <summary>Join by address (Local: "ip:port"; Steam: lobby id or SteamID64). Null/empty = default from config.</summary>
        void Join(string address);
        void Leave();
        /// <summary>Steam: open the friends invite overlay. Local: no-op.</summary>
        void InviteFriends();
    }

    /// <summary>Static facade so the UI compiles without the session implementation.</summary>
    public static class SessionControl
    {
        public static ISessionControl Impl;
        public static SessionState State => Impl?.State ?? SessionState.Offline;
        public static string LastError => Impl?.LastError;
        public static string JoinCode => Impl?.JoinCode;
        public static string TransportName => Impl?.TransportName ?? "none";
        public static void Host() { if (Impl == null) CtLog.Error("No session implementation"); else Impl.Host(); }
        public static void Join(string address) { if (Impl == null) CtLog.Error("No session implementation"); else Impl.Join(address); }
        public static void Leave() => Impl?.Leave();
        public static void InviteFriends() => Impl?.InviteFriends();
        public static event Action<SessionState> StateChanged;
        public static void RaiseStateChanged(SessionState s) { try { StateChanged?.Invoke(s); } catch (Exception e) { CtLog.Error("StateChanged", e); } }
    }
}
