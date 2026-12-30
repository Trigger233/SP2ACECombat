using System;
using System.Collections;
using System.Collections.Generic;
using Assets.Scripts;
using Assets.Scripts.Craft;
using Assets.Scripts.Craft.Parts;
using Assets.Scripts.Flight;
using Assets.Scripts.Flight.Combat;
using Assets.Scripts.Flight.Damage;
using Assets.Scripts.Flight.Explosions;
using FishNet;
using FishNet.Connection;
using FishNet.Transporting;
using UnityEngine;

namespace SP2AC5Tunnel
{
    // Host-authoritative Arkbird (White Bird) BOSS, first version.
    // The host spawns it above its own aircraft on request, every player can
    // damage it, and it never attacks. On death it plays a 4.5 s falling
    // animation locally on every machine (pose comes from the host).
    internal sealed class Ac5ArkbirdBossSystem : MonoBehaviour
    {
        private static Ac5ArkbirdBossSystem _instance;
        private bool _serverHooked;
        private bool _clientHooked;
        private bool _warned;

        private static float AliveStateInterval { get { return Ac5Params.F("Boss", "AliveStateInterval", 0.1f); } }
        private static float DyingStateInterval { get { return Ac5Params.F("Boss", "DyingStateInterval", 0.05f); } }
        private static float StateTimeout { get { return Ac5Params.F("Boss", "StateTimeout", 5f); } }
        private static float DefaultFallSeconds { get { return Ac5Params.F("Boss", "DefaultFallSeconds", 12f); } }
        // Generation height: fixed 5000 ft above the host aircraft.
        private static float SpawnHeightFeet { get { return Ac5Params.F("Boss", "SpawnHeightFeet", 5000f); } }
        private static float FeetToMeters { get { return Ac5Params.F("Boss", "FeetToMeters", 0.3048f); } }
        // Fixed cruise speed (m/s), same unit as the SU-47 track and missiles.
        private static float CruiseSpeed { get { return Ac5Params.F("Boss", "CruiseSpeed", 200f); } }
        private static float ImpactExplosionScale { get { return Ac5Params.F("Boss", "ImpactExplosionScale", 5f); } }

        private GameObject _bossRoot;
        private Transform _bossTransform;
        private Ac5ArkbirdHitbox _hitbox;

        // 0..3 smoke points (BOSS-root local space).
        private Transform[] _fxPoints;

        private bool _alive;
        private bool _dying;
        private bool _impacting;
        private int _generation;
        private float _health;
        private float _maxHealth;
        private float _nextStateAt;
        private float _dyingElapsed;
        private float _lastStateRecvAt;
        private Vector3 _deathBasePos;
        private float _deathBaseYaw;
        private float _deathGroundY;
        private float _fallDuration = DefaultFallSeconds;
        private Vector3 _netPos;
        private Vector3 _netEuler;
        private bool _hasNetPose;
        private int _lastAttackerId = -1;
        private readonly List<ParticleSystem> _deathSmoke = new List<ParticleSystem>();

        private float _halfWidth = 230f;
        private float _halfLength = 502f;
        private float _halfHeight = 58f;

        private TargetRegistry _registry;
        private Ac5AAGunTarget _target;

        private static Texture2D _whiteTex;
        private static GUIStyle _labelStyle;

        internal static void SpawnFromHost()
        {
            if (_instance == null)
            {
                Ac5TunnelPlugin.Log.LogWarning("[AC5Tunnel] Arkbird boss system is not present in this scene");
                return;
            }
            _instance.SpawnNow();
        }

        internal static void DespawnFromHost()
        {
            if (_instance != null)
                _instance.DespawnNow();
        }

        internal void Setup(GameObject bossRoot, Ac5ArkbirdHitbox hitbox)
        {
            _instance = this;
            _bossRoot = bossRoot;
            _bossTransform = bossRoot != null ? bossRoot.transform : null;
            _hitbox = hitbox;
            if (_hitbox != null)
                _hitbox.System = this;

            // Measure the packed model for spawn clearance and FX points.
            if (_bossRoot != null)
            {
                bool first = true;
                Bounds total = new Bounds(Vector3.zero, Vector3.zero);
                MeshFilter[] filters = _bossRoot.GetComponentsInChildren<MeshFilter>(true);
                for (int i = 0; i < filters.Length; i++)
                {
                    MeshFilter mf = filters[i];
                    if (mf == null || mf.sharedMesh == null)
                        continue;
                    Bounds mb = mf.sharedMesh.bounds;
                    mb.center += mf.transform.localPosition;
                    if (first)
                    {
                        total = mb;
                        first = false;
                    }
                    else
                    {
                        total.Encapsulate(mb);
                    }
                }
                if (!first)
                {
                    _halfWidth = Mathf.Max(10f, total.extents.x);
                    _halfLength = Mathf.Max(10f, total.extents.z);
                    _halfHeight = Mathf.Max(10f, total.extents.y);
                }

                _fxPoints = new Transform[5];
                Vector3[] pts = new Vector3[]
                {
                    new Vector3(0f, 4f, 120f),
                    new Vector3(180f, 4f, 60f),
                    new Vector3(-180f, 4f, 60f),
                    new Vector3(0f, 4f, -300f),
                    new Vector3(0f, 4f, 450f)
                };
                for (int i = 0; i < pts.Length; i++)
                {
                    GameObject go = new GameObject("AC5 Arkbird FX " + i);
                    go.transform.SetParent(_bossRoot.transform, false);
                    go.transform.localPosition = pts[i];
                    _fxPoints[i] = go.transform;
                }
                _bossRoot.SetActive(false);
            }
            else
            {
                Ac5TunnelPlugin.Log.LogWarning("[AC5Tunnel] Arkbird boss built without a root object");
            }
            _alive = false;
            _dying = false;
        }

        internal static bool IsActiveNow
        {
            get { return _instance != null && (_instance._alive || _instance._dying); }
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

        private static string PlayerName(int playerId, FlightSceneScript scene)
        {
            try
            {
                if (scene != null && playerId >= 0)
                {
                    FlightScenePlayer p = scene.GetPlayer(playerId);
                    if (p != null && p.NetworkPlayer != null)
                        return p.NetworkPlayer.Name;
                }
            }
            catch { }
            return null;
        }

        private void Update()
        {
            try
            {
                EnsureNetworkHooks();
                float now = Time.time;
                if (Ac5AAGunSystem.IsAuthorityNow())
                {
                    if (_alive)
                    {
                        if (_bossTransform != null)
                        {
                            float moveDt = Time.deltaTime;
                            if (moveDt > 0.1f)
                                moveDt = 0.1f;
                            _bossTransform.position += _bossTransform.forward * (CruiseSpeed * moveDt);
                        }
                        if (now >= _nextStateAt)
                        {
                            _nextStateAt = now + AliveStateInterval;
                            BroadcastState();
                        }
                    }
                    else if (_dying)
                    {
                        float dt = Time.deltaTime;
                        if (dt > 0.05f)
                            dt = 0.05f;
                        _dyingElapsed += dt;
                        ApplyDeathPose(_dyingElapsed);
                        if (now >= _nextStateAt)
                        {
                            _nextStateAt = now + DyingStateInterval;
                            BroadcastState();
                        }
                        if (_dyingElapsed >= _fallDuration)
                            BeginImpact();
                    }
                }
                else
                {
                    UpdateClient(now);
                }
            }
            catch (Exception e)
            {
                if (!_warned)
                {
                    _warned = true;
                    Ac5TunnelPlugin.Log.LogWarning("[AC5Tunnel] Arkbird boss update failed: " + e.Message);
                }
            }
        }

        // ---- host side -------------------------------------------------------

        private static float ConfigHealth()
        {
            return Ac5TunnelPlugin.BossHealth != null ? Mathf.Max(1f, Ac5TunnelPlugin.BossHealth.Value) : 3000f;
        }

        private static float ConfigFallSeconds()
        {
            return Ac5TunnelPlugin.BossFallSeconds != null
                ? Mathf.Clamp((float)Ac5TunnelPlugin.BossFallSeconds.Value, 3f, 60f)
                : DefaultFallSeconds;
        }

        private void SpawnNow()
        {
            try
            {
                FlightSceneScript scene = FlightSceneScript.Instance;
                if (scene == null || scene.LocalPlayer == null)
                {
                    Ac5TunnelPlugin.Log.LogWarning("[AC5Tunnel] Arkbird spawn skipped: no active flight scene");
                    return;
                }
                if (!Ac5AAGunSystem.IsAuthorityNow())
                {
                    ShowInfo(scene, "Only the host can spawn the Arkbird boss");
                    Ac5TunnelPlugin.Log.LogWarning("[AC5Tunnel] Arkbird spawn refused: only the host can spawn it");
                    return;
                }
                AircraftScript hostAc = scene.LocalPlayer.Aircraft;
                if (hostAc == null || hostAc.gameObject == null)
                {
                    ShowInfo(scene, "Spawn the Arkbird while flying an aircraft");
                    return;
                }
                if (_bossRoot == null)
                    return;

                // Replace an existing boss silently: the new generation's Life
                // spawn message makes every client swap it out.
                ClearLocal(true);

                Vector3 hostPos = hostAc.Position;
                Vector3 spawnPos;
                spawnPos.x = hostPos.x;
                spawnPos.z = hostPos.z;
                spawnPos.y = hostPos.y + SpawnHeightFeet * FeetToMeters;
                float yaw = hostAc.transform.eulerAngles.y;

                _maxHealth = ConfigHealth();
                _health = _maxHealth;
                _alive = true;
                _dying = false;
                _impacting = false;
                _dyingElapsed = 0f;
                _lastAttackerId = -1;
                _deathGroundY = 0f;
                _nextStateAt = 0f;
                _generation++;

                _bossRoot.SetActive(true);
                _bossTransform.position = spawnPos;
                _bossTransform.rotation = Quaternion.Euler(0f, yaw, 0f);
                _deathBasePos = spawnPos;
                _deathBaseYaw = yaw;
                RegisterTarget(scene);

                Ac5TunnelPlugin.Log.LogInfo("[AC5Tunnel] Arkbird spawned gen=" + _generation +
                    " pos=" + spawnPos.x.ToString("F0") + "," + spawnPos.y.ToString("F0") + "," + spawnPos.z.ToString("F0") +
                    " yaw=" + yaw.ToString("F0") + " hp=" + _maxHealth.ToString("F0") +
                    " halfH=" + _halfHeight.ToString("F0"));
                BroadcastLife(1, 0);
                BroadcastState();
            }
            catch (Exception e)
            {
                Ac5TunnelPlugin.Log.LogWarning("[AC5Tunnel] Arkbird spawn failed: " + e.Message);
            }
        }

        private void DespawnNow()
        {
            try
            {
                if (!_alive && !_dying && !_impacting)
                    return;
                if (!Ac5AAGunSystem.IsAuthorityNow())
                {
                    FlightSceneScript s = FlightSceneScript.Instance;
                    ShowInfo(s, "Only the host can remove the Arkbird boss");
                    return;
                }
                int oldGen = _generation;
                ClearLocal(true);
                _generation = oldGen + 1;
                BroadcastLife(0, 1);
                Ac5TunnelPlugin.Log.LogInfo("[AC5Tunnel] Arkbird removed gen=" + _generation);
            }
            catch (Exception e)
            {
                Ac5TunnelPlugin.Log.LogWarning("[AC5Tunnel] Arkbird remove failed: " + e.Message);
            }
        }

        private void ApplyDamage(float damage, int? attackerId)
        {
            if (!_alive || _dying || !(damage > 0f))
                return;
            if (attackerId.HasValue)
                _lastAttackerId = attackerId.Value;
            _health -= damage;
            if (_health <= 0f)
            {
                _health = 0f;
                BeginDeath();
            }
        }

        private void BeginDeath()
        {
            _alive = false;
            _dying = true;
            _impacting = false;
            _dyingElapsed = 0f;
            _fallDuration = ConfigFallSeconds();
            _nextStateAt = 0f;
            _deathBasePos = _bossTransform != null ? _bossTransform.position : Vector3.zero;
            _deathBaseYaw = _bossTransform != null ? _bossTransform.eulerAngles.y : 0f;
            _deathGroundY = FindGroundY(_deathBasePos);
            UnregisterTarget();
            CreateDeathSmoke();
            BroadcastLife(2, 0);
            BroadcastState();
            Ac5TunnelPlugin.Log.LogInfo("[AC5Tunnel] Arkbird dying gen=" + _generation + " attacker=" + _lastAttackerId +
                " baseY=" + _deathBasePos.y.ToString("F0") + " groundY=" + _deathGroundY.ToString("F0") +
                " fall=" + _fallDuration.ToString("F0") + "s");
        }

        private float FindGroundY(Vector3 pos)
        {
            float startY = pos.y - _halfHeight - 20f;
            RaycastHit[] hits = Physics.RaycastAll(new Vector3(pos.x, startY, pos.z),
                Vector3.down, 20000f, ~0, QueryTriggerInteraction.Ignore);
            float best = float.MinValue;
            for (int i = 0; i < hits.Length; i++)
            {
                Collider col = hits[i].collider;
                if (col == null || col.isTrigger)
                    continue;
                if (_bossRoot != null && col.transform.IsChildOf(_bossRoot.transform))
                    continue;
                if (col.GetComponentInParent<AircraftScript>() != null)
                    continue;
                if (hits[i].point.y > best)
                    best = hits[i].point.y;
            }
            if (best == float.MinValue)
                return 0f;   // no terrain below (open sea / off map): crash at sea level
            return best;
        }

        private void ApplyDeathPose(float elapsed)
        {
            if (_bossTransform == null)
                return;
            float u = Mathf.Clamp01(elapsed / _fallDuration);
            float s = u * u * (3f - 2f * u);
            float roll = 60f * s;
            float pitch = -38f * s;
            float yaw = _deathBaseYaw;
            float drop = _deathBasePos.y - (_deathGroundY + _halfHeight);
            if (drop < 1f)
                drop = 1f;
            float y = _deathBasePos.y - drop * (u * u);
            _bossTransform.position = new Vector3(_deathBasePos.x, y, _deathBasePos.z);
            _bossTransform.rotation = Quaternion.Euler(pitch, yaw, roll);
        }

        // The dive has reached the terrain. One 5-scale explosion at the crash
        // point (host and every client play it locally), then the kill notice.
        private void BeginImpact()
        {
            if (!_dying)
                return;
            _dying = false;
            _alive = false;
            _impacting = true;
            _health = 0f;
            Vector3 crashPos = _bossTransform != null ? _bossTransform.position : _deathBasePos;
            Vector3 boomPos = new Vector3(crashPos.x, _deathGroundY + 3f, crashPos.z);
            SpawnDeathExplosion(ImpactExplosionScale, boomPos);
            ReleaseDeathSmoke(false);
            if (_bossRoot != null)
                _bossRoot.SetActive(false);
            BroadcastImpact(boomPos);
            Ac5TunnelPlugin.Log.LogInfo("[AC5Tunnel] Arkbird impact gen=" + _generation +
                " y=" + boomPos.y.ToString("F0") + " boom=" + ImpactExplosionScale.ToString("F0"));
            FinishCrash();
        }

        private void FinishCrash()
        {
            _impacting = false;
            int killedBy = _lastAttackerId;
            _generation++;
            BroadcastLife(0, 0);
            AnnounceKill(killedBy);
            Ac5TunnelPlugin.Log.LogInfo("[AC5Tunnel] Arkbird destroyed gen=" + _generation + " killer=" + killedBy);
            _lastAttackerId = -1;
        }

        private void AnnounceKill(int attackerId)
        {
            try
            {
                FlightSceneScript scene = FlightSceneScript.Instance;
                if (scene == null)
                    return;
                string killer = PlayerName(attackerId, scene);
                string message = !string.IsNullOrEmpty(killer)
                    ? "Arkbird was " + Ac5AAGunSystem.PickKillVerb() + " by " + killer
                    : "Arkbird was destroyed";
                bool cli = InstanceFinder.ClientManager != null && InstanceFinder.ClientManager.Started;
                bool srv = InstanceFinder.IsServerStarted;
                if (!cli && !srv)
                {
                    if (scene.FlightUI != null)
                        scene.FlightUI.ShowMessage(message);
                }
                else if (srv && scene.FlightSceneNetwork != null)
                {
                    scene.FlightSceneNetwork.BroadcastMessageToAllClients(message);
                }
            }
            catch { }
        }

        // ---- damage entry points (hitbox) -----------------------------------

        internal void ReportPlayerDamage(float damage, int? playerId)
        {
            if (!(damage > 0f))
                return;
            if (Ac5AAGunSystem.IsAuthorityNow())
            {
                ApplyDamage(damage, playerId.HasValue ? playerId.Value : (int?)LocalPlayerId());
                return;
            }
            if (!_alive || _dying)
                return;
            try
            {
                if (InstanceFinder.ClientManager == null || !InstanceFinder.ClientManager.Started)
                    return;
                Ac5BossHitMsg msg = new Ac5BossHitMsg();
                msg.Generation = _generation;
                msg.Damage = damage;
                msg.AttackerPlayerId = playerId.HasValue ? playerId.Value : LocalPlayerId();
                InstanceFinder.ClientManager.Broadcast<Ac5BossHitMsg>(msg, Channel.Reliable);
            }
            catch { }
        }

        internal void ReportExplosionDamage(float force, int? playerId)
        {
            if (!Ac5AAGunSystem.IsAuthorityNow())
                return;
            if (!(force > 0f))
                return;
            ApplyDamage(force, playerId.HasValue ? playerId.Value : (int?)LocalPlayerId());
        }

        private void ApplyNetworkHit(int generation, float damage, int attackerId)
        {
            if (!Ac5AAGunSystem.IsAuthorityNow())
                return;
            if (!_alive || _dying || generation != _generation)
                return;
            ApplyDamage(damage, attackerId);
        }

        // ---- targets / HUD ---------------------------------------------------

        private void RegisterTarget(FlightSceneScript scene)
        {
            try
            {
                if (_target != null || _bossRoot == null || scene == null)
                    return;
                TargetRegistry registry = scene.TargetRegistry;
                if (registry == null)
                    return;
                _registry = registry;
                Ac5AAGunTarget t = new Ac5AAGunTarget("Arkbird", _bossRoot.transform, 20000f, Ac5AAGunSystem.EnemyTeamId);
                t.SetSeekerSignatures(Ac5AAGunSystem.EnemyRadiationSignature,
                    Ac5AAGunSystem.EnemyInfraredSignature, Ac5AAGunSystem.EnemyRadarSignature);
                _target = t;
                registry.RegisterTarget(t);
            }
            catch { }
        }

        private void UnregisterTarget()
        {
            if (_target == null)
                return;
            try
            {
                _target.MarkAsDead();
                if (_registry != null)
                    _registry.UnregisterTarget(_target);
            }
            catch { }
            _target = null;
        }

        private static void ShowInfo(FlightSceneScript scene, string message)
        {
            try
            {
                if (scene != null && scene.FlightUI != null)
                    scene.FlightUI.ShowLogMessage(message);
            }
            catch { }
            Ac5TunnelPlugin.Log.LogInfo("[AC5Tunnel] " + message);
        }

        private void OnGUI()
        {
            if (!_alive || _dying || _bossRoot == null)
                return;
            if (Ac5TunnelPlugin.BossShowHealthBar == null || !Ac5TunnelPlugin.BossShowHealthBar.Value)
                return;
            if (_whiteTex == null)
            {
                _whiteTex = new Texture2D(1, 1, TextureFormat.RGBA32, false);
                _whiteTex.SetPixel(0, 0, Color.white);
                _whiteTex.Apply();
            }
            if (_labelStyle == null)
            {
                _labelStyle = new GUIStyle(GUI.skin.label);
                _labelStyle.alignment = TextAnchor.MiddleCenter;
                _labelStyle.fontSize = 14;
                _labelStyle.normal.textColor = Color.white;
            }
            float w = 420f;
            float h = 12f;
            float x = (Screen.width - w) * 0.5f;
            float y = 26f;
            Color old = GUI.color;
            GUI.color = new Color(0f, 0f, 0f, 0.55f);
            GUI.DrawTexture(new Rect(x - 2f, y - 2f, w + 4f, h + 4f), _whiteTex);
            GUI.color = Color.white;
            float ratio = _maxHealth > 0f ? Mathf.Clamp01(_health / _maxHealth) : 0f;
            GUI.DrawTexture(new Rect(x, y, w * ratio, h), _whiteTex);
            GUI.color = old;
            GUI.Label(new Rect(x, y - 20f, w, 18f), "ARKBIRD", _labelStyle);
        }

        // ---- death animation -------------------------------------------------

        private void CreateDeathSmoke()
        {
            ReleaseDeathSmoke(true);
            if (_fxPoints == null)
                return;
            Color[] colors = new Color[]
            {
                new Color(0.12f, 0.12f, 0.12f, 0.85f),
                new Color(1f, 0.42f, 0.10f, 0.85f),
                new Color(0.10f, 0.10f, 0.10f, 0.85f),
                new Color(0.85f, 0.85f, 0.85f, 0.80f)
            };
            for (int i = 0; i < 4 && i < _fxPoints.Length; i++)
            {
                if (_fxPoints[i] == null)
                    continue;
                ParticleSystem ps = Ac5SmokeFx.CreateTrail(_fxPoints[i], 22f, 14f, 4.5f, 2.5f, 6f,
                    colors[i], 2.2f, -0.015f);
                if (ps != null)
                    _deathSmoke.Add(ps);
            }
        }

        private void ReleaseDeathSmoke(bool immediate)
        {
            for (int i = 0; i < _deathSmoke.Count; i++)
            {
                if (_deathSmoke[i] != null)
                    Ac5SmokeFx.Release(_deathSmoke[i], transform, immediate ? 0f : 2.5f, immediate);
            }
            _deathSmoke.Clear();
        }

        private void SpawnDeathExplosion(float scale, Vector3 worldPos)
        {
            try
            {
                FlightSceneScript scene = FlightSceneScript.Instance;
                if (scene == null || scene.FlightSceneNetwork == null)
                    return;
                CreateExplosionInfo info = new CreateExplosionInfo();
                info.ExplosionPrefabName = "MissileExplosion";
                info.ExplosionScale = scale;
                info.GlobalPosition = Utility.ConvertFloatingOriginToAbsolutePosition(worldPos);
                info.BlastDirection = Vector3.up;
                info.ImpactDirection = null;
                info.ImpactType = ExplosiveWeaponImpactType.Air;
                info.AttackerPlayerId = null;
                // 0.13.40: immediate audible explosion (see Ac5ExplosionAudio).
                Ac5ExplosionAudio.Spawn(scene, info, worldPos);
            }
            catch { }
        }

        private void ClearLocal(bool immediateSmoke)
        {
            ReleaseDeathSmoke(immediateSmoke);
            if (_bossRoot != null)
                _bossRoot.SetActive(false);
            _alive = false;
            _dying = false;
            _impacting = false;
            _hasNetPose = false;
            UnregisterTarget();
        }

        // ---- client side -----------------------------------------------------

        private void UpdateClient(float now)
        {
            if (_bossTransform == null)
                return;
            float dt = Time.deltaTime;
            if (dt > 0.1f)
                dt = 0.1f;
            // Mask the fixed 10/20 Hz state cadence with per-frame extrapolation
            // (alive cruise) and exponential smoothing toward the last host pose
            // (alive or dying). This is what removes the old "teleport every
            // state" stutter.
            if (_alive)
                _bossTransform.position += _bossTransform.forward * (CruiseSpeed * dt);
            if ((_alive || _dying) && _hasNetPose)
            {
                float k = _alive ? 12f : 20f;
                float a = 1f - Mathf.Exp(-k * dt);
                _bossTransform.position = Vector3.Lerp(_bossTransform.position, _netPos, a);
                _bossTransform.rotation = Quaternion.Slerp(_bossTransform.rotation, Quaternion.Euler(_netEuler), a);
            }
            if (!_alive && !_dying)
                return;
            if (now - _lastStateRecvAt > StateTimeout)
                ClearLocal(true);
        }

        private void ApplyLifeToClient(Ac5BossLifeMsg msg)
        {
            if (msg.Generation < _generation)
                return;
            bool genAdvanced = msg.Generation > _generation;
            if (msg.Alive == 0)
            {
                // Normal end after the crash explosion, or a manual despawn.
                // The single 5-scale boom was already started by Alive==3.
                _generation = msg.Generation;
                ClearLocal(msg.Reason != 0);
                _lastStateRecvAt = Time.time;
                return;
            }
            if (genAdvanced)
            {
                ClearLocal(true);
                _generation = msg.Generation;
            }
            if (msg.Alive == 1)
            {
                if (_bossRoot == null)
                    return;
                // A delayed old "alive" message must not undo a death that has
                // already started for this generation.
                if (_dying || _impacting)
                    return;
                _bossRoot.SetActive(true);
                if (_bossTransform != null)
                {
                    _bossTransform.position = msg.Position;
                    _bossTransform.rotation = Quaternion.Euler(msg.Euler);
                }
                _netPos = msg.Position;
                _netEuler = msg.Euler;
                _hasNetPose = true;
                _health = msg.Health;
                _maxHealth = msg.MaxHealth;
                _alive = true;
                FlightSceneScript scene = FlightSceneScript.Instance;
                RegisterTarget(scene);
                _lastStateRecvAt = Time.time;
                return;
            }
            if (msg.Alive == 2)
            {
                if (_bossRoot == null)
                    return;
                _bossRoot.SetActive(true);
                if (_bossTransform != null)
                {
                    _bossTransform.position = msg.Position;
                    _bossTransform.rotation = Quaternion.Euler(msg.Euler);
                }
                _netPos = msg.Position;
                _netEuler = msg.Euler;
                _hasNetPose = true;
                _health = 0f;
                _maxHealth = msg.MaxHealth;
                UnregisterTarget();
                if (!_dying || _impacting)
                {
                    _alive = false;
                    _dying = true;
                    _impacting = false;
                    _dyingElapsed = 0f;
                    CreateDeathSmoke();
                }
                _lastStateRecvAt = Time.time;
                return;
            }
            if (msg.Alive == 3)
            {
                if (_bossRoot == null)
                    return;
                _health = 0f;
                _alive = false;
                _dying = false;
                _impacting = true;
                ReleaseDeathSmoke(false);
                _hasNetPose = false;
                _bossRoot.SetActive(false);
                UnregisterTarget();
                SpawnDeathExplosion(ImpactExplosionScale, msg.Position);
                _lastStateRecvAt = Time.time;
                return;
            }
        }

        private void ApplyStateToClient(Ac5BossStateMsg msg)
        {
            if (msg.Generation < _generation)
                return;
            if (msg.Generation > _generation)
            {
                ClearLocal(true);
                _generation = msg.Generation;
            }
            if (msg.Alive == 0)
                return;
            if (_bossRoot == null)
                return;
            if (msg.Alive == 1)
            {
                if (_dying || _impacting)
                    return;
                bool wasActive = _alive;
                _bossRoot.SetActive(true);
                if (_bossTransform != null && !wasActive)
                {
                    _bossTransform.position = msg.Position;
                    _bossTransform.rotation = Quaternion.Euler(msg.Euler);
                }
                _netPos = msg.Position;
                _netEuler = msg.Euler;
                _hasNetPose = true;
                if (!_alive)
                {
                    _alive = true;
                    RegisterTarget(FlightSceneScript.Instance);
                }
                _health = msg.Health;
                _maxHealth = msg.MaxHealth;
                _lastStateRecvAt = Time.time;
                return;
            }
            if (msg.Alive == 2)
            {
                if (_impacting)
                    return;
                _bossRoot.SetActive(true);
                if (_bossTransform != null && !_dying)
                {
                    _bossTransform.position = msg.Position;
                    _bossTransform.rotation = Quaternion.Euler(msg.Euler);
                }
                _netPos = msg.Position;
                _netEuler = msg.Euler;
                _hasNetPose = true;
                _health = 0f;
                _maxHealth = msg.MaxHealth;
                UnregisterTarget();
                if (!_dying)
                {
                    _alive = false;
                    _dying = true;
                    CreateDeathSmoke();
                }
                _dyingElapsed = msg.DyingElapsed;
                _lastStateRecvAt = Time.time;
            }
        }

        // ---- network ---------------------------------------------------------

        private static void OnServerBossHit(NetworkConnection conn, Ac5BossHitMsg msg, Channel channel)
        {
            Ac5ArkbirdBossSystem sys = _instance;
            if (sys != null)
                sys.ApplyNetworkHit(msg.Generation, msg.Damage, msg.AttackerPlayerId);
        }

        private static void OnClientBossLife(Ac5BossLifeMsg msg, Channel channel)
        {
            Ac5ArkbirdBossSystem sys = _instance;
            if (sys == null || Ac5AAGunSystem.IsAuthorityNow())
                return;
            try
            {
                sys.ApplyLifeToClient(msg);
            }
            catch { }
        }

        private static void OnClientBossState(Ac5BossStateMsg msg, Channel channel)
        {
            Ac5ArkbirdBossSystem sys = _instance;
            if (sys == null || Ac5AAGunSystem.IsAuthorityNow())
                return;
            try
            {
                sys.ApplyStateToClient(msg);
            }
            catch { }
        }

        private void EnsureNetworkHooks()
        {
            try
            {
                Ac5ArkbirdNet.EnsureSerializers();
                bool srv = InstanceFinder.IsServerStarted;
                if (srv && !_serverHooked)
                {
                    if (InstanceFinder.ServerManager != null)
                        InstanceFinder.ServerManager.RegisterBroadcast<Ac5BossHitMsg>(OnServerBossHit);
                    _serverHooked = true;
                }
                else if (!srv)
                {
                    _serverHooked = false;
                }
                bool cli = InstanceFinder.ClientManager != null && InstanceFinder.ClientManager.Started;
                if (cli && !_clientHooked)
                {
                    InstanceFinder.ClientManager.RegisterBroadcast<Ac5BossLifeMsg>(OnClientBossLife);
                    InstanceFinder.ClientManager.RegisterBroadcast<Ac5BossStateMsg>(OnClientBossState);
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
                    Ac5TunnelPlugin.Log.LogWarning("[AC5Tunnel] Arkbird network hook failed: " + e.Message);
                }
            }
        }

        private void BroadcastLife(byte alive, byte reason)
        {
            try
            {
                if (!InstanceFinder.IsServerStarted || InstanceFinder.ServerManager == null)
                    return;
                Ac5BossLifeMsg msg = new Ac5BossLifeMsg();
                msg.Generation = _generation;
                msg.Alive = alive;
                msg.Reason = reason;
                if (_bossTransform != null)
                {
                    msg.Position = _bossTransform.position;
                    msg.Euler = _bossTransform.eulerAngles;
                }
                msg.Health = _health;
                msg.MaxHealth = _maxHealth;
                InstanceFinder.ServerManager.Broadcast<Ac5BossLifeMsg>(msg, true, Channel.Reliable);
            }
            catch { }
        }

        private void BroadcastImpact(Vector3 boomPos)
        {
            try
            {
                if (!InstanceFinder.IsServerStarted || InstanceFinder.ServerManager == null)
                    return;
                Ac5BossLifeMsg msg = new Ac5BossLifeMsg();
                msg.Generation = _generation;
                msg.Alive = 3;
                msg.Reason = 0;
                msg.Position = boomPos;
                if (_bossTransform != null)
                    msg.Euler = _bossTransform.eulerAngles;
                msg.Health = 0f;
                msg.MaxHealth = _maxHealth;
                InstanceFinder.ServerManager.Broadcast<Ac5BossLifeMsg>(msg, true, Channel.Reliable);
            }
            catch { }
        }

        private void BroadcastState()
        {
            try
            {
                if (!InstanceFinder.IsServerStarted || InstanceFinder.ServerManager == null)
                    return;
                Ac5BossStateMsg msg = new Ac5BossStateMsg();
                msg.Generation = _generation;
                msg.Alive = (byte)(_dying ? 2 : 1);
                msg.DyingElapsed = _dyingElapsed;
                msg.Health = _health;
                msg.MaxHealth = _maxHealth;
                if (_bossTransform != null)
                {
                    msg.Position = _bossTransform.position;
                    msg.Euler = _bossTransform.eulerAngles;
                }
                InstanceFinder.ServerManager.Broadcast<Ac5BossStateMsg>(msg, true, Channel.Unreliable);
            }
            catch { }
        }

        private void OnDestroy()
        {
            ReleaseDeathSmoke(true);
            UnregisterTarget();
            if (_instance == this)
                _instance = null;
        }
    }

    internal sealed class Ac5ArkbirdHitbox : MonoBehaviour, IDamageableObject
    {
        internal Ac5ArkbirdBossSystem System;

        public Rigidbody RigidBody
        {
            get { return null; }
        }

        public void OnDamageReceived(DamageType type, float damage, int? playerId,
            Vector3? position = null, Vector3? normal = null)
        {
            if (System != null)
                System.ReportPlayerDamage(damage, playerId);
        }

        public void OnExplosiveForce(float force, int? playerId, Vector3 position, Vector3? normal)
        {
            if (System != null)
                System.ReportExplosionDamage(force, playerId);
        }

        public void OnStandardBulletHit(float damage, int? playerId, Vector3 hitLocation, Vector3 hitNormal)
        {
            if (System != null)
                System.ReportPlayerDamage(damage, playerId);
        }
    }
}
