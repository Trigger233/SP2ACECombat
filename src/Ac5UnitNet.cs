using FishNet.Broadcast;
using FishNet.Serializing;
using UnityEngine;

namespace SP2AC5Tunnel
{
    // ---- Host-authoritative tunnel unit network messages ------------------
    // Follows the SP2 AI-aircraft model: the host (server) owns every tunnel
    // unit, broadcasts its state, and clients only apply / display it.

    // Periodic (Unreliable) state: alive + kind + SU-47 track distance.
    public struct Ac5UnitStateMsg : IBroadcast
    {
        public byte Count;
        public byte[] Alive;
        public byte[] Kind;
        public float[] Dist;
        public float[] Yaw;
        // 0.13.48: enemy-plane gallery lane offset (0 = east, negative = west).
        public float[] Lane;
    }

    // Full reliable snapshot (also carries the random display names):
    // sent on join/hello, periodically, and on any unit change.
    public struct Ac5UnitSnapshotMsg : IBroadcast
    {
        public byte Count;
        public byte[] Alive;
        public byte[] Kind;
        public float[] Dist;
        public float[] Lane;
        public string[] Name;
    }

    // Client -> server: "send me a snapshot".
    public struct Ac5UnitHelloMsg : IBroadcast
    {
        public int PlayerId;
    }

    // Client -> server: a player hit a unit; the host resolves the damage.
    public struct Ac5UnitHitMsg : IBroadcast
    {
        public byte UnitIndex;
        public float Damage;
        public int AttackerPlayerId;
    }

    // Host -> all: a unit fired a round (clients draw a visual tracer if the
    // target is their own aircraft).
    public struct Ac5UnitFireMsg : IBroadcast
    {
        public byte UnitIndex;
        public int TargetPlayerId;
        public Vector3 AimWorld;
    }

    // Host -> all: a missile was launched (clients create a visual mirror).
    public struct Ac5MissileLaunchMsg : IBroadcast
    {
        public byte Id;
        public byte OwnerIndex;
        public int TargetPlayerId;
        public Vector3 Spawn;
        public Vector3 Dir;
        public Vector3 Aim;
        public float Fuse;
    }

    // Host -> all: a missile ended (hit / fuse / aim point / decoy / lifetime).
    public struct Ac5MissileEndMsg : IBroadcast
    {
        public byte Id;
        public Vector3 Pos;
    }

    // Host -> all: missiles locked on this player lost lock (the target
    // dispensed countermeasures); mirrors stop homing and fly straight on.
    public struct Ac5MissileUnlockMsg : IBroadcast
    {
        public int PlayerId;
    }

    // Client -> server: "my aircraft dispensed countermeasures".
    public struct Ac5CountermeasureMsg : IBroadcast
    {
        public int PlayerId;
    }

    // Host -> all: credit the victim player's last unit killer (used by the
    // local Ac5KillFeed when that player dies without a human killer id).
    public struct Ac5UnitCreditMsg : IBroadcast
    {
        public int PlayerId;
        public string UnitName;
    }

    internal static class Ac5UnitNet
    {
        private static bool _ready;

        internal static void EnsureSerializers()
        {
            if (_ready)
                return;
            _ready = true;

            GenericWriter<Ac5UnitStateMsg>.SetWrite(delegate(Writer w, Ac5UnitStateMsg v)
            {
                byte n = v.Count;
                w.WriteUInt8Unpacked(n);
                for (int i = 0; i < n; i++)
                    w.WriteUInt8Unpacked(v.Alive[i]);
                for (int i = 0; i < n; i++)
                    w.WriteUInt8Unpacked(v.Kind[i]);
                for (int i = 0; i < n; i++)
                    w.WriteSingle(v.Dist[i]);
                for (int i = 0; i < n; i++)
                    w.WriteSingle(v.Yaw[i]);
                for (int i = 0; i < n; i++)
                    w.WriteSingle(v.Lane[i]);
            });
            GenericReader<Ac5UnitStateMsg>.SetRead(delegate(Reader r)
            {
                Ac5UnitStateMsg v = new Ac5UnitStateMsg();
                byte n = r.ReadUInt8Unpacked();
                if (n > 64)
                    n = 64;
                v.Count = n;
                v.Alive = new byte[n];
                v.Kind = new byte[n];
                v.Dist = new float[n];
                v.Yaw = new float[n];
                v.Lane = new float[n];
                for (int i = 0; i < n; i++)
                    v.Alive[i] = r.ReadUInt8Unpacked();
                for (int i = 0; i < n; i++)
                    v.Kind[i] = r.ReadUInt8Unpacked();
                for (int i = 0; i < n; i++)
                    v.Dist[i] = r.ReadSingle();
                for (int i = 0; i < n; i++)
                    v.Yaw[i] = r.ReadSingle();
                for (int i = 0; i < n; i++)
                    v.Lane[i] = r.ReadSingle();
                return v;
            });

            GenericWriter<Ac5UnitSnapshotMsg>.SetWrite(delegate(Writer w, Ac5UnitSnapshotMsg v)
            {
                byte n = v.Count;
                w.WriteUInt8Unpacked(n);
                for (int i = 0; i < n; i++)
                    w.WriteUInt8Unpacked(v.Alive[i]);
                for (int i = 0; i < n; i++)
                    w.WriteUInt8Unpacked(v.Kind[i]);
                for (int i = 0; i < n; i++)
                    w.WriteSingle(v.Dist[i]);
                for (int i = 0; i < n; i++)
                    w.WriteSingle(v.Lane[i]);
                for (int i = 0; i < n; i++)
                    w.WriteString(v.Name[i] ?? string.Empty);
            });
            GenericReader<Ac5UnitSnapshotMsg>.SetRead(delegate(Reader r)
            {
                Ac5UnitSnapshotMsg v = new Ac5UnitSnapshotMsg();
                byte n = r.ReadUInt8Unpacked();
                if (n > 64)
                    n = 64;
                v.Count = n;
                v.Alive = new byte[n];
                v.Kind = new byte[n];
                v.Dist = new float[n];
                v.Lane = new float[n];
                v.Name = new string[n];
                for (int i = 0; i < n; i++)
                    v.Alive[i] = r.ReadUInt8Unpacked();
                for (int i = 0; i < n; i++)
                    v.Kind[i] = r.ReadUInt8Unpacked();
                for (int i = 0; i < n; i++)
                    v.Dist[i] = r.ReadSingle();
                for (int i = 0; i < n; i++)
                    v.Lane[i] = r.ReadSingle();
                for (int i = 0; i < n; i++)
                    v.Name[i] = r.ReadStringAllocated();
                return v;
            });

            GenericWriter<Ac5UnitHelloMsg>.SetWrite(delegate(Writer w, Ac5UnitHelloMsg v)
            {
                w.WriteInt32(v.PlayerId);
            });
            GenericReader<Ac5UnitHelloMsg>.SetRead(delegate(Reader r)
            {
                Ac5UnitHelloMsg v = new Ac5UnitHelloMsg();
                v.PlayerId = r.ReadInt32();
                return v;
            });

            GenericWriter<Ac5UnitHitMsg>.SetWrite(delegate(Writer w, Ac5UnitHitMsg v)
            {
                w.WriteUInt8Unpacked(v.UnitIndex);
                w.WriteSingle(v.Damage);
                w.WriteInt32(v.AttackerPlayerId);
            });
            GenericReader<Ac5UnitHitMsg>.SetRead(delegate(Reader r)
            {
                Ac5UnitHitMsg v = new Ac5UnitHitMsg();
                v.UnitIndex = r.ReadUInt8Unpacked();
                v.Damage = r.ReadSingle();
                v.AttackerPlayerId = r.ReadInt32();
                return v;
            });

            GenericWriter<Ac5UnitFireMsg>.SetWrite(delegate(Writer w, Ac5UnitFireMsg v)
            {
                w.WriteUInt8Unpacked(v.UnitIndex);
                w.WriteInt32(v.TargetPlayerId);
                w.WriteVector3(v.AimWorld);
            });
            GenericReader<Ac5UnitFireMsg>.SetRead(delegate(Reader r)
            {
                Ac5UnitFireMsg v = new Ac5UnitFireMsg();
                v.UnitIndex = r.ReadUInt8Unpacked();
                v.TargetPlayerId = r.ReadInt32();
                v.AimWorld = r.ReadVector3();
                return v;
            });

            GenericWriter<Ac5MissileLaunchMsg>.SetWrite(delegate(Writer w, Ac5MissileLaunchMsg v)
            {
                w.WriteUInt8Unpacked(v.Id);
                w.WriteUInt8Unpacked(v.OwnerIndex);
                w.WriteInt32(v.TargetPlayerId);
                w.WriteVector3(v.Spawn);
                w.WriteVector3(v.Dir);
                w.WriteVector3(v.Aim);
                w.WriteSingle(v.Fuse);
            });
            GenericReader<Ac5MissileLaunchMsg>.SetRead(delegate(Reader r)
            {
                Ac5MissileLaunchMsg v = new Ac5MissileLaunchMsg();
                v.Id = r.ReadUInt8Unpacked();
                v.OwnerIndex = r.ReadUInt8Unpacked();
                v.TargetPlayerId = r.ReadInt32();
                v.Spawn = r.ReadVector3();
                v.Dir = r.ReadVector3();
                v.Aim = r.ReadVector3();
                v.Fuse = r.ReadSingle();
                return v;
            });

            GenericWriter<Ac5MissileEndMsg>.SetWrite(delegate(Writer w, Ac5MissileEndMsg v)
            {
                w.WriteUInt8Unpacked(v.Id);
                w.WriteVector3(v.Pos);
            });
            GenericReader<Ac5MissileEndMsg>.SetRead(delegate(Reader r)
            {
                Ac5MissileEndMsg v = new Ac5MissileEndMsg();
                v.Id = r.ReadUInt8Unpacked();
                v.Pos = r.ReadVector3();
                return v;
            });

            GenericWriter<Ac5MissileUnlockMsg>.SetWrite(delegate(Writer w, Ac5MissileUnlockMsg v)
            {
                w.WriteInt32(v.PlayerId);
            });
            GenericReader<Ac5MissileUnlockMsg>.SetRead(delegate(Reader r)
            {
                Ac5MissileUnlockMsg v = new Ac5MissileUnlockMsg();
                v.PlayerId = r.ReadInt32();
                return v;
            });

            GenericWriter<Ac5CountermeasureMsg>.SetWrite(delegate(Writer w, Ac5CountermeasureMsg v)
            {
                w.WriteInt32(v.PlayerId);
            });
            GenericReader<Ac5CountermeasureMsg>.SetRead(delegate(Reader r)
            {
                Ac5CountermeasureMsg v = new Ac5CountermeasureMsg();
                v.PlayerId = r.ReadInt32();
                return v;
            });

            GenericWriter<Ac5UnitCreditMsg>.SetWrite(delegate(Writer w, Ac5UnitCreditMsg v)
            {
                w.WriteInt32(v.PlayerId);
                w.WriteString(v.UnitName ?? string.Empty);
            });
            GenericReader<Ac5UnitCreditMsg>.SetRead(delegate(Reader r)
            {
                Ac5UnitCreditMsg v = new Ac5UnitCreditMsg();
                v.PlayerId = r.ReadInt32();
                v.UnitName = r.ReadStringAllocated();
                return v;
            });
        }
    }
}
