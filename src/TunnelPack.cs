using System;
using System.IO;
using System.Text;
using UnityEngine;

namespace SP2AC5Tunnel
{
    internal sealed class TunnelTexture
    {
        public string Name;
        public int Width;
        public int Height;
        public byte[] Png;
    }

    internal sealed class TunnelSubmesh
    {
        public int TextureIndex;
        public Vector3[] Positions;
        public Vector2[] Uvs;
        public int[] Indices;
    }

    internal sealed class TunnelChunk
    {
        public float ZMin;
        public float ZMax;
        public TunnelSubmesh[] Submeshes;
    }

    internal sealed class TunnelTerrainChunk
    {
        public int Px;
        public int Py;
        public byte[] Heights; // 33 x 33, row major (z, x), height = byte * 20 m
        public byte[] Tiles;   // 256 pairs: [tileIndex, atlasIndex]
    }

    internal sealed class TunnelDoor
    {
        public int TextureIndex;
        public int Mode;             // 0 = closes on approach, 1 = opens on approach
        public float ClosedOffsetX;
        public float OpenLiftY;      // vertical travel from closed to fully open
        public Vector3 TriggerCenter;
        public Vector3[] Positions;
        public Vector2[] Uvs;
        public int[] Indices;
    }

    internal sealed class TunnelAAGun
    {
        public TunnelTexture Texture;
        public Vector3[] Positions;
        public Vector2[] Uvs;
        public int[] Indices;
        public Vector3[] Instances;
    }

    internal sealed class TunnelEnemyPlane
    {
        public TunnelTexture[] Textures;
        // 0.13.42: optional normal map for the lit enemy-plane material.
        public TunnelTexture Normal;
        public Vector3[] Positions;
        public Vector2[] Uvs;
        public int[] Indices;
    }

    internal sealed class TunnelMissile
    {
        public TunnelTexture Texture;
        public Vector3[] Positions;
        public Vector2[] Uvs;
        public int[] Indices;
    }

    // Arkbird BOSS parts. The first version only packs the body, but the
    // format is per-part so the remaining m24a packages can be appended later.
    internal sealed class TunnelBossPart
    {
        public TunnelTexture Texture;
        public Vector3 Offset;
        public Vector3[] Positions;
        public Vector2[] Uvs;
        public int[] Indices;
    }

    internal sealed class TunnelBoss
    {
        public TunnelBossPart[] Parts;
    }

    // Pack layout (little endian):
    //   "AC5FTN01"
    //   int objectTextureCount
    //     ushort nameLen, ascii name, int width, int height, int pngLen, png bytes
    //   int landTextureCount
    //     ushort nameLen, ascii name, int width, int height, int pngLen, png bytes
    //   int objectChunkCount
    //     float zMin, float zMax, int submeshCount
    //       int textureIndex, int vertexCount, vertexCount * (x,y,z,u,v) floats,
    //       int indexCount, indexCount ints
    //   int terrainChunkCount
    //     int px, int py, byte[1089] heights, byte[512] tile pairs
    internal sealed class TunnelPack
    {
        public TunnelTexture[] Textures;
        public TunnelTexture[] LandTextures;
        public TunnelChunk[] Chunks;
        public TunnelTerrainChunk[] TerrainChunks;
        public TunnelDoor[] Doors;
        public TunnelAAGun[] AAGuns;
        public TunnelEnemyPlane EnemyPlane;
        public TunnelMissile Missile;
        public TunnelAAGun SAM;
        public TunnelBoss Boss;
        public int TotalVertices;
        public int TotalTriangles;

        public static TunnelPack Load(Stream stream)
        {
            using (BinaryReader r = new BinaryReader(stream, Encoding.ASCII, false))
            {
                byte[] magic = r.ReadBytes(8);
                if (Encoding.ASCII.GetString(magic) != "AC5FTN01")
                    throw new InvalidDataException("bad fortress pack magic");

                TunnelPack pack = new TunnelPack();
                pack.Textures = ReadTextureList(r, "object");
                pack.LandTextures = ReadTextureList(r, "land");

                int chunkCount = r.ReadInt32();
                if (chunkCount <= 0 || chunkCount > 128)
                    throw new InvalidDataException("bad object chunk count " + chunkCount);
                pack.Chunks = new TunnelChunk[chunkCount];
                for (int c = 0; c < chunkCount; c++)
                {
                    TunnelChunk chunk = new TunnelChunk();
                    chunk.ZMin = r.ReadSingle();
                    chunk.ZMax = r.ReadSingle();
                    int subCount = r.ReadInt32();
                    if (subCount <= 0 || subCount > 32)
                        throw new InvalidDataException("bad submesh count " + subCount);
                    chunk.Submeshes = new TunnelSubmesh[subCount];
                    for (int s = 0; s < subCount; s++)
                    {
                        TunnelSubmesh sub = new TunnelSubmesh();
                        sub.TextureIndex = r.ReadInt32();
                        if (sub.TextureIndex < 0 || sub.TextureIndex >= pack.Textures.Length)
                            throw new InvalidDataException("bad texture index " + sub.TextureIndex);
                        int vc = r.ReadInt32();
                        if (vc <= 0 || vc > 500000)
                            throw new InvalidDataException("bad vertex count " + vc);
                        sub.Positions = new Vector3[vc];
                        sub.Uvs = new Vector2[vc];
                        for (int v = 0; v < vc; v++)
                        {
                            sub.Positions[v] = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                            sub.Uvs[v] = new Vector2(r.ReadSingle(), r.ReadSingle());
                        }
                        int ic = r.ReadInt32();
                        if (ic <= 0 || ic > 1500000 || (ic % 3) != 0)
                            throw new InvalidDataException("bad index count " + ic);
                        sub.Indices = new int[ic];
                        for (int k = 0; k < ic; k++)
                            sub.Indices[k] = r.ReadInt32();
                        chunk.Submeshes[s] = sub;
                        pack.TotalVertices += vc;
                        pack.TotalTriangles += ic / 3;
                    }
                    pack.Chunks[c] = chunk;
                }

                int terrainCount = r.ReadInt32();
                if (terrainCount <= 0 || terrainCount > 512)
                    throw new InvalidDataException("bad terrain chunk count " + terrainCount);
                pack.TerrainChunks = new TunnelTerrainChunk[terrainCount];
                for (int t = 0; t < terrainCount; t++)
                {
                    TunnelTerrainChunk chunk = new TunnelTerrainChunk();
                    chunk.Px = r.ReadInt32();
                    chunk.Py = r.ReadInt32();
                    chunk.Heights = r.ReadBytes(1089);
                    chunk.Tiles = r.ReadBytes(512);
                    if (chunk.Heights.Length != 1089 || chunk.Tiles.Length != 512)
                        throw new EndOfStreamException("truncated terrain chunk");
                    for (int k = 0; k < 256; k++)
                    {
                        int atlas = chunk.Tiles[k * 2 + 1];
                        int tile = chunk.Tiles[k * 2];
                        if (atlas >= pack.LandTextures.Length || tile >= 225)
                            throw new InvalidDataException("bad terrain tile " + tile + "," + atlas);
                    }
                    pack.TerrainChunks[t] = chunk;
                }
                pack.Doors = new TunnelDoor[0];
                if (r.BaseStream.Position < r.BaseStream.Length)
                {
                    int doorCount = r.ReadInt32();
                    if (doorCount < 0 || doorCount > 128)
                        throw new InvalidDataException("bad door count " + doorCount);
                    pack.Doors = new TunnelDoor[doorCount];
                    for (int d = 0; d < doorCount; d++)
                    {
                        TunnelDoor door = new TunnelDoor();
                        door.TextureIndex = r.ReadInt32();
                        door.Mode = r.ReadInt32();
                        door.ClosedOffsetX = r.ReadSingle();
                        door.OpenLiftY = r.ReadSingle();
                        door.TriggerCenter = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                        if (door.TextureIndex < 0 || door.TextureIndex >= pack.Textures.Length)
                            throw new InvalidDataException("bad door texture " + door.TextureIndex);
                        if (door.Mode != 0 && door.Mode != 1)
                            throw new InvalidDataException("bad door mode " + door.Mode);
                        int vc = r.ReadInt32();
                        if (vc <= 0 || vc > 200000)
                            throw new InvalidDataException("bad door vertex count " + vc);
                        door.Positions = new Vector3[vc];
                        door.Uvs = new Vector2[vc];
                        for (int v = 0; v < vc; v++)
                        {
                            door.Positions[v] = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                            door.Uvs[v] = new Vector2(r.ReadSingle(), r.ReadSingle());
                        }
                        int ic = r.ReadInt32();
                        if (ic <= 0 || ic > 300000 || (ic % 3) != 0)
                            throw new InvalidDataException("bad door index count " + ic);
                        door.Indices = new int[ic];
                        for (int k = 0; k < ic; k++)
                            door.Indices[k] = r.ReadInt32();
                        pack.Doors[d] = door;
                    }
                }
                pack.AAGuns = new TunnelAAGun[0];
                if (r.BaseStream.Position < r.BaseStream.Length)
                {
                    int present = r.ReadInt32();
                    if (present == 1)
                    {
                        TunnelAAGun gun = new TunnelAAGun();
                        TunnelTexture tex = new TunnelTexture();
                        int nameLen = r.ReadUInt16();
                        tex.Name = Encoding.ASCII.GetString(r.ReadBytes(nameLen));
                        tex.Width = r.ReadInt32();
                        tex.Height = r.ReadInt32();
                        int pngLen = r.ReadInt32();
            if (pngLen <= 0 || pngLen > 16 * 1024 * 1024)
                throw new InvalidDataException("bad aa gun png length " + pngLen);
                        tex.Png = r.ReadBytes(pngLen);
                        gun.Texture = tex;
                        int vc = r.ReadInt32();
                        if (vc <= 0 || vc > 200000)
                            throw new InvalidDataException("bad aa gun vertex count " + vc);
                        gun.Positions = new Vector3[vc];
                        gun.Uvs = new Vector2[vc];
                        for (int v = 0; v < vc; v++)
                        {
                            gun.Positions[v] = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                            gun.Uvs[v] = new Vector2(r.ReadSingle(), r.ReadSingle());
                        }
                        int ic = r.ReadInt32();
                        if (ic <= 0 || ic > 300000 || (ic % 3) != 0)
                            throw new InvalidDataException("bad aa gun index count " + ic);
                        gun.Indices = new int[ic];
                        for (int k = 0; k < ic; k++)
                            gun.Indices[k] = r.ReadInt32();
                        int inst = r.ReadInt32();
                        if (inst < 0 || inst > 64)
                            throw new InvalidDataException("bad aa gun instance count " + inst);
                        gun.Instances = new Vector3[inst];
                        for (int k = 0; k < inst; k++)
                            gun.Instances[k] = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                        pack.AAGuns = new TunnelAAGun[] { gun };
                    }
                }
                pack.EnemyPlane = null;
                if (r.BaseStream.Position < r.BaseStream.Length)
                {
                    int presentSu = r.ReadInt32();
                    if (presentSu == 1)
                    {
                        TunnelEnemyPlane su = new TunnelEnemyPlane();
                        int texCount = r.ReadInt32();
                        if (texCount <= 0 || texCount > 8)
                            throw new InvalidDataException("bad enemy plane texture count " + texCount);
                        su.Textures = new TunnelTexture[texCount];
                        for (int t = 0; t < texCount; t++)
                        {
                            TunnelTexture tex = new TunnelTexture();
                            int nameLen = r.ReadUInt16();
                            tex.Name = Encoding.ASCII.GetString(r.ReadBytes(nameLen));
                            tex.Width = r.ReadInt32();
                            tex.Height = r.ReadInt32();
                            int pngLen = r.ReadInt32();
            if (pngLen <= 0 || pngLen > 32 * 1024 * 1024)
                throw new InvalidDataException("bad enemy plane png length " + pngLen);
                            tex.Png = r.ReadBytes(pngLen);
                            su.Textures[t] = tex;
                        }
                        int vc = r.ReadInt32();
                        if (vc <= 0 || vc > 300000)
                            throw new InvalidDataException("bad enemy plane vertex count " + vc);
                        su.Positions = new Vector3[vc];
                        su.Uvs = new Vector2[vc];
                        for (int v = 0; v < vc; v++)
                        {
                            su.Positions[v] = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                            su.Uvs[v] = new Vector2(r.ReadSingle(), r.ReadSingle());
                        }
                        int ic = r.ReadInt32();
                        if (ic <= 0 || ic > 600000 || (ic % 3) != 0)
                            throw new InvalidDataException("bad enemy plane index count " + ic);
                        su.Indices = new int[ic];
                        for (int k = 0; k < ic; k++)
                            su.Indices[k] = r.ReadInt32();
                        // 0.13.42: optional normal map (appended after the
                        // indices by build_arena_assets.py).
                        su.Normal = null;
                        int hasNormal = r.ReadInt32();
                        if (hasNormal == 1)
                        {
                            TunnelTexture ntex = new TunnelTexture();
                            int nNameLen = r.ReadUInt16();
                            ntex.Name = Encoding.ASCII.GetString(r.ReadBytes(nNameLen));
                            ntex.Width = r.ReadInt32();
                            ntex.Height = r.ReadInt32();
                            int nPngLen = r.ReadInt32();
                            if (nPngLen <= 0 || nPngLen > 32 * 1024 * 1024)
                                throw new InvalidDataException("bad enemy plane normal png length " + nPngLen);
                            ntex.Png = r.ReadBytes(nPngLen);
                            su.Normal = ntex;
                        }
                        pack.EnemyPlane = su;
                    }
                }
                pack.Missile = null;
                if (r.BaseStream.Position < r.BaseStream.Length)
                {
                    int presentMsl = r.ReadInt32();
                    if (presentMsl == 1)
                    {
                        TunnelMissile msl = new TunnelMissile();
                        TunnelTexture tex = new TunnelTexture();
                        int nameLen = r.ReadUInt16();
                        tex.Name = Encoding.ASCII.GetString(r.ReadBytes(nameLen));
                        tex.Width = r.ReadInt32();
                        tex.Height = r.ReadInt32();
                        int pngLen = r.ReadInt32();
            if (pngLen <= 0 || pngLen > 16 * 1024 * 1024)
                throw new InvalidDataException("bad missile png length " + pngLen);
                        tex.Png = r.ReadBytes(pngLen);
                        msl.Texture = tex;
                        int vc = r.ReadInt32();
                        if (vc <= 0 || vc > 100000)
                            throw new InvalidDataException("bad missile vertex count " + vc);
                        msl.Positions = new Vector3[vc];
                        msl.Uvs = new Vector2[vc];
                        for (int v = 0; v < vc; v++)
                        {
                            msl.Positions[v] = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                            msl.Uvs[v] = new Vector2(r.ReadSingle(), r.ReadSingle());
                        }
                        int ic = r.ReadInt32();
                        if (ic <= 0 || ic > 300000 || (ic % 3) != 0)
                            throw new InvalidDataException("bad missile index count " + ic);
                        msl.Indices = new int[ic];
                        for (int k = 0; k < ic; k++)
                            msl.Indices[k] = r.ReadInt32();
                        pack.Missile = msl;
                    }
                }
                pack.SAM = null;
                if (r.BaseStream.Position < r.BaseStream.Length)
                {
                    int presentSam = r.ReadInt32();
                    if (presentSam == 1)
                    {
                        TunnelAAGun sam = new TunnelAAGun();
                        TunnelTexture tex = new TunnelTexture();
                        int nameLen = r.ReadUInt16();
                        tex.Name = Encoding.ASCII.GetString(r.ReadBytes(nameLen));
                        tex.Width = r.ReadInt32();
                        tex.Height = r.ReadInt32();
                        int pngLen = r.ReadInt32();
                        if (pngLen <= 0 || pngLen > 16 * 1024 * 1024)
                            throw new InvalidDataException("bad sam png length " + pngLen);
                        tex.Png = r.ReadBytes(pngLen);
                        sam.Texture = tex;
                        int vc = r.ReadInt32();
                        if (vc <= 0 || vc > 200000)
                            throw new InvalidDataException("bad sam vertex count " + vc);
                        sam.Positions = new Vector3[vc];
                        sam.Uvs = new Vector2[vc];
                        for (int v = 0; v < vc; v++)
                        {
                            sam.Positions[v] = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                            sam.Uvs[v] = new Vector2(r.ReadSingle(), r.ReadSingle());
                        }
                        int ic = r.ReadInt32();
                        if (ic <= 0 || ic > 300000 || (ic % 3) != 0)
                            throw new InvalidDataException("bad sam index count " + ic);
                        sam.Indices = new int[ic];
                        for (int k = 0; k < ic; k++)
                            sam.Indices[k] = r.ReadInt32();
                        int inst = r.ReadInt32();
                        if (inst < 0 || inst > 64)
                            throw new InvalidDataException("bad sam instance count " + inst);
                        sam.Instances = new Vector3[inst];
                        for (int k = 0; k < inst; k++)
                            sam.Instances[k] = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                        pack.SAM = sam;
                    }
                }
                pack.Boss = null;
                if (r.BaseStream.Position < r.BaseStream.Length)
                {
                    int presentBoss = r.ReadInt32();
                    if (presentBoss == 1)
                    {
                        TunnelBoss boss = new TunnelBoss();
                        int partCount = r.ReadInt32();
                        if (partCount <= 0 || partCount > 32)
                            throw new InvalidDataException("bad boss part count " + partCount);
                        boss.Parts = new TunnelBossPart[partCount];
                        for (int b = 0; b < partCount; b++)
                        {
                            TunnelBossPart part = new TunnelBossPart();
                            TunnelTexture tex = new TunnelTexture();
                            int nameLen = r.ReadUInt16();
                            tex.Name = Encoding.ASCII.GetString(r.ReadBytes(nameLen));
                            tex.Width = r.ReadInt32();
                            tex.Height = r.ReadInt32();
                            int pngLen = r.ReadInt32();
                            if (pngLen <= 0 || pngLen > 32 * 1024 * 1024)
                                throw new InvalidDataException("bad boss png length " + pngLen);
                            tex.Png = r.ReadBytes(pngLen);
                            part.Texture = tex;
                            part.Offset = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                            int vc = r.ReadInt32();
                            if (vc <= 0 || vc > 400000)
                                throw new InvalidDataException("bad boss vertex count " + vc);
                            part.Positions = new Vector3[vc];
                            part.Uvs = new Vector2[vc];
                            for (int v = 0; v < vc; v++)
                            {
                                part.Positions[v] = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                                part.Uvs[v] = new Vector2(r.ReadSingle(), r.ReadSingle());
                            }
                            int ic = r.ReadInt32();
                            if (ic <= 0 || ic > 1200000 || (ic % 3) != 0)
                                throw new InvalidDataException("bad boss index count " + ic);
                            part.Indices = new int[ic];
                            for (int k = 0; k < ic; k++)
                                part.Indices[k] = r.ReadInt32();
                            boss.Parts[b] = part;
                        }
                        pack.Boss = boss;
                    }
                }
                return pack;
            }
        }

        private static TunnelTexture[] ReadTextureList(BinaryReader r, string kind)
        {
            int count = r.ReadInt32();
            if (count <= 0 || count > 64)
                throw new InvalidDataException("bad " + kind + " texture count " + count);
            TunnelTexture[] textures = new TunnelTexture[count];
            for (int i = 0; i < count; i++)
            {
                int nameLen = r.ReadUInt16();
                TunnelTexture t = new TunnelTexture();
                t.Name = Encoding.ASCII.GetString(r.ReadBytes(nameLen));
                t.Width = r.ReadInt32();
                t.Height = r.ReadInt32();
                int pngLen = r.ReadInt32();
            if (pngLen <= 0 || pngLen > 32 * 1024 * 1024)
                throw new InvalidDataException("bad png length " + pngLen);
                t.Png = r.ReadBytes(pngLen);
                textures[i] = t;
            }
            return textures;
        }
    }
}
