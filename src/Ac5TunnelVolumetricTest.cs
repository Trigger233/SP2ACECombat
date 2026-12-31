using System.Collections.Generic;
using UnityEngine;

namespace SP2AC5Tunnel
{
    // 0.13.104: lightweight fake volumetric light. Additive, opaque-free cone
    // meshes hang under the H5 ceiling and fade out toward the floor. This is
    // deliberately not a raymarched volume and does not change the renderer.
    internal static class Ac5TunnelVolumetricTest
    {
        internal static int Build(Transform root)
        {
            if (root == null || !Ac5Params.B("VolumetricTest", "Enabled", false))
                return 0;

            int count = Mathf.Clamp(Ac5Params.I("VolumetricTest", "Count", 3), 0, 16);
            if (count <= 0)
                return 0;
            float centerX = Ac5Params.F("VolumetricTest", "CenterX", -8705f);
            float zStart = Ac5Params.F("VolumetricTest", "ZStart", 18100f);
            float zStep = Ac5Params.F("VolumetricTest", "ZStep", 332f);
            float topY = Ac5Params.F("VolumetricTest", "TopY", 1126f);
            float bottomY = Ac5Params.F("VolumetricTest", "BottomY", 975f);
            float topRadius = Mathf.Max(0.1f, Ac5Params.F("VolumetricTest", "TopRadius", 4f));
            float bottomRadius = Mathf.Max(topRadius, Ac5Params.F("VolumetricTest", "BottomRadius", 45f));
            float opacity = Mathf.Clamp01(Ac5Params.F("VolumetricTest", "Opacity", 0.10f));
            float colorR = Mathf.Clamp01(Ac5Params.F("VolumetricTest", "ColorR", 1f));
            float colorG = Mathf.Clamp01(Ac5Params.F("VolumetricTest", "ColorG", 0.92f));
            float colorB = Mathf.Clamp01(Ac5Params.F("VolumetricTest", "ColorB", 0.82f));
            int segments = Mathf.Clamp(Ac5Params.I("VolumetricTest", "Segments", 16), 6, 48);

            Shader shader = FindParticleShader();
            if (shader == null)
                return 0;

            Texture2D white = new Texture2D(1, 1, TextureFormat.RGBA32, false);
            white.name = "AC5 Volumetric White";
            white.SetPixel(0, 0, Color.white);
            white.Apply();
            Material mat = new Material(shader);
            mat.name = "AC5 Volumetric Test Material";
            mat.mainTexture = white;
            if (mat.HasProperty("_MainTex"))
                mat.SetTexture("_MainTex", white);
            if (mat.HasProperty("_Color"))
                mat.SetColor("_Color", Color.white);
            if (mat.HasProperty("_TintColor"))
                mat.SetColor("_TintColor", Color.white);

            Color shaftColor = new Color(colorR, colorG, colorB, 1f);
            List<Vector3> verts = new List<Vector3>();
            List<Color> colors = new List<Color>();
            List<int> tris = new List<int>();
            for (int i = 0; i < count; i++)
            {
                float z = zStart + i * zStep;
                AddCone(verts, colors, tris, centerX, topY, bottomY, z,
                    topRadius, bottomRadius, segments, shaftColor, opacity);
            }

            Mesh mesh = new Mesh();
            mesh.name = "AC5 Volumetric Test Shafts";
            mesh.SetVertices(verts);
            mesh.SetColors(colors);
            mesh.SetTriangles(tris, 0, false);
            mesh.RecalculateBounds();

            GameObject go = new GameObject("AC5 Volumetric Test Shafts");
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

            Ac5TunnelPlugin.Log.LogInfo(
                "[AC5Tunnel] volumetric test: shafts=" + count +
                " centerX=" + centerX.ToString("F0") +
                " z=" + zStart.ToString("F0") + " step=" + zStep.ToString("F0") +
                " topY=" + topY.ToString("F0") + " bottomY=" + bottomY.ToString("F0") +
                " topR=" + topRadius.ToString("F1") + " bottomR=" + bottomRadius.ToString("F1") +
                " opacity=" + opacity.ToString("F2") + " shader=" + shader.name);
            return count;
        }

        private static void AddCone(
            List<Vector3> verts, List<Color> colors, List<int> tris,
            float cx, float topY, float bottomY, float cz,
            float topRadius, float bottomRadius, int segments,
            Color color, float opacity)
        {
            Color topColor = new Color(color.r, color.g, color.b, opacity);
            Color bottomColor = new Color(color.r, color.g, color.b, 0f);
            for (int s = 0; s < segments; s++)
            {
                float a = (s / (float)segments) * Mathf.PI * 2f;
                float b = ((s + 1) / (float)segments) * Mathf.PI * 2f;
                float ax = Mathf.Cos(a);
                float az = Mathf.Sin(a);
                float bx = Mathf.Cos(b);
                float bz = Mathf.Sin(b);
                int baseIndex = verts.Count;
                verts.Add(new Vector3(cx + ax * topRadius, topY, cz + az * topRadius));
                verts.Add(new Vector3(cx + bx * topRadius, topY, cz + bz * topRadius));
                verts.Add(new Vector3(cx + ax * bottomRadius, bottomY, cz + az * bottomRadius));
                verts.Add(new Vector3(cx + bx * bottomRadius, bottomY, cz + bz * bottomRadius));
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

        private static Shader FindParticleShader()
        {
            string[] names = {
                "Legacy Shaders/Particles/Additive",
                "Particles/Additive",
                "Mobile/Particles/Additive",
                "Sprites/Default",
                "Unlit/Transparent"
            };
            for (int i = 0; i < names.Length; i++)
            {
                Shader shader = Shader.Find(names[i]);
                if (shader != null)
                    return shader;
            }
            return null;
        }
    }
}
