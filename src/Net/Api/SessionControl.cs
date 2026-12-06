using System;

namespace ClimbTogether.Networking
{
    public enum SessionState { Offline, Starting, Hosting, Connecting, Connected, Disconnecting }

    public interface ISessionControl
    {
        SessionState State { get; }
        string LastError { get; }
        string JoinCode { get; }
        string TransportName { get; }
        void Host();
        void Join(string address);
        void Leave();
        void InviteFriends();
    }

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
