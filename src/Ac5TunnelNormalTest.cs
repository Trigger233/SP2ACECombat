using System.Collections.Generic;
using Assets.Scripts.Flight;
using UnityEngine;

namespace SP2AC5Tunnel
{
    // 0.13.94-0.13.99: rail-floor normal-map experiment. Only the configured
    // test zone (MinZ..MaxZ) gets the URP/Lit normal overlay; the rest of the
    // tunnel stays on the original unlit shell for A/B comparison.
    internal static class Ac5TunnelNormalTest
    {
        private sealed class Batch
        {
            internal readonly List<Vector3> Positions = new List<Vector3>();
            internal readonly List<Vector3> Normals = new List<Vector3>();
            internal readonly List<Vector2> Uvs = new List<Vector2>();
            internal readonly List<int> Indices = new List<int>();
        }

        internal static int Build(Transform root, TunnelPack pack, Shader lit, Material[] objectMaterials)
        {
            if (root == null || pack == null || lit == null || objectMaterials == null)
                return 0;
            if (!Ac5Params.B("NormalTest", "Enabled", false))
                return 0;

            float horizontalMin = Ac5Params.F("NormalTest", "HorizontalMin", 0.85f);
            float floorBinMeters = Mathf.Max(16f, Ac5Params.F("NormalTest", "FloorBinMeters", 256f));
            float floorTolerance = Mathf.Max(0.1f, Ac5Params.F("NormalTest", "FloorTolerance", 2f));
            float tunnelMinX = Ac5Params.F("NormalTest", "TunnelMinX", -9450f);
            float tunnelMaxX = Ac5Params.F("NormalTest", "TunnelMaxX", -8050f);
            float tunnelMinY = Ac5Params.F("NormalTest", "TunnelMinY", 150f);
            float tunnelMaxY = Ac5Params.F("NormalTest", "TunnelMaxY", 1350f);
            float tunnelMinZ = Ac5Params.F("NormalTest", "TunnelMinZ", -51500f);
            float tunnelMaxZ = Ac5Params.F("NormalTest", "TunnelMaxZ", 23600f);
            float testMinZ = Ac5Params.F("NormalTest", "MinZ", 17920f);
            float testMaxZ = Ac5Params.F("NormalTest", "MaxZ", 18944f);
            float lightMarginZ = Ac5Params.F("NormalTest", "LightZoneMargin", 1500f);
            float offset = Ac5Params.F("NormalTest", "OffsetMeters", 0.35f);
            float normalStrength = Ac5Params.F("NormalTest", "NormalStrength", 4f);
            float bumpScale = Ac5Params.F("NormalTest", "BumpScale", 1.2f);
            float baseColor = Mathf.Clamp01(Ac5Params.F("NormalTest", "BaseColor", 0.65f));
            float smoothness = Mathf.Clamp01(Ac5Params.F("NormalTest", "Smoothness", 0.02f));
            float metallic = Mathf.Clamp01(Ac5Params.F("NormalTest", "Metallic", 0f));
            float lightIntensity = Ac5Params.F("NormalTest", "LightIntensity", 0.9f);
            float lightPitch = Ac5Params.F("NormalTest", "LightPitch", 40f);
            float lightYaw = Ac5Params.F("NormalTest", "LightYaw", 25f);
            float lightR = Mathf.Clamp01(Ac5Params.F("NormalTest", "LightColorR", 0.95f));
            float lightG = Mathf.Clamp01(Ac5Params.F("NormalTest", "LightColorG", 0.97f));
            float lightB = Mathf.Clamp01(Ac5Params.F("NormalTest", "LightColorB", 1f));
            float contrast = Mathf.Max(0.1f, Ac5Params.F("NormalTest", "Contrast", 1.25f));
            float saturation = Mathf.Max(0f, Ac5Params.F("NormalTest", "Saturation", 1.12f));
            float brightness = Ac5Params.F("NormalTest", "Brightness", 0.02f);

            // Pass 1: the floor is the lowest upward-facing surface in each z
            // bin. This gives the same kind of floor-height lookup as the
            // offline geometry check, without hardcoding every tunnel section.
            Dictionary<int, float> floorByBin = new Dictionary<int, float>();
            for (int c = 0; c < pack.Chunks.Length; c++)
            {
                TunnelChunk chunk = pack.Chunks[c];
                for (int s = 0; s < chunk.Submeshes.Length; s++)
                {
                    TunnelSubmesh sub = chunk.Submeshes[s];
                    int[] idx = sub.Indices;
                    for (int k = 0; k + 2 < idx.Length; k += 3)
                    {
                        Vector3 a = sub.Positions[idx[k]];
                        Vector3 b = sub.Positions[idx[k + 1]];
                        Vector3 c3 = sub.Positions[idx[k + 2]];
                        float centerX = (a.x + b.x + c3.x) / 3f;
                        float centerY = (a.y + b.y + c3.y) / 3f;
                        float centerZ = (a.z + b.z + c3.z) / 3f;
                        if (centerX < tunnelMinX || centerX > tunnelMaxX ||
                            centerY < tunnelMinY || centerY > tunnelMaxY ||
                            centerZ < tunnelMinZ || centerZ > tunnelMaxZ ||
                            centerZ < testMinZ || centerZ > testMaxZ)
                            continue;
                        Vector3 n = Vector3.Cross(b - a, c3 - a);
                        if (n.sqrMagnitude < 1e-8f)
                            continue;
                        n.Normalize();
                        if (n.y < horizontalMin)
                            continue;
                        int bin = Mathf.FloorToInt((centerZ - tunnelMinZ) / floorBinMeters);
                        float existing;
                        if (!floorByBin.TryGetValue(bin, out existing) || centerY < existing)
                            floorByBin[bin] = centerY;
                    }
                }
            }

            // Pass 2: copy only triangles at the detected floor height.
            Dictionary<int, Batch> batches = new Dictionary<int, Batch>();
            int selectedTriangles = 0;
            for (int c = 0; c < pack.Chunks.Length; c++)
            {
                TunnelChunk chunk = pack.Chunks[c];
                for (int s = 0; s < chunk.Submeshes.Length; s++)
                {
                    TunnelSubmesh sub = chunk.Submeshes[s];
                    int[] idx = sub.Indices;
                    for (int k = 0; k + 2 < idx.Length; k += 3)
                    {
                        int ia = idx[k];
                        int ib = idx[k + 1];
                        int ic = idx[k + 2];
                        Vector3 a = sub.Positions[ia];
                        Vector3 b = sub.Positions[ib];
                        Vector3 c3 = sub.Positions[ic];
                        float centerX = (a.x + b.x + c3.x) / 3f;
                        float centerY = (a.y + b.y + c3.y) / 3f;
                        float centerZ = (a.z + b.z + c3.z) / 3f;
                        if (centerX < tunnelMinX || centerX > tunnelMaxX ||
                            centerY < tunnelMinY || centerY > tunnelMaxY ||
                            centerZ < tunnelMinZ || centerZ > tunnelMaxZ ||
                            centerZ < testMinZ || centerZ > testMaxZ)
                            continue;
                        Vector3 n = Vector3.Cross(b - a, c3 - a);
                        if (n.sqrMagnitude < 1e-8f)
                            continue;
                        n.Normalize();
                        if (n.y < horizontalMin)
                            continue;
                        int bin = Mathf.FloorToInt((centerZ - tunnelMinZ) / floorBinMeters);
                        float floorY;
                        if (!floorByBin.TryGetValue(bin, out floorY) || centerY > floorY + floorTolerance)
                            continue;
                        Batch batch;
                        if (!batches.TryGetValue(chunk.Submeshes[s].TextureIndex, out batch))
                        {
                            batch = new Batch();
                            batches.Add(chunk.Submeshes[s].TextureIndex, batch);
                        }
                        // Reversed-winding copy for the other side. Each copy is
                        // pushed slightly off the unlit source to avoid z-fighting.
                        AddTriangle(batch, a, b, c3, sub.Uvs[ia], sub.Uvs[ib], sub.Uvs[ic], n, offset);
                        AddTriangle(batch, a, c3, b, sub.Uvs[ia], sub.Uvs[ic], sub.Uvs[ib], -n, offset);
                        selectedTriangles++;
                    }
                }
            }

            int builtMaterials = 0;
            int overlayTriangles = 0;
            foreach (KeyValuePair<int, Batch> kv in batches)
            {
                int texIndex = kv.Key;
                Batch batch = kv.Value;
                if (texIndex < 0 || texIndex >= objectMaterials.Length)
                    continue;
                Material baseMaterial = objectMaterials[texIndex];
                Texture2D baseTex = baseMaterial != null ? baseMaterial.mainTexture as Texture2D : null;
                if (baseTex == null)
                    continue;
                Texture2D gradedBase = CreateGradedTexture(baseTex, contrast, saturation, brightness);

                Mesh mesh = new Mesh();
                mesh.name = "AC5 Normal Test " + texIndex;
                mesh.SetVertices(batch.Positions);
                mesh.SetUVs(0, batch.Uvs);
                mesh.SetNormals(batch.Normals);
                mesh.SetTriangles(batch.Indices, 0, false);
                mesh.RecalculateBounds();
                mesh.RecalculateTangents();

                GameObject go = new GameObject("AC5 Normal Test " + texIndex);
                go.layer = 20;
                go.transform.SetParent(root, false);
                go.transform.localPosition = Vector3.zero;
                go.transform.localRotation = Quaternion.identity;
                go.AddComponent<MeshFilter>().sharedMesh = mesh;
                MeshRenderer renderer = go.AddComponent<MeshRenderer>();
                renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                renderer.receiveShadows = false;
                renderer.lightProbeUsage = UnityEngine.Rendering.LightProbeUsage.Off;
                renderer.reflectionProbeUsage = UnityEngine.Rendering.ReflectionProbeUsage.Off;

                Texture2D normal = CreateNormalMap(baseTex, normalStrength);
                Material mat = new Material(lit);
                mat.name = "AC5 Normal Test Material " + texIndex;
                mat.mainTexture = gradedBase;
                mat.color = Color.white;
                if (mat.HasProperty("_BaseMap"))
                    mat.SetTexture("_BaseMap", gradedBase);
                if (mat.HasProperty("_BaseColor"))
                    mat.SetColor("_BaseColor", new Color(baseColor, baseColor, baseColor, 1f));
                if (mat.HasProperty("_Metallic"))
                    mat.SetFloat("_Metallic", metallic);
                if (mat.HasProperty("_Smoothness"))
                    mat.SetFloat("_Smoothness", smoothness);
                if (mat.HasProperty("_Glossiness"))
                    mat.SetFloat("_Glossiness", smoothness);
                if (mat.HasProperty("_BumpMap") && normal != null)
                {
                    mat.SetTexture("_BumpMap", normal);
                    mat.SetFloat("_BumpScale", bumpScale);
                    mat.EnableKeyword("_NORMALMAP");
                }
                renderer.sharedMaterial = mat;
                builtMaterials++;
                overlayTriangles += batch.Indices.Count / 3;
            }

            if (overlayTriangles > 0)
            {
                GameObject lightGo = new GameObject("AC5 Normal Test Light");
                lightGo.layer = 20;
                lightGo.transform.SetParent(root, false);
                lightGo.transform.localPosition = Vector3.zero;
                lightGo.transform.localRotation = Quaternion.Euler(lightPitch, lightYaw, 0f);
                Light light = lightGo.AddComponent<Light>();
                light.type = LightType.Directional;
                light.color = new Color(lightR, lightG, lightB, 1f);
                light.intensity = lightIntensity;
                light.shadows = LightShadows.None;
                // The test geometry and the rest of the tunnel sit on layer 20;
                // keep the extra light away from player aircraft where supported.
                light.cullingMask = 1 << 20;
                light.enabled = false;
                Ac5TunnelNormalTestLight toggler = lightGo.AddComponent<Ac5TunnelNormalTestLight>();
                toggler.Initialize(light, testMinZ, testMaxZ, lightMarginZ);
            }

            Ac5TunnelPlugin.Log.LogInfo(
                "[AC5Tunnel] normal test: zoneZ=" + testMinZ.ToString("F0") + ".." + testMaxZ.ToString("F0") +
                " bins=" + floorByBin.Count +
                " selectedTris=" + selectedTriangles +
                " overlayTris=" + overlayTriangles +
                " materials=" + builtMaterials +
                " floorTolerance=" + floorTolerance.ToString("F1") +
                " contrast=" + contrast.ToString("F2") +
                " saturation=" + saturation.ToString("F2") +
                " normalStrength=" + normalStrength.ToString("F2") +
                " bumpScale=" + bumpScale.ToString("F2") +
                " light=" + lightIntensity.ToString("F2"));
            return overlayTriangles;
        }

        private static void AddTriangle(
            Batch batch, Vector3 a, Vector3 b, Vector3 c,
            Vector2 ua, Vector2 ub, Vector2 uc, Vector3 normal, float offset)
        {
            int baseIndex = batch.Positions.Count;
            batch.Positions.Add(a + normal * offset);
            batch.Positions.Add(b + normal * offset);
            batch.Positions.Add(c + normal * offset);
            batch.Normals.Add(normal);
            batch.Normals.Add(normal);
            batch.Normals.Add(normal);
            batch.Uvs.Add(ua);
            batch.Uvs.Add(ub);
            batch.Uvs.Add(uc);
            batch.Indices.Add(baseIndex);
            batch.Indices.Add(baseIndex + 1);
            batch.Indices.Add(baseIndex + 2);
        }

        internal static Texture2D CreateNormalMap(Texture2D source, float strength)
        {
            int w = source.width;
            int h = source.height;
            Color32[] px = source.GetPixels32();
            float[] lum = new float[w * h];
            for (int i = 0; i < px.Length; i++)
                lum[i] = (0.299f * px[i].r + 0.587f * px[i].g + 0.114f * px[i].b) / 255f;

            Texture2D normal = new Texture2D(w, h, TextureFormat.RGBA32, true, true);
            normal.name = source.name + " Normal";
            Color32[] np = new Color32[w * h];
            for (int y = 0; y < h; y++)
            {
                int ym = y > 0 ? y - 1 : y;
                int yp = y < h - 1 ? y + 1 : y;
                int row = y * w;
                for (int x = 0; x < w; x++)
                {
                    int xm = x > 0 ? x - 1 : x;
                    int xp = x < w - 1 ? x + 1 : x;
                    float dx = (lum[row + xp] - lum[row + xm]) * strength;
                    float dy = (lum[yp * w + x] - lum[ym * w + x]) * strength;
                    float nx = -dx;
                    float ny = -dy;
                    float inv = 1f / Mathf.Sqrt(nx * nx + ny * ny + 1f);
                    np[row + x] = new Color32(
                        (byte)Mathf.Clamp(Mathf.RoundToInt((nx * inv * 0.5f + 0.5f) * 255f), 0, 255),
                        (byte)Mathf.Clamp(Mathf.RoundToInt((ny * inv * 0.5f + 0.5f) * 255f), 0, 255),
                        (byte)Mathf.Clamp(Mathf.RoundToInt((inv * 0.5f + 0.5f) * 255f), 0, 255),
                        255);
                }
            }
            normal.wrapMode = source.wrapMode;
            normal.filterMode = FilterMode.Trilinear;
            normal.anisoLevel = 8;
            normal.SetPixels32(np);
            normal.Apply(true, false);
            return normal;
        }

        private static Texture2D CreateGradedTexture(
            Texture2D source, float contrast, float saturation, float brightness)
        {
            if (Mathf.Abs(contrast - 1f) < 0.001f &&
                Mathf.Abs(saturation - 1f) < 0.001f &&
                Mathf.Abs(brightness) < 0.001f)
                return source;
            Color32[] px = source.GetPixels32();
            Color32[] outp = new Color32[px.Length];
            for (int i = 0; i < px.Length; i++)
            {
                float r = px[i].r / 255f;
                float g = px[i].g / 255f;
                float b = px[i].b / 255f;
                float lum = 0.299f * r + 0.587f * g + 0.114f * b;
                r = lum + (r - lum) * saturation;
                g = lum + (g - lum) * saturation;
                b = lum + (b - lum) * saturation;
                r = (r - 0.5f) * contrast + 0.5f + brightness;
                g = (g - 0.5f) * contrast + 0.5f + brightness;
                b = (b - 0.5f) * contrast + 0.5f + brightness;
                outp[i] = new Color32(
                    (byte)Mathf.Clamp(Mathf.RoundToInt(r * 255f), 0, 255),
                    (byte)Mathf.Clamp(Mathf.RoundToInt(g * 255f), 0, 255),
                    (byte)Mathf.Clamp(Mathf.RoundToInt(b * 255f), 0, 255),
                    px[i].a);
            }
            Texture2D graded = new Texture2D(source.width, source.height, TextureFormat.RGBA32, true);
            graded.name = source.name + " Contrast";
            graded.wrapMode = source.wrapMode;
            graded.filterMode = FilterMode.Trilinear;
            graded.anisoLevel = 8;
            graded.SetPixels32(outp);
            graded.Apply(true, false);
            return graded;
        }
    }

    // The test light is enabled only around the test zone, and only for the
    // local client's rendering. Non-test tunnel sections stay untouched.
    internal sealed class Ac5TunnelNormalTestLight : MonoBehaviour
    {
        private Light _light;
        private float _minZ;
        private float _maxZ;
        private float _marginZ;
        private bool _on;
        private bool _initialized;

        internal void Initialize(Light light, float minZ, float maxZ, float marginZ)
        {
            _light = light;
            _minZ = minZ;
            _maxZ = maxZ;
            _marginZ = marginZ;
            _initialized = true;
            if (_light != null)
                _light.enabled = false;
        }

        private void Update()
        {
            if (!_initialized || _light == null)
                return;
            bool near = false;
            try
            {
                FlightSceneScript scene = FlightSceneScript.Instance;
                if (scene != null && scene.LocalPlayer != null)
                {
                    Vector3 local = Ac5TunnelPlugin.ArenaLocalPoint(scene.LocalPlayer.GlobalPosition);
                    near = local.z >= _minZ - _marginZ && local.z <= _maxZ + _marginZ;
                }
            }
            catch { }
            if (near == _on)
                return;
            _on = near;
            _light.enabled = near;
            Ac5TunnelPlugin.Log.LogInfo("[AC5Tunnel] normal test light " + (near ? "on" : "off"));
        }
    }
}
