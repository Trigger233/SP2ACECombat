using System.Reflection;
using Assets.Scripts.Craft;
using Assets.Scripts.Flight;
using Assets.Scripts.Multiplayer.ActivityFramework;
using Assets.Scripts.Multiplayer.ActivityFramework.Activities.Races;
using UnityEngine;

namespace SP2AC5Tunnel
{
    // 2026-12-30: the stock race checkpoint prefab uses a trigger
    // SphereCollider (70 m) and RaceCheckpointScript.OnTriggerEnter. SP2 has
    // Physics.queriesHitTriggers = true, and the target-occlusion raycast in
    // TargetingSystem / NpcTargetingSystem only tests layer 20 (TerrainLayer).
    // The checkpoint objects are on layer 20, so those huge trigger spheres
    // were treated as terrain and blocked missile locks between racers in the
    // tunnel. We disable the checkpoint trigger colliders and run the same
    // trigger logic by distance here, calling the stock
    // RaceCourseScript.OnCheckpointHitByLocalPlayer for the local aircraft.
    // Only checkpoints whose private _state is Next or SecondNext can fire,
    // which preserves the stock skipped-checkpoint behaviour.
    internal sealed class Ac5RaceCheckpointDetector : MonoBehaviour
    {
        // 0.13.26: shared with the race's CheckpointTriggerRadius param.
        private static float TriggerRadius { get { return Ac5Params.F("Race", "CheckpointTriggerRadius", 70f); } }
        private static float TriggerSlop { get { return Ac5Params.F("Race", "CheckpointTriggerSlop", 10f); } }

        private RaceCourseScript _course;
        private RaceCheckpointScript[] _checkpoints;
        private Vector3[] _gateOffsets;
        private bool[] _gateDual;
        private FieldInfo _stateField;

        internal void Setup(RaceCourseScript course, RaceCheckpointScript[] checkpoints,
            Vector3[] gateOffsets, bool[] gateDual)
        {
            _course = course;
            _checkpoints = checkpoints;
            _gateOffsets = gateOffsets;
            _gateDual = gateDual;
            try
            {
                _stateField = typeof(RaceCheckpointScript).GetField("_state",
                    BindingFlags.Instance | BindingFlags.NonPublic);
            }
            catch { _stateField = null; }
        }

        private void Update()
        {
            try
            {
                if (_course == null || _checkpoints == null)
                    return;
                RaceActivityScript race = _course.RaceActivity;
                if (race == null || race.State != NetworkedActivityState.Started)
                    return;
                FlightSceneScript scene = FlightSceneScript.Instance;
                if (scene == null || scene.LocalPlayer == null)
                    return;
                AircraftScript aircraft = scene.LocalPlayer.Aircraft;
                if (aircraft == null || aircraft.gameObject == null || !aircraft.gameObject.activeInHierarchy || aircraft.CriticallyDamaged)
                    return;
                Vector3 pos = aircraft.Position;
                float limit = TriggerRadius + TriggerSlop;
                float limitSq = limit * limit;
                for (int k = 0; k < _checkpoints.Length; k++)
                {
                    RaceCheckpointScript cp = _checkpoints[k];
                    if (cp == null || !IsTriggerableState(cp))
                        continue;
                    Transform t = cp.transform;
                    if ((pos - t.position).sqrMagnitude <= limitSq)
                    {
                        _course.OnCheckpointHitByLocalPlayer(aircraft, cp);
                        return;
                    }
                    if (_gateDual != null && k < _gateDual.Length && _gateDual[k] &&
                        _gateOffsets != null && k < _gateOffsets.Length)
                    {
                        Vector3 mirror = t.position + t.rotation * _gateOffsets[k];
                        if ((pos - mirror).sqrMagnitude <= limitSq)
                        {
                            _course.OnCheckpointHitByLocalPlayer(aircraft, cp);
                            return;
                        }
                    }
                }
            }
            catch { }
        }

        private bool IsTriggerableState(RaceCheckpointScript cp)
        {
            if (_stateField == null)
                return true;
            try
            {
                object v = _stateField.GetValue(cp);
                int state = v != null ? (int)v : 0;
                // RaceCheckpointScript.CheckpointState:
                // Inactive=0, Next=1, SecondNext=2, Passed=3, Skipped=4
                return state == 1 || state == 2;
            }
            catch { return true; }
        }
    }
}
