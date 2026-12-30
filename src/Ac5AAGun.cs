using System;
using System.Collections.Generic;
using Assets.Scripts;
using Assets.Scripts.Craft;
using Assets.Scripts.Craft.Parts.Modifiers.Weapons;
using Assets.Scripts.Flight;
using Assets.Scripts.Flight.Combat;
using Assets.Scripts.Flight.Combat.Bullets;
using Assets.Scripts.Flight.Damage;
using Assets.Scripts.Flight.Explosions;
using FishNet;
using FishNet.Broadcast;
using FishNet.Connection;
using FishNet.Serializing;
using FishNet.Transporting;
using UnityEngine;

namespace SP2AC5Tunnel
{
    // Ground target that also carries the Air bit so the TargetingSystem's
    // AirToAir filter (TargetFilter = Air|Information = 9) still selects it.
    // AirToGround filter (Ground|Laser|Information = 14) selects it as well.
    internal sealed class Ac5AAGunTarget : GroundTarget
    {
        public Ac5AAGunTarget(string name, Transform transform, float maxVisibleRange, ushort teamId)
            : base(name, transform, maxVisibleRange, teamId)
        {
        }

        public override TargetType TargetType
        {
            get { return TargetType.AirAndGround; }
        }
    }

    // AC5 AA guns placed in the tunnel. Design:
    //  - selectable ground targets (GroundTarget in the FlightScene TargetRegistry)
    //  - 100 HP, destroyed by any weapon damage, respawn 60 s later
    //  - only engages aircraft faster than 60 m/s (slow planes / walking players
    //    are ignored, so slowing down is the safe counter)
    //  - every few seconds picks one target aim point (lead intercept from the
    //    target's current velocity), LOCKS that world position, and fires a
    //    short burst at the locked point. It never re-tracks the target while
    //    firing, so a constant-speed straight flight gets hit but changing
    //    direction evades.
    //  - multiplayer: every client simulates the same guns against all players'
    //    (non-NPC) aircraft; bullets are visual-only on clients where the target
    //    is remote (Rule: RemoteBullet), so only the target's own client applies
    //    the hit. Gun damage/death/respawn are broadcast through FishNet so all
    //    clients agree on the cannon's HP and destroyed state.
    internal sealed class Ac5AAGunSystem : MonoBehaviour
    {
        private sealed class GunState
        {
            public int Index;
            public GameObject Root;
            public Transform Transform;
            public MeshRenderer Renderer;
            public Collider Collider;
            public Vector3 LocalPosition;
            public GroundTarget Target;
            public float Health;
            public bool Alive;
            public float RespawnAt;
            public float NextVolleyAt;
            public float BurstEndAt;
            public float NextRoundAt;
            public Vector3 AimLocal;
            public bool Aiming;
            public AircraftScript TargetAircraft;
            public bool TargetIsLocal;
            public bool IsPlane;
            public bool IsSam;
            public Mesh DefaultMesh;
            public Material DefaultMaterial;
            public Ac5EnemyPlaneMover Mover;
            public Ac5EnemyPlaneCrash Crash;
            public string DisplayName;
            public float NextMissileAt;
            public int ActiveMissiles;
            public float NextCreditAt;
            public int LastAttackerId = -1;
            // 0.13.48: host lane-change evasion timer (see UpdatePlaneLaneChoice).
            public float EvadeUntil;
        }

        internal static float MaxHealth { get { return Ac5Params.F("AA", "MaxHealth", 100f); } }
        internal static float RespawnSeconds { get { return Ac5Params.F("AA", "RespawnSeconds", 30f); } }
        internal static float EnemyRespawnSeconds { get { return Ac5Params.F("AA", "EnemyRespawnSeconds", 15f); } }
        internal static float MinTargetSpeed { get { return Ac5Params.F("AA", "MinTargetSpeed", 60f); } }
        internal static float VolleyInterval { get { return Ac5Params.F("AA", "VolleyInterval", 5f); } }
        internal static float BurstInterval { get { return Ac5Params.F("AA", "BurstInterval", 0.08f); } }
        internal static float BulletSpeed { get { return Ac5Params.F("AA", "BulletSpeed", 400f); } }
        internal static float BulletLifetime { get { return Ac5Params.F("AA", "BulletLifetime", 16f); } }
        internal static float MaxEngagementRange { get { return Ac5Params.F("AA", "MaxEngagementRange", 5500f); } }
        internal static int BurstCount { get { return Ac5Params.I("AA", "BurstCount", 8); } }
        internal const ushort EnemyTeamId = 1;
        // Enemy aircraft may only fire at targets within 20 degrees of their nose.
        internal static float PlaneMaxOffAxisDeg { get { return Ac5Params.F("AA", "PlaneMaxOffAxisDeg", 20f); } }
        // Strong IR / radar signatures so players lock an SU-47 much faster
        // (GroundTarget defaults are IR 100, radar 50).
        internal static float EnemyRadiationSignature { get { return Ac5Params.F("AA", "EnemyRadiationSignature", 250f); } }
        internal static float EnemyInfraredSignature { get { return Ac5Params.F("AA", "EnemyInfraredSignature", 400f); } }
        internal static float EnemyRadarSignature { get { return Ac5Params.F("AA", "EnemyRadarSignature", 200f); } }
        // SU-47 / SAM missiles home on the target aircraft's CURRENT position
        // (position tracking, not the gun's lead/aim point): every frame the
        // velocity direction is rotated toward the aircraft at no more than
        // MissileTurnRateDegPerSec (15 deg/s). 250 m/s, 30 s lifetime, contact
        // detonation only ("碰炸"): they explode only when the flight path
        // actually hits a collider (target aircraft, tunnel, terrain, ...); a
        // clean miss expires with no explosion. MissileExplosion's blast
        // radius is 4 m * scale (scale 2 = 8 m). Countermeasures (chaff/flares
        // dispensed by the locked aircraft) make the missile lose lock: it
        // stops warning its pilot, stops homing and continues straight on.
        internal static float MissileSpeed { get { return Ac5Params.F("Missiles", "MissileSpeed", 250f); } }
        internal static float MissileTurnRateDegPerSec { get { return Ac5Params.F("Missiles", "MissileTurnRateDegPerSec", 15f); } }
        internal static float MissileLifetime { get { return Ac5Params.F("Missiles", "MissileLifetime", 30f); } }
        // Too close: no missile launch at targets inside this range.
        internal static float MissileMinRange { get { return Ac5Params.F("Missiles", "MissileMinRange", 200f); } }
        internal static float MissileLaunchCooldown { get { return Ac5Params.F("Missiles", "MissileLaunchCooldown", 5.5f); } }
        internal static int MissileMaxActivePerPlane { get { return Ac5Params.I("Missiles", "MissileMaxActivePerPlane", 2); } }
        // Compact explosion: blast radius 4 m * 2 = 8 m, enough for a direct
        // hit without a huge 28 m fireball.
        internal static float MissileExplosionScale { get { return Ac5Params.F("Missiles", "MissileExplosionScale", 2f); } }
        internal static float MissileNoseOffset { get { return Ac5Params.F("Missiles", "MissileNoseOffset", 3f); } }
        internal static readonly Vector3 MuzzleOffset = new Vector3(10.4f, 8.0f, 0f);

        private static Ac5AAGunSystem _instance;

        internal static Ac5AAGunSystem Instance
        {
            get { return _instance; }
        }

        private readonly List<GunState> _guns = new List<GunState>();
        private sealed class MissileRuntime
        {
            public byte Id;
            public GameObject Go;
            public Transform Transform;
            public Vector3 Dir;
            public Vector3 Aim;
            public AircraftScript TargetAircraft;
            public AircraftScript CreditAircraft;
            public CounterMeasureDispenserScript[] TargetDispensers;
            public int TargetDecoyAmmo;
            public float Fuse;
            public float Born;
            public int OwnerIndex;
            public ParticleSystem Smoke;
            public Transform OwnerTransform;
        }
        // Client-side visual mirror of a host missile (no collision / damage).
        private sealed class MirrorMissile
        {
            public byte Id;
            public GameObject Go;
            public Transform Transform;
            public Vector3 Dir;
            public Vector3 Aim;
            public int TargetPlayerId;
            public AircraftScript TargetAircraft;
            public float Fuse;
            public float Born;
            public ParticleSystem Smoke;
        }
        private readonly List<MissileRuntime> _missiles = new List<MissileRuntime>();
        private readonly List<MirrorMissile> _mirrorMissiles = new List<MirrorMissile>();
        private readonly RaycastHit[] _missileHits = new RaycastHit[24];
        private readonly RaycastHit[] _losHits = new RaycastHit[32];
        private Mesh _missileMesh;
        private Material _missileMat;
        private Mesh _samMesh;
        private Material _samMat;
        private BulletPool _damagePool;
        private BulletPool _visualPool;
        private TargetRegistry _registry;
        private bool _warned;
        private bool _serverHooked;
        private bool _clientHooked;
        private bool _unitsEnabled = true;
        private float _nextHostStateAt;
        private float _nextSnapshotAt;
        private float _nextEvadeCheckAt;
        private float _nextHelloAt;
        private byte _nextMissileId;
        private bool _clientHidden;
        private int _lastStateSig;
        private AircraftScript _counterAircraft;
        private int _lastCounterAmmo = -1;

        private AircraftScript[] _candAc = new AircraftScript[8];
        private Vector3[] _candPos = new Vector3[8];
        private Vector3[] _candVel = new Vector3[8];
        private bool[] _candLocal = new bool[8];
        private int _candCount;

        private void Awake()
        {
            _instance = this;
        }

        internal static Transform ArenaRootTransform
        {
            get { return _instance != null ? _instance.transform : null; }
        }

        // The host (server) owns and simulates every tunnel unit. Single
        // player (no FishNet client) is its own authority.
        internal static bool IsAuthorityNow()
        {
            try
            {
                if (InstanceFinder.IsServerStarted)
                    return true;
                bool cli = InstanceFinder.ClientManager != null && InstanceFinder.ClientManager.Started;
                return !cli;
            }
            catch
            {
                return true;
            }
        }

        private static int PlayerIdOf(AircraftScript ac)
        {
            if (ac == null)
                return -1;
            try
            {
                FlightSceneScript scene = FlightSceneScript.Instance;
                if (scene == null || scene.AllPlayers == null)
                    return -1;
                IReadOnlyList<FlightScenePlayer> players = scene.AllPlayers;
                for (int i = 0; i < players.Count; i++)
                {
                    FlightScenePlayer p = players[i];
                    if (p != null && ReferenceEquals(p.Aircraft, ac) && p.NetworkPlayer != null)
                        return p.NetworkPlayer.PlayerId;
                }
            }
            catch { }
            return -1;
        }

        internal static void SetUnitsEnabledGlobal(bool enabled)
        {
            if (_instance != null)
                _instance.SetUnitsEnabled(enabled);
        }

        // Runtime main switch for every tunnel unit (AA guns + SU-47s + their
        // missiles). Disabling removes every unit immediately (destroyed units
        // included), clears all in-flight missiles/rounds and stops respawns;
        // enabling builds a fresh wave identical to a respawn of all units.
        // The arena geometry and doors stay untouched. Per-client switch: the
        // units are simulated locally on each client.
        internal void SetUnitsEnabled(bool enabled)
        {
            if (_unitsEnabled == enabled)
                return;
            _unitsEnabled = enabled;
            if (IsAuthorityNow())
            {
                if (!enabled)
                    ClearAllUnits();
                else
                    RestoreAllUnits();
            }
            else
            {
                // Clients never own unit state; they only hide/show the host's
                // units locally. The next state message restores the visuals.
                if (!enabled)
                    ClientLocalHide(true);
                else
                {
                    ClientLocalHide(false);
                    _nextHelloAt = 0f;
                }
            }
            Ac5TunnelPlugin.Log.LogInfo(
                "[AC5Tunnel] units " + (enabled ? "enabled" : "disabled") +
                ": units=" + _guns.Count + " missiles=" + _missiles.Count);
        }

        private void ClearAllUnits()
        {
            for (int i = 0; i < _missiles.Count; i++)
            {
                MissileRuntime m = _missiles[i];
                if (m.Smoke != null)
                    Ac5SmokeFx.Release(m.Smoke, transform, 0f, true);
                if (m.Go != null)
                    UnityEngine.Object.Destroy(m.Go);
            }
            _missiles.Clear();
            ClearMirrorMissiles();
            for (int i = 0; i < _guns.Count; i++)
            {
                GunState g = _guns[i];
                g.Alive = false;
                g.Aiming = false;
                g.Health = 0f;
                g.TargetAircraft = null;
                g.ActiveMissiles = 0;
                g.RespawnAt = float.MaxValue;
                if (g.Target != null)
                {
                    try
                    {
                        g.Target.MarkAsDead();
                        if (_registry != null)
                            _registry.UnregisterTarget(g.Target);
                    }
                    catch { }
                    g.Target = null;
                }
                if (g.IsPlane && g.Mover != null)
                    g.Mover.Stop();
                if (g.IsPlane && g.Crash != null)
                    g.Crash.Cancel();
                if (g.Root != null)
                    g.Root.SetActive(false);
            }
            try
            {
                if (_damagePool != null)
                    _damagePool.Dispose();
                if (_visualPool != null)
                    _visualPool.Dispose();
            }
            catch { }
            _damagePool = null;
            _visualPool = null;
        }

        private void RestoreAllUnits()
        {
            FlightSceneScript scene = FlightSceneScript.Instance;
            TargetRegistry registry = scene != null ? scene.TargetRegistry : null;
            _registry = registry;
            for (int i = 0; i < _guns.Count; i++)
                Respawn(_guns[i], registry);
        }

        internal void SetMissileVisual(Mesh mesh, Material material)
        {
            _missileMesh = mesh;
            _missileMat = material;
        }

        internal void SetSamVisual(Mesh mesh, Material material)
        {
            _samMesh = mesh;
            _samMat = material;
        }

        // Each AA-gun placement randomly spawns as the tracked SAM launcher
        // or the original AA gun; re-rolled on every respawn.
        private void RollKind(GunState g)
        {
            if (g.IsPlane)
                return;
            g.IsSam = _samMesh != null && _samMat != null && UnityEngine.Random.value < 0.5f;
            ApplyKindVisual(g);
        }

        private void ApplyKindVisual(GunState g)
        {
            if (g.IsPlane || g.Root == null)
                return;
            bool sam = g.IsSam && _samMesh != null && _samMat != null;
            g.IsSam = sam;
            MeshFilter mf = g.Root.GetComponent<MeshFilter>();
            if (mf != null)
                mf.sharedMesh = sam ? _samMesh : g.DefaultMesh;
            if (g.Renderer != null)
                g.Renderer.sharedMaterial = sam ? _samMat : g.DefaultMaterial;
            MeshCollider mc = g.Root.GetComponent<MeshCollider>();
            if (mc != null)
                mc.sharedMesh = sam ? _samMesh : g.DefaultMesh;
            // The AA gun prop is authored facing +X (it was placed yawed -90);
            // the SAM launcher's rails lean along its own local -Z.
            g.Root.transform.localRotation = sam
                ? Quaternion.identity
                : Quaternion.Euler(0f, -90f, 0f);
        }

        internal void AddGun(int index, GameObject go, MeshRenderer renderer, Collider collider, Vector3 localPosition)
        {
            GunState g = new GunState();
            g.Index = index;
            g.Root = go;
            g.Transform = go.transform;
            g.Renderer = renderer;
            g.Collider = collider;
            g.LocalPosition = localPosition;
            g.Health = MaxHealth;
            g.Alive = true;
            MeshFilter defaultFilter = go.GetComponent<MeshFilter>();
            g.DefaultMesh = defaultFilter != null ? defaultFilter.sharedMesh : null;
            g.DefaultMaterial = renderer != null ? renderer.sharedMaterial : null;
            if (IsAuthorityNow())
            {
                RollKind(g);
                g.DisplayName = Ac5RandomNames.Pick(g.IsSam ? "SAM" : "AA Gun");
            }
            else
            {
                // Clients only draw the unit; the host decides SAM/AA and name.
                g.DisplayName = "AA Gun";
            }
            g.NextVolleyAt = Time.time + 1.0f + index * 0.4f;
            Ac5AAGunHitbox hb = go.GetComponent<Ac5AAGunHitbox>();
            if (hb != null)
            {
                hb.System = this;
                hb.Index = index;
            }
            _guns.Add(g);
        }

        // Enemy aircraft (SU-47) fly a fixed track. They reuse the AA gun
        // targeting/firing/network pipeline, but die from ANY damage (health 1)
        // and respawn after 30 s at their track start.
        internal void AddEnemyPlane(GameObject go, MeshRenderer renderer, Collider collider, Ac5EnemyPlaneMover mover)
        {
            GunState g = new GunState();
            g.Index = _guns.Count;
            g.Root = go;
            g.Transform = go.transform;
            g.Renderer = renderer;
            g.Collider = collider;
            g.LocalPosition = go.transform.localPosition;
            g.Health = 1f;
            g.Alive = true;
            g.IsPlane = true;
            g.DisplayName = IsAuthorityNow() ? Ac5RandomNames.Pick("F-22A") : "F-22A";
            g.NextMissileAt = Time.time + 4.0f + g.Index * 0.35f;
            g.Mover = mover;
            g.NextVolleyAt = Time.time + 2.0f + g.Index * 0.5f;
            Ac5AAGunHitbox hb = go.GetComponent<Ac5AAGunHitbox>();
            if (hb == null)
                hb = go.AddComponent<Ac5AAGunHitbox>();
            hb.System = this;
            hb.Index = g.Index;
            Ac5EnemyPlaneCrash crash = go.AddComponent<Ac5EnemyPlaneCrash>();
            crash.enabled = false;
            g.Crash = crash;
            _guns.Add(g);
        }

        private static string Label(GunState g)
        {
            if (g.IsPlane)
                return "F-22A #" + (g.Index + 1);
            return (g.IsSam ? "SAM " : "AA gun ") + (g.Index + 1);
        }

        // 0.13.83: minimap read-only snapshots. Coordinates are the tunnel
        // root's local space (same as Ac5TunnelPlugin.ArenaLocalPoint), which
        // avoids floating-origin issues for the units and missiles parented
        // under this system.
        internal int MinimapUnitCount
        {
            get { return _guns.Count; }
        }

        internal bool TryGetMinimapUnit(int index, out Vector3 localPosition, out bool isPlane, out Vector3 localForward)
        {
            localPosition = Vector3.zero;
            isPlane = false;
            localForward = Vector3.forward;
            if (index < 0 || index >= _guns.Count)
                return false;
            GunState g = _guns[index];
            if (g == null || !g.Alive || g.Transform == null)
                return false;
            if (g.Root != null && !g.Root.activeInHierarchy)
                return false;
            localPosition = transform.InverseTransformPoint(g.Transform.position);
            isPlane = g.IsPlane;
            Vector3 fwd = transform.InverseTransformDirection(g.Transform.forward);
            if (fwd.sqrMagnitude > 0.0001f)
                localForward = fwd.normalized;
            return true;
        }

        internal int MinimapMissileCount
        {
            get { return _missiles.Count + _mirrorMissiles.Count; }
        }

        internal bool TryGetMinimapMissile(int index, out Vector3 localPosition, out Vector3 localDirection)
        {
            localPosition = Vector3.zero;
            localDirection = Vector3.forward;
            if (index < 0)
                return false;
            Transform tr = null;
            Vector3 dir = Vector3.forward;
            if (index < _missiles.Count)
            {
                MissileRuntime m = _missiles[index];
                if (m == null || m.Transform == null)
                    return false;
                tr = m.Transform;
                dir = m.Dir;
            }
            else
            {
                int mi = index - _missiles.Count;
                if (mi < 0 || mi >= _mirrorMissiles.Count)
                    return false;
                MirrorMissile m = _mirrorMissiles[mi];
                if (m == null || m.Transform == null)
                    return false;
                tr = m.Transform;
                dir = m.Dir;
            }
            if (tr.gameObject != null && !tr.gameObject.activeInHierarchy)
                return false;
            localPosition = transform.InverseTransformPoint(tr.position);
            Vector3 d = transform.InverseTransformDirection(dir);
            if (d.sqrMagnitude > 0.0001f)
                localDirection = d.normalized;
            return true;
        }

        private Ac5AAGunTarget MakeTarget(GunState g)
        {
            Ac5AAGunTarget t = new Ac5AAGunTarget(g.DisplayName, g.Transform, 8000f, EnemyTeamId);
            if (g.IsPlane)
                t.SetSeekerSignatures(EnemyRadiationSignature, EnemyInfraredSignature, EnemyRadarSignature);
            return t;
        }

        private void TryLaunchMissile(GunState g, int cand, Vector3 aimLocal, float now)
        {
            if ((!g.IsPlane && !g.IsSam) || _missileMesh == null || _missileMat == null)
                return;
            if (now < g.NextMissileAt || g.ActiveMissiles >= MissileMaxActivePerPlane)
                return;
            Vector3 aimWorld = transform.TransformPoint(aimLocal);
            int side = (g.ActiveMissiles % 2 == 0) ? -1 : 1;
            Vector3 spawn;
            if (g.IsSam)
                spawn = g.Transform.position + g.Transform.up * 7.5f
                    + g.Transform.right * (side * 1.2f);
            else
                spawn = g.Transform.position + g.Transform.forward * 1.5f
                    + g.Transform.right * (side * 6.0f) - g.Transform.up * 2.8f;
            // Position tracking, not lead/aim-point tracking: launch toward
            // the target aircraft's current position; UpdateMissiles then
            // turns toward its live position at up to 15 deg/s.
            if (cand >= 0 && cand < _candCount && _candAc[cand] != null)
            {
                Vector3 targetPos = _candAc[cand].Position;
                // Too close: do not launch (and do not start the cooldown, so
                // the next volley can fire once the target is far enough).
                if (Vector3.Distance(spawn, targetPos) < MissileMinRange)
                    return;
                aimWorld = targetPos;
            }
            g.NextMissileAt = now + MissileLaunchCooldown;
            Vector3 d = aimWorld - spawn;
            if (d.sqrMagnitude < 1f)
                return;
            d.Normalize();
            GameObject go = new GameObject(g.IsSam ? "AC5 SAM Missile" : "AC5 SU-47 Missile");
            go.layer = 20;
            go.transform.SetParent(transform, true);
            go.transform.position = spawn;
            go.transform.rotation = Quaternion.LookRotation(d, Vector3.up);
            MeshFilter mf = go.AddComponent<MeshFilter>();
            mf.sharedMesh = _missileMesh;
            MeshRenderer mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterial = _missileMat;
            mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            mr.receiveShadows = false;
            mr.lightProbeUsage = UnityEngine.Rendering.LightProbeUsage.Off;
            mr.reflectionProbeUsage = UnityEngine.Rendering.ReflectionProbeUsage.Off;
            MissileRuntime m = new MissileRuntime();
            m.Id = NextMissileId();
            m.Go = go;
            m.Transform = go.transform;
            m.Dir = d;
            m.Aim = aimWorld;
            m.TargetAircraft = _candAc[cand];
            m.CreditAircraft = m.TargetAircraft;
            m.TargetDispensers = m.TargetAircraft != null
                ? m.TargetAircraft.GetComponentsInChildren<CounterMeasureDispenserScript>(true)
                : null;
            m.TargetDecoyAmmo = SumCountermeasureAmmo(m.TargetDispensers);
            m.Fuse = 0f;    // legacy wire field; detonation is contact-only now
            m.Born = now;
            m.OwnerIndex = g.Index;
            m.OwnerTransform = g.Transform;
            // Bright grey exhaust trail; world-simulated so it stays behind the
            // 400 m/s missile (~340 m long, ~85 puffs/s).
            m.Smoke = Ac5SmokeFx.CreateTrail(go.transform, 85f, 2.6f, 0.85f, 3f, 0.5f,
                new Color(0.92f, 0.92f, 0.92f, 0.86f), 2.4f, -0.01f);
            _missiles.Add(m);
            g.ActiveMissiles++;
            try
            {
                if (InstanceFinder.IsServerStarted && InstanceFinder.ServerManager != null)
                {
                    Ac5MissileLaunchMsg lm = new Ac5MissileLaunchMsg();
                    lm.Id = m.Id;
                    lm.OwnerIndex = (byte)g.Index;
                    lm.TargetPlayerId = PlayerIdOf(m.TargetAircraft);
                    lm.Spawn = spawn;
                    lm.Dir = d;
                    lm.Aim = aimWorld;
                    lm.Fuse = m.Fuse;
                    InstanceFinder.ServerManager.Broadcast<Ac5MissileLaunchMsg>(lm, true, Channel.Reliable);
                }
            }
            catch { }
            Ac5TunnelPlugin.Log.LogInfo("[AC5Tunnel] " + Label(g) + " launched homing missile, range=" +
                Vector3.Distance(spawn, aimWorld).ToString("F0") + "m, turn=" +
                MissileTurnRateDegPerSec.ToString("F0") + "deg/s, contact-only");
        }

        private void UpdateMissiles(float now)
        {
            if (_missiles.Count == 0)
                return;
            float dt = Time.deltaTime;
            if (dt > 0.05f)
                dt = 0.05f;
            for (int i = _missiles.Count - 1; i >= 0; i--)
            {
                MissileRuntime m = _missiles[i];
                if (m.Transform == null)
                {
                    _missiles.RemoveAt(i);
                    continue;
                }
                Vector3 prev = m.Transform.position;
                float step = MissileSpeed * dt;
                // Track the target aircraft's CURRENT position (not the launch
                // aim / lead point). The velocity direction may turn at most
                // 15 deg/s toward it. Once the target is gone or the missile
                // lost lock (countermeasures), TargetAircraft is null and the
                // missile keeps its last direction and flies straight.
                AircraftScript homingTarget = m.TargetAircraft;
                if (homingTarget != null && homingTarget.gameObject != null &&
                    homingTarget.gameObject.activeInHierarchy)
                {
                    Vector3 toTarget = homingTarget.Position - prev;
                    if (toTarget.sqrMagnitude > 0.0001f)
                    {
                        Vector3 desired = toTarget.normalized;
                        Vector3 turned = Vector3.RotateTowards(
                            m.Dir, desired,
                            MissileTurnRateDegPerSec * Mathf.Deg2Rad * dt, 0f);
                        if (turned.sqrMagnitude > 0.0001f)
                            m.Dir = turned.normalized;
                    }
                }
                Vector3 pos = prev + m.Dir * step;
                bool boom = false;
                // Countermeasures: any chaff/flare dispensed by the locked
                // aircraft while this missile is in flight breaks its lock.
                // After that the missile stops alerting its pilot and just
                // flies straight on.
                if (m.TargetAircraft != null && m.TargetDispensers != null)
                {
                    int ammoNow = SumCountermeasureAmmo(m.TargetDispensers);
                    if (ammoNow < m.TargetDecoyAmmo)
                    {
                        m.TargetAircraft = null;
                        Ac5TunnelPlugin.Log.LogInfo("[AC5Tunnel] missile lost lock: target dispensed countermeasures");
                    }
                    m.TargetDecoyAmmo = ammoNow;
                }
                // Collide with the tunnel shells, terrain, doors, aircraft and
                // any other world collider; ignore the launching plane's own
                // colliders. Contact with any of these is what detonates the
                // missile ("碰炸").
                int hitCount = Physics.RaycastNonAlloc(prev, m.Dir, _missileHits, step + 0.05f, ~0, QueryTriggerInteraction.Ignore);
                float bestHit = float.MaxValue;
                Vector3 hitPoint = pos;
                for (int h = 0; h < hitCount; h++)
                {
                    Collider col = _missileHits[h].collider;
                    if (col == null || col.isTrigger || _missileHits[h].distance > step + 0.05f)
                        continue;
                    if (m.OwnerTransform != null && col.transform.IsChildOf(m.OwnerTransform))
                        continue;
                    if (_missileHits[h].distance < bestHit)
                    {
                        bestHit = _missileHits[h].distance;
                        hitPoint = _missileHits[h].point;
                    }
                }
                if (bestHit != float.MaxValue)
                {
                    boom = true;
                    pos = hitPoint;
                }
                m.Transform.position = pos;
                m.Transform.rotation = Quaternion.LookRotation(m.Dir, Vector3.up);
                // Contact-only ("碰炸"): the missile detonates only when its
                // own flight path actually hits a collider (the target
                // aircraft, tunnel shells, terrain, doors, ...). There is no
                // proximity air-burst and no explosion at the old aim point;
                // a clean miss simply expires.
                if (boom)
                {
                    SendMissileEnd(m, pos);
                    DetonateMissile(m, pos);
                }
                else if (now - m.Born > MissileLifetime)
                {
                    SendMissileEnd(m, pos);
                }
                else
                {
                    continue;
                }
                if (m.Smoke != null)
                    Ac5SmokeFx.Release(m.Smoke, transform, 1.4f, false);
                if (m.Go != null)
                    UnityEngine.Object.Destroy(m.Go);
                if (m.OwnerIndex >= 0 && m.OwnerIndex < _guns.Count)
                {
                    GunState owner = _guns[m.OwnerIndex];
                    if (owner.ActiveMissiles > 0)
                        owner.ActiveMissiles--;
                }
                _missiles.RemoveAt(i);
            }
        }

        private void SendMissileEnd(MissileRuntime m, Vector3 pos)
        {
            try
            {
                if (InstanceFinder.IsServerStarted && InstanceFinder.ServerManager != null)
                {
                    Ac5MissileEndMsg end = new Ac5MissileEndMsg();
                    end.Id = m.Id;
                    end.Pos = pos;
                    InstanceFinder.ServerManager.Broadcast<Ac5MissileEndMsg>(end, true, Channel.Reliable);
                }
            }
            catch { }
        }

        private void DetonateMissile(MissileRuntime m, Vector3 pos)
        {
            try
            {
                FlightSceneScript scene = FlightSceneScript.Instance;
                if (scene == null || scene.FlightSceneNetwork == null)
                    return;
                CreateExplosionInfo info = new CreateExplosionInfo();
                info.ExplosionPrefabName = "MissileExplosion";
                info.ExplosionScale = MissileExplosionScale;
                info.GlobalPosition = Utility.ConvertFloatingOriginToAbsolutePosition(pos);
                info.BlastDirection = m.Dir;
                info.ImpactDirection = m.Dir;
                info.ImpactType = ExplosiveWeaponImpactType.Air;
                info.AttackerPlayerId = null;
                FlightScenePlayer lp = scene.LocalPlayer;
                if (lp != null && lp.Aircraft != null && m.CreditAircraft != null &&
                    ReferenceEquals(m.CreditAircraft, lp.Aircraft) &&
                    m.OwnerIndex >= 0 && m.OwnerIndex < _guns.Count &&
                    Vector3.Distance(pos, lp.Aircraft.Position) <= 25f)
                    Ac5KillFeed.Record(_guns[m.OwnerIndex].DisplayName);
                // Credit the victim player's client so Ac5KillFeed can replace
                // the stock "bad landing" notice with the unit kill message.
                try
                {
                    int targetPid = PlayerIdOf(m.CreditAircraft);
                    if (targetPid >= 0 && m.OwnerIndex >= 0 && m.OwnerIndex < _guns.Count &&
                        m.CreditAircraft != null &&
                        Vector3.Distance(pos, m.CreditAircraft.Position) <= 25f &&
                        InstanceFinder.IsServerStarted && InstanceFinder.ServerManager != null)
                    {
                        Ac5UnitCreditMsg credit = new Ac5UnitCreditMsg();
                        credit.PlayerId = targetPid;
                        credit.UnitName = _guns[m.OwnerIndex].DisplayName;
                        InstanceFinder.ServerManager.Broadcast<Ac5UnitCreditMsg>(credit, true, Channel.Reliable);
                    }
                }
                catch { }
                // Multiplayer host: go through the game's explosion relay so the
                // victim's own client applies the damage locally (this is how
                // the stock missiles damage remote players). Single player has
                // no FishNet client to flush the batcher, so explode locally.
                if (InstanceFinder.IsServerStarted)
                    scene.FlightSceneNetwork.CreateExplosion(info);
                else
                    scene.FlightSceneNetwork.CreateExplosionLocal(info);
            }
            catch (Exception e)
            {
                Ac5TunnelPlugin.Log.LogWarning("[AC5Tunnel] missile explosion failed: " + e.Message);
            }
        }

        // Enemy aircraft: only engage when the aim direction is within
        // PlaneMaxOffAxisDeg of the plane's nose (localDir in map-root space).
        private bool WithinFiringArc(GunState g, Vector3 localDir)
        {
            if (!g.IsPlane)
                return true;
            if (localDir.sqrMagnitude < 0.0001f)
                return false;
            Vector3 fwdLocal = transform.InverseTransformDirection(g.Transform.forward);
            return Vector3.Angle(localDir, fwdLocal) <= PlaneMaxOffAxisDeg;
        }

        private static int SumCountermeasureAmmo(CounterMeasureDispenserScript[] dispensers)
        {
            int sum = 0;
            if (dispensers == null)
                return 0;
            for (int i = 0; i < dispensers.Length; i++)
            {
                CounterMeasureDispenserScript d = dispensers[i];
                if (d != null)
                    sum += d.Ammo;
            }
            return sum;
        }

        // Make a ground unit face its firing direction. The AA gun barrel and
        // the SAM rails both point along their model-local -Z, so aim -Z at
        // the target and use -direction as LookRotation forward.
        //  - AA gun: toward its current firing/aim point (g.AimLocal, the lead
        //    point its bullets are fired at).
        //  - SAM: toward the locked aircraft's CURRENT position (the same
        //    point its homing missile is launched at).
        // SU-47 aircraft already face their flight/nose direction; skip them.
        private void FaceFiringDirection(GunState g)
        {
            if (g == null || g.IsPlane || g.Transform == null)
                return;
            Vector3 point;
            if (g.IsSam)
            {
                AircraftScript ac = g.TargetAircraft;
                if (ac == null || ac.gameObject == null)
                    return;
                point = ac.Position;
            }
            else
            {
                point = transform.TransformPoint(g.AimLocal);
            }
            Vector3 d = point - g.Transform.position;
            d.y = 0f;
            if (d.sqrMagnitude < 0.0001f)
                return;
            d.Normalize();
            g.Transform.rotation = Quaternion.LookRotation(-d, Vector3.up);
        }

        // Muzzle position in map-root space: the AA gun barrel tip rotates
        // with the gun (model-local (0, 8, -10.4) == the old +X 10.4 / Y 8
        // offset when the gun was yawed -90); enemy aircraft fire from the
        // nose (+12.5 m along forward). SAM has no gun muzzle.
        private Vector3 MuzzleLocal(GunState g)
        {
            if (g.IsPlane)
                return g.LocalPosition + transform.InverseTransformDirection(g.Transform.forward) * 12.5f;
            if (g.IsSam)
                return g.LocalPosition + MuzzleOffset;
            Vector3 barrelTipLocal = new Vector3(0f, 8.0f, -10.4f);
            return transform.InverseTransformPoint(g.Transform.TransformPoint(barrelTipLocal));
        }

        // "See the target to fire": a physics line from the muzzle to the
        // aircraft centre must be clear. Terrain, tunnel shells, buildings and
        // other aircraft block; trigger volumes and the shooter's / target's
        // own colliders are ignored.
        private bool HasLineOfSight(GunState g, AircraftScript targetAc)
        {
            if (targetAc == null || targetAc.gameObject == null)
                return false;
            try
            {
                Vector3 muzzle = transform.TransformPoint(MuzzleLocal(g));
                Vector3 target = targetAc.Position;
                Vector3 delta = target - muzzle;
                float dist = delta.magnitude;
                if (dist < 0.01f)
                    return true;
                int count = Physics.RaycastNonAlloc(
                    muzzle, delta / dist, _losHits, dist, ~0, QueryTriggerInteraction.Ignore);
                Transform selfRoot = g.Root != null ? g.Root.transform : g.Transform;
                Transform targetRoot = targetAc.gameObject.transform;
                for (int i = 0; i < count; i++)
                {
                    Collider c = _losHits[i].collider;
                    if (c == null)
                        continue;
                    if (_losHits[i].distance >= dist - 0.05f)
                        continue;
                    Transform t = c.transform;
                    if (selfRoot != null && (t == selfRoot || t.IsChildOf(selfRoot)))
                        continue;
                    if (t == targetRoot || t.IsChildOf(targetRoot))
                        continue;
                    return false;
                }
                return true;
            }
            catch
            {
                return false;
            }
        }

        internal void ApplyDamage(int index, float damage, DamageType type, Vector3? position, int? playerId)
        {
            if (index < 0 || index >= _guns.Count || damage <= 0f)
                return;
            if (!_guns[index].Alive)
                return;
            if (!_unitsEnabled)
                return;
            int attackerId = playerId.HasValue ? playerId.Value : LocalPlayerId();
            if (IsAuthorityNow())
            {
                ApplyDamageLocal(index, damage, attackerId);
                return;
            }
            // Client: the host resolves all unit damage. Only report the hit.
            try
            {
                if (InstanceFinder.ClientManager != null && InstanceFinder.ClientManager.Started)
                {
                    Ac5UnitHitMsg msg = new Ac5UnitHitMsg();
                    msg.UnitIndex = (byte)index;
                    msg.Damage = damage;
                    msg.AttackerPlayerId = attackerId;
                    InstanceFinder.ClientManager.Broadcast<Ac5UnitHitMsg>(msg, Channel.Reliable);
                }
            }
            catch { }
        }

        private static int LocalPlayerId()
        {
            try
            {
                FlightSceneScript scene = FlightSceneScript.Instance;
                if (scene != null && scene.LocalPlayer != null && scene.LocalPlayer.NetworkPlayer != null)
                    return scene.LocalPlayer.NetworkPlayer.PlayerId;
            }
            catch { }
            return 0;
        }

        private static void EnsureSerializers()
        {
            Ac5UnitNet.EnsureSerializers();
        }

        private static void OnServerUnitHit(NetworkConnection conn, Ac5UnitHitMsg msg, Channel channel)
        {
            Ac5AAGunSystem sys = _instance;
            if (sys != null)
                sys.ApplyDamageLocal((int)msg.UnitIndex, msg.Damage, msg.AttackerPlayerId);
        }

        private static void OnServerUnitHello(NetworkConnection conn, Ac5UnitHelloMsg msg, Channel channel)
        {
            Ac5AAGunSystem sys = _instance;
            if (sys != null)
                sys.BroadcastSnapshot();
        }

        private static void OnServerCountermeasure(NetworkConnection conn, Ac5CountermeasureMsg msg, Channel channel)
        {
            Ac5AAGunSystem sys = _instance;
            if (sys != null)
                sys.UnlockMissilesOnPlayer(msg.PlayerId);
        }

        private static void OnClientUnitState(Ac5UnitStateMsg msg, Channel channel)
        {
            Ac5AAGunSystem sys = _instance;
            if (sys != null)
                sys.ApplyHostUnitState(msg);
        }

        private static void OnClientSnapshot(Ac5UnitSnapshotMsg msg, Channel channel)
        {
            Ac5AAGunSystem sys = _instance;
            if (sys != null)
                sys.ApplyHostSnapshot(msg);
        }

        private static void OnClientUnitFire(Ac5UnitFireMsg msg, Channel channel)
        {
            Ac5AAGunSystem sys = _instance;
            if (sys != null)
                sys.ClientUnitFired(msg);
        }

        private static void OnClientMissileLaunch(Ac5MissileLaunchMsg msg, Channel channel)
        {
            Ac5AAGunSystem sys = _instance;
            if (sys != null)
                sys.ClientMissileLaunched(msg);
        }

        private static void OnClientMissileEnd(Ac5MissileEndMsg msg, Channel channel)
        {
            Ac5AAGunSystem sys = _instance;
            if (sys != null)
                sys.ClientMissileEnded(msg);
        }

        private static void OnClientMissileUnlock(Ac5MissileUnlockMsg msg, Channel channel)
        {
            Ac5AAGunSystem sys = _instance;
            if (sys != null)
                sys.ClientMissileUnlocked(msg);
        }

        private static void OnClientUnitCredit(Ac5UnitCreditMsg msg, Channel channel)
        {
            if (msg.PlayerId == LocalPlayerId())
                Ac5KillFeed.Record(msg.UnitName);
        }

        private void EnsureNetworkHooks()
        {
            try
            {
                EnsureSerializers();
                Ac5KillFeed.EnsureSerializers();
                bool srv = InstanceFinder.IsServerStarted;
                if (srv && !_serverHooked)
                {
                    InstanceFinder.ServerManager.RegisterBroadcast<Ac5UnitHitMsg>(OnServerUnitHit);
                    InstanceFinder.ServerManager.RegisterBroadcast<Ac5UnitHelloMsg>(OnServerUnitHello);
                    InstanceFinder.ServerManager.RegisterBroadcast<Ac5CountermeasureMsg>(OnServerCountermeasure);
                    InstanceFinder.ServerManager.RegisterBroadcast<Ac5UnitKillMsg>(Ac5KillFeed.OnServerUnitKill);
                    _serverHooked = true;
                }
                else if (!srv)
                {
                    _serverHooked = false;
                }
                bool cli = InstanceFinder.ClientManager != null && InstanceFinder.ClientManager.Started;
                if (cli && !_clientHooked)
                {
                    InstanceFinder.ClientManager.RegisterBroadcast<Ac5UnitKillMsg>(Ac5KillFeed.OnClientUnitKill);
                    InstanceFinder.ClientManager.RegisterBroadcast<Ac5UnitStateMsg>(OnClientUnitState);
                    InstanceFinder.ClientManager.RegisterBroadcast<Ac5UnitSnapshotMsg>(OnClientSnapshot);
                    InstanceFinder.ClientManager.RegisterBroadcast<Ac5UnitFireMsg>(OnClientUnitFire);
                    InstanceFinder.ClientManager.RegisterBroadcast<Ac5MissileLaunchMsg>(OnClientMissileLaunch);
                    InstanceFinder.ClientManager.RegisterBroadcast<Ac5MissileEndMsg>(OnClientMissileEnd);
                    InstanceFinder.ClientManager.RegisterBroadcast<Ac5MissileUnlockMsg>(OnClientMissileUnlock);
                    InstanceFinder.ClientManager.RegisterBroadcast<Ac5UnitCreditMsg>(OnClientUnitCredit);
                    _clientHooked = true;
                }
                else if (!cli)
                {
                    _clientHooked = false;
                }
            }
            catch (Exception e)
            {
                if (!_warned)
                {
                    _warned = true;
                    Ac5TunnelPlugin.Log.LogWarning("[AC5Tunnel] AA gun network hook failed: " + e.Message);
                }
            }
        }

        private void ApplyDamageLocal(int index, float damage, int attackerId)
        {
            if (index < 0 || index >= _guns.Count || damage <= 0f)
                return;
            GunState g = _guns[index];
            if (!g.Alive)
                return;
            g.LastAttackerId = attackerId;
            if (g.IsPlane)
                g.Health = 0f;      // any hit destroys an enemy aircraft
            else
                g.Health -= damage;
            Ac5TunnelPlugin.Log.LogInfo(
                "[AC5Tunnel] " + Label(g) + " took " + damage.ToString("F0") +
                " damage, hp=" + Mathf.Max(0f, g.Health).ToString("F0"));
            if (g.Health <= 0f)
                Kill(g);
        }

        private void Kill(GunState g)
        {
            g.Alive = false;
            g.Health = 0f;
            g.Aiming = false;
            g.TargetAircraft = null;
            float respawn = g.IsPlane ? EnemyRespawnSeconds : RespawnSeconds;
            g.RespawnAt = Time.time + respawn;
            if (g.Target != null)
            {
                g.Target.MarkAsDead();
                try
                {
                    if (_registry != null)
                        _registry.UnregisterTarget(g.Target);
                }
                catch { }
                g.Target = null;
            }
            if (g.IsPlane)
            {
                // Shot down: no instant explosion. Disable the track mover and
                // let Ac5EnemyPlaneCrash do a smoking barrel-roll dive into
                // the tunnel floor, where OnPlaneImpacted blows it up.
                // Any hit destroys an SU-47, so send the kill message right
                // here (the moment it is hit) instead of waiting for the
                // crash dive to reach the floor.
                NotifyKill(g);
                if (g.Mover != null)
                    g.Mover.Stop();
                try
                {
                    if (g.Crash != null)
                        g.Crash.Begin(this, g.Index);
                    else
                    {
                        if (g.Root != null)
                            g.Root.SetActive(false);
                        SpawnDestroyExplosion(g.Transform, 6f);
                    }
                }
                catch (Exception e)
                {
                    Ac5TunnelPlugin.Log.LogWarning("[AC5Tunnel] crash start failed: " + e.Message);
                    if (g.Root != null)
                        g.Root.SetActive(false);
                    SpawnDestroyExplosion(g.Transform, 6f);
                }
                Ac5TunnelPlugin.Log.LogInfo("[AC5Tunnel] " + Label(g) + " hit, entering crash dive, respawn in " + respawn + "s");
                return;
            }
            if (g.Root != null)
                g.Root.SetActive(false);
            SpawnDestroyExplosion(g.Transform, 4f);
            NotifyKill(g);
            Ac5TunnelPlugin.Log.LogInfo("[AC5Tunnel] " + Label(g) + " destroyed, respawn in " + respawn + "s");
        }

        // Called by Ac5EnemyPlaneCrash when the diving SU-47 hits the floor.
        internal void OnPlaneImpacted(int index)
        {
            if (index < 0 || index >= _guns.Count)
                return;
            GunState g = _guns[index];
            if (!g.IsPlane)
                return;
            try
            {
                FlightSceneScript sc = FlightSceneScript.Instance;
                if (sc != null && sc.LocalPlayer != null && sc.LocalPlayer.Aircraft != null && g.Transform != null &&
                    Vector3.Distance(g.Transform.position, sc.LocalPlayer.Aircraft.Position) <= 25f)
                    Ac5KillFeed.Record(g.DisplayName);
            }
            catch { }
            if (g.Transform != null)
                SpawnDestroyExplosion(g.Transform, 6f);
            if (g.Root != null)
                g.Root.SetActive(false);
            Ac5TunnelPlugin.Log.LogInfo("[AC5Tunnel] " + Label(g) + " crashed into the floor and exploded");
        }

        // Original-SP2 style kill notification:
        //   "<victim> was <random original verb> by <killer>" 
        // sent with FlightSceneNetwork.BroadcastMessageToAllClients, exactly
        // like NetworkAircraftScript does for player kills in multiplayer.
        // Single-player falls back to FlightUI.ShowMessage (no network).
        // Only the killer's own client broadcasts (or the host when the
        // attacker id is unknown), so the message is not duplicated.
        private static readonly string[] KillVerbs = new string[]
        {
            "killed", "wasted", "obliterated", "smashed", "owned", "embarrassed", "made dead", "crushed", "demolished", "ended",
            "stomped", "annihilated", "erased", "terminated", "neutralized", "zapped", "dispatched", "wrecked", "vaporized", "pummeled",
            "flattened", "destroyed", "atomized", "smoked", "dusted", "shattered", "thrashed", "overpowered", "deleted", "dominated",
            "absolutely wrecked", "clobbered", "yeeted", "fragged"
        };

        private static void NotifyKill(GunState g)
        {
            // Only the host decides kills; clients follow the host state and
            // must not broadcast a second message.
            if (!IsAuthorityNow())
                return;
            try
            {
                FlightSceneScript scene = FlightSceneScript.Instance;
                if (scene == null)
                    return;
                string victim = string.IsNullOrEmpty(g.DisplayName) ? (g.IsPlane ? "F-22A" : "AA Gun") : g.DisplayName;
                string killerName = null;
                if (g.LastAttackerId >= 0)
                {
                    FlightScenePlayer killer = scene.GetPlayer(g.LastAttackerId);
                    if (killer != null && killer.NetworkPlayer != null)
                        killerName = killer.NetworkPlayer.Name;
                }
                string message;
                if (!string.IsNullOrEmpty(killerName))
                    message = victim + " was " + PickKillVerb() + " by " + killerName;
                else
                    message = victim + " was destroyed";
                bool cli = InstanceFinder.ClientManager != null && InstanceFinder.ClientManager.Started;
                bool srv = InstanceFinder.IsServerStarted;
                if (!cli && !srv)
                {
                    // Single player: same message, shown with the game's own toast.
                    if (scene.FlightUI != null)
                        scene.FlightUI.ShowMessage(message);
                    return;
                }
                // Only the server/host announces the kill to everyone, so the
                // message is broadcast exactly once regardless of who hit it.
                if (srv)
                {
                    if (scene.FlightSceneNetwork != null)
                        scene.FlightSceneNetwork.BroadcastMessageToAllClients(message);
                }
            }
            catch { }
        }

        internal static string PickKillVerb()
        {
            return KillVerbs[UnityEngine.Random.Range(0, KillVerbs.Length)];
        }

        // Killed AA guns play the game's round volumetric explosion (the same
        // MissileExplosion fireball used for missile hits / AA missiles).
        // Spawned locally on every client; the kill itself is already synced
        // through the host's unit state, so no extra network message is needed.
        private void SpawnDestroyExplosion(Transform t, float scale)
        {
            if (t == null)
                return;
            try
            {
                FlightSceneScript scene = FlightSceneScript.Instance;
                if (scene == null || scene.FlightSceneNetwork == null)
                    return;
                CreateExplosionInfo info = new CreateExplosionInfo();
                info.ExplosionPrefabName = "MissileExplosion";
                info.ExplosionScale = scale;
                info.GlobalPosition = Utility.ConvertFloatingOriginToAbsolutePosition(t.position);
                info.BlastDirection = Vector3.up;
                info.ImpactDirection = null;
                info.ImpactType = ExplosiveWeaponImpactType.Structure;
                info.AttackerPlayerId = null;
                // 0.13.40: immediate audible explosion (the prefab's own
                // distance-delayed sound can be scheduled after its 6 s
                // lifetime, leaving far crashes silent).
                Ac5ExplosionAudio.Spawn(scene, info, t.position);
            }
            catch (Exception e)
            {
                Ac5TunnelPlugin.Log.LogWarning("[AC5Tunnel] AA gun explosion effect failed: " + e.Message);
            }
        }

        private void Respawn(GunState g, TargetRegistry registry)
        {
            // Host / single player: pick the type and name for the new life.
            RollKind(g);
            string name = Ac5RandomNames.Pick(g.IsPlane ? "F-22A" : (g.IsSam ? "SAM" : "AA Gun"));
            ApplyRespawn(g, registry, name);
        }

        // Client side: the host decided the new life's name (and type, which is
        // applied before this call). Never roll a local name/kind here.
        private void RespawnFromHost(GunState g, TargetRegistry registry, string hostName)
        {
            ApplyRespawn(g, registry, string.IsNullOrEmpty(hostName) ? g.DisplayName : hostName);
        }

        private void ApplyRespawn(GunState g, TargetRegistry registry, string name)
        {
            g.Alive = true;
            g.Health = g.IsPlane ? 1f : MaxHealth;
            g.Aiming = false;
            g.LastAttackerId = -1;
            g.DisplayName = name;
            g.NextMissileAt = Time.time + 2.0f;
            g.NextVolleyAt = Time.time + 1.5f + g.Index * 0.3f;
            if (g.IsPlane)
            {
                g.EvadeUntil = 0f;
                if (g.Crash != null)
                    g.Crash.Cancel();
                if (g.Mover != null)
                    g.Mover.ResetToStart();
            }
            if (g.Transform != null)
                g.LocalPosition = g.Transform.localPosition;
            if (g.Root != null)
                g.Root.SetActive(true);
            if (g.Target == null && g.Transform != null)
            {
                g.Target = MakeTarget(g);
                if (registry != null)
                    registry.RegisterTarget(g.Target);
            }
            Ac5TunnelPlugin.Log.LogInfo("[AC5Tunnel] " + Label(g) + " respawned");
        }

        private static float SolveIntercept(Vector3 d, Vector3 v, float bulletSpeed)
        {
            // Solve |d + v*t| = bulletSpeed*t for the smallest positive t.
            float a = Vector3.Dot(v, v) - bulletSpeed * bulletSpeed;
            float b = 2f * Vector3.Dot(d, v);
            float c = Vector3.Dot(d, d);
            float fallback = Mathf.Sqrt(c) / bulletSpeed;
            if (Mathf.Abs(a) < 1e-4f || c < 1e-4f)
                return fallback;
            float disc = b * b - 4f * a * c;
            if (disc < 0f)
                return fallback;
            float sq = Mathf.Sqrt(disc);
            float t1 = (-b - sq) / (2f * a);
            float t2 = (-b + sq) / (2f * a);
            float best = float.MaxValue;
            if (t1 > 0f && t1 < best)
                best = t1;
            if (t2 > 0f && t2 < best)
                best = t2;
            if (best == float.MaxValue || best > 30f)
                return fallback;
            return best;
        }

        private void EnsureCapacity(int n)
        {
            if (n <= _candAc.Length)
                return;
            int cap = _candAc.Length * 2;
            while (cap < n)
                cap *= 2;
            AircraftScript[] na = new AircraftScript[cap];
            Vector3[] np = new Vector3[cap];
            Vector3[] nv = new Vector3[cap];
            bool[] nl = new bool[cap];
            Array.Copy(_candAc, na, _candAc.Length);
            Array.Copy(_candPos, np, _candPos.Length);
            Array.Copy(_candVel, nv, _candVel.Length);
            Array.Copy(_candLocal, nl, _candLocal.Length);
            _candAc = na; _candPos = np; _candVel = nv; _candLocal = nl;
        }

        private void CollectCandidates(FlightSceneScript scene)
        {
            _candCount = 0;
            IReadOnlyList<FlightScenePlayer> players = scene.AllPlayers;
            if (players == null)
                return;
            for (int i = 0; i < players.Count; i++)
            {
                FlightScenePlayer p = players[i];
                if (p == null || p.NetworkPlayer == null || p.NetworkPlayer.IsNPC)
                    continue;
                AircraftScript ac = p.Aircraft;
                if (ac == null || ac.gameObject == null || !ac.gameObject.activeInHierarchy || ac.CriticallyDamaged)
                    continue;
                if (ac.Velocity.magnitude <= MinTargetSpeed)
                    continue;
                EnsureCapacity(_candCount + 1);
                _candAc[_candCount] = ac;
                _candPos[_candCount] = transform.InverseTransformPoint(ac.Position);
                _candVel[_candCount] = transform.InverseTransformDirection(ac.Velocity);
                _candLocal[_candCount] = ReferenceEquals(p, scene.LocalPlayer);
                _candCount++;
            }
        }

        private bool TargetStillValid(GunState g)
        {
            AircraftScript ac = g.TargetAircraft;
            return ac != null && ac.gameObject != null && ac.gameObject.activeInHierarchy &&
                   !ac.CriticallyDamaged && ac.Velocity.magnitude > MinTargetSpeed;
        }

        private void FireRound(GunState g)
        {
            if (!IsAuthorityNow() || _damagePool == null)
                return;
            Vector3 spawn = transform.TransformPoint(MuzzleLocal(g));
            Vector3 aimWorld = transform.TransformPoint(g.AimLocal);
            Vector3 dir = aimWorld - spawn;
            if (dir.sqrMagnitude < 0.0001f)
                return;
            dir.Normalize();
            spawn += dir * 2.5f;
            Vector3 velocity = dir * BulletSpeed + UnityEngine.Random.insideUnitSphere * 0.8f;
            // The host fires the real (damaging) rounds. Against a client's
            // aircraft the game's own BulletPoolManager damage path routes the
            // hit to that aircraft's owner (NetworkAircraftScript.DamagePart).
            _damagePool.CreateBullet(spawn, velocity, velocity.normalized);

            int targetPid = PlayerIdOf(g.TargetAircraft);
            // Single player (and the host's own aircraft): the local player is
            // the target; credit it regardless of whether it has a player id.
            if (g.TargetIsLocal)
                Ac5KillFeed.Record(g.DisplayName);
            if (targetPid < 0)
                return;
            try
            {
                if (InstanceFinder.IsServerStarted && InstanceFinder.ServerManager != null)
                {
                    // Tracer + (throttled) kill credit for the target's client.
                    Ac5UnitFireMsg fire = new Ac5UnitFireMsg();
                    fire.UnitIndex = (byte)g.Index;
                    fire.TargetPlayerId = targetPid;
                    fire.AimWorld = aimWorld;
                    InstanceFinder.ServerManager.Broadcast<Ac5UnitFireMsg>(fire, true, Channel.Unreliable);
                    if (Time.time >= g.NextCreditAt)
                    {
                        g.NextCreditAt = Time.time + 0.5f;
                        Ac5UnitCreditMsg credit = new Ac5UnitCreditMsg();
                        credit.PlayerId = targetPid;
                        credit.UnitName = g.DisplayName;
                        InstanceFinder.ServerManager.Broadcast<Ac5UnitCreditMsg>(credit, true, Channel.Reliable);
                    }
                }
            }
            catch { }
            if (targetPid == LocalPlayerId())
                Ac5KillFeed.Record(g.DisplayName);
        }

        private float _perfMsSum;
        private int _perfCalls;
        private float _nextPerfAt;

        // 0.13.30: lightweight timing around the whole unit system Update
        // (temporary diagnostic; gated by [Diagnostics] PerfLog).
        private void Update()
        {
            float t0 = Time.realtimeSinceStartup;
            try { UpdateInner(); }
            finally
            {
                _perfMsSum += (Time.realtimeSinceStartup - t0) * 1000f;
                _perfCalls++;
                if (Time.unscaledTime >= _nextPerfAt)
                {
                    _nextPerfAt = Time.unscaledTime + 5f;
                    if (_perfCalls > 0 && Ac5Params.B("Diagnostics", "PerfLog", true))
                        Ac5TunnelPlugin.Log.LogInfo("[AC5Tunnel] units perf: avg=" +
                            (_perfMsSum / _perfCalls).ToString("0.000") + "ms calls=" + _perfCalls +
                            " units=" + _guns.Count + " missiles=" + _missiles.Count +
                            " enabled=" + _unitsEnabled);
                    _perfMsSum = 0f; _perfCalls = 0;
                }
            }
        }

        private void UpdateInner()
        {
            try
            {
                EnsureNetworkHooks();
                FlightSceneScript scene = FlightSceneScript.Instance;
                if (scene == null || _guns.Count == 0)
                    return;
                float now = Time.time;
                bool authority = IsAuthorityNow();
                if (!_unitsEnabled)
                {
                    if (authority)
                        return;
                    ClientLocalHide(true);
                    return;
                }
                if (!authority)
                {
                    // Client: only display the host's units + visual tracers /
                    // mirrored missiles. No targeting, no firing, no respawns.
                    ClientLocalHide(false);
                    UpdateClient(scene, now);
                    return;
                }
                TargetRegistry registry = scene.TargetRegistry;
                if (registry == null)
                    return;
                _registry = registry;

                if (_damagePool == null && BulletPoolManager.Instance != null)
                {
                    BulletData data = new BulletData();
                    data.Damage = 30f;
                    data.Lifetime = BulletLifetime;
                    _damagePool = BulletPoolManager.Instance.CreatePool(data);
                }
                CollectCandidates(scene);
                UpdatePlaneLaneChoice(scene, now);
                for (int i = 0; i < _guns.Count; i++)
                {
                    GunState g = _guns[i];
                    if (!g.Alive)
                    {
                        if (now >= g.RespawnAt && g.Transform != null)
                            Respawn(g, registry);
                        continue;
                    }
                    if (g.IsPlane && g.Transform != null)
                        g.LocalPosition = transform.InverseTransformPoint(g.Transform.position);
            if (g.Target == null && g.Transform != null)
            {
                g.Target = MakeTarget(g);
                if (registry != null)
                    registry.RegisterTarget(g.Target);
            }
                    if (g.NextVolleyAt <= 0f)
                        g.NextVolleyAt = now + 1.0f + g.Index * 0.4f;

                    if (now >= g.NextVolleyAt)
                    {
                        g.NextVolleyAt = now + VolleyInterval;
                        g.Aiming = false;
                        g.TargetAircraft = null;
                        int best = -1;
                        float bestRange = MaxEngagementRange;
                        Vector3 bestAim = Vector3.zero;
                        float bestLead = 0f;
                        Vector3 muzzle = MuzzleLocal(g);
                        for (int c = 0; c < _candCount; c++)
                        {
                            Vector3 d = _candPos[c] - muzzle;
                            float t = SolveIntercept(d, _candVel[c], BulletSpeed);
                            Vector3 aim = _candPos[c] + _candVel[c] * t;
                            if (!WithinFiringArc(g, aim - muzzle))
                                continue;
                            float range = Vector3.Distance(muzzle, aim);
                            if (range <= bestRange && HasLineOfSight(g, _candAc[c]))
                            {
                                best = c;
                                bestRange = range;
                                bestAim = aim;
                                bestLead = t;
                            }
                        }
                        if (best >= 0)
                        {
                            g.AimLocal = bestAim;
                            g.Aiming = true;
                            g.TargetAircraft = _candAc[best];
                            g.TargetIsLocal = _candLocal[best];
                            if (g.BurstEndAt <= 0f)
                                g.NextRoundAt = now;
                            g.BurstEndAt = 1f;
                            FaceFiringDirection(g);
                            Ac5TunnelPlugin.Log.LogInfo(
                                "[AC5Tunnel] " + Label(g) + " locked aim point, range=" +
                                bestRange.ToString("F0") + "m, lead=" + bestLead.ToString("F2") +
                                "s, local=" + (g.TargetIsLocal ? "1" : "0"));
                            TryLaunchMissile(g, best, bestAim, now);
                        }
                    }

                    if (g.Aiming)
                    {
                        if (!TargetStillValid(g))
                        {
                            g.Aiming = false;
                        }
                        else if (!WithinFiringArc(g, g.AimLocal - MuzzleLocal(g)))
                        {
                            g.Aiming = false;
                        }
                        else if (!HasLineOfSight(g, g.TargetAircraft))
                        {
                            g.Aiming = false;
                        }
                        else if (!g.IsSam)
                        {
                            if (g.NextRoundAt < now - 0.5f)
                                g.NextRoundAt = now;
                            while (now >= g.NextRoundAt)
                            {
                                FireRound(g);
                                g.NextRoundAt += BurstInterval;
                            }
                        }
                        if (g.Aiming)
                            FaceFiringDirection(g);
                    }
                }
                UpdateMissiles(now);
                UpdateIncomingMissileWarning(scene);
                UpdateHostUnitState(now);
                if (now >= _nextSnapshotAt)
                {
                    _nextSnapshotAt = now + 2f;
                    BroadcastSnapshot();
                }
            }
            catch (Exception e)
            {
                if (!_warned)
                {
                    _warned = true;
                    Ac5TunnelPlugin.Log.LogWarning("[AC5Tunnel] AA gun update failed: " + e.Message);
                }
            }
        }

        // Drives the game's own missile-lock HUD warning for the LOCAL player.
        // Enemy missiles are custom objects, so nothing in the game's seeker
        // code calls Target.Alert() for them; we feed TargetingSystem.Alert:
        //   distance > 1200 m  -> Acquiring ("WARNING" + warning tone)
        //   distance <= 1200 m -> Locked    ("LOCKED"  + lock tone)
        // Called every frame while a missile targets the local aircraft; the
        // warning decays by itself (0.5 s) once no missile is incoming.
        private void UpdateIncomingMissileWarning(FlightSceneScript scene)
        {
            try
            {
                if (scene == null || scene.LocalPlayer == null)
                    return;
                AircraftScript local = scene.LocalPlayer.Aircraft;
                if (local == null || local.TargetingSystem == null)
                    return;
                float minDist = float.MaxValue;
                if (IsAuthorityNow())
                {
                    for (int i = 0; i < _missiles.Count; i++)
                    {
                        MissileRuntime m = _missiles[i];
                        if (m.TargetAircraft != local || m.Transform == null)
                            continue;
                        float d = Vector3.Distance(m.Transform.position, local.Position);
                        if (d < minDist)
                            minDist = d;
                    }
                }
                else
                {
                    int localId = LocalPlayerId();
                    for (int i = 0; i < _mirrorMissiles.Count; i++)
                    {
                        MirrorMissile m = _mirrorMissiles[i];
                        if (m.TargetPlayerId != localId || m.Transform == null)
                            continue;
                        float d = Vector3.Distance(m.Transform.position, local.Position);
                        if (d < minDist)
                            minDist = d;
                    }
                }
                if (minDist == float.MaxValue)
                    return;
                local.TargetingSystem.Alert(minDist <= 1200f);
            }
            catch { }
        }

        // ---- client side: display host state, visual tracers, mirror missiles --
        private void UpdateClient(FlightSceneScript scene, float now)
        {
            TargetRegistry registry = scene.TargetRegistry;
            if (registry != null)
                _registry = registry;
            for (int i = 0; i < _guns.Count; i++)
            {
                GunState g = _guns[i];
                if (!g.Alive || g.Transform == null)
                    continue;
                if (registry != null && g.Target == null)
                {
                    g.Target = MakeTarget(g);
                    registry.RegisterTarget(g.Target);
                }
            }
            UpdateMirrorMissiles(now);
            UpdateIncomingMissileWarning(scene);
            UpdateClientCountermeasures(scene);
            if (now >= _nextHelloAt)
            {
                _nextHelloAt = now + 2.0f;
                SendHello();
            }
        }

        private void SendHello()
        {
            try
            {
                if (InstanceFinder.ClientManager == null || !InstanceFinder.ClientManager.Started)
                    return;
                Ac5UnitHelloMsg hello = new Ac5UnitHelloMsg();
                hello.PlayerId = LocalPlayerId();
                InstanceFinder.ClientManager.Broadcast<Ac5UnitHelloMsg>(hello, Channel.Reliable);
            }
            catch { }
        }

        // Local-only hide/show for a client that used the units toggle. The
        // host keeps simulating; this client just does not show its units.
        private void ClientLocalHide(bool hide)
        {
            if (_clientHidden == hide)
                return;
            _clientHidden = hide;
            if (hide)
            {
                for (int i = 0; i < _guns.Count; i++)
                {
                    GunState g = _guns[i];
                    if (g.Target != null)
                    {
                        try
                        {
                            if (_registry != null)
                                _registry.UnregisterTarget(g.Target);
                        }
                        catch { }
                        g.Target = null;
                    }
                    if (g.Root != null)
                        g.Root.SetActive(false);
                }
                ClearMirrorMissiles();
            }
            else
            {
                for (int i = 0; i < _guns.Count; i++)
                {
                    GunState g = _guns[i];
                    if (g.Root != null)
                        g.Root.SetActive(g.Alive);
                }
            }
        }

        private void ClearMirrorMissiles()
        {
            for (int i = 0; i < _mirrorMissiles.Count; i++)
            {
                MirrorMissile m = _mirrorMissiles[i];
                if (m.Smoke != null)
                    Ac5SmokeFx.Release(m.Smoke, transform, 0f, true);
                if (m.Go != null)
                    UnityEngine.Object.Destroy(m.Go);
            }
            _mirrorMissiles.Clear();
        }

        private static AircraftScript FindRemoteAircraft(FlightSceneScript scene)
        {
            try
            {
                IReadOnlyList<FlightScenePlayer> players = scene.AllPlayers;
                if (players == null)
                    return null;
                for (int i = 0; i < players.Count; i++)
                {
                    FlightScenePlayer p = players[i];
                    if (p == null || ReferenceEquals(p, scene.LocalPlayer) || p.Aircraft == null)
                        continue;
                    if (p.NetworkPlayer != null && p.NetworkPlayer.IsNPC)
                        continue;
                    if (p.Aircraft.RemoteAircraft)
                        return p.Aircraft;
                }
            }
            catch { }
            return null;
        }

        // Host -> client: draw a tracer for the unit's real (host-simulated)
        // round when it is aimed at this client's own aircraft.
        private void ClientUnitFired(Ac5UnitFireMsg msg)
        {
            try
            {
                if (IsAuthorityNow())
                    return;
                if (!_unitsEnabled)
                    return;
                if (msg.TargetPlayerId < 0 || msg.TargetPlayerId != LocalPlayerId())
                    return;
                if (msg.UnitIndex >= _guns.Count || BulletPoolManager.Instance == null)
                    return;
                FlightSceneScript scene = FlightSceneScript.Instance;
                if (scene == null || scene.LocalPlayer == null)
                    return;
                if (_visualPool == null)
                {
                    AircraftScript remote = FindRemoteAircraft(scene);
                    if (remote != null)
                    {
                        // Owner is a remote aircraft => RemoteBullet == true =>
                        // pure visual tracer (never damages locally).
                        _visualPool = BulletPoolManager.Instance.CreatePool(
                            new BulletData(remote, false, BulletLifetime,
                                GunData.DefaultTracerColor, Vector3.one, 30f, 10f));
                    }
                    else
                    {
                        BulletData vd = new BulletData();
                        vd.Damage = 0f;
                        vd.ImpactForce = 0f;
                        vd.Lifetime = BulletLifetime;
                        _visualPool = BulletPoolManager.Instance.CreatePool(vd);
                    }
                }
                if (_visualPool == null)
                    return;
                GunState g = _guns[(int)msg.UnitIndex];
                if (g == null || g.Transform == null)
                    return;
                Vector3 spawn = transform.TransformPoint(MuzzleLocal(g));
                Vector3 dir = msg.AimWorld - spawn;
                if (dir.sqrMagnitude < 0.0001f)
                    return;
                dir.Normalize();
                spawn += dir * 2.5f;
                Vector3 velocity = dir * BulletSpeed + UnityEngine.Random.insideUnitSphere * 0.8f;
                _visualPool.CreateBullet(spawn, velocity, velocity.normalized);
            }
            catch { }
        }

        private void ClientMissileLaunched(Ac5MissileLaunchMsg msg)
        {
            try
            {
                if (IsAuthorityNow() || _missileMesh == null || _missileMat == null)
                    return;
                if (!_unitsEnabled)
                    return;
                for (int i = 0; i < _mirrorMissiles.Count; i++)
                {
                    if (_mirrorMissiles[i].Id == msg.Id)
                        return;
                }
                GameObject go = new GameObject("AC5 Mirror Missile");
                go.layer = 20;
                go.transform.SetParent(transform, true);
                go.transform.position = msg.Spawn;
                go.transform.rotation = Quaternion.LookRotation(msg.Dir, Vector3.up);
                MeshFilter mf = go.AddComponent<MeshFilter>();
                mf.sharedMesh = _missileMesh;
                MeshRenderer mr = go.AddComponent<MeshRenderer>();
                mr.sharedMaterial = _missileMat;
                mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                mr.receiveShadows = false;
                mr.lightProbeUsage = UnityEngine.Rendering.LightProbeUsage.Off;
                mr.reflectionProbeUsage = UnityEngine.Rendering.ReflectionProbeUsage.Off;
                MirrorMissile m = new MirrorMissile();
                m.Id = msg.Id;
                m.Go = go;
                m.Transform = go.transform;
                m.Dir = msg.Dir;
                m.Aim = msg.Aim;
                m.TargetPlayerId = msg.TargetPlayerId;
                try
                {
                    FlightSceneScript scene = FlightSceneScript.Instance;
                    if (scene != null && msg.TargetPlayerId >= 0)
                    {
                        FlightScenePlayer tp = scene.GetPlayer(msg.TargetPlayerId);
                        m.TargetAircraft = tp != null ? tp.Aircraft : null;
                    }
                }
                catch { }
                m.Fuse = msg.Fuse;
                m.Born = Time.time;
                // Bright grey exhaust trail, identical to the host's missile.
                m.Smoke = Ac5SmokeFx.CreateTrail(go.transform, 85f, 2.6f, 0.85f, 3f, 0.5f,
                    new Color(0.92f, 0.92f, 0.92f, 0.86f), 2.4f, -0.01f);
                _mirrorMissiles.Add(m);
            }
            catch { }
        }

        private void UpdateMirrorMissiles(float now)
        {
            if (_mirrorMissiles.Count == 0)
                return;
            float dt = Time.deltaTime;
            if (dt > 0.05f)
                dt = 0.05f;
            for (int i = _mirrorMissiles.Count - 1; i >= 0; i--)
            {
                MirrorMissile m = _mirrorMissiles[i];
                if (m.Transform == null)
                {
                    _mirrorMissiles.RemoveAt(i);
                    continue;
                }
                Vector3 prev = m.Transform.position;
                float step = MissileSpeed * dt;
                // Mirror the host's 15 deg/s position-tracking homing so the
                // visible missile follows the same curved path. The target is
                // resolved from TargetPlayerId at launch; unlock (counter-
                // measures) or a missing target leaves it flying straight.
                AircraftScript homingTarget = m.TargetAircraft;
                if (homingTarget != null && homingTarget.gameObject != null &&
                    homingTarget.gameObject.activeInHierarchy)
                {
                    Vector3 toTarget = homingTarget.Position - prev;
                    if (toTarget.sqrMagnitude > 0.0001f)
                    {
                        Vector3 desired = toTarget.normalized;
                        Vector3 turned = Vector3.RotateTowards(
                            m.Dir, desired,
                            MissileTurnRateDegPerSec * Mathf.Deg2Rad * dt, 0f);
                        if (turned.sqrMagnitude > 0.0001f)
                            m.Dir = turned.normalized;
                    }
                }
                Vector3 pos = prev + m.Dir * step;
                m.Transform.position = pos;
                m.Transform.rotation = Quaternion.LookRotation(m.Dir, Vector3.up);
                // The host owns the real missile and sends End when it hits
                // something or expires. A mirror has no collision, so it keeps
                // flying straight until End / unlock / a lifetime fallback.
                if (now - m.Born <= MissileLifetime + 2f)
                    continue;
                if (m.Smoke != null)
                    Ac5SmokeFx.Release(m.Smoke, transform, 1.4f, false);
                if (m.Go != null)
                    UnityEngine.Object.Destroy(m.Go);
                _mirrorMissiles.RemoveAt(i);
            }
        }

        // End message only removes the mirror; the explosion visual (and the
        // damage to the victim's own aircraft) arrives through the game's own
        // networked explosion relay, so nothing is applied twice.
        private void ClientMissileEnded(Ac5MissileEndMsg msg)
        {
            for (int i = 0; i < _mirrorMissiles.Count; i++)
            {
                MirrorMissile m = _mirrorMissiles[i];
                if (m.Id != msg.Id)
                    continue;
                if (m.Smoke != null)
                    Ac5SmokeFx.Release(m.Smoke, transform, 1.4f, false);
                if (m.Go != null)
                    UnityEngine.Object.Destroy(m.Go);
                _mirrorMissiles.RemoveAt(i);
                return;
            }
        }

        // Host -> all: these missiles just lost lock on this target because
        // the target dispensed countermeasures. Mirrors stop homing and keep
        // flying straight on their current direction (the host's real missiles
        // do the same), and the incoming warning for that target is cleared.
        private void ClientMissileUnlocked(Ac5MissileUnlockMsg msg)
        {
            for (int i = 0; i < _mirrorMissiles.Count; i++)
            {
                MirrorMissile m = _mirrorMissiles[i];
                if (m.TargetPlayerId != msg.PlayerId)
                    continue;
                m.TargetPlayerId = 0;
                m.TargetAircraft = null;
            }
        }

        private void UpdateClientCountermeasures(FlightSceneScript scene)
        {
            try
            {
                if (scene.LocalPlayer == null)
                    return;
                AircraftScript local = scene.LocalPlayer.Aircraft;
                if (local == null)
                    return;
                if (!ReferenceEquals(local, _counterAircraft))
                {
                    _counterAircraft = local;
                    _lastCounterAmmo = -1;
                }
                CounterMeasureDispenserScript[] ds = local.GetComponentsInChildren<CounterMeasureDispenserScript>(true);
                int ammo = SumCountermeasureAmmo(ds);
                if (_lastCounterAmmo >= 0 && ammo < _lastCounterAmmo)
                {
                    int localId = LocalPlayerId();
                    // The host will break lock on our aircraft; stop the lock
                    // warning on the mirrored missiles right away.
                    for (int i = 0; i < _mirrorMissiles.Count; i++)
                    {
                        if (_mirrorMissiles[i].TargetPlayerId == localId)
                        {
                            _mirrorMissiles[i].TargetPlayerId = 0;
                            _mirrorMissiles[i].TargetAircraft = null;
                        }
                    }
                    if (InstanceFinder.ClientManager != null && InstanceFinder.ClientManager.Started)
                    {
                        Ac5CountermeasureMsg cm = new Ac5CountermeasureMsg();
                        cm.PlayerId = localId;
                        InstanceFinder.ClientManager.Broadcast<Ac5CountermeasureMsg>(cm, Channel.Reliable);
                    }
                }
                _lastCounterAmmo = ammo;
            }
            catch { }
        }

        private void UnlockMissilesOnPlayer(int playerId)
        {
            if (!IsAuthorityNow() || playerId < 0)
                return;
            try
            {
                FlightSceneScript scene = FlightSceneScript.Instance;
                if (scene == null)
                    return;
                FlightScenePlayer p = scene.GetPlayer(playerId);
                if (p == null || p.Aircraft == null)
                    return;
                AircraftScript ac = p.Aircraft;
                bool anyUnlocked = false;
                for (int i = 0; i < _missiles.Count; i++)
                {
                    if (_missiles[i].TargetAircraft == ac)
                    {
                        _missiles[i].TargetAircraft = null;
                        anyUnlocked = true;
                        Ac5TunnelPlugin.Log.LogInfo("[AC5Tunnel] missile lost lock: target dispensed countermeasures (net)");
                    }
                }
                if (anyUnlocked && InstanceFinder.IsServerStarted && InstanceFinder.ServerManager != null)
                {
                    Ac5MissileUnlockMsg unlock = new Ac5MissileUnlockMsg();
                    unlock.PlayerId = playerId;
                    InstanceFinder.ServerManager.Broadcast<Ac5MissileUnlockMsg>(unlock, true, Channel.Reliable);
                }
            }
            catch { }
        }

        // 0.13.48: host-side lane-change decision for the enemy planes in the
        // long straight gallery (z -32256..-8192, two lanes separated by the
        // alternating centre divider walls). A plane goes to the west lane
        // when a player is on its tail (behind it inside a cone), has it as
        // the targeting-system target, or a fired player missile is homing on
        // it. The move itself (safe open-cell window, smooth lateral shift) is
        // done by Ac5EnemyPlaneMover; the shift is synced to clients.
        private void UpdatePlaneLaneChoice(FlightSceneScript scene, float now)
        {
            if (!Ac5Params.B("Enemies", "LaneChangeEnabled", true))
            {
                for (int i = 0; i < _guns.Count; i++)
                {
                    GunState g = _guns[i];
                    if (g.IsPlane && g.Mover != null)
                    {
                        g.Mover.SetLaneTarget(0f);
                        g.EvadeUntil = 0f;
                    }
                }
                return;
            }
            if (now < _nextEvadeCheckAt)
                return;
            _nextEvadeCheckAt = now + 0.12f;
            MissileScript[] missiles = null;
            try
            {
                missiles = UnityEngine.Object.FindObjectsByType<MissileScript>(FindObjectsSortMode.None);
            }
            catch { missiles = null; }
            float tailRange = Mathf.Max(100f, Ac5Params.F("Enemies", "LaneTailRange", 1100f));
            float tailCos = Mathf.Cos(Mathf.Clamp(Ac5Params.F("Enemies", "LaneTailCone", 20f), 1f, 80f) * Mathf.Deg2Rad);
            float hold = Mathf.Max(0.5f, Ac5Params.F("Enemies", "LaneEvadeHold", 4f));
            float separation = Mathf.Abs(Ac5Params.F("Enemies", "LaneSeparation", 219.3f));
            for (int i = 0; i < _guns.Count; i++)
            {
                GunState g = _guns[i];
                if (!g.IsPlane || g.Mover == null || g.Transform == null || !g.Alive ||
                    g.Mover.IsStopped || (g.Crash != null && g.Crash.IsActive))
                    continue;
                bool threatened = false;
                try
                {
                    Vector3 pos = g.Transform.position;
                    Vector3 fwd = g.Transform.forward;
                    for (int c = 0; c < _candCount && !threatened; c++)
                    {
                        AircraftScript ac = _candAc[c];
                        if (ac == null)
                            continue;
                        // ac.Position and the unit transform are both in the
                        // current floating-origin frame (same as the aim code).
                        Vector3 rel = ac.Position - pos;
                        float d = rel.magnitude;
                        if (d > 0.01f && d < tailRange &&
                            Vector3.Dot(fwd, rel) / d < -tailCos)
                        {
                            threatened = true;   // a player is on this plane's tail
                            break;
                        }
                        TargetingSystem ts = ac.TargetingSystem;
                        if (ts != null && g.Target != null && ReferenceEquals(ts.CurrentTarget, g.Target))
                        {
                            threatened = true;   // player has selected / locked this plane
                            break;
                        }
                    }
                    if (!threatened && missiles != null)
                    {
                        for (int m = 0; m < missiles.Length; m++)
                        {
                            MissileScript ms = missiles[m];
                            if (ms == null || !ms.Fired)
                                continue;
                            TrackedTarget tt = ms.CurrentTarget;
                            if (tt != null && tt.Target != null && g.Target != null &&
                                ReferenceEquals(tt.Target, g.Target))
                            {
                                threatened = true;   // a missile is homing on it
                                break;
                            }
                        }
                    }
                }
                catch { }
                if (threatened)
                    g.EvadeUntil = now + hold;
                float z = g.Transform.localPosition.z;
                // Force the normal east lane before the straight ends in the
                // travel direction: northbound planes must be back by the last
                // open cell (k=45, from z=-9216); southbound planes by the
                // south-end open cell (k=1, window starts at z=-31292).
                bool northbound = g.Transform.forward.z >= 0f;
                bool canGoWest = northbound ? z < -9216f : z > -31292f;
                bool wantWest = now < g.EvadeUntil && canGoWest;
                float target = wantWest ? -separation : 0f;
                if (Mathf.Abs(g.Mover.LaneTarget - target) > 0.01f)
                {
                    g.Mover.SetLaneTarget(target);
                    Ac5TunnelPlugin.Log.LogInfo("[AC5Tunnel] " + Label(g) +
                        (wantWest ? " evading: lane target WEST" : " evading: lane target EAST") +
                        " at z=" + z.ToString("F0"));
                }
            }
        }

        // ---- host-authoritative unit state ----------------------------------
        // The host owns the tunnel units: every 0.3 s it broadcasts which unit
        // is alive, which ground slot is a SAM and where each SU-47 is on its
        // track. Clients follow that snapshot (dead / respawn / kind / track),
        // so a unit killed or respawned on the host is the same there.
        private void UpdateHostUnitState(float now)
        {
            if (!InstanceFinder.IsServerStarted || _guns.Count == 0 || _guns.Count > 64)
                return;
            if (now < _nextHostStateAt)
                return;
            _nextHostStateAt = now + 0.3f;
            try
            {
                int n = _guns.Count;
                Ac5UnitStateMsg msg = new Ac5UnitStateMsg();
                msg.Count = (byte)n;
                msg.Alive = new byte[n];
                msg.Kind = new byte[n];
                msg.Dist = new float[n];
                msg.Yaw = new float[n];
                msg.Lane = new float[n];
                int sig = 17;
                for (int i = 0; i < n; i++)
                {
                    GunState g = _guns[i];
                    msg.Alive[i] = (byte)(OnTrack(g) ? 1 : 0);
                    msg.Kind[i] = (byte)(g.IsSam ? 1 : 0);
                    msg.Dist[i] = g.IsPlane && g.Mover != null ? g.Mover.Distance : 0f;
                    msg.Yaw[i] = (!g.IsPlane && g.Transform != null)
                        ? g.Transform.localEulerAngles.y : 0f;
                    msg.Lane[i] = g.IsPlane && g.Mover != null ? g.Mover.LaneShift : 0f;
                    sig = sig * 31 + msg.Alive[i] * 2 + msg.Kind[i];
                }
                if (InstanceFinder.ServerManager != null)
                    InstanceFinder.ServerManager.Broadcast<Ac5UnitStateMsg>(msg, true, Channel.Unreliable);
                if (sig != _lastStateSig)
                {
                    _lastStateSig = sig;
                    BroadcastSnapshot();
                }
            }
            catch { }
        }

        private static bool OnTrack(GunState g)
        {
            if (g.IsPlane)
                return g.Alive && g.Mover != null && !g.Mover.IsStopped &&
                    (g.Crash == null || !g.Crash.IsActive);
            return g.Alive;
        }

        private void BroadcastSnapshot()
        {
            if (!InstanceFinder.IsServerStarted || _guns.Count == 0 || _guns.Count > 64 ||
                InstanceFinder.ServerManager == null)
                return;
            try
            {
                int n = _guns.Count;
                Ac5UnitSnapshotMsg msg = new Ac5UnitSnapshotMsg();
                msg.Count = (byte)n;
                msg.Alive = new byte[n];
                msg.Kind = new byte[n];
                msg.Dist = new float[n];
                msg.Lane = new float[n];
                msg.Name = new string[n];
                for (int i = 0; i < n; i++)
                {
                    GunState g = _guns[i];
                    msg.Alive[i] = (byte)(OnTrack(g) ? 1 : 0);
                    msg.Kind[i] = (byte)(g.IsSam ? 1 : 0);
                    msg.Dist[i] = g.IsPlane && g.Mover != null ? g.Mover.Distance : 0f;
                    msg.Lane[i] = g.IsPlane && g.Mover != null ? g.Mover.LaneShift : 0f;
                    msg.Name[i] = g.DisplayName ?? string.Empty;
                }
                InstanceFinder.ServerManager.Broadcast<Ac5UnitSnapshotMsg>(msg, true, Channel.Reliable);
            }
            catch { }
        }

        private void ApplyHostUnitState(Ac5UnitStateMsg msg)
        {
            if (msg.Alive == null || msg.Kind == null || msg.Dist == null || msg.Yaw == null)
                return;
            if (!IsAuthorityNow() && !_unitsEnabled)
                return;
            FlightSceneScript scene = FlightSceneScript.Instance;
            TargetRegistry registry = scene != null ? scene.TargetRegistry : null;
            int n = Mathf.Min((int)msg.Count, _guns.Count);
            if (n > msg.Alive.Length || n > msg.Kind.Length || n > msg.Dist.Length || n > msg.Yaw.Length)
                return;
            for (int i = 0; i < n; i++)
            {
                GunState g = _guns[i];
                ApplyHostUnit(g, msg.Alive[i] != 0, msg.Kind[i] != 0, msg.Dist[i], null, registry);
                if (g.IsPlane && g.Mover != null && g.Alive && msg.Lane != null && i < msg.Lane.Length)
                    g.Mover.SetRemoteLaneShift(msg.Lane[i]);
                if (!g.IsPlane && g.Transform != null && g.Alive)
                    g.Transform.localRotation = Quaternion.Euler(0f, msg.Yaw[i], 0f);
            }
        }

        private void ApplyHostSnapshot(Ac5UnitSnapshotMsg msg)
        {
            if (msg.Alive == null || msg.Kind == null || msg.Dist == null || msg.Name == null)
                return;
            if (!IsAuthorityNow() && !_unitsEnabled)
                return;
            FlightSceneScript scene = FlightSceneScript.Instance;
            TargetRegistry registry = scene != null ? scene.TargetRegistry : null;
            int n = Mathf.Min((int)msg.Count, _guns.Count);
            if (n > msg.Alive.Length || n > msg.Kind.Length || n > msg.Dist.Length || n > msg.Name.Length)
                return;
            for (int i = 0; i < n; i++)
            {
                GunState g = _guns[i];
                ApplyHostUnit(g, msg.Alive[i] != 0, msg.Kind[i] != 0, msg.Dist[i], msg.Name[i], registry);
                if (g.IsPlane && g.Mover != null && g.Alive && msg.Lane != null && i < msg.Lane.Length)
                    g.Mover.SetRemoteLaneShift(msg.Lane[i]);
            }
        }

        // Apply one unit's host-decided state to this machine's local copy.
        private void ApplyHostUnit(GunState g, bool hostAlive, bool hostSam, float dist, string name, TargetRegistry registry)
        {
            if (!g.IsPlane)
            {
                bool want = hostSam && _samMesh != null && _samMat != null;
                if (g.IsSam != want)
                {
                    g.IsSam = want;
                    ApplyKindVisual(g);
                }
            }
            if (hostAlive && !g.Alive)
            {
                RespawnFromHost(g, registry, name);
            }
            else if (!hostAlive && g.Alive)
            {
                Kill(g);
            }
            else if (hostAlive && g.Alive)
            {
                if (g.IsPlane && g.Mover != null && !g.Mover.IsStopped &&
                    (g.Crash == null || !g.Crash.IsActive) &&
                    Mathf.Abs(g.Mover.Distance - dist) > 40f)
                {
                    // Only pull the SU-47 back when it has drifted far from the
                    // host track (avoids the old per-frame jitter).
                    g.Mover.SetDistance(dist);
                }
                if (!string.IsNullOrEmpty(name) && g.DisplayName != name)
                {
                    g.DisplayName = name;
                    if (g.Target != null)
                        g.Target.Name = name;
                }
            }
        }

        private byte NextMissileId()
        {
            _nextMissileId++;
            if (_nextMissileId == 0)
                _nextMissileId = 1;
            return _nextMissileId;
        }

        // Client side: take the host's unit type (SAM / AA gun) for a ground slot.
        private void ForceKind(GunState g, bool sam)
        {
            if (g.IsPlane)
                return;
            bool want = sam && _samMesh != null && _samMat != null;
            if (g.IsSam == want)
                return;
            g.IsSam = want;
            ApplyKindVisual(g);
        }

        private void OnDestroy()
        {
            if (_instance == this)
                _instance = null;
            for (int i = 0; i < _missiles.Count; i++)
            {
                if (_missiles[i].Smoke != null)
                    Ac5SmokeFx.Release(_missiles[i].Smoke, transform, 0f, true);
                if (_missiles[i].Go != null)
                    UnityEngine.Object.Destroy(_missiles[i].Go);
            }
            _missiles.Clear();
            for (int i = 0; i < _guns.Count; i++)
            {
                GunState g = _guns[i];
                if (g.Target != null)
                {
                    try
                    {
                        g.Target.MarkAsDead();
                        if (_registry != null)
                            _registry.UnregisterTarget(g.Target);
                    }
                    catch { }
                    g.Target = null;
                }
            }
            try
            {
                if (_damagePool != null)
                    _damagePool.Dispose();
                if (_visualPool != null)
                    _visualPool.Dispose();
            }
            catch { }
            _damagePool = null;
            _visualPool = null;
        }
    }

    internal sealed class Ac5AAGunHitbox : MonoBehaviour, IDamageableObject
    {
        internal Ac5AAGunSystem System;
        internal int Index;

        public Rigidbody RigidBody
        {
            get { return null; }
        }

        public void OnDamageReceived(DamageType type, float damage, int? playerId, Vector3? position = null, Vector3? normal = null)
        {
            if (System != null)
                System.ApplyDamage(Index, damage, type, position, playerId);
        }

        public void OnExplosiveForce(float force, int? playerId, Vector3 position, Vector3? normal)
        {
            // The blast itself is networked by the game and applied on the
            // host; clients must not report it a second time.
            if (!Ac5AAGunSystem.IsAuthorityNow())
                return;
            if (System != null)
                System.ApplyDamage(Index, force, DamageType.Explosion, position, playerId);
        }

        public void OnStandardBulletHit(float damage, int? playerId, Vector3 hitLocation, Vector3 hitNormal)
        {
            if (System != null)
                System.ApplyDamage(Index, damage, DamageType.StandardBullets, hitLocation, playerId);
        }
    }
}
