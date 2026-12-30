using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using Assets.Scripts.Flight;
using UnityEngine;
using UnityEngine.Networking;

namespace SP2AC5Tunnel
{
    // Tunnel music: while the local player is inside the AC5 tunnel, play a
    // random track from <plugin dir>/resources/music (fade in); on exit fade
    // out and hand the stock music back. The stock game music is faded out
    // while the tunnel music plays. Music is deliberately kept outside the
    // DLL so tracks can be swapped without rebuilding: drop .ogg/.mp3 files
    // into BepInEx\plugins\SP2AC5Tunnel\resources\music\ and restart.
    internal sealed class Ac5TunnelMusic : MonoBehaviour
    {
        private AudioSource _src;
        private bool _inside;
        private bool _ducked;
        private float _gain;
        private int _last = -1;
        private bool _clipsLoaded;
        private static float FadeIn { get { return Ac5Params.F("Music", "FadeIn", 1.5f); } }
        private static float FadeOut { get { return Ac5Params.F("Music", "FadeOut", 2.5f); } }
        private readonly List<AudioClip> _clips = new List<AudioClip>();

        private static string MusicDir
        {
            get
            {
                string dir = null;
                try { dir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location); }
                catch { }
                if (string.IsNullOrEmpty(dir))
                    dir = ".";
                return Path.Combine(dir, "resources", "music");
            }
        }

        private void Awake()
        {
            _src = gameObject.AddComponent<AudioSource>();
            _src.playOnAwake = false;
            _src.loop = true;
            _src.spatialBlend = 0f;
            _src.volume = 0f;
            _src.priority = 0;
        }

        private IEnumerator Start()
        {
            yield return LoadClips();
            _clipsLoaded = true;
            Ac5TunnelPlugin.Log.LogInfo(
                "[AC5Tunnel] tunnel music clips=" + _clips.Count + " dir=" + MusicDir);
        }

        private IEnumerator LoadClips()
        {
            string[] files = new string[0];
            try
            {
                if (Directory.Exists(MusicDir))
                    files = Directory.GetFiles(MusicDir);
            }
            catch (Exception e)
            {
                Ac5TunnelPlugin.Log.LogWarning("[AC5Tunnel] tunnel music dir: " + e.Message);
            }
            for (int i = 0; i < files.Length; i++)
            {
                string f = files[i];
                string ext = Path.GetExtension(f).ToLowerInvariant();
                if (ext != ".ogg" && ext != ".mp3")
                    continue;
                string url;
                try { url = new Uri(f).AbsoluteUri; }
                catch { continue; }
                AudioType type = ext == ".ogg" ? AudioType.OGGVORBIS : AudioType.MPEG;
                UnityWebRequest req = UnityWebRequestMultimedia.GetAudioClip(url, type);
                yield return req.SendWebRequest();
                if (req.result != UnityWebRequest.Result.Success)
                {
                    Ac5TunnelPlugin.Log.LogWarning("[AC5Tunnel] tunnel music decode failed: " + f + " : " + req.error);
                }
                else
                {
                    AudioClip clip = DownloadHandlerAudioClip.GetContent(req);
                    if (clip != null)
                    {
                        clip.name = Path.GetFileNameWithoutExtension(f);
                        _clips.Add(clip);
                    }
                }
                req.Dispose();
            }
        }

        private void Update()
        {
            if (!_clipsLoaded || _clips.Count == 0)
                return;
            bool enabled = Ac5TunnelPlugin.TunnelMusicEnabled == null || Ac5TunnelPlugin.TunnelMusicEnabled.Value;
            if (!enabled)
            {
                if (_src.isPlaying)
                    _src.Stop();
                _gain = 0f;
                _inside = false;
                RestoreStockMusic();
                return;
            }
            bool inside = Ac5EnvironmentFix.InsideTunnel(FlightSceneScript.Instance);
            if (inside && !_inside)
            {
                StartRandomTrack();
                DuckStockMusic();
            }
            else if (!inside && _inside)
            {
                RestoreStockMusic();
            }
            _inside = inside;
            float rate = inside ? FadeIn : FadeOut;
            _gain = Mathf.MoveTowards(_gain, inside ? 1f : 0f, Time.unscaledDeltaTime / Mathf.Max(0.01f, rate));
            float vol = Ac5TunnelPlugin.TunnelMusicVolume != null ? Ac5TunnelPlugin.TunnelMusicVolume.Value : 0.5f;
            _src.volume = Mathf.Clamp01(vol) * _gain;
            if (!inside && _gain <= 0.0001f && _src.isPlaying)
                _src.Stop();
        }

        private void StartRandomTrack()
        {
            if (_clips.Count == 0)
                return;
            int idx = UnityEngine.Random.Range(0, _clips.Count);
            if (_clips.Count > 1 && idx == _last)
                idx = (idx + 1) % _clips.Count;
            _last = idx;
            AudioClip clip = _clips[idx];
            _src.clip = clip;
            _src.time = 0f;
            _src.loop = true;
            _src.volume = 0f;
            _gain = 0f;
            _src.Play();
            Ac5TunnelPlugin.Log.LogInfo(
                "[AC5Tunnel] tunnel music: " + clip.name + " (" + (idx + 1) + "/" + _clips.Count + ")");
        }

        private void DuckStockMusic()
        {
            try
            {
                Assets.Scripts.Game g = Assets.Scripts.Game.Instance;
                if (g != null && g.MusicPlayer != null)
                {
                    g.MusicPlayer.FadeVolumeOut(1.5f);
                    _ducked = true;
                }
            }
            catch { }
        }

        private void RestoreStockMusic()
        {
            if (!_ducked)
                return;
            _ducked = false;
            try
            {
                Assets.Scripts.Game g = Assets.Scripts.Game.Instance;
                if (g != null && g.MusicPlayer != null)
                    g.MusicPlayer.FadeVolumeIn(2.5f);
            }
            catch { }
        }
    }
}
