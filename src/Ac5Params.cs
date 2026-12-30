using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;

namespace SP2AC5Tunnel
{
    // 2026-12-30 (0.13.26): external parameter file support.
    // The file lives at <plugin dir>\resources\params.cfg (BepInEx-style
    // sections and key = value lines, # / ; comments). It is the parameter
    // package: tuning values can be updated without rebuilding the DLL or
    // replacing the resource pack. Missing keys fall back to the built-in
    // defaults below (which are the 0.13.25 values).
    internal static class Ac5Params
    {
        private static readonly Dictionary<string, string> Values =
            new Dictionary<string, string>();
        // 0.13.36: local overrides written by the game (Gravy) config menu.
        // params.local.cfg sits next to params.cfg, wins over it at startup,
        // and is NOT part of the shipped parameter package.
        private static readonly Dictionary<string, string> LocalOverrides =
            new Dictionary<string, string>();
        private static readonly object SaveSync = new object();
        internal static string LocalPath = "";
        private static bool _loaded;
        internal static string FilePath = "";
        internal static string LoadError = "";
        internal static bool FileExists;

        internal static void EnsureLoaded()
        {
            if (_loaded)
                return;
            _loaded = true;
            try
            {
                string dir = Path.GetDirectoryName(
                    Assembly.GetExecutingAssembly().Location);
                Load(Path.Combine(dir, "resources", "params.cfg"));
            }
            catch (Exception e)
            {
                LoadError = e.Message;
            }
        }

        internal static void Load(string path)
        {
            FilePath = path ?? "";
            Values.Clear();
            LocalOverrides.Clear();
            FileExists = false;
            LoadError = "";
            try
            {
                if (string.IsNullOrEmpty(path))
                {
                    LoadError = "params file not found";
                    return;
                }
                LocalPath = Path.Combine(Path.GetDirectoryName(path) ?? "", "params.local.cfg");
                if (File.Exists(path))
                {
                    FileExists = true;
                    Parse(path, Values);
                }
                else
                {
                    LoadError = "params file not found: " + path;
                }
                if (File.Exists(LocalPath))
                {
                    Parse(LocalPath, LocalOverrides);
                    foreach (KeyValuePair<string, string> kv in LocalOverrides)
                        Values[kv.Key] = kv.Value;
                }
            }
            catch (Exception e)
            {
                LoadError = e.Message;
            }
        }

        private static void Parse(string path, Dictionary<string, string> target)
        {
            string section = "";
            string[] lines = File.ReadAllLines(path);
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i].Trim();
                if (line.Length == 0 || line[0] == '#' || line[0] == ';')
                    continue;
                if (line[0] == '[')
                {
                    int end = line.IndexOf(']');
                    if (end > 1)
                        section = line.Substring(1, end - 1).Trim();
                    continue;
                }
                int eq = line.IndexOf('=');
                if (eq <= 0)
                    continue;
                string key = line.Substring(0, eq).Trim();
                string val = line.Substring(eq + 1).Trim();
                int hash = val.IndexOf('#');
                if (hash >= 0)
                    val = val.Substring(0, hash).Trim();
                if (key.Length == 0)
                    continue;
                target[MakeKey(section, key)] = val;
            }
        }

        // Called when a Gravy / BepInEx ConfigEntry is changed by the user.
        // Persists the key into resources\params.local.cfg so the next game
        // start keeps the user's choice (instead of params.cfg resetting it).
        internal static void SaveOverride<T>(string section, string key, T value)
        {
            try
            {
                EnsureLoaded();
                string text = Convert.ToString(value, CultureInfo.InvariantCulture);
                SaveOverride(section, key, text);
            }
            catch { }
        }

        internal static void SaveOverride(string section, string key, string value)
        {
            try
            {
                EnsureLoaded();
                lock (SaveSync)
                {
                    string k = MakeKey(section, key);
                    LocalOverrides[k] = value ?? "";
                    Values[k] = value ?? "";
                    if (string.IsNullOrEmpty(LocalPath))
                        return;
                    StringBuilder sb = new StringBuilder();
                    sb.AppendLine("# Local overrides written by the game config menu (Gravy).");
                    sb.AppendLine("# Delete this file to fall back to resources\\params.cfg.");
                    Dictionary<string, List<string>> sections =
                        new Dictionary<string, List<string>>();
                    List<string> order = new List<string>();
                    foreach (KeyValuePair<string, string> kv in LocalOverrides)
                    {
                        int slash = kv.Key.IndexOf('/');
                        if (slash <= 0)
                            continue;
                        string sec = kv.Key.Substring(0, slash);
                        string name = kv.Key.Substring(slash + 1);
                        List<string> list;
                        if (!sections.TryGetValue(sec, out list))
                        {
                            list = new List<string>();
                            sections[sec] = list;
                            order.Add(sec);
                        }
                        list.Add(name + " = " + kv.Value);
                    }
                    for (int i = 0; i < order.Count; i++)
                    {
                        sb.AppendLine("[" + order[i] + "]");
                        List<string> list = sections[order[i]];
                        for (int j = 0; j < list.Count; j++)
                            sb.AppendLine(list[j]);
                    }
                    string dir = Path.GetDirectoryName(LocalPath);
                    if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                        Directory.CreateDirectory(dir);
                    File.WriteAllText(LocalPath, sb.ToString());
                }
            }
            catch { }
        }

        private static string MakeKey(string section, string key)
        {
            return (section + "/" + key).ToLowerInvariant();
        }

        internal static bool Has(string section, string key)
        {
            EnsureLoaded();
            return Values.ContainsKey(MakeKey(section, key));
        }

        internal static string S(string section, string key, string def)
        {
            EnsureLoaded();
            string v;
            if (Values.TryGetValue(MakeKey(section, key), out v))
                return v;
            return def;
        }

        internal static float F(string section, string key, float def)
        {
            EnsureLoaded();
            string v;
            if (Values.TryGetValue(MakeKey(section, key), out v))
            {
                float f;
                if (float.TryParse(v, NumberStyles.Float,
                    CultureInfo.InvariantCulture, out f))
                    return f;
            }
            return def;
        }

        internal static int I(string section, string key, int def)
        {
            EnsureLoaded();
            string v;
            if (Values.TryGetValue(MakeKey(section, key), out v))
            {
                int i;
                if (int.TryParse(v, NumberStyles.Integer,
                    CultureInfo.InvariantCulture, out i))
                    return i;
            }
            return def;
        }

        internal static bool B(string section, string key, bool def)
        {
            EnsureLoaded();
            string v;
            if (Values.TryGetValue(MakeKey(section, key), out v))
            {
                if (v == "1" || v.Equals("true", StringComparison.OrdinalIgnoreCase))
                    return true;
                if (v == "0" || v.Equals("false", StringComparison.OrdinalIgnoreCase))
                    return false;
            }
            return def;
        }

        internal static float[] Floats(string section, string key, float[] def)
        {
            EnsureLoaded();
            string v;
            if (!Values.TryGetValue(MakeKey(section, key), out v))
                return def;
            string[] parts = v.Split(',');
            List<float> list = new List<float>();
            for (int i = 0; i < parts.Length; i++)
            {
                float f;
                if (float.TryParse(parts[i].Trim(), NumberStyles.Float,
                    CultureInfo.InvariantCulture, out f))
                    list.Add(f);
            }
            return list.Count > 0 ? list.ToArray() : def;
        }

        internal static int[] Ints(string section, string key, int[] def)
        {
            EnsureLoaded();
            string v;
            if (!Values.TryGetValue(MakeKey(section, key), out v))
                return def;
            string[] parts = v.Split(',');
            List<int> list = new List<int>();
            for (int i = 0; i < parts.Length; i++)
            {
                int n;
                if (int.TryParse(parts[i].Trim(), NumberStyles.Integer,
                    CultureInfo.InvariantCulture, out n))
                    list.Add(n);
            }
            return list.Count > 0 ? list.ToArray() : def;
        }
    }
}
