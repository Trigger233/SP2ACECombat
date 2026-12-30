using System;
using System.Globalization;
using System.IO;
using System.Text;
using Assets.Scripts;
using Assets.Scripts.Craft;
using Assets.Scripts.Flight;
using UnityEngine;

namespace SP2AC5Tunnel
{
    // 0.13.86: local-flight recorder for the future AC5 tunnel ghost aircraft.
    // While the local aircraft is inside the tunnel, sample the cockpit
    // position and rotation in arena-local coordinates (20 Hz by default) and
    // write a CSV under <plugin dir>\tracks\. Each tunnel visit is one file.
    // Read-only: never touches controls, physics, networking or the craft.
    internal sealed class Ac5FlightRecorder : MonoBehaviour
    {
        private const float StopDelaySeconds = 1.0f;
        private StreamWriter _writer;
        private float _startTime;
        private float _nextSampleTime;
        private float _outsideSince = -1f;
        private int _sampleCount;
        private int _sampleHz = 20;
        private string _currentPath;

        private void OnEnable()
        {
            _outsideSince = -1f;
        }

        private void OnDisable()
        {
            FinishRecording();
            _outsideSince = -1f;
        }

        private void OnDestroy()
        {
            FinishRecording();
        }

        private void OnApplicationQuit()
        {
            FinishRecording();
        }

        private void FixedUpdate()
        {
            try
            {
                bool enabled = Ac5TunnelPlugin.GhostRecordEnabled == null ||
                    Ac5TunnelPlugin.GhostRecordEnabled.Value;
                if (!enabled)
                {
                    if (_writer != null)
                        FinishRecording();
                    return;
                }
                FlightSceneScript scene = FlightSceneScript.Instance;
                FlightScenePlayer player = scene != null ? scene.LocalPlayer : null;
                AircraftScript ac = player != null ? player.Aircraft : null;
                bool inside = false;
                try
                {
                    inside = ac != null && Ac5EnvironmentFix.InsideTunnel(scene);
                }
                catch { }
                float now = Time.unscaledTime;
                if (!inside || ac == null)
                {
                    if (_writer != null)
                    {
                        if (_outsideSince < 0f)
                            _outsideSince = now;
                        else if (now - _outsideSince >= StopDelaySeconds)
                            FinishRecording();
                    }
                    return;
                }
                _outsideSince = -1f;
                if (_writer == null)
                    BeginRecording(ac);
                if (_writer == null)
                    return;
                float simNow = Time.time;
                if (_nextSampleTime <= 0f)
                {
                    _startTime = simNow;
                    _nextSampleTime = simNow;
                }
                // 0.13.90: sample in FixedUpdate (same clock as the physics
                // pose) so render-frame timing can no longer alias against
                // the 50 Hz physics transform update.
                if (simNow >= _nextSampleTime - 0.0001f)
                {
                    WriteSample(ac, Mathf.Max(0f, simNow - _startTime));
                    _nextSampleTime += 1f / Mathf.Max(1, _sampleHz);
                }
                if (simNow - _nextSampleTime > 0.5f)
                    _nextSampleTime = simNow + 1f / Mathf.Max(1, _sampleHz);
            }
            catch { }
        }

        private void BeginRecording(AircraftScript ac)
        {
            try
            {
                FinishRecording();
                _sampleHz = Ac5TunnelPlugin.GhostSampleHz != null
                    ? Mathf.Clamp(Ac5TunnelPlugin.GhostSampleHz.Value, 5, 60) : 20;
                string dir = Path.Combine(Ac5TunnelPlugin.PluginDirectory, "tracks");
                if (!Directory.Exists(dir))
                    Directory.CreateDirectory(dir);
                string timeName = DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
                string path = Path.Combine(dir, "track_" + timeName + ".csv");
                int suffix = 1;
                while (File.Exists(path))
                {
                    suffix++;
                    path = Path.Combine(dir, "track_" + timeName + "_" +
                        suffix.ToString(CultureInfo.InvariantCulture) + ".csv");
                }
                _writer = new StreamWriter(path, false, new UTF8Encoding(false));
                _currentPath = path;
                _sampleCount = 0;
                _startTime = Time.time;
                _nextSampleTime = _startTime;
                string craftName = "unknown";
                try { craftName = ac != null ? ac.name : "unknown"; } catch { }
                _writer.WriteLine("# AC5Tunnel ghost track v1");
                _writer.WriteLine("# aircraft=" + craftName);
                _writer.WriteLine("# sample_hz=" + _sampleHz.ToString(CultureInfo.InvariantCulture));
                _writer.WriteLine("# space=arena-local body position, arena-local cockpit rotation (quaternion x y z w)");
                _writer.WriteLine("# saved_at=" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
                _writer.WriteLine("time,x,y,z,qx,qy,qz,qw");
                Ac5TunnelPlugin.Log.LogInfo("[AC5Tunnel] ghost track recording started: " + path);
            }
            catch (Exception e)
            {
                Ac5TunnelPlugin.Log.LogWarning("[AC5Tunnel] ghost track recording failed to start: " + e.Message);
                FinishRecording();
            }
        }

        private void WriteSample(AircraftScript ac, float t)
        {
            try
            {
                if (_writer == null || ac == null)
                    return;
                Transform tr = ac.MainCockpit != null ? ac.MainCockpit.transform : ac.transform;
                if (tr == null)
                    return;
                // 0.13.89: use the aircraft's body/frame position (the same
                // point as FlightScenePlayer.GlobalPosition) instead of the
                // cockpit transform, so cockpit bob/shake is not recorded as
                // ghost path jitter. Orientation still comes from the cockpit
                // (the craft root's forward is not the real heading in SP2).
                Vector3 absolute;
                try
                {
                    FlightSceneScript scene = FlightSceneScript.Instance;
                    FlightScenePlayer player = scene != null ? scene.LocalPlayer : null;
                    absolute = player != null
                        ? player.GlobalPosition
                        : Utility.ConvertFloatingOriginToAbsolutePosition(tr.position);
                }
                catch
                {
                    absolute = Utility.ConvertFloatingOriginToAbsolutePosition(tr.position);
                }
                Vector3 p = Ac5TunnelPlugin.ArenaLocalPoint(absolute);
                Quaternion q = Ac5TunnelPlugin.ArenaLocalRotation(tr.rotation);
                _writer.WriteLine(
                    t.ToString("F4", CultureInfo.InvariantCulture) + "," +
                    p.x.ToString("F4", CultureInfo.InvariantCulture) + "," +
                    p.y.ToString("F4", CultureInfo.InvariantCulture) + "," +
                    p.z.ToString("F4", CultureInfo.InvariantCulture) + "," +
                    q.x.ToString("F5", CultureInfo.InvariantCulture) + "," +
                    q.y.ToString("F5", CultureInfo.InvariantCulture) + "," +
                    q.z.ToString("F5", CultureInfo.InvariantCulture) + "," +
                    q.w.ToString("F5", CultureInfo.InvariantCulture));
                _sampleCount++;
            }
            catch { }
        }

        private void FinishRecording()
        {
            if (_writer == null)
                return;
            try
            {
                _writer.Flush();
                _writer.Dispose();
            }
            catch { }
            _writer = null;
            int count = _sampleCount;
            _sampleCount = 0;
            string path = _currentPath;
            _currentPath = null;
            if (!string.IsNullOrEmpty(path))
                Ac5TunnelPlugin.Log.LogInfo("[AC5Tunnel] ghost track saved: " + path + " samples=" + count);
        }
    }
}
