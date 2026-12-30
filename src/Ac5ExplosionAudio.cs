using System;
using Assets.Scripts.Audio;
using Assets.Scripts.Flight;
using UnityEngine;

namespace SP2AC5Tunnel
{
    // 0.13.40: immediate explosion sound for the tunnel's own explosions
    // (SU-47 crash, AA/SAM destroyed, Arkbird impact).
    //
    // The game's MissileExplosion prefab plays its audio with
    // AudioSource.PlayDelayed(distance / 340.29) and destroys itself after
    // 6 s. Beyond ~2 km the sound is therefore scheduled for a moment after
    // the object is already gone (silent), and even closer it arrives late
    // and pitched down by 1 / scale. This helper mutes that delayed source on
    // the prefab we just created and plays the game's own explosion clip
    // immediately at the crash position, in the game's Explosions mixer
    // group. The clip goes through Resources.Load so SP2SoundReplace's
    // replacement (if installed) is used as well.
    internal static class Ac5ExplosionAudio
    {
        private static AudioClip _clip;
        private static bool _clipTried;

        private static bool Enabled { get { return Ac5Params.B("ExplosionSound", "Enabled", true); } }
        private static float Volume { get { return Ac5Params.F("ExplosionSound", "Volume", 1.0f); } }
        private static float MinDistance { get { return Ac5Params.F("ExplosionSound", "MinDistance", 300f); } }
        private static float MaxDistance { get { return Ac5Params.F("ExplosionSound", "MaxDistance", 6000f); } }

        private static AudioClip ResolveClip()
        {
            if (_clipTried)
                return _clip;
            _clipTried = true;
            try { _clip = Resources.Load<AudioClip>("Sound/explosion"); }
            catch { }
            if (_clip == null)
            {
                try { _clip = AudioStore.ExplosionAudio.Resource; }
                catch { }
            }
            return _clip;
        }

        // Create the game's explosion (visuals + damage) at the given floating
        // world position, then replace its delayed audio with an immediate one.
        internal static void Spawn(FlightSceneScript scene, CreateExplosionInfo info, Vector3 floatingWorldPos)
        {
            if (scene == null || scene.FlightSceneNetwork == null || info == null)
                return;
            Transform parent = null;
            int childrenBefore = 0;
            try
            {
                parent = scene.FlightSceneNetwork.transform.parent;
                if (parent != null)
                    childrenBefore = parent.childCount;
            }
            catch { }
            scene.FlightSceneNetwork.CreateExplosionLocal(info);
            if (!Enabled)
                return;
            MuteNewExplosionAudios(parent, childrenBefore);
            PlayAt(floatingWorldPos);
        }

        // The explosion prefab instantiated by CreateExplosionLocal is added as
        // a new child of FlightSceneNetwork.transform.parent. Stop any audio
        // it scheduled so our immediate sound is the only explosion heard.
        private static void MuteNewExplosionAudios(Transform parent, int childrenBefore)
        {
            if (parent == null || parent.childCount <= childrenBefore)
                return;
            for (int i = childrenBefore; i < parent.childCount; i++)
            {
                Transform child = parent.GetChild(i);
                AudioSource[] sources = child.GetComponentsInChildren<AudioSource>(true);
                for (int a = 0; a < sources.Length; a++)
                {
                    try
                    {
                        sources[a].Stop();
                        sources[a].volume = 0f;
                        sources[a].enabled = false;
                    }
                    catch { }
                }
            }
        }

        private static void PlayAt(Vector3 floatingWorldPos)
        {
            AudioClip clip = ResolveClip();
            if (clip == null)
                return;
            try
            {
                GameObject go = new GameObject("AC5 Explosion Sound");
                go.transform.position = floatingWorldPos;
                AudioSource src = go.AddComponent<AudioSource>();
                src.playOnAwake = false;
                src.loop = false;
                src.clip = clip;
                src.volume = Volume;
                src.dopplerLevel = 0f;
                src.spread = 0f;
                src.spatialBlend = 1f;
                src.rolloffMode = AudioRolloffMode.Linear;
                src.minDistance = Mathf.Max(1f, MinDistance);
                src.maxDistance = Mathf.Max(src.minDistance + 1f, MaxDistance);
                try { src.outputAudioMixerGroup = AudioStore.Explosions; }
                catch { }
                src.Play();
                UnityEngine.Object.Destroy(go, clip.length + 1f);
            }
            catch (Exception e)
            {
                Ac5TunnelPlugin.Log.LogWarning("[AC5Tunnel] explosion sound failed: " + e.Message);
            }
        }
    }
}
