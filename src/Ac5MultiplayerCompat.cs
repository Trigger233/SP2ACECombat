using System;
using System.Collections.Generic;
using Assets.Scripts.Flight;
using FishNet;
using FishNet.Broadcast;
using FishNet.Connection;
using FishNet.Serializing;
using FishNet.Transporting;
using UnityEngine;

namespace SP2AC5Tunnel
{
    // NOTE 2026-12-30: no longer attached to the arena root (see
    // Ac5TunnelMap.cs) at the user's request, so this handshake is inactive
    // and sends nothing. The code is kept for reference / possible re-enable.
    //
    // Lightweight FishNet presence handshake used for a multiplayer
    // compatibility check. Every modded client periodically broadcasts its
    // protocol/revision + player id; after an 8 s grace period the component
    // compares the replies with the human players in FlightSceneScript.AllPlayers.
    //   - no reply  -> that player almost certainly has no copy of this mod
    //   - reply with other protocol/revision -> mod version mismatch
    // The result is written to the BepInEx log; a warning is also shown in the
    // in-game log for mismatches/missing mods. Purely diagnostic, never
    // changes gameplay or damages anyone.
    public struct Ac5CompatMsg : IBroadcast
    {
        public byte Protocol;
        public byte Revision;
        public int PlayerId;
    }

    internal sealed class Ac5MultiplayerCompat : MonoBehaviour
    {
        internal const byte Protocol = 1;
    internal const byte Revision = 255;   // 0.13.107 (byte max; compat check disabled)

        private static Ac5MultiplayerCompat _instance;
        private static bool _serializersReady;

        private bool _serverHooked;
        private bool _clientHooked;
        private bool _hookWarned;
        private bool _singleLogged;
        private readonly Dictionary<int, string> _peers = new Dictionary<int, string>();
        private float _sceneStart;
        private float _nextBroadcast;
        private float _nextEvaluate;
        private int _lastSignature = -1;

        private void Awake()
        {
            _instance = this;
            _sceneStart = Time.time;
            _nextBroadcast = Time.time + 0.6f;
        }

        private void OnDestroy()
        {
            if (_instance == this)
                _instance = null;
        }

        private static string KeyString(byte protocol, byte revision)
        {
            return "proto=" + protocol + " rev=" + revision;
        }

        private static void EnsureSerializers()
        {
            if (_serializersReady)
                return;
            _serializersReady = true;
            GenericWriter<Ac5CompatMsg>.SetWrite(delegate(Writer w, Ac5CompatMsg v)
            {
                w.WriteByte(v.Protocol);
                w.WriteByte(v.Revision);
                w.WriteInt32(v.PlayerId);
            });
            GenericReader<Ac5CompatMsg>.SetRead(delegate(Reader r)
            {
                Ac5CompatMsg v = new Ac5CompatMsg();
                v.Protocol = r.ReadByte();
                v.Revision = r.ReadByte();
                v.PlayerId = r.ReadInt32();
                return v;
            });
        }

        private static void OnServerCompat(NetworkConnection conn, Ac5CompatMsg msg, Channel channel)
        {
            try
            {
                if (InstanceFinder.ServerManager != null)
                    InstanceFinder.ServerManager.Broadcast<Ac5CompatMsg>(msg, true, Channel.Reliable);
            }
            catch { }
        }

        private static void OnClientCompat(Ac5CompatMsg msg, Channel channel)
        {
            Ac5MultiplayerCompat sys = _instance;
            if (sys != null)
                sys._peers[msg.PlayerId] = KeyString(msg.Protocol, msg.Revision);
        }

        private void EnsureHooks()
        {
            try
            {
                EnsureSerializers();
                bool srv = InstanceFinder.IsServerStarted;
                if (srv && !_serverHooked)
                {
                    InstanceFinder.ServerManager.RegisterBroadcast<Ac5CompatMsg>(OnServerCompat);
                    _serverHooked = true;
                }
                else if (!srv)
                {
                    _serverHooked = false;
                }
                bool cli = InstanceFinder.ClientManager != null && InstanceFinder.ClientManager.Started;
                if (cli && !_clientHooked)
                {
                    InstanceFinder.ClientManager.RegisterBroadcast<Ac5CompatMsg>(OnClientCompat);
                    _clientHooked = true;
                }
                else if (!cli)
                {
                    _clientHooked = false;
                }
            }
            catch (Exception e)
            {
                if (!_hookWarned)
                {
                    _hookWarned = true;
                    Ac5TunnelPlugin.Log.LogWarning("[AC5Tunnel] MP compat hook failed: " + e.Message);
                }
            }
        }

        private void Update()
        {
            try
            {
                EnsureHooks();
                FlightSceneScript scene = FlightSceneScript.Instance;
                if (scene == null || scene.LocalPlayer == null || scene.LocalPlayer.NetworkPlayer == null)
                    return;
                int localId = scene.LocalPlayer.NetworkPlayer.PlayerId;
                float now = Time.time;
                if (now < _nextBroadcast)
                    return;
                _nextBroadcast = now + 2.0f;
                // Register self + broadcast our presence once every 2 s.
                _peers[localId] = KeyString(Protocol, Revision);
                Ac5CompatMsg msg = new Ac5CompatMsg();
                msg.Protocol = Protocol;
                msg.Revision = Revision;
                msg.PlayerId = localId;
                bool cli = InstanceFinder.ClientManager != null && InstanceFinder.ClientManager.Started;
                if (cli)
                    InstanceFinder.ClientManager.Broadcast<Ac5CompatMsg>(msg, Channel.Reliable);
                else if (InstanceFinder.IsServerStarted)
                    InstanceFinder.ServerManager.Broadcast<Ac5CompatMsg>(msg, true, Channel.Reliable);
                if (now - _sceneStart < 8.0f || now < _nextEvaluate)
                    return;
                _nextEvaluate = now + 2.0f;
                Evaluate(scene, localId);
            }
            catch (Exception e)
            {
                if (!_hookWarned)
                {
                    _hookWarned = true;
                    Ac5TunnelPlugin.Log.LogWarning("[AC5Tunnel] MP compat update failed: " + e.Message);
                }
            }
        }

        private void Evaluate(FlightSceneScript scene, int localId)
        {
            IReadOnlyList<FlightScenePlayer> players = scene.AllPlayers;
            int humans = 0;
            int okPeers = 0;
            List<string> missing = new List<string>();
            List<string> mismatch = new List<string>();
            int count = players != null ? players.Count : 0;
            for (int i = 0; i < count; i++)
            {
                FlightScenePlayer p = players[i];
                if (p == null || p.NetworkPlayer == null || p.NetworkPlayer.IsNPC)
                    continue;
                humans++;
                int pid = p.NetworkPlayer.PlayerId;
                if (pid == localId)
                {
                    okPeers++;
                    continue;
                }
                string key;
                string pname = "player" + pid;
                try { if (!string.IsNullOrEmpty(p.NetworkPlayer.Name)) pname = p.NetworkPlayer.Name; } catch { }
                if (_peers.TryGetValue(pid, out key))
                {
                    if (key == KeyString(Protocol, Revision))
                        okPeers++;
                    else
                        mismatch.Add(pname + "(" + key + ")");
                }
                else
                {
                    missing.Add(pname);
                }
            }
            if (humans <= 1)
            {
                if (!_singleLogged)
                {
                    _singleLogged = true;
                    Ac5TunnelPlugin.Log.LogInfo("[AC5Tunnel] MP compat: single player, check skipped (protocol=" + Protocol +
                        " rev=" + Revision + ")");
                }
                return;
            }
            bool compatible = missing.Count == 0 && mismatch.Count == 0;
            int sig = humans * 10000 + okPeers * 100 + (compatible ? 1 : 0) + missing.Count * 2 + mismatch.Count * 3;
            if (sig == _lastSignature)
                return;
            _lastSignature = sig;
            string line = "[AC5Tunnel] MP compat: humans=" + humans + " modded=" + okPeers +
                " protocol=" + Protocol + " revision=" + Revision + " status=" + (compatible ? "OK" : "INCOMPATIBLE");
            if (missing.Count > 0)
                line += " noModReply=[" + string.Join(",", missing.ToArray()) + "]";
            if (mismatch.Count > 0)
                line += " versionMismatch=[" + string.Join(",", mismatch.ToArray()) + "]";
            if (compatible)
            {
                Ac5TunnelPlugin.Log.LogInfo(line);
            }
            else
            {
                Ac5TunnelPlugin.Log.LogWarning(line);
                try
                {
                    if (scene.FlightUI != null)
                        scene.FlightUI.ShowLogMessage("AC5 tunnel: " + (missing.Count + mismatch.Count) + " player(s) missing/mismatched mod - enemies/doors will not sync");
                }
                catch { }
            }
        }
    }
}
