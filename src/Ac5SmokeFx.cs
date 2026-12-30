using UnityEngine;

namespace SP2AC5Tunnel
{
    // Small shared smoke-trail helper (missiles use this). Uses a generated
    // soft round texture + Sprites/Default so it stays visible in the dark
    // Unlit tunnel and needs no lighting.
    internal static class Ac5SmokeFx
    {
        private static Texture2D _tex;
        private static Material _mat;

        private static Material GetMaterial()
        {
            if (_mat != null)
                return _mat;
            if (_tex == null)
            {
                const int n = 32;
                _tex = new Texture2D(n, n, TextureFormat.RGBA32, false);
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
                _tex.SetPixels32(px);
                _tex.Apply();
                _tex.wrapMode = TextureWrapMode.Clamp;
            }
            Shader sh = Shader.Find("Sprites/Default");
            if (sh == null)
                sh = Shader.Find("Legacy Shaders/Particles/Alpha Blended");
            if (sh == null)
                sh = Shader.Find("Unlit/Texture");
            _mat = new Material(sh);
            _mat.name = "AC5 Smoke Trail";
            _mat.mainTexture = _tex;
            _mat.color = Color.white;
            if (_mat.HasProperty("_BaseMap"))
                _mat.SetTexture("_BaseMap", _tex);
            if (_mat.HasProperty("_BaseColor"))
                _mat.SetColor("_BaseColor", Color.white);
            return _mat;
        }

        internal static ParticleSystem CreateTrail(Transform parent, float rate, float startSize,
            float life, float speed, float shapeRadius, Color color, float endScale, float gravity)
        {
            GameObject go = new GameObject("AC5 Smoke Trail");
            go.transform.SetParent(parent, false);
            go.transform.localPosition = Vector3.zero;
            ParticleSystem ps = go.AddComponent<ParticleSystem>();
            ParticleSystem.MainModule main = ps.main;
            main.loop = true;
            main.playOnAwake = true;
            main.startLifetime = life;
            main.startSpeed = speed;
            main.startSize = startSize;
            main.startColor = color;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.maxParticles = 500;
            main.gravityModifier = gravity;
            ParticleSystem.EmissionModule em = ps.emission;
            em.enabled = true;
            em.rateOverTime = rate;
            ParticleSystem.ShapeModule shape = ps.shape;
            shape.enabled = true;
            shape.shapeType = ParticleSystemShapeType.Sphere;
            shape.radius = shapeRadius;
            ParticleSystem.ColorOverLifetimeModule col = ps.colorOverLifetime;
            col.enabled = true;
            Gradient g = new Gradient();
            g.SetKeys(
                new GradientColorKey[]
                {
                    new GradientColorKey(Color.white, 0f),
                    new GradientColorKey(new Color(0.78f, 0.78f, 0.78f), 1f)
                },
                new GradientAlphaKey[]
                {
                    new GradientAlphaKey(color.a, 0f),
                    new GradientAlphaKey(color.a * 0.6f, 0.45f),
                    new GradientAlphaKey(0f, 1f)
                });
            col.color = new ParticleSystem.MinMaxGradient(g);
            ParticleSystem.SizeOverLifetimeModule sz = ps.sizeOverLifetime;
            sz.enabled = true;
            sz.size = new ParticleSystem.MinMaxCurve(1f, new AnimationCurve(new Keyframe(0f, 0.8f), new Keyframe(1f, endScale)));
            ParticleSystemRenderer pr = go.GetComponent<ParticleSystemRenderer>();
            pr.renderMode = ParticleSystemRenderMode.Billboard;
            pr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            pr.receiveShadows = false;
            pr.sharedMaterial = GetMaterial();
            return ps;
        }

        // Detach a live trail from an object about to be destroyed, stop
        // emitting and let the remaining particles fade out naturally.
        internal static void Release(ParticleSystem ps, Transform newParent, float linger, bool immediate)
        {
            if (ps == null)
                return;
            if (immediate)
            {
                ps.Clear();
                UnityEngine.Object.Destroy(ps.gameObject);
                return;
            }
            ps.Stop(true, ParticleSystemStopBehavior.StopEmitting);
            if (newParent != null)
                ps.transform.SetParent(newParent, true);
            UnityEngine.Object.Destroy(ps.gameObject, linger);
        }
    }
}
