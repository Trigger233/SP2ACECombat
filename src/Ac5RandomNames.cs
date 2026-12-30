using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace SP2AC5Tunnel
{
    // Same random-name pool as SP2SandboxAdmin: every non-empty cell of
    // BepInEx/config/SP2SandboxAdmin/name.csv (copied once from the legacy
    // F:\Desktop\name.csv if missing). One random name per tunnel unit.
    internal static class Ac5RandomNames
    {
        private const string LegacyCsvPath = @"F:\Desktop\name.csv";
        private static readonly List<string> Names = new List<string>();
        private static DateTime _loadedWriteTime = DateTime.MinValue;
        private static bool _loaded;

        private static string CsvPath
        {
            get
            {
                try
                {
                    return Path.Combine(BepInEx.Paths.ConfigPath, "SP2SandboxAdmin", "name.csv");
                }
                catch { return LegacyCsvPath; }
            }
        }

        private static void AddCell(List<string> list, StringBuilder cell)
        {
            string value = cell.ToString().Trim();
            cell.Length = 0;
            if (value.Length == 0)
                return;
            if (value == "\\n" || value == "\\r\\n")
                return;
            list.Add(value);
        }

        private static void Reload()
        {
            _loaded = true;
            Names.Clear();
            try
            {
                string csvPath = CsvPath;
                if (!File.Exists(csvPath) && File.Exists(LegacyCsvPath))
                {
                    try
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(csvPath));
                        File.Copy(LegacyCsvPath, csvPath, false);
                    }
                    catch { }
                }
                if (!File.Exists(csvPath))
                {
                    Ac5TunnelPlugin.Log.LogWarning("[AC5Tunnel] random name csv missing: " + csvPath);
                    return;
                }
                _loadedWriteTime = File.GetLastWriteTimeUtc(csvPath);
                string text = File.ReadAllText(csvPath, Encoding.UTF8);
                StringBuilder cell = new StringBuilder();
                bool quoted = false;
                for (int i = 0; i < text.Length; i++)
                {
                    char c = text[i];
                    if (quoted)
                    {
                        if (c == '"')
                        {
                            if (i + 1 < text.Length && text[i + 1] == '"')
                            {
                                cell.Append('"');
                                i++;
                            }
                            else quoted = false;
                        }
                        else cell.Append(c);
                    }
                    else if (c == '"') quoted = true;
                    else if (c == ',' || c == '\r' || c == '\n')
                        AddCell(Names, cell);
                    else cell.Append(c);
                }
                AddCell(Names, cell);
                Ac5TunnelPlugin.Log.LogInfo("[AC5Tunnel] random name pool loaded count=" + Names.Count + " path=" + csvPath);
            }
            catch (Exception e)
            {
                Ac5TunnelPlugin.Log.LogWarning("[AC5Tunnel] random name csv load failed: " + e.Message);
            }
        }

        internal static string Pick(string fallback)
        {
            try
            {
                string csvPath = CsvPath;
                DateTime write = File.Exists(csvPath) ? File.GetLastWriteTimeUtc(csvPath) : DateTime.MinValue;
                if (!_loaded || write != _loadedWriteTime)
                    Reload();
            }
            catch { if (!_loaded) Reload(); }
            if (Names.Count == 0)
                return fallback;
            string name = Names[UnityEngine.Random.Range(0, Names.Count)];
            return string.IsNullOrEmpty(name) ? fallback : name;
        }
    }
}
