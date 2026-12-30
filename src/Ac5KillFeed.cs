using System;
using System.Reflection;
using Assets.Scripts.Flight;
using Assets.Scripts.Flight.Events;
using Assets.Scripts.Multiplayer;
using FishNet;
using FishNet.Broadcast;
using FishNet.Connection;
using FishNet.Serializing;
using FishNet.Transporting;
using HarmonyLib;
using UnityEngine;

namespace SP2AC5Tunnel
{
    // Custom kill notice for a PLAYER killed by a tunnel unit (AA gun / SU-47
    // bullets, missiles or a crashing SU-47). The game's own NetworkAircraftScript
    // builds "... was <verb> by <killer>" only when KillerId resolves to a real
    // FlightScenePlayer; our units are not players, so this damage carries no
    // attacker id and the stock notice falls back to "victim had a bad landing".
    //
    // Flow:
    //  - Ac5AAGunSystem records "recently fired at / blew up on the local aircraft
    //    by unit <name>" (3 s window).
    //  - Harmony prefix on NetworkAircraftScript.OnAircraftKilled: when the local
    //    player's aircraft dies with no human killer and our credit is fresh, skip
    //    the stock null-killer ServerRpc and send Ac5UnitKillMsg to the server.
    //  - Server relays the message, marks the victim aircraft critically damaged
    //    on its side and broadcasts the original-style text:
    //      "Victim was <original verb> by <unit name>"
    //  - Clients receiving Ac5UnitKillMsg mark the victim aircraft critically
    //    damaged locally (equivalent to OnAircraftKilledClient).
    public struct Ac5UnitKillMsg : IBroadcast
    {
        public int VictimPlayerId;
        public string KillerName;
    }

    internal static class Ac5KillFeed
    {
        private static float CreditSeconds { get { return Ac5Params.F("KillFeed", "CreditSeconds", 3.0f); } }
        private static float _creditTime = -999f;
        private static string _creditKiller;
        private static bool _serializersReady;
        private static bool _patched;

        internal static void Record(string unitName)
        {
            if (string.IsNullOrEmpty(unitName))
                return;
            _creditTime = Time.time;
            _creditKiller = unitName;
        }

        private static bool TryGetCredit(out string killer)
        {
            killer = null;
            if (_creditKiller == null || Time.time - _creditTime > CreditSeconds)
                return false;
            killer = _creditKiller;
            return true;
        }

        internal static void EnsureSerializers()
        {
            if (_serializersReady)
                return;
            _serializersReady = true;
            GenericWriter<Ac5UnitKillMsg>.SetWrite(delegate(Writer w, Ac5UnitKillMsg v)
            {
                w.WriteInt32(v.VictimPlayerId);
                w.WriteString(v.KillerName);
            });
            GenericReader<Ac5UnitKillMsg>.SetRead(delegate(Reader r)
            {
                Ac5UnitKillMsg v = new Ac5UnitKillMsg();
                v.VictimPlayerId = r.ReadInt32();
                v.KillerName = r.ReadStringAllocated();
                return v;
            });
        }

        internal static void OnServerUnitKill(NetworkConnection conn, Ac5UnitKillMsg msg, Channel channel)
        {
            try
            {
                if (InstanceFinder.ServerManager != null)
                    InstanceFinder.ServerManager.Broadcast<Ac5UnitKillMsg>(msg, true, Channel.Reliable);
                ApplyOnServer(msg);
            }
            catch { }
        }

        internal static void OnClientUnitKill(Ac5UnitKillMsg msg, Channel channel)
        {
            try
            {
                FlightSceneScript scene = FlightSceneScript.Instance;
                if (scene == null)
                    return;
                FlightScenePlayer victim = scene.GetPlayer(msg.VictimPlayerId);
                if (victim != null && victim.Aircraft != null)
                    victim.Aircraft.MarkAsCriticallyDamaged();
            }
            catch { }
        }

        private static void ApplyOnServer(Ac5UnitKillMsg msg)
        {
            try
            {
                FlightSceneScript scene = FlightSceneScript.Instance;
                if (scene == null)
                    return;
                FlightScenePlayer victim = scene.GetPlayer(msg.VictimPlayerId);
                if (victim != null && victim.Aircraft != null)
                    victim.Aircraft.MarkAsCriticallyDamaged();
                string victimName = "Player" + msg.VictimPlayerId;
                if (victim != null && victim.NetworkPlayer != null && !string.IsNullOrEmpty(victim.NetworkPlayer.Name))
                    victimName = victim.NetworkPlayer.Name;
                string message = victimName + " was " + Ac5AAGunSystem.PickKillVerb() + " by " + msg.KillerName;
                if (scene.FlightSceneNetwork != null)
                    scene.FlightSceneNetwork.BroadcastMessageToAllClients(message);
            }
            catch { }
        }

        internal static void InstallHarmony()
        {
            if (_patched)
                return;
            _patched = true;
            try
            {
                MethodInfo target = AccessTools.Method(typeof(NetworkAircraftScript), "OnAircraftKilled",
                    new Type[] { typeof(object), typeof(AircraftKilledEventArgs) });
                if (target == null)
                {
                    Ac5TunnelPlugin.Log.LogWarning("[AC5Tunnel] kill-credit patch target not found");
                    return;
                }
                MethodInfo prefix = typeof(Ac5KillFeed).GetMethod("OnAircraftKilledPrefix",
                    BindingFlags.Static | BindingFlags.NonPublic);
                Harmony harmony = new Harmony("local.sp2.ac5tunnel.killfeed");
                harmony.Patch(target, prefix: new HarmonyMethod(prefix));
                Ac5TunnelPlugin.Log.LogInfo("[AC5Tunnel] patched NetworkAircraftScript.OnAircraftKilled for unit kill credit");
            }
            catch (Exception e)
            {
                Ac5TunnelPlugin.Log.LogWarning("[AC5Tunnel] kill-credit patch failed: " + e.Message);
            }
        }

        private static bool OnAircraftKilledPrefix(NetworkAircraftScript __instance, object sender, AircraftKilledEventArgs e)
        {
            try
            {
                if (e == null || e.KillerId.HasValue)
                    return true;
                FlightSceneScript scene = FlightSceneScript.Instance;
                if (scene == null || scene.LocalPlayer == null)
                    return true;
                if (!ReferenceEquals(e.Aircraft, scene.LocalPlayer.Aircraft))
                    return true;
                string killer;
                if (!TryGetCredit(out killer))
                    return true;
                bool cli = InstanceFinder.ClientManager != null && InstanceFinder.ClientManager.Started;
                bool srv = InstanceFinder.IsServerStarted;
                if (!cli && !srv)
                    return true;
                if (scene.LocalPlayer.NetworkPlayer == null)
                    return true;
                int victimId = scene.LocalPlayer.NetworkPlayer.PlayerId;
                Ac5UnitKillMsg msg = new Ac5UnitKillMsg();
                msg.VictimPlayerId = victimId;
                msg.KillerName = killer;
                if (cli)
                    InstanceFinder.ClientManager.Broadcast<Ac5UnitKillMsg>(msg, Channel.Reliable);
                else
                    OnServerUnitKill(null, msg, Channel.Reliable);
                return false;   // suppress the stock null-killer ServerRpc + message
            }
            catch (Exception ex)
            {
                Ac5TunnelPlugin.Log.LogWarning("[AC5Tunnel] kill-credit prefix failed: " + ex.Message);
                return true;
            }
        }
    }
}
