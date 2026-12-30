using System;
using System.Collections.Generic;
using Assets.Scripts.Flight;
using Assets.Scripts.Flight.Combat;
using Assets.Scripts.Flight.Combat.Teams;
using Assets.Scripts.Multiplayer;
using Assets.Scripts.Multiplayer.ActivityFramework;
using FishNet;
using UnityEngine;

namespace SP2AC5Tunnel
{
    // Race start PvP rule: when an AC5 tunnel race starts with at least two
    // human racers, all of them are put on team 3 (friendly; no player-vs-
    // player targeting or damage). Once the leader passes the first fork (the
    // north end of the first dual-lane section, arena-local z = 17920; the
    // race runs north -> south so z decreases) everyone is moved to distinct
    // teams 11..99 and every pair is set to Neutral, which opens PvP (green
    // boxes). When the race ends, players still on team 3 are restored to
    // their pre-race team; the distinct neutral teams are left as a normal
    // "PvP on" state.
    //
    // Team changes are server-authoritative (NetworkPlayerScript.ChangeTeam).
    // Every client syncs its own TargetRegistry player targets' TeamId to the
    // player's real team, because ChangeTeam does not refresh an existing
    // PlayerTarget.TeamId (the target box would otherwise stay blue).
    //
    // Note: SP2SandboxAdmin's PvpDisable (1.9.778+) no longer forces activity
    // players back to their captured original team while its "关闭PVP" option
    // is off, so the two mods no longer fight over the team ids.
    internal sealed class Ac5RaceTeams : MonoBehaviour
    {
        private const ushort SafeTeam = 3;
        private static float FirstForkZ { get { return Ac5Params.F("Teams", "FirstForkZ", 17920f); } }
        private static float ForkPassMargin { get { return Ac5Params.F("Teams", "ForkPassMargin", 80f); } }
        private static float ScanInterval { get { return Ac5Params.F("Teams", "ScanInterval", 0.15f); } }
        private static float RetrySameTeamSeconds { get { return Ac5Params.F("Teams", "RetrySameTeamSeconds", 2.0f); } }
        private static float RestoreTimeoutSeconds { get { return Ac5Params.F("Teams", "RestoreTimeoutSeconds", 6f); } }

        private sealed class Tracked
        {
            public string Name;
            public ushort Original;
            public ushort Assigned;
            public ushort LastSent;
            public float LastSentAt = -999f;
        }

        private readonly Dictionary<NetworkPlayerScript, Tracked> _tracked = new Dictionary<NetworkPlayerScript, Tracked>();
        private readonly HashSet<int> _neutralPairs = new HashSet<int>();
        private bool _neutralPhase;
        private bool _wasRacing;
        private float _restoreStartedAt = -1f;
        private float _nextScanAt;
        private float _nextWarnAt;

        private void Update()
        {
            try
            {
                float now = Time.unscaledTime;
                if (now < _nextScanAt)
                    return;
                _nextScanAt = now + ScanInterval;
                Tick(now);
            }
            catch (Exception e)
            {
                if (Time.unscaledTime >= _nextWarnAt)
                {
                    _nextWarnAt = Time.unscaledTime + 2f;
                    Ac5TunnelPlugin.Log.LogWarning("[AC5Tunnel] race team tick failed: " + e.Message);
                }
            }
        }

        private void Tick(float now)
        {
            FlightSceneScript scene = FlightSceneScript.Instance;
            if (scene == null)
                return;
            SyncLocalPlayerTargets(scene);

            NetworkedActivityScript race = FindRace();
            Ac5RaceKillBonus.Tick(race);
            bool racing = race != null && race.State == NetworkedActivityState.Started;
            List<FlightScenePlayer> racers = new List<FlightScenePlayer>();
            if (racing)
                CollectRacers(race, racers);

            bool active = racing && racers.Count >= 2;
            if (active)
            {
                _restoreStartedAt = -1f;
                if (!_wasRacing)
                {
                    _tracked.Clear();
                    _neutralPairs.Clear();
                    _neutralPhase = false;
                    _wasRacing = true;
                }
                bool isServer = InstanceFinder.IsServerStarted;

                // Track new racers and capture their pre-race team.
                for (int i = 0; i < racers.Count; i++)
                {
                    FlightScenePlayer fp = racers[i];
                    NetworkPlayerScript np = fp != null ? fp.NetworkPlayer : null;
                    if (np == null || np.IsNPC || _tracked.ContainsKey(np))
                        continue;
                    Tracked t = new Tracked();
                    t.Name = np.Name;
                    t.Original = np.TeamId;
                    _tracked[np] = t;
                    Ac5TunnelPlugin.Log.LogInfo("[AC5Tunnel] race team capture player=" + t.Name + " team=" + t.Original);
                }

                // Racers that left the race mid-way.
                if (_tracked.Count > 0)
                {
                    List<NetworkPlayerScript> gone = null;
                    foreach (NetworkPlayerScript np in _tracked.Keys)
                    {
                        if (np == null)
                        {
                            if (gone == null) gone = new List<NetworkPlayerScript>();
                            gone.Add(np);
                            continue;
                        }
                        bool present = false;
                        for (int i = 0; i < racers.Count; i++)
                        {
                            if (racers[i] != null && ReferenceEquals(racers[i].NetworkPlayer, np))
                            {
                                present = true;
                                break;
                            }
                        }
                        if (!present)
                        {
                            if (gone == null) gone = new List<NetworkPlayerScript>();
                            gone.Add(np);
                        }
                    }
                    if (gone != null)
                    {
                        for (int i = 0; i < gone.Count; i++)
                        {
                            NetworkPlayerScript np = gone[i];
                            if (np == null)
                            {
                                _tracked.Remove(np);
                                continue;
                            }
                            Tracked t = _tracked[np];
                            if (isServer && np.TeamId == SafeTeam)
                                TryChangeTeam(np, t.Original, now, "leave-race");
                            _tracked.Remove(np);
                        }
                    }
                }

                // First fork: leader (smallest arena-local z) reaches
                // z <= 17920 - 80.
                if (!_neutralPhase)
                {
                    float leaderZ = float.MaxValue;
                    for (int i = 0; i < racers.Count; i++)
                    {
                        if (racers[i] == null)
                            continue;
                        Vector3 lp;
                        try { lp = Ac5TunnelPlugin.ArenaLocalPoint(racers[i].GlobalPosition); }
                        catch { continue; }
                        if (lp.z < leaderZ)
                            leaderZ = lp.z;
                    }
                    if (leaderZ <= FirstForkZ - ForkPassMargin)
                    {
                        _neutralPhase = true;
                        Ac5TunnelPlugin.Log.LogInfo("[AC5Tunnel] race teams: first fork passed (leader z=" +
                            leaderZ.ToString("F0") + "), opening PvP as neutral");
                    }
                }

                if (isServer)
                {
                    if (_neutralPhase)
                        AssignNeutralTeams(scene, racers);
                    for (int i = 0; i < racers.Count; i++)
                    {
                        FlightScenePlayer fp = racers[i];
                        NetworkPlayerScript np = fp != null ? fp.NetworkPlayer : null;
                        if (np == null || np.IsNPC)
                            continue;
                        Tracked t;
                        if (!_tracked.TryGetValue(np, out t))
                            continue;
                        ushort desired = SafeTeam;
                        if (_neutralPhase && t.Assigned >= 11 && t.Assigned <= 99)
                            desired = t.Assigned;
                        TryChangeTeam(np, desired, now, _neutralPhase ? "neutral" : "start");
                    }
                    if (_neutralPhase)
                        NeutralizePairs(scene);
                }
            }
            else if (_tracked.Count > 0)
            {
                _wasRacing = false;
                Restore(now);
            }
            else
            {
                _wasRacing = false;
                _restoreStartedAt = -1f;
            }
        }

        private void Restore(float now)
        {
            bool isServer = InstanceFinder.IsServerStarted;
            if (!isServer)
            {
                _tracked.Clear();
                _neutralPairs.Clear();
                _neutralPhase = false;
                _restoreStartedAt = -1f;
                return;
            }
            if (_restoreStartedAt < 0f)
                _restoreStartedAt = now;
            List<NetworkPlayerScript> keys = new List<NetworkPlayerScript>(_tracked.Keys);
            bool waiting = false;
            for (int i = 0; i < keys.Count; i++)
            {
                NetworkPlayerScript np = keys[i];
                if (np == null)
                {
                    _tracked.Remove(np);
                    continue;
                }
                Tracked t = _tracked[np];
                // Only undo the temporary team-3 override; the distinct neutral
                // teams are a valid "PvP on" state and are left in place.
                if (np.TeamId == SafeTeam)
                {
                    waiting = true;
                    TryChangeTeam(np, t.Original, now, "restore");
                }
            }
            if (!waiting || now - _restoreStartedAt > RestoreTimeoutSeconds)
            {
                _tracked.Clear();
                _neutralPairs.Clear();
                _neutralPhase = false;
                _restoreStartedAt = -1f;
            }
        }

        private void AssignNeutralTeams(FlightSceneScript scene, List<FlightScenePlayer> racers)
        {
            HashSet<ushort> used = new HashSet<ushort>();
            IReadOnlyList<FlightScenePlayer> all = scene.AllPlayers;
            if (all != null)
            {
                for (int i = 0; i < all.Count; i++)
                {
                    FlightScenePlayer fp = all[i];
                    if (fp == null || fp.NetworkPlayer == null || fp.NetworkPlayer.IsNPC)
                        continue;
                    if (!IsRacer(racers, fp))
                        used.Add(fp.TeamId);
                }
            }
            for (int i = 0; i < racers.Count; i++)
            {
                NetworkPlayerScript np = racers[i] != null ? racers[i].NetworkPlayer : null;
                if (np == null) continue;
                Tracked t;
                if (_tracked.TryGetValue(np, out t) && t.Assigned >= 11 && t.Assigned <= 99)
                    used.Add(t.Assigned);
            }
            for (int i = 0; i < racers.Count; i++)
            {
                NetworkPlayerScript np = racers[i] != null ? racers[i].NetworkPlayer : null;
                if (np == null) continue;
                Tracked t;
                if (!_tracked.TryGetValue(np, out t))
                    continue;
                if (t.Assigned >= 11 && t.Assigned <= 99)
                    continue;
                ushort pick = 0;
                for (ushort team = 11; team <= 99; team++)
                {
                    if (!used.Contains(team))
                    {
                        pick = team;
                        break;
                    }
                }
                if (pick == 0)
                    pick = 99;
                t.Assigned = pick;
                used.Add(pick);
                Ac5TunnelPlugin.Log.LogInfo("[AC5Tunnel] race team assign " + t.Name + " -> " + pick + " (neutral)");
            }
        }

        private static bool IsRacer(List<FlightScenePlayer> racers, FlightScenePlayer fp)
        {
            for (int i = 0; i < racers.Count; i++)
            {
                if (ReferenceEquals(racers[i], fp))
                    return true;
            }
            return false;
        }

        private void NeutralizePairs(FlightSceneScript scene)
        {
            TeamAggressionManager manager = scene.TeamAggressionManager;
            if (manager == null)
                return;
            List<ushort> teams = new List<ushort>();
            foreach (Tracked t in _tracked.Values)
            {
                if (t != null && t.Assigned >= 11 && t.Assigned <= 99)
                    teams.Add(t.Assigned);
            }
            for (int i = 0; i < teams.Count; i++)
            {
                for (int j = i + 1; j < teams.Count; j++)
                {
                    ushort a = teams[i];
                    ushort b = teams[j];
                    if (a == b) continue;
                    int key = a < b ? ((a << 16) | b) : ((b << 16) | a);
                    if (!_neutralPairs.Add(key))
                        continue;
                    try
                    {
                        manager.SetAggressionLevel(a, b, AggressionLevel.Neutral);
                        Ac5TunnelPlugin.Log.LogInfo("[AC5Tunnel] race team neutral pair " + a + " <-> " + b);
                    }
                    catch { }
                }
            }
        }

        private void TryChangeTeam(NetworkPlayerScript np, ushort desired, float now, string reason)
        {
            if (np == null || np.TeamId == desired)
                return;
            Tracked t;
            if (_tracked.TryGetValue(np, out t))
            {
                if (t.LastSent == desired && t.LastSentAt > 0f && now - t.LastSentAt < RetrySameTeamSeconds)
                    return;
                t.LastSent = desired;
                t.LastSentAt = now;
            }
            ushort old = np.TeamId;
            try
            {
                np.ChangeTeam(desired);
                Ac5TunnelPlugin.Log.LogInfo("[AC5Tunnel] race team change " + (np.Name ?? "?") + " " +
                    old + " -> " + desired + " (" + reason + ")");
            }
            catch (Exception e)
            {
                if (now >= _nextWarnAt)
                {
                    _nextWarnAt = now + 2f;
                    Ac5TunnelPlugin.Log.LogWarning("[AC5Tunnel] race team change failed: " + e.Message);
                }
            }
        }

        private static void CollectRacers(NetworkedActivityScript race, List<FlightScenePlayer> racers)
        {
            IReadOnlyList<NetworkedActivityPlayer> players = race.Players;
            if (players == null)
                return;
            for (int i = 0; i < players.Count; i++)
            {
                NetworkedActivityPlayer p = players[i];
                if (p == null || p.Player == null)
                    continue;
                NetworkPlayerScript np = p.Player.NetworkPlayer;
                if (np == null || np.IsNPC)
                    continue;
                if (p.State == NetworkedActivityPlayerState.Ended || p.State == NetworkedActivityPlayerState.Spectating)
                    continue;
                racers.Add(p.Player);
            }
        }

        private static void SyncLocalPlayerTargets(FlightSceneScript scene)
        {
            TargetRegistry registry = null;
            try { registry = scene.TargetRegistry; } catch { }
            if (registry == null || registry.Targets == null)
                return;
            for (int i = 0; i < registry.Targets.Count; i++)
            {
                Target target = registry.Targets[i];
                if (target == null)
                    continue;
                FlightScenePlayer p = target.Player;
                if (p == null || p.NetworkPlayer == null || p.NetworkPlayer.IsNPC)
                    continue;
                ushort actual = p.TeamId;
                if (target.TeamId == actual)
                    continue;
                try { target.TeamId = actual; } catch { }
            }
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
    }
}
