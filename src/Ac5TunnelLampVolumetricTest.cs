using System.Collections.Generic;
using UnityEngine;

namespace SP2AC5Tunnel
{
    // 0.13.106/0.13.107: automatic-lamp volumetric prototype. Uses the 16 H5
    // wall-lamp positions back-projected from tex005 and the wall UVs. The
    // beams are enlarged, and a stack of soft alpha-blended billboard halos
    // along each beam provides a cheap scattering layer.
    internal static class Ac5TunnelLampVolumetricTest
    {
        internal static int Build(Transform root)
        {
            if (root == null || !Ac5Params.B("LampVolumetricTest", "Enabled", false))
                return 0;
            float[][] lamps = Ac5TunnelLampData.H5WallLamps;
            if (lamps == null || lamps.Length == 0)
                return 0;

            float opacity = Mathf.Clamp01(Ac5Params.F("LampVolumetricTest", "Opacity", 0.06f));
            float length = Mathf.Max(2f, Ac5Params.F("LampVolumetricTest", "Length", 60f));
            float topRadius = Mathf.Max(0.1f, Ac5Params.F("LampVolumetricTest", "TopRadius", 2f));
            float bottomRadius = Mathf.Max(topRadius, Ac5Params.F("LampVolumetricTest", "BottomRadius", 18f));
            float downTilt = Ac5Params.F("LampVolumetricTest", "DownTilt", 0.2f);
            float startOffset = Ac5Params.F("LampVolumetricTest", "StartOffset", 0.6f);
            float colorR = Mathf.Clamp01(Ac5Params.F("LampVolumetricTest", "ColorR", 1f));
            float colorG = Mathf.Clamp01(Ac5Params.F("LampVolumetricTest", "ColorG", 0.9f));
            float colorB = Mathf.Clamp01(Ac5Params.F("LampVolumetricTest", "ColorB", 0.82f));
            int segments = Mathf.Clamp(Ac5Params.I("LampVolumetricTest", "Segments", 16), 6, 32);
            bool scatterHalo = Ac5Params.B("LampVolumetricTest", "ScatterHalo", true);
            bool showCone = Ac5Params.B("LampVolumetricTest", "ShowCone", false);
            int haloCount = Mathf.Clamp(Ac5Params.I("LampVolumetricTest", "HaloCount", 5), 2, 12);
            float haloOpacity = Mathf.Clamp01(Ac5Params.F("LampVolumetricTest", "HaloOpacity", 0.08f));
            float haloSizeStart = Mathf.Max(0.5f, Ac5Params.F("LampVolumetricTest", "HaloSizeStart", 6f));
            float haloSizeEnd = Mathf.Max(haloSizeStart, Ac5Params.F("LampVolumetricTest", "HaloSizeEnd", 26f));

            Shader shader = FindShader();
            if (shader == null)
                return 0;
            Texture2D white = new Texture2D(1, 1, TextureFormat.RGBA32, false);
            white.name = "AC5 Lamp Volumetric White";
            white.SetPixel(0, 0, Color.white);
            white.Apply();
            Material mat = new Material(shader);
            mat.name = "AC5 Lamp Volumetric Material";
            mat.mainTexture = white;
            if (mat.HasProperty("_MainTex"))
                mat.SetTexture("_MainTex", white);
            if (mat.HasProperty("_Color"))
                mat.SetColor("_Color", Color.white);

            Color color = new Color(colorR, colorG, colorB, 1f);
            List<Vector3> verts = new List<Vector3>();
            List<Vector2> uvs = new List<Vector2>();
            List<Color> colors = new List<Color>();
            List<int> tris = new List<int>();
            for (int i = 0; i < lamps.Length; i++)
            {
                float[] lamp = lamps[i];
                if (lamp == null || lamp.Length < 6)
                    continue;
                Vector3 pos = new Vector3(lamp[0], lamp[1], lamp[2]);
                Vector3 inward = new Vector3(lamp[3], lamp[4], lamp[5]);
                if (inward.sqrMagnitude < 1e-6f)
                    continue;
                inward.Normalize();
                Vector3 dir = (inward + Vector3.down * downTilt).normalized;
                Vector3 start = pos + inward * startOffset;
                if (showCone)
                {
                    AddCone(verts, uvs, colors, tris, start, dir, length, topRadius, bottomRadius,
                        segments, color, opacity);
                }
            }

            if (showCone && verts.Count > 0)
            {
                Mesh mesh = new Mesh();
                mesh.name = "AC5 Lamp Volumetric Cones";
                mesh.SetVertices(verts);
                mesh.SetUVs(0, uvs);
                mesh.SetColors(colors);
                mesh.SetTriangles(tris, 0, false);
                mesh.RecalculateBounds();

                GameObject go = new GameObject("AC5 Lamp Volumetric Cones");
                go.layer = 20;
                go.transform.SetParent(root, false);
                go.transform.localPosition = Vector3.zero;
                go.transform.localRotation = Quaternion.identity;
                go.AddComponent<MeshFilter>().sharedMesh = mesh;
                MeshRenderer renderer = go.AddComponent<MeshRenderer>();
                renderer.sharedMaterial = mat;
                renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                renderer.receiveShadows = false;
                renderer.lightProbeUsage = UnityEngine.Rendering.LightProbeUsage.Off;
                renderer.reflectionProbeUsage = UnityEngine.Rendering.ReflectionProbeUsage.Off;
            }

            int haloObjects = 0;
            if (scatterHalo)
            {
                Texture2D haloTexture = CreateRadialTexture(64);
                Material[] haloMaterials = new Material[haloCount];
                for (int j = 0; j < haloCount; j++)
                {
                    float t = haloCount == 1 ? 0f : j / (float)(haloCount - 1);
                    float alpha = haloOpacity * Mathf.Lerp(1f, 0.35f, t);
                    Material haloMat = new Material(shader);
                    haloMat.name = "AC5 Lamp Halo Material " + j;
                    haloMat.mainTexture = haloTexture;
                    if (haloMat.HasProperty("_MainTex"))
                        haloMat.SetTexture("_MainTex", haloTexture);
                    if (haloMat.HasProperty("_Color"))
                        haloMat.SetColor("_Color", new Color(colorR, colorG, colorB, alpha));
                    haloMaterials[j] = haloMat;
                }
                Mesh quad = CreateQuadMesh();
                for (int i = 0; i < lamps.Length; i++)
                {
                    float[] lamp = lamps[i];
                    if (lamp == null || lamp.Length < 6)
                        continue;
                    Vector3 pos = new Vector3(lamp[0], lamp[1], lamp[2]);
                    Vector3 inward = new Vector3(lamp[3], lamp[4], lamp[5]);
                    if (inward.sqrMagnitude < 1e-6f)
                        continue;
                    inward.Normalize();
                    Vector3 dir = (inward + Vector3.down * downTilt).normalized;
                    Vector3 start = pos + inward * startOffset;
                    for (int j = 0; j < haloCount; j++)
                    {
                        float t = haloCount == 1 ? 0f : j / (float)(haloCount - 1);
                        float at = Mathf.Lerp(0.15f, 0.9f, t);
                        float size = Mathf.Lerp(haloSizeStart, haloSizeEnd, t);
                        GameObject halo = new GameObject("AC5 Lamp Halo " + i + "_" + j);
                        halo.layer = 20;
                        halo.transform.SetParent(root, false);
                        halo.transform.localPosition = start + dir * (length * at);
                        halo.transform.localScale = Vector3.one * size;
                        halo.AddComponent<MeshFilter>().sharedMesh = quad;
                        MeshRenderer haloRenderer = halo.AddComponent<MeshRenderer>();
                        haloRenderer.sharedMaterial = haloMaterials[j];
                        haloRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                        haloRenderer.receiveShadows = false;
                        haloRenderer.lightProbeUsage = UnityEngine.Rendering.LightProbeUsage.Off;
                        haloRenderer.reflectionProbeUsage = UnityEngine.Rendering.ReflectionProbeUsage.Off;
                        halo.AddComponent<Ac5TunnelBillboard>();
                        haloObjects++;
                    }
                }
            }

            Ac5TunnelPlugin.Log.LogInfo(
                "[AC5Tunnel] lamp volumetric test: lamps=" + lamps.Length +
                " length=" + length.ToString("F1") +
                " topR=" + topRadius.ToString("F1") +
                " bottomR=" + bottomRadius.ToString("F1") +
                " opacity=" + opacity.ToString("F2") +
                " showCone=" + showCone +
                " scatterHalo=" + scatterHalo +
                " halos=" + haloObjects +
                " haloOpacity=" + haloOpacity.ToString("F2") +
                " shader=" + shader.name);
            return lamps.Length;
        }

        private static void AddCone(
            List<Vector3> verts, List<Vector2> uvs, List<Color> colors, List<int> tris,
            Vector3 start, Vector3 dir, float length, float topRadius, float bottomRadius,
            int segments, Color color, float opacity)
        {
            Vector3 u = Vector3.Cross(dir, Vector3.up);
            if (u.sqrMagnitude < 1e-6f)
                u = Vector3.Cross(dir, Vector3.right);
            u.Normalize();
            Vector3 v = Vector3.Cross(dir, u).normalized;
            Vector3 end = start + dir * length;
            Color topColor = new Color(color.r, color.g, color.b, opacity);
            Color bottomColor = new Color(color.r, color.g, color.b, 0f);
            for (int s = 0; s < segments; s++)
            {
                float a = (s / (float)segments) * Mathf.PI * 2f;
                float b = ((s + 1) / (float)segments) * Mathf.PI * 2f;
                Vector3 da = u * Mathf.Cos(a) + v * Mathf.Sin(a);
                Vector3 db = u * Mathf.Cos(b) + v * Mathf.Sin(b);
                int baseIndex = verts.Count;
                verts.Add(start + da * topRadius);
                verts.Add(start + db * topRadius);
                verts.Add(end + da * bottomRadius);
                verts.Add(end + db * bottomRadius);
                uvs.Add(Vector2.zero);
                uvs.Add(Vector2.zero);
                uvs.Add(Vector2.zero);
                uvs.Add(Vector2.zero);
                colors.Add(topColor);
                colors.Add(topColor);
                colors.Add(bottomColor);
                colors.Add(bottomColor);
                tris.Add(baseIndex);
                tris.Add(baseIndex + 2);
                tris.Add(baseIndex + 1);
                tris.Add(baseIndex + 1);
                tris.Add(baseIndex + 2);
                tris.Add(baseIndex + 3);
            }
        }

        private static Shader FindShader()
        {
            string[] names = {
                "Sprites/Default",
                "Legacy Shaders/Particles/Alpha Blended",
                "Unlit/Transparent",
                "Unlit/Texture"
            };
            for (int i = 0; i < names.Length; i++)
            {
                Shader shader = Shader.Find(names[i]);
                if (shader != null)
                    return shader;
            }
            return null;
        }

        private static Texture2D CreateRadialTexture(int size)
        {
            Texture2D tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
            tex.name = "AC5 Lamp Halo Radial";
            tex.wrapMode = TextureWrapMode.Clamp;
            tex.filterMode = FilterMode.Bilinear;
            Color32[] px = new Color32[size * size];
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float dx = ((x + 0.5f) / size) * 2f - 1f;
                    float dy = ((y + 0.5f) / size) * 2f - 1f;
                    float r = Mathf.Sqrt(dx * dx + dy * dy);
                    float a = Mathf.Clamp01(1f - r);
                    a *= a;
                    px[y * size + x] = new Color32(255, 255, 255, (byte)Mathf.RoundToInt(a * 255f));
                }
            }
            tex.SetPixels32(px);
            tex.Apply();
            return tex;
        }

        private static Mesh CreateQuadMesh()
        {
            Mesh mesh = new Mesh();
            mesh.name = "AC5 Lamp Halo Quad";
            mesh.SetVertices(new List<Vector3>
            {
                new Vector3(-0.5f, -0.5f, 0f),
                new Vector3(0.5f, -0.5f, 0f),
                new Vector3(0.5f, 0.5f, 0f),
                new Vector3(-0.5f, 0.5f, 0f)
            });
            mesh.SetUVs(0, new List<Vector2>
            {
                new Vector2(0f, 0f),
                new Vector2(1f, 0f),
                new Vector2(1f, 1f),
                new Vector2(0f, 1f)
            });
            mesh.SetTriangles(new int[] { 0, 2, 1, 0, 3, 2 }, 0, false);
            mesh.RecalculateBounds();
            return mesh;
        }
    }

    internal sealed class Ac5TunnelBillboard : MonoBehaviour
    {
        private void LateUpdate()
        {
            try
            {
                Camera cam = Camera.main;
                if (cam != null)
                    transform.rotation = cam.transform.rotation;
            }
            catch { }
        }
    }
}
