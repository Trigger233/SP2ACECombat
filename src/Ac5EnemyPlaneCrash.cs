using UnityEngine;

namespace SP2AC5Tunnel
{
    // Shot-down SU-47: stops following the track, pulls up briefly while
    // barrel-rolling and pouring smoke, then noses over and dives into the
    // tunnel floor, where the owning Ac5AAGunSystem plays the big explosion.
    // Everything is done in arena-LOCAL space: the arena root is rotated 180°
    // and offset from the floating world, so world z must never be fed to the
    // tunnel floor table.
    internal sealed class Ac5EnemyPlaneCrash : MonoBehaviour
    {
        private static float ClimbTime { get { return Ac5Params.F("EnemyCrash", "ClimbTime", 1.5f); } }
        private static float ClimbRate { get { return Ac5Params.F("EnemyCrash", "ClimbRate", 35f); } }
        private static float ClimbSpeed { get { return Ac5Params.F("EnemyCrash", "ClimbSpeed", 185f); } }
        private static float DiveAccel { get { return Ac5Params.F("EnemyCrash", "DiveAccel", 50f); } }
        private static float MaxDiveSpeed { get { return Ac5Params.F("EnemyCrash", "MaxDiveSpeed", 150f); } }
        private static float RollSpeedClimb { get { return Ac5Params.F("EnemyCrash", "RollSpeedClimb", 340f); } }
        private static float RollSpeedDive { get { return Ac5Params.F("EnemyCrash", "RollSpeedDive", 430f); } }
        private static float FloorMargin { get { return Ac5Params.F("EnemyCrash", "FloorMargin", 2.4f); } }

        private Ac5AAGunSystem _system;
        private int _index;
        private bool _active;
        private Vector3 _heading;     // local-space horizontal heading
        private float _age;
        private float _roll;
        private GameObject _smoke;
        private ParticleSystem _ps;

        internal bool IsActive
        {
            get { return _active; }
        }

        internal void Begin(Ac5AAGunSystem system, int index)
        {
            _system = system;
            _index = index;
            _active = true;
            _age = 0f;
            _roll = 0f;
            Vector3 f = transform.localRotation * Vector3.forward;
            f.y = 0f;
            if (f.sqrMagnitude < 0.001f)
                f = Vector3.forward;
            _heading = f.normalized;
            enabled = true;
            CreateSmoke();
        }

        internal void Cancel()
        {
            _active = false;
            enabled = false;
            CleanupSmoke(true);
        }

        private void Update()
        {
            if (!_active)
                return;
            try
            {
                CrashStep();
            }
            catch (System.Exception e)
            {
                _active = false;
                enabled = false;
                Ac5TunnelPlugin.Log.LogWarning("[AC5Tunnel] crash update failed: " + e.Message);
                try { CleanupSmoke(false); } catch { }
                if (_system != null)
                    _system.OnPlaneImpacted(_index);
            }
        }

        private void CrashStep()
        {
            float dt = Time.deltaTime;
            if (dt > 0.05f)
                dt = 0.05f;
            _age += dt;
            float vy;
            float hSpeed;
            float rollSpeed;
            if (_age < ClimbTime)
            {
                float k = 1f - _age / ClimbTime;
                vy = ClimbRate * k;
                hSpeed = ClimbSpeed;
                rollSpeed = RollSpeedClimb;
            }
            else
            {
                float td = _age - ClimbTime;
                vy = -DiveAccel * td;
                if (vy < -MaxDiveSpeed)
                    vy = -MaxDiveSpeed;
                hSpeed = Mathf.Lerp(170f, 60f, Mathf.Clamp01(td / 1.5f));
                rollSpeed = RollSpeedDive;
            }
            Vector3 dir = _heading * hSpeed + Vector3.up * vy;
            Vector3 lp = transform.localPosition + dir * dt;
            _roll += rollSpeed * dt;
            if (_roll > 360f)
                _roll -= 360f;
            transform.localPosition = lp;
            if (dir.sqrMagnitude > 0.0001f)
                transform.localRotation = Quaternion.LookRotation(dir.normalized, Vector3.up) * Quaternion.AngleAxis(_roll, Vector3.forward);
            // Arena-local Z/Y vs the generated tunnel floor profile.
            float floor = Ac5EnemyAircraft.FloorAt(lp.z);
            if (lp.y <= floor + FloorMargin)
            {
                lp.y = floor + 2.0f;
                transform.localPosition = lp;
                _active = false;
                enabled = false;
                CleanupSmoke(false);
                if (_system != null)
                    _system.OnPlaneImpacted(_index);
            }
        }

        private void CreateSmoke()
        {
            CleanupSmoke(true);
            _smoke = new GameObject("AC5 F-22A Crash Smoke");
            _smoke.transform.SetParent(transform, false);
            _smoke.transform.localPosition = Vector3.zero;
            _ps = _smoke.AddComponent<ParticleSystem>();
            ParticleSystem.MainModule main = _ps.main;
            main.loop = true;
            main.playOnAwake = true;
            main.startLifetime = 1.9f;
            main.startSpeed = 4f;
            main.startSize = 9f;
            main.startColor = new Color(0.80f, 0.80f, 0.80f, 0.92f);
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.maxParticles = 280;
            main.gravityModifier = -0.01f;
            ParticleSystem.EmissionModule em = _ps.emission;
            em.enabled = true;
            em.rateOverTime = 75f;
            ParticleSystem.ShapeModule shape = _ps.shape;
            shape.enabled = true;
            shape.shapeType = ParticleSystemShapeType.Sphere;
            shape.radius = 2.6f;
            ParticleSystem.ColorOverLifetimeModule col = _ps.colorOverLifetime;
            col.enabled = true;
            Gradient g = new Gradient();
            g.SetKeys(
                new GradientColorKey[]
                {
                    new GradientColorKey(new Color(0.95f, 0.95f, 0.95f), 0f),
                    new GradientColorKey(new Color(0.62f, 0.62f, 0.62f), 1f)
                },
                new GradientAlphaKey[]
                {
                    new GradientAlphaKey(0.92f, 0f),
                    new GradientAlphaKey(0.62f, 0.4f),
                    new GradientAlphaKey(0f, 1f)
                });
            col.color = new ParticleSystem.MinMaxGradient(g);
            ParticleSystem.SizeOverLifetimeModule sz = _ps.sizeOverLifetime;
            sz.enabled = true;
            sz.size = new ParticleSystem.MinMaxCurve(1f, new AnimationCurve(new Keyframe(0f, 0.7f), new Keyframe(1f, 2.6f)));
            ParticleSystemRenderer pr = _smoke.GetComponent<ParticleSystemRenderer>();
            pr.renderMode = ParticleSystemRenderMode.Billboard;
            pr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            pr.receiveShadows = false;
            pr.sharedMaterial = CreateSmokeMaterial();
        }

        private static Texture2D _smokeTex;
        private static Material _smokeMat;

        private static Material CreateSmokeMaterial()
        {
            if (_smokeMat != null)
                return _smokeMat;
            if (_smokeTex == null)
            {
                const int n = 32;
                _smokeTex = new Texture2D(n, n, TextureFormat.RGBA32, false);
                Color32[] px = new Color32[n * n];
                for (int y = 0; y < n; y++)
                {
                    for (int x = 0; x < n; x++)
                    {
                        float dx = (x + 0.5f) / n * 2f - 1f;
                        float dy = (y + 0.5f) / n * 2f - 1f;
                        float r = Mathf.Sqrt(dx * dx + dy * dy);
                        float a = Mathf.Clamp01(1f - r);
                        a = a * a;
                        px[y * n + x] = new Color32(255, 255, 255, (byte)(a * 255f));
                    }
                }
                _smokeTex.SetPixels32(px);
                _smokeTex.Apply();
                _smokeTex.wrapMode = TextureWrapMode.Clamp;
            }
            Shader sh = Shader.Find("Sprites/Default");
            if (sh == null)
                sh = Shader.Find("Legacy Shaders/Particles/Alpha Blended");
            if (sh == null)
                sh = Shader.Find("Unlit/Texture");
            _smokeMat = new Material(sh);
            _smokeMat.name = "AC5 F-22A Crash Smoke";
            _smokeMat.mainTexture = _smokeTex;
            _smokeMat.color = Color.white;
            if (_smokeMat.HasProperty("_BaseMap"))
                _smokeMat.SetTexture("_BaseMap", _smokeTex);
            if (_smokeMat.HasProperty("_BaseColor"))
                _smokeMat.SetColor("_BaseColor", Color.white);
            return _smokeMat;
        }

        private void CleanupSmoke(bool immediate)
        {
            if (_smoke == null)
                return;
            if (_ps != null)
            {
                if (immediate)
                    _ps.Clear();
                else
                    _ps.Stop(true, ParticleSystemStopBehavior.StopEmitting);
            }
            if (!immediate)
            {
                _smoke.transform.SetParent(transform.parent, true);
                Destroy(_smoke, 4f);
            }
            else
            {
                Destroy(_smoke);
            }
            _smoke = null;
            _ps = null;
        }
    }
}
