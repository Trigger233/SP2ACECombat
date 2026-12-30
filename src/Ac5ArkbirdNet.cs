using FishNet.Broadcast;
using FishNet.Serializing;
using UnityEngine;

namespace SP2AC5Tunnel
{
    // Host-authoritative Arkbird (White Bird) BOSS messages. The BOSS is a
    // separate system from the tunnel units: only the host spawns it, moves
    // its death animation and resolves damage; clients only display it and
    // report their own bullet hits.

    // Reliable host -> all: lifecycle change.
    //   Alive 0 = gone (removed or death animation finished)
    //   Alive 1 = spawned / alive
    //   Alive 2 = death animation started (pose is the starting pose)
    public struct Ac5BossLifeMsg : IBroadcast
    {
        public int Generation;
        public byte Alive;
        public byte Reason;      // 0 = normal life/death, 1 = manual despawn
        public Vector3 Position;
        public Vector3 Euler;
        public float Health;
        public float MaxHealth;
    }

    // Unreliable host -> all: 10 Hz while alive, 20 Hz while dying.
    public struct Ac5BossStateMsg : IBroadcast
    {
        public int Generation;
        public byte Alive;
        public float DyingElapsed;
        public float Health;
        public float MaxHealth;
        public Vector3 Position;
        public Vector3 Euler;
    }

    // Reliable client -> server: a client's bullet/cannon hit on the BOSS.
    public struct Ac5BossHitMsg : IBroadcast
    {
        public int Generation;
        public float Damage;
        public int AttackerPlayerId;
    }

    internal static class Ac5ArkbirdNet
    {
        private static bool _ready;

        internal static void EnsureSerializers()
        {
            if (_ready)
                return;
            _ready = true;

            GenericWriter<Ac5BossLifeMsg>.SetWrite(delegate(Writer w, Ac5BossLifeMsg v)
            {
                w.WriteInt32(v.Generation);
                w.WriteUInt8Unpacked(v.Alive);
                w.WriteUInt8Unpacked(v.Reason);
                w.WriteVector3(v.Position);
                w.WriteVector3(v.Euler);
                w.WriteSingle(v.Health);
                w.WriteSingle(v.MaxHealth);
            });
            GenericReader<Ac5BossLifeMsg>.SetRead(delegate(Reader r)
            {
                Ac5BossLifeMsg v = new Ac5BossLifeMsg();
                v.Generation = r.ReadInt32();
                v.Alive = r.ReadUInt8Unpacked();
                v.Reason = r.ReadUInt8Unpacked();
                v.Position = r.ReadVector3();
                v.Euler = r.ReadVector3();
                v.Health = r.ReadSingle();
                v.MaxHealth = r.ReadSingle();
                return v;
            });

            GenericWriter<Ac5BossStateMsg>.SetWrite(delegate(Writer w, Ac5BossStateMsg v)
            {
                w.WriteInt32(v.Generation);
                w.WriteUInt8Unpacked(v.Alive);
                w.WriteSingle(v.DyingElapsed);
                w.WriteSingle(v.Health);
                w.WriteSingle(v.MaxHealth);
                w.WriteVector3(v.Position);
                w.WriteVector3(v.Euler);
            });
            GenericReader<Ac5BossStateMsg>.SetRead(delegate(Reader r)
            {
                Ac5BossStateMsg v = new Ac5BossStateMsg();
                v.Generation = r.ReadInt32();
                v.Alive = r.ReadUInt8Unpacked();
                v.DyingElapsed = r.ReadSingle();
                v.Health = r.ReadSingle();
                v.MaxHealth = r.ReadSingle();
                v.Position = r.ReadVector3();
                v.Euler = r.ReadVector3();
                return v;
            });

            GenericWriter<Ac5BossHitMsg>.SetWrite(delegate(Writer w, Ac5BossHitMsg v)
            {
                w.WriteInt32(v.Generation);
                w.WriteSingle(v.Damage);
                w.WriteInt32(v.AttackerPlayerId);
            });
            GenericReader<Ac5BossHitMsg>.SetRead(delegate(Reader r)
            {
                Ac5BossHitMsg v = new Ac5BossHitMsg();
                v.Generation = r.ReadInt32();
                v.Damage = r.ReadSingle();
                v.AttackerPlayerId = r.ReadInt32();
                return v;
            });
        }
    }
}
