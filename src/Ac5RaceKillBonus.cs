using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using Assets.Scripts.Flight;
using Assets.Scripts.Multiplayer;
using Assets.Scripts.Multiplayer.ActivityFramework;
using Assets.Scripts.Multiplayer.ActivityFramework.Activities.Races;
using UnityEngine;

namespace SP2AC5Tunnel
{
    // 2026-12-30: "击杀减时间" for the AC5 tunnel race. When a human racer
    // kills another human racer during the race, the killer's final race time
    // is reduced. The reduction grows with the time the race has been running
    // at the kill:
    //   bonus = elapsedMinutes * KillTimeBonusSecondsPerMinute   (default 5 s)
    // e.g. a kill at 2:00 gives -10 s, at 4:00 gives -20 s. The per-race total
    // is capped (default 60 s). The bonus is accumulated on the server in the
    // stock kill ServerRpc prefix and applied to the killer's Final time /
    // "Final" score when that player finishes (postfix of the stock checkpoint
    // ServerRpc logic). Only human-vs-human kills of active racers count;
    // AI/unit kills and crashes without a player killer give no bonus.
    internal static class Ac5RaceKillBonus
    {
        private static readonly Dictionary<int, float> Bonus = new Dictionary<int, float>();
        private static int _raceId;
        private static float _nextWarnAt;

        private static readonly FieldInfo TimerField =
            typeof(NetworkedActivityScript).GetField("_timerValueServer",
                BindingFlags.Instance | BindingFlags.NonPublic);

        // Called every ~0.15 s from Ac5RaceTeams: drop the table when the
        // tunnel race is no longer running (a new race starts empty).
        internal static void Tick(NetworkedActivityScript race)
        {
            bool active = race != null && race.State == NetworkedActivityState.Started;
            int id = active ? race.GetInstanceID() : 0;
            if (!active || id != _raceId)
            {
                if (Bonus.Count > 0)
                    Bonus.Clear();
                _raceId = active ? id : 0;
            }
        }

        private static float ElapsedSeconds(NetworkedActivityScript race)
        {
            try
            {
                if (TimerField != null)
                {
                    object v = TimerField.GetValue(race);
                    if (v is float)
                    {
                        float t = (float)v;
                        return t < 0f ? 0f : t;
                    }
                }
            }
            catch { }
            return 0f;
        }

        private static bool IsPlayingRacer(NetworkedActivityScript race, FlightScenePlayer player)
        {
            if (race == null || player == null || player.NetworkPlayer == null)
                return false;
            IReadOnlyList<NetworkedActivityPlayer> players = race.Players;
            if (players == null)
                return false;
            int id = player.NetworkPlayer.PlayerId;
            for (int i = 0; i < players.Count; i++)
            {
                NetworkedActivityPlayer p = players[i];
                if (p == null || p.PlayerId != id)
                    continue;
                return p.State == NetworkedActivityPlayerState.Playing;
            }
            return false;
        }

        private static NetworkedActivityScript FindRace()
        {
            try
            {
                Assets.Scripts.Game game = Assets.Scripts.Game.Instance;
                if (game == null || game.NetworkedActivityManager == null)
                    return null;
                IReadOnlyList<NetworkedActivityScript> activities = game.NetworkedActivityManager.Activities;
                if (activities == null)
                    return null;
                for (int i = 0; i < activities.Count; i++)
                {
                    NetworkedActivityScript a = activities[i];
                    if (a == null || a.Data == null)
                        continue;
                    if (a.Data.Id == Ac5TunnelRaceActivity.ActivityId)
                        return a;
                }
            }
            catch { }
            return null;
        }

        // Prefix of the stock NetworkAircraftScript RpcLogic for
        // OnAircraftKilledServer (runs on the server for the victim's craft).
        private static void OnAircraftKilledServerPrefix(NetworkAircraftScript __instance, int? __0)
        {
            try
            {
                if (__instance == null || !__0.HasValue)
                    return;
                if (Ac5TunnelPlugin.KillTimeBonusEnabled == null || !Ac5TunnelPlugin.KillTimeBonusEnabled.Value)
                    return;
                float perMinute = Ac5TunnelPlugin.KillTimeBonusSecondsPerMinute != null
                    ? Mathf.Max(0f, Ac5TunnelPlugin.KillTimeBonusSecondsPerMinute.Value) : 0f;
                if (perMinute <= 0f)
                    return;
                FlightSceneScript scene = FlightSceneScript.Instance;
                if (scene == null)
                    return;
                FlightScenePlayer victim = __instance.Player;
                if (victim == null || victim.NetworkPlayer == null || victim.NetworkPlayer.IsNPC)
                    return;
                FlightScenePlayer killer = scene.GetPlayer(__0.Value);
                if (killer == null || ReferenceEquals(killer, victim) || killer.NetworkPlayer == null || killer.NetworkPlayer.IsNPC)
                    return;
                NetworkedActivityScript race = FindRace();
                if (race == null || race.State != NetworkedActivityState.Started)
                    return;
                if (!IsPlayingRacer(race, killer) || !IsPlayingRacer(race, victim))
                    return;
                float elapsed = ElapsedSeconds(race);
                float bonus = elapsed / 60f * perMinute;
                if (bonus <= 0f)
                    return;
                float maxTotal = Ac5TunnelPlugin.KillTimeBonusMaxPerRaceSeconds != null
                    ? Mathf.Max(0f, Ac5TunnelPlugin.KillTimeBonusMaxPerRaceSeconds.Value) : 0f;
                int raceId = race.GetInstanceID();
                if (raceId != _raceId)
                {
                    Bonus.Clear();
                    _raceId = raceId;
                }
                int killerId = killer.NetworkPlayer.PlayerId;
                float total;
                Bonus.TryGetValue(killerId, out total);
                total = Mathf.Min(maxTotal, total + bonus);
                Bonus[killerId] = total;
                Ac5TunnelPlugin.Log.LogInfo("[AC5Tunnel] kill time bonus: killer=" +
                    (killer.NetworkPlayer.Name ?? "?") + " (" + killerId + ") victim=" +
                    (victim.NetworkPlayer.Name ?? "?") + " elapsed=" + elapsed.ToString("F1") +
                    "s bonus=" + bonus.ToString("F1") + "s total=" + total.ToString("F1") + "s");
            }
            catch (Exception e)
            {
                if (Time.unscaledTime >= _nextWarnAt)
                {
                    _nextWarnAt = Time.unscaledTime + 2f;
                    Ac5TunnelPlugin.Log.LogWarning("[AC5Tunnel] kill bonus record failed: " + e.Message);
                }
            }
        }

        // Postfix of the stock RaceActivityScript RpcLogic for
        // PlayerPassedCheckpointServer (runs on the server after a checkpoint
        // pass). When the pass was the finish, subtract the accumulated bonus
        // from the player's Final time and update the "Final" score.
        private static void PassedCheckpointPostfix(RaceActivityScript __instance, int __0, int __1)
        {
            try
            {
                if (__instance == null || __instance.Data == null || __instance.Data.Id != Ac5TunnelRaceActivity.ActivityId)
                    return;
                int playerId = __0;
                float total;
                if (!Bonus.TryGetValue(playerId, out total) || total <= 0f)
                    return;
                FieldInfo statusesField = typeof(RaceActivityScript).GetField("_playerStatuses",
                    BindingFlags.Instance | BindingFlags.NonPublic);
                if (statusesField == null)
                    return;
                IDictionary statuses = statusesField.GetValue(__instance) as IDictionary;
                if (statuses == null || !statuses.Contains(playerId))
                    return;
                object status = statuses[playerId];
                if (status == null)
                    return;
                PropertyInfo finalProp = status.GetType().GetProperty("FinalTime");
                if (finalProp == null)
                    return;
                float finalTime = (float)finalProp.GetValue(status, null);
                if (finalTime <= 0f)
                    return; // not a finishing pass
                float newFinal = Mathf.Max(1f, finalTime - total);
                finalProp.SetValue(status, newFinal, null);
                __instance.UpdatePlayerScore(playerId, "Final", newFinal, NetworkedActivityScript.UpdateScoreType.Set);
                Bonus.Remove(playerId);
                Ac5TunnelPlugin.Log.LogInfo("[AC5Tunnel] kill time bonus applied: playerId=" + playerId +
                    " final=" + finalTime.ToString("F2") + " -> " + newFinal.ToString("F2") +
                    " (bonus " + total.ToString("F2") + "s)");
            }
            catch (Exception e)
            {
                if (Time.unscaledTime >= _nextWarnAt)
                {
                    _nextWarnAt = Time.unscaledTime + 2f;
                    Ac5TunnelPlugin.Log.LogWarning("[AC5Tunnel] kill bonus apply failed: " + e.Message);
                }
            }
        }
    }
}
