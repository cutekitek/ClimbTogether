using System;
using System.Collections.Generic;
using ClimbTogether.Networking.Transport;

namespace ClimbTogether.Networking.Session
{
    public sealed partial class NetSession
    {

        private void OnTransportConnected(int conn)
        {
            double now = _opt.Clock();
            var r = new Remote { Conn = conn, ConnectedAt = now, LastRecv = now };
            if (_isHost)
            {
                _remotes[conn] = r;
                CtLog.Debug($"Connection {conn} opened, waiting for Hello");
                return;
            }
            if (_state != SessionState.Connecting || _hostRemote != null) { _transport.Disconnect(conn, "unexpected connection"); return; }
            _hostRemote = r;
            _remotes[conn] = r;
            SendControl(r, new HelloMsg
            {
                Protocol = NetConst.ProtocolVersion,
                Schema = _opt.SchemaHash(),
                GameMvid = _opt.GameMvid,
                ModVersion = _opt.ModVersion,
                Name = SanitizeName(_opt.LocalName?.Invoke()),
                SteamId = _opt.LocalSteamId?.Invoke() ?? 0,
            }, Delivery.Reliable);
            FlushRemote(r);
        }

        private void OnTransportDisconnected(int conn, string reason)
        {
            if (!_remotes.TryGetValue(conn, out var r))
            {
                if (!_isHost && _state == SessionState.Connecting && _hostRemote == null) Fail($"Could not connect to {_joinAddress}: {reason}");
                return;
            }
            if (_isHost) { DropRemote(r, string.IsNullOrEmpty(reason) ? "disconnected" : reason, disconnectTransport: false); return; }

            if (_state == SessionState.Connecting) Fail($"Could not connect to {_joinAddress}: {reason}");
            else EndSession("Disconnected from host: " + reason, isError: true);
        }

        private void OnTransportData(int conn, ArraySegment<byte> data)
        {
            if (!_remotes.TryGetValue(conn, out var r)) return;
            r.LastRecv = _opt.Clock();
            Stats.PacketIn(r.Id, data.Count);
            try { ParsePacket(r, data); }
            catch (Exception e)
            {
                CtLog.Error($"Packet from connection {conn} failed", e);
                Malformed(r, "exception while parsing");
            }
        }


        private void ParsePacket(Remote r, ArraySegment<byte> data)
        {
            var cur = new PacketCursor(data);
            ushort magic = cur.ReadUShort();
            byte proto = cur.ReadByte();
            byte flags = cur.ReadByte();
            if (!cur.Ok || magic != NetConst.Magic) { Malformed(r, "bad header"); return; }
            if (proto != NetConst.ProtocolVersion)
            {
                if (_isHost && r.Info == null)
                    RejectHandshake(r, $"Protocol mismatch: host uses protocol {NetConst.ProtocolVersion}, you use {proto}. Install the same ClimbTogether version.");
                else if (!_isHost)
                    EndSession($"Protocol mismatch with host (host {proto}, you {NetConst.ProtocolVersion})", isError: true);
                return;
            }
            bool reliable = (flags & PacketFormat.FlagReliable) != 0;
            if (_isHost && !reliable && data.Count > _opt.MaxUnreliablePacketBytes) { Malformed(r, "oversized unreliable packet"); return; }
            var delivery = reliable ? Delivery.Reliable : Delivery.Unreliable;

            bool haveCtx = false;
            BlockContext ctx = default;
            while (!cur.AtEnd)
            {
                uint tag = cur.ReadVarUInt();
                if (!cur.Ok) { Malformed(r, "truncated entry"); return; }
                if (tag == 0)
                {
                    byte origin = cur.ReadByte(), kind = cur.ReadByte(), tpeer = cur.ReadByte();
                    uint timeMs = cur.ReadVarUInt();
                    if (!cur.Ok || kind > (byte)TargetKind.AllExcept) { Malformed(r, "bad context"); return; }
                    if (_isHost && origin != r.Id)
                    {
                        Stats.DroppedSpoofed++;
                        Malformed(r, $"sender spoofing (claims peer {origin}, is {r.Id})");
                        return;
                    }
                    ctx = new BlockContext(origin, (TargetKind)kind, tpeer, timeMs);
                    haveCtx = true;
                    continue;
                }
                if (!haveCtx || tag > ushort.MaxValue + 1u) { Malformed(r, "message without context / bad id"); return; }
                ushort id = (ushort)(tag - 1);
                uint len = cur.ReadVarUInt();
                if (!cur.Ok || len > cur.Remaining || len > _opt.MaxMessageBytes) { Malformed(r, $"bad length for message {id}"); return; }
                int offset = cur.Position;
                cur.Skip((int)len);

                if (_isHost) HostHandle(r, ctx, id, data.Array, offset, (int)len, delivery);
                else ClientHandle(ctx, id, data.Array, offset, (int)len, delivery);

                if (_transport == null || !_remotes.ContainsKey(r.Conn)) return;
                if (_isHost && id == CoreIds.Hello) haveCtx = false;
            }
        }

        private void HostHandle(Remote r, in BlockContext ctx, ushort id, byte[] buf, int offset, int len, Delivery delivery)
        {
            if (CoreIds.IsControl(id)) { HostControl(r, id, buf, offset, len); return; }
            if (r.Info == null) return;
            if (!MessageRegistry.TryGetAttribute(id, out var attr)) { Stats.DroppedUnknown++; return; }
            if (attr.HostOnly) { Stats.DroppedHostOnly++; return; }
            if (attr.RateLimit > 0 && !r.Rate.Allow(id, attr.RateLimit, _opt.Clock())) { Stats.DroppedRateLimited++; return; }
            Stats.MessageIn(id, len);

            _reader.SetBuffer(buf, offset, len);
            if (!MessageRegistry.Decode(id, _reader)) { Malformed(r, "payload of " + MessageRegistry.NameOf(id) + " is malformed"); return; }

            foreach (var other in _remotes.Values)
            {
                if (other == r || other.Info == null) continue;
                if (!PacketFormat.InTarget(ctx.Kind, ctx.TargetPeer, ctx.Origin, other.Info.Id)) continue;
                other.Stream(delivery).Append(ctx, id, buf, offset, len);
                Stats.MessageOut(id, len);
            }

            if (PacketFormat.InTarget(ctx.Kind, ctx.TargetPeer, ctx.Origin, NetConst.HostPeer))
                MessageRegistry.DispatchDecoded(id, new MessageContext(ctx.Origin, ctx.SentTime, delivery));
            else
                MessageRegistry.DiscardDecoded(id);
        }

        private void ClientHandle(in BlockContext ctx, ushort id, byte[] buf, int offset, int len, Delivery delivery)
        {
            if (CoreIds.IsControl(id))
            {
                if (ctx.Origin == NetConst.HostPeer) ClientControl(id, buf, offset, len);
                return;
            }
            if (_state != SessionState.Connected) return;
            if (!MessageRegistry.TryGetAttribute(id, out var attr)) { Stats.DroppedUnknown++; return; }
            if (attr.HostOnly && ctx.Origin != NetConst.HostPeer) { Stats.DroppedHostOnly++; return; }
            if (!PacketFormat.InTarget(ctx.Kind, ctx.TargetPeer, ctx.Origin, _localPeer)) { Stats.DroppedNotInTarget++; return; }
            Stats.MessageIn(id, len);
            if (!Dispatch(id, buf, offset, len, ctx, delivery)) Stats.Malformed++;
        }

        private bool Dispatch(ushort id, byte[] buf, int offset, int len, in BlockContext ctx, Delivery delivery)
        {
            _reader.SetBuffer(buf, offset, len);
            var mctx = new MessageContext(ctx.Origin, ctx.SentTime, delivery);
            return MessageRegistry.DecodeAndDispatch(id, _reader, mctx);
        }

        private void Malformed(Remote r, string what)
        {
            Stats.Malformed++;
            if (!_isHost)
            {
                CtLog.Warn("Malformed data from host: " + what);
                return;
            }
            double now = _opt.Clock();
            if (now - r.MalformedSince > _opt.MalformedWindow) { r.MalformedSince = now; r.Malformed = 0; }
            r.Malformed++;
            CtLog.Warn($"Malformed data from {(r.Info != null ? r.Info.ToString() : "connection " + r.Conn)}: {what} ({r.Malformed}/{_opt.MalformedKickThreshold})");
            if (r.Malformed >= _opt.MalformedKickThreshold && _remotes.ContainsKey(r.Conn))
            {
                Stats.Kicks++;
                if (r.Info == null) DropRemote(r, "malformed handshake", disconnectTransport: true);
                else KickRemote(r, "Kicked: malformed network traffic");
            }
        }


        private void HostControl(Remote r, ushort id, byte[] buf, int offset, int len)
        {
            _reader.SetBuffer(buf, offset, len);
            switch (id)
            {
                case CoreIds.Hello:
                {
                    if (r.Info != null) return;
                    var m = default(HelloMsg); m.Read(_reader);
                    if (_reader.Overflow) { Malformed(r, "bad Hello"); return; }
                    AcceptOrReject(r, m);
                    return;
                }
                case CoreIds.Ping:
                {
                    if (r.Info == null) return;
                    var m = default(PingMsg); m.Read(_reader);
                    if (_reader.Overflow) { Malformed(r, "bad Ping"); return; }
                    r.Info.RttMs = m.RttMs;
                    r.Info.Loss = Math.Min(100, (int)m.LossPct) / 100f;
                    var pt = Stats.Peer(r.Info.Id); pt.RttMs = r.Info.RttMs; pt.Loss = r.Info.Loss; pt.Name = r.Info.Name;
                    SendControl(r, new PongMsg { Seq = m.Seq, ClientTime = m.ClientTime, HostTime = Time }, Delivery.Unreliable);
                    return;
                }
                case CoreIds.Goodbye:
                {
                    var m = default(GoodbyeMsg); m.Read(_reader);
                    DropRemote(r, "left", disconnectTransport: true);
                    return;
                }
                default:
                    return;
            }
        }

        private void AcceptOrReject(Remote r, HelloMsg m)
        {
            ulong verified = (_transport as ITransportPeers)?.AuthenticatedSteamId(r.Conn) ?? 0UL;
            if (verified != 0 && m.SteamId != verified)
            {
                if (m.SteamId != 0) CtLog.Warn($"Connection {r.Conn} claims SteamID {m.SteamId} but is authenticated as {verified}");
                m.SteamId = verified;
            }
            if (m.Protocol != NetConst.ProtocolVersion) { RejectHandshake(r, $"Protocol mismatch: host {NetConst.ProtocolVersion}, you {m.Protocol}. Install the same ClimbTogether version."); return; }
            if (m.ModVersion != _opt.ModVersion) { RejectHandshake(r, $"ClimbTogether version mismatch: host has {_opt.ModVersion}, you have {m.ModVersion}."); return; }
            if (m.GameMvid != _opt.GameMvid) { RejectHandshake(r, "White Knuckle version mismatch: host and client run different game builds. Update the game on both machines."); return; }
            uint schema = _opt.SchemaHash();
            if (m.Schema != schema) { RejectHandshake(r, $"Mod build mismatch (message schema {m.Schema:X8} vs host {schema:X8}). Use the exact same ClimbTogether build."); return; }
            if (_state != SessionState.Hosting) { RejectHandshake(r, "The host is not accepting players right now."); return; }

            string wanted = SanitizeName(m.Name);
            foreach (var other in new List<Remote>(_remotes.Values))
            {
                if (other == r || other.Info == null) continue;
                bool same = m.SteamId != 0
                    ? other.Info.SteamId == m.SteamId
                    : other.Info.SteamId == 0 && other.Info.Name == wanted && _opt.Clock() - other.LastRecv > 2.0;
                if (same) DropRemote(other, "reconnected", disconnectTransport: true);
            }

            byte id = NetConst.InvalidPeer;
            for (byte candidate = 1; candidate < _opt.MaxPlayers; candidate++)
                if (FindRemote(candidate) == null) { id = candidate; break; }
            if (id == NetConst.InvalidPeer) { RejectHandshake(r, $"Session is full ({_opt.MaxPlayers}/{_opt.MaxPlayers} players)."); return; }

            var info = new NetPeerInfo { Id = id, Name = UniqueName(SanitizeName(m.Name)), SteamId = m.SteamId };
            r.Info = info;
            (_transport as ITransportPeers)?.Admit(r.Conn);
            r.LastRecv = _opt.Clock();
            _peers.Add(info);
            _peers.Sort((a, b) => a.Id.CompareTo(b.Id));
            Stats.RemovePeer(NetConst.InvalidPeer);
            Stats.Peer(id).Name = info.Name;

            var list = new List<PeerEntry>(_peers.Count);
            foreach (var p in _peers) list.Add(new PeerEntry { Id = p.Id, Name = p.Name, SteamId = p.SteamId });
            SendControl(r, new WelcomeMsg { YourId = id, HostTime = Time, Peers = list }, Delivery.Reliable);
            var joined = new PeerJoinedMsg { Peer = new PeerEntry { Id = id, Name = info.Name, SteamId = info.SteamId } };
            foreach (var other in _remotes.Values)
                if (other != r && other.Info != null) SendControl(other, joined, Delivery.Reliable);

            CtLog.Info($"Player joined: {info} (steam {info.SteamId})");
            Net.RaisePeerJoined(info);
        }

        private string UniqueName(string name)
        {
            string n = name;
            for (int k = 2; _peers.Exists(p => p.Name == n); k++) n = name + " (" + k + ")";
            return n;
        }

        private void RejectHandshake(Remote r, string reason)
        {
            CtLog.Info($"Rejecting connection {r.Conn}: {reason}");
            SendControl(r, new RejectMsg { Reason = reason }, Delivery.Reliable);
            FlushRemote(r);
            DropRemote(r, "rejected", disconnectTransport: true);
        }

        private void DropRemote(Remote r, string reason, bool disconnectTransport)
        {
            if (!_remotes.Remove(r.Conn)) return;
            if (disconnectTransport && _transport != null)
            {
                try { _transport.Disconnect(r.Conn, reason); } catch (Exception e) { CtLog.Warn("Disconnect: " + e.Message); }
            }
            var info = r.Info;
            if (info == null || !_isHost) return;
            _peers.Remove(info);
            Stats.RemovePeer(info.Id);
            var left = new PeerLeftMsg { Id = info.Id, Reason = reason };
            foreach (var other in _remotes.Values)
                if (other.Info != null) SendControl(other, left, Delivery.Reliable);
            CtLog.Info($"Player left: {info} ({reason})");
            Net.RaisePeerLeft(info);
        }

        private void BroadcastPeerStats()
        {
            int n = Math.Min(_peers.Count, NetConst.MaxPlayers);
            if (n == 0 || _remotes.Count == 0) return;
            var m = new PeerStatsMsg { Count = (byte)n, Ids = new byte[n], Rtt = new ushort[n], Loss = new byte[n] };
            for (int i = 0; i < n; i++)
            {
                m.Ids[i] = _peers[i].Id;
                m.Rtt[i] = (ushort)Math.Min(ushort.MaxValue, _peers[i].RttMs);
                m.Loss[i] = (byte)Math.Min(100, _peers[i].Loss * 100f);
            }
            foreach (var r in _remotes.Values) if (r.Info != null) SendControl(r, m, Delivery.Unreliable);
        }


        private void ClientControl(ushort id, byte[] buf, int offset, int len)
        {
            _reader.SetBuffer(buf, offset, len);
            double now = _opt.Clock();
            switch (id)
            {
                case CoreIds.Welcome:
                {
                    if (_state != SessionState.Connecting) return;
                    var m = default(WelcomeMsg); m.Read(_reader);
                    if (_reader.Overflow || m.YourId == NetConst.HostPeer || m.YourId >= NetConst.MaxPlayers) { Fail("Invalid welcome from host"); return; }
                    _localPeer = m.YourId;
                    _clock.Init(m.HostTime, now);
                    _peers.Clear();
                    foreach (var e in m.Peers)
                        _peers.Add(new NetPeerInfo { Id = e.Id, Name = e.Name, SteamId = e.SteamId, IsLocal = e.Id == _localPeer });
                    if (!_peers.Exists(p => p.Id == _localPeer))
                        _peers.Add(new NetPeerInfo { Id = _localPeer, Name = SanitizeName(_opt.LocalName?.Invoke()), IsLocal = true });
                    _peers.Sort((a, b) => a.Id.CompareTo(b.Id));
                    _hostRemote.Info = _peers.Find(p => p.Id == NetConst.HostPeer);
                    Stats.RemovePeer(NetConst.InvalidPeer);
                    foreach (var p in _peers) if (!p.IsLocal) Stats.Peer(p.Id).Name = p.Name;
                    _nextPing = now; _pingsSent = 0;
                    CtLog.Info($"Joined session as peer {_localPeer} ({_peers.Count} players)");
                    SetState(SessionState.Connected);
                    StartSession();
                    foreach (var p in _peers.ToArray())
                    {
                        if (p.IsLocal || _state != SessionState.Connected) continue;
                        Net.RaisePeerJoined(p);
                    }
                    return;
                }
                case CoreIds.Reject:
                {
                    var m = default(RejectMsg); m.Read(_reader);
                    string reason = string.IsNullOrEmpty(m.Reason) ? "Rejected by host" : m.Reason;
                    if (_state == SessionState.Connecting) Fail(reason);
                    else EndSession(reason, isError: true);
                    return;
                }
                case CoreIds.Goodbye:
                {
                    var m = default(GoodbyeMsg); m.Read(_reader);
                    EndSession(string.IsNullOrEmpty(m.Reason) ? "The host closed the session" : m.Reason, isError: true);
                    return;
                }
                case CoreIds.PeerJoined:
                {
                    if (_state != SessionState.Connected) return;
                    var m = default(PeerJoinedMsg); m.Read(_reader);
                    if (_reader.Overflow || m.Peer.Id == _localPeer || m.Peer.Id >= NetConst.MaxPlayers || _peers.Exists(p => p.Id == m.Peer.Id)) return;
                    var info = new NetPeerInfo { Id = m.Peer.Id, Name = m.Peer.Name, SteamId = m.Peer.SteamId };
                    _peers.Add(info);
                    _peers.Sort((a, b) => a.Id.CompareTo(b.Id));
                    Stats.Peer(info.Id).Name = info.Name;
                    CtLog.Info($"Player joined: {info}");
                    Net.RaisePeerJoined(info);
                    return;
                }
                case CoreIds.PeerLeft:
                {
                    if (_state != SessionState.Connected) return;
                    var m = default(PeerLeftMsg); m.Read(_reader);
                    var info = _peers.Find(p => p.Id == m.Id);
                    if (info == null || info.IsLocal) return;
                    _peers.Remove(info);
                    Stats.RemovePeer(info.Id);
                    CtLog.Info($"Player left: {info} ({m.Reason})");
                    Net.RaisePeerLeft(info);
                    return;
                }
                case CoreIds.Pong:
                {
                    var m = default(PongMsg); m.Read(_reader);
                    if (_reader.Overflow) return;
                    int slot = m.Seq % _pingSentAt.Length;
                    if (_pingSeqs[slot] != m.Seq || _pingAnswered[slot]) return;
                    _pingAnswered[slot] = true;
                    _clock.AddSample(m.ClientTime, m.HostTime, now);
                    var host = _peers.Find(p => p.Id == NetConst.HostPeer);
                    if (host != null) host.RttMs = (float)(_clock.SmoothedRtt * 1000.0);
                    Stats.Peer(NetConst.HostPeer).RttMs = (float)(_clock.SmoothedRtt * 1000.0);
                    return;
                }
                case CoreIds.PeerStats:
                {
                    var m = default(PeerStatsMsg); m.Read(_reader);
                    if (_reader.Overflow) return;
                    for (int i = 0; i < m.Count; i++)
                    {
                        if (m.Ids[i] == NetConst.HostPeer || m.Ids[i] == _localPeer) continue;
                        var p = _peers.Find(x => x.Id == m.Ids[i]);
                        if (p == null) continue;
                        p.RttMs = m.Rtt[i]; p.Loss = m.Loss[i] / 100f;
                        var pt = Stats.Peer(p.Id); pt.RttMs = p.RttMs; pt.Loss = p.Loss;
                    }
                    return;
                }
            }
        }

        private void SendPing(double now)
        {
            _nextPing = now + (_pingsSent < 5 ? 0.2 : _opt.PingInterval);
            ushort seq = ++_pingSeq;
            int slot = seq % _pingSentAt.Length;
            _pingSeqs[slot] = seq; _pingSentAt[slot] = now; _pingAnswered[slot] = false;
            _pingsSent++;
            var host = _peers.Find(p => p.Id == NetConst.HostPeer);
            SendControl(_hostRemote, new PingMsg
            {
                Seq = seq,
                ClientTime = now,
                RttMs = (ushort)Math.Min(ushort.MaxValue, _clock.SmoothedRtt * 1000.0),
                LossPct = (byte)Math.Min(100, (host?.Loss ?? 0) * 100f),
            }, Delivery.Unreliable);
        }

        private void UpdateLoss(double now)
        {
            int sent = 0, lost = 0;
            for (int i = 0; i < _pingSentAt.Length; i++)
            {
                if (_pingSeqs[i] == 0) continue;
                double age = now - _pingSentAt[i];
                if (age < 2.0 || age > 22.0) continue;
                sent++;
                if (!_pingAnswered[i]) lost++;
            }
            float loss = sent == 0 ? 0f : lost / (float)sent;
            var host = _peers.Find(p => p.Id == NetConst.HostPeer);
            if (host != null) host.Loss = loss;
            Stats.Peer(NetConst.HostPeer).Loss = loss;
        }
    }
}
