using System.Collections.Generic;
using Assets.Scripts.Craft;
using Assets.Scripts.Flight;
using Assets.Scripts.Multiplayer.ActivityFramework;
using UnityEngine;

namespace SP2AC5Tunnel
{
    // PID catch-up ("后追补偿") for the tunnel race. It only runs when the
    // host enabled the activity's "道具赛模式" setting (ItemRace = true), which
    // is toggled on the stock activity selection page and replicated with the
    // activity data to every client.
    //
    // Target: keep the gap between the leader and the chasers below
    // [Catchup] TargetMeters (default 800 m). Each client only controls its
    // own aircraft using the race data that the stock activity framework
    // already syncs:
    //   - a non-leader racer uses gap = own z - leader z and REDUCES its drag;
    //   - the leader uses gap = nearest chaser z - own z and ADDS drag.
    // In both cases error = gap - TargetMeters. While error > 0 a PID produces
    // u in [0, MaxDragChangePercent/100]; the chaser's drag becomes 1 - u and
    // the leader's drag becomes 1 + u. The chaser cap is MaxDragChangePercent
    // (default 80 %, drag x 0.2); the leader cap is
    // LeaderMaxDragIncreasePercent (default 150 %, drag x 2.5). Inside the
    // target band (error <= 0) no force is applied and the integrator is
    // cleared.
    //
    // Anti-windup: conditional integration (no integration while the output
    // is saturated high) + tracking clamp on the integral + the integral is
    // reset inside the target band. The derivative is low-pass filtered
    // (0.2 s) to damp measurement/sync jitter.
    //
    // The drag change is not done inside SP2's aero code: for every connected
    // body a forward/backward force of (1 - factor) x its current drag
    // (BodyDragPhysics + AeroForcesManager) is added along the airflow. That
    // is equivalent to scaling the drag by `factor` without touching the
    // aircraft XML, the flight model or the stock race timing/ranking.
    internal sealed class Ac5Catchup : MonoBehaviour
    {
        private const string RaceActivityId = Ac5TunnelRaceActivity.ActivityId;
        private static float DerivativeFilterSeconds { get { return Ac5Params.F("Catchup", "DerivativeFilterSeconds", 0.2f); } }
        private static float LeaderToleranceMeters { get { return Ac5Params.F("Catchup", "LeaderToleranceMeters", 0.5f); } }

        private AircraftScript _aircraft;
        private float _factor = 1f;
        private bool _apply;
        private int _role;              // 0 = none, 1 = chaser (reduce drag), 2 = leader (add drag)
        private bool _pidActive;        // PID state initialised for the current role/segment
        private float _integral;        // integral of positive gap error (m*s)
        private float _prevE;
        private float _derivFiltered;
        private float _nextLogAt;

        private void Update()
        {
            try
            {
                if (Ac5TunnelPlugin.CatchupEnabled == null || !Ac5TunnelPlugin.CatchupEnabled.Value)
                {
                    Reset();
                    return;
                }

                FlightSceneScript scene = FlightSceneScript.Instance;
                if (scene == null || scene.LocalPlayer == null || scene.LocalPlayer.NetworkPlayer == null)
                {
                    Reset();
                    return;
                }
                AircraftScript localAircraft = scene.LocalPlayer.Aircraft;
                if (localAircraft == null)
                {
                    Reset();
                    return;
                }

                NetworkedActivityScript race = FindRace();
                if (race == null || race.State != NetworkedActivityState.Started)
                {
                    Reset();
                    return;
                }
                if (race.Data.Settings == null || !race.Data.Settings.GetValueBool("ItemRace", false))
                {
                    Reset();
                    return;
                }

                int localId = scene.LocalPlayer.NetworkPlayer.PlayerId;
                IReadOnlyList<NetworkedActivityPlayer> players = race.Players;
                int count = players != null ? players.Count : 0;
                int humans = 0;
                bool localPlaying = false;
                float localZ = 0f;
                float leaderZ = float.MaxValue;
                // First pass: count the playing human racers and find the leader.
                for (int i = 0; i < count; i++)
                {
                    NetworkedActivityPlayer p = players[i];
                    if (p == null || p.Player == null)
                        continue;
                    try
                    {
                        if (p.Player.NetworkPlayer == null || p.Player.NetworkPlayer.IsNPC)
                            continue;
                    }
                    catch { continue; }
                    if (p.State != NetworkedActivityPlayerState.Playing)
                        continue;
                    Vector3 localPos;
                    try
                    {
                        localPos = Ac5TunnelPlugin.ArenaLocalPoint(p.Player.GlobalPosition);
                    }
                    catch { continue; }
                    humans++;
                    // Race runs north (city) -> south: arena-local z decreases
                    // along the course, so the leader has the smallest z.
                    if (localPos.z < leaderZ)
                        leaderZ = localPos.z;
                    if (p.PlayerId == localId)
                    {
                        localPlaying = true;
                        localZ = localPos.z;
                    }
                }

                if (!localPlaying || humans < 2)
                {
                    Reset();
                    return;
                }

                bool isLeader = localZ <= leaderZ + LeaderToleranceMeters;
                float gap;
                int newRole;
                if (isLeader)
                {
                    // Distance to the nearest human chaser behind us.
                    float nearestChaserGap = float.MaxValue;
                    bool haveChaser = false;
                    for (int i = 0; i < count; i++)
                    {
                        NetworkedActivityPlayer p = players[i];
                        if (p == null || p.Player == null)
                            continue;
                        try
                        {
                            if (p.Player.NetworkPlayer == null || p.Player.NetworkPlayer.IsNPC)
                                continue;
                        }
                        catch { continue; }
                        if (p.State != NetworkedActivityPlayerState.Playing)
                            continue;
                        if (p.PlayerId == localId)
                            continue;
                        Vector3 localPos;
                        try
                        {
                            localPos = Ac5TunnelPlugin.ArenaLocalPoint(p.Player.GlobalPosition);
                        }
                        catch { continue; }
                        float behind = localPos.z - localZ;
                        if (behind > LeaderToleranceMeters && behind < nearestChaserGap)
                        {
                            nearestChaserGap = behind;
                            haveChaser = true;
                        }
                    }
                    if (!haveChaser)
                    {
                        Reset();
                        return;
                    }
                    gap = nearestChaserGap;
                    newRole = 2;
                }
                else
                {
                    gap = localZ - leaderZ;
                    newRole = 1;
                }

                if (newRole != _role)
                {
                    _role = newRole;
                    _pidActive = false;
                    _integral = 0f;
                    _derivFiltered = 0f;
                    _prevE = 0f;
                }

                float target = Mathf.Max(0f, Ac5TunnelPlugin.CatchupTargetMeters.Value);
                // The user asked for a much stronger slow-down on the leader:
                // up to +300 % drag (x4.0), while the trailing racer keeps the
                // old -80 % cap (drag x0.2).
                float maxChange = newRole == 2
                    ? Mathf.Clamp(Ac5TunnelPlugin.CatchupLeaderDragIncreasePercent.Value / 100f, 0f, 3f)
                    : Mathf.Clamp01(Ac5TunnelPlugin.CatchupMaxDragChangePercent.Value / 100f);
                float e = gap - target;
                float u = 0f;
                if (e > 0f && maxChange > 0f)
                {
                    float kp = Mathf.Max(0f, Ac5TunnelPlugin.CatchupKp.Value);
                    float ki = Mathf.Max(0f, Ac5TunnelPlugin.CatchupKi.Value);
                    float kd = Mathf.Max(0f, Ac5TunnelPlugin.CatchupKd.Value);
                    float dt = Time.deltaTime;
                    if (dt < 0.0001f) dt = 0.0001f;
                    if (dt > 0.1f) dt = 0.1f;
                    if (!_pidActive)
                    {
                        // Fresh segment: avoid a derivative spike from stale
                        // history when the race starts or the role changes.
                        _pidActive = true;
                        _integral = 0f;
                        _derivFiltered = 0f;
                        _prevE = e;
                    }
                    float rawDeriv = (e - _prevE) / dt;
                    _derivFiltered += (rawDeriv - _derivFiltered) * Mathf.Clamp01(dt / DerivativeFilterSeconds);
                    float p = kp * e;
                    float d = kd * _derivFiltered;
                    float raw = p + ki * _integral + d;
                    float maxIntegral = ki > 1e-9f ? maxChange / ki : 0f;
                    // Conditional integration (anti-windup): do not accumulate
                    // while the output is already saturated at the upper limit.
                    if (raw < maxChange)
                        _integral = Mathf.Clamp(_integral + e * dt, 0f, maxIntegral);
                    u = p + d + ki * _integral;
                    if (u > maxChange)
                    {
                        // Tracking clamp: keep the integrator consistent with
                        // the saturated output so it cannot wind up.
                        u = maxChange;
                        if (ki > 1e-9f)
                            _integral = Mathf.Clamp((maxChange - p - d) / ki, 0f, maxIntegral);
                    }
                    else if (u < 0f)
                    {
                        u = 0f;
                        if (ki > 1e-9f)
                            _integral = Mathf.Clamp((0f - p - d) / ki, 0f, maxIntegral);
                    }
                }
                else
                {
                    // Inside the target band (or no configured effect): no aid
                    // and clear the integrator so nothing can wind up.
                    _integral = 0f;
                    _derivFiltered = 0f;
                    _prevE = e;
                    _pidActive = true;
                }
                _prevE = e;

                _factor = newRole == 2 ? 1f + u : 1f - u;
                _aircraft = localAircraft;
                _apply = Mathf.Abs(_factor - 1f) > 0.0001f;

                if (_apply && Time.unscaledTime >= _nextLogAt)
                {
                    _nextLogAt = Time.unscaledTime + 2f;
                    Ac5TunnelPlugin.Log.LogInfo("[AC5Tunnel] catchup: role=" + (newRole == 2 ? "leader" : "chaser") +
                        " gap=" + gap.ToString("F0") + "m target=" + target.ToString("F0") +
                        " u=" + Mathf.RoundToInt(u * 100f) + "% dragScale=" + _factor.ToString("F3") +
                        " humans=" + humans);
                }
            }
            catch
            {
                Reset();
            }
        }

        // Apply the equivalent drag change as forces along the airflow. Runs
        // in FixedUpdate so it is tied to the physics step. factor < 1 removes
        // (1 - factor) of the drag (forward force); factor > 1 adds
        // (factor - 1) of the drag (backward force).
        private void FixedUpdate()
        {
            try
            {
                if (!_apply || _factor <= 0f)
                    return;
                if (Mathf.Abs(_factor - 1f) < 0.0001f)
                    return;
                AircraftScript ac = _aircraft;
                if (ac == null || ac.Bodies == null)
                    return;
                float delta = 1f - _factor;
                Vector3 airVelocity = ac.Velocity - ac.WindVelocity;
                if (airVelocity.sqrMagnitude < 4f)
                    return;
                Vector3 dir = airVelocity.normalized;
                List<BodyScript> bodies = ac.Bodies;
                for (int i = 0; i < bodies.Count; i++)
                {
                    BodyScript b = bodies[i];
                    if (b == null || !b.ConnectedToMainCockpit)
                        continue;
                    float drag = 0f;
                    try { if (b.DragPhysics != null) drag += b.DragPhysics.TotalDragForceMagnitude; } catch { }
                    try { if (b.AeroManager != null) drag += b.AeroManager.TotalDragForceMagnitude; } catch { }
                    if (drag <= 0f)
                        continue;
                    IRigidBody rb = b.RigidBody;
                    if (rb == null)
                        continue;
                    rb.AddForce(dir * (drag * delta));
                }
            }
            catch { }
        }

        private void Reset()
        {
            _factor = 1f;
            _apply = false;
            _aircraft = null;
            _role = 0;
            _pidActive = false;
            _integral = 0f;
            _prevE = 0f;
            _derivFiltered = 0f;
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
                    if (a.Data.Id == RaceActivityId)
                        return a;
                }
            }
            catch { }
            return null;
        }
    }
}
