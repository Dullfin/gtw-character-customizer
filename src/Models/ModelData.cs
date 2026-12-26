using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace CharacterCustomizer.Models
{
    /// <summary>
    /// A model file once it's read: plain data, so it can be read off the main thread. Unity's axes (X right, Y up,
    /// Z ahead). All of its meshes are merged into one, standing as the file has them; each point knows which nodes it
    /// moves with, so the same mesh works as a fixed thing (a hat) and as a character with a skeleton.
    /// </summary>
    internal sealed class ModelData
    {
        internal sealed class Node
        {
            public string Name = "";
            public int Parent = -1;
            public Vector3 Position;
            public Quaternion Rotation = Quaternion.identity;
            public Vector3 Scale = Vector3.one;
            /// <summary>Some of the mesh moves with it.</summary>
            public bool Skinned;
        }

        internal sealed class Picture
        {
            public string Name;
            public byte[] Bytes;
        }

        internal sealed class Look
        {
            public string Name = "";
            public Color Colour = Color.white; // as shown (sRGB)
            public Color Glow = Color.black;
            public float GlowStrength = 1f;
            public float Metal, Rough = 0.8f;
            /// <summary>Indexes into <see cref="Pictures"/>, or -1. <see cref="Palette"/> is used instead of a base picture when it's there.</summary>
            public int Base = -1, Surface = -1, Normal = -1, GlowMap = -1;
            public Color32[] Palette;
            public bool Transparent, DoubleSided;
        }

        internal sealed class Part
        {
            public int Look;
            public readonly List<int> Triangles = new List<int>();
        }

        public const int MaxPoints = 3000000;
        public const int PaletteSize = 64;

        public readonly List<Node> Nodes = new List<Node>();
        public readonly List<Picture> Pictures = new List<Picture>();
        public readonly List<Look> Looks = new List<Look>();
        public readonly List<Part> Parts = new List<Part>();
        public readonly List<Vector3> Points = new List<Vector3>();
        public readonly List<Vector3> Normals = new List<Vector3>();
        public readonly List<Vector2> UVs = new List<Vector2>();
        /// <summary>The nodes each point moves with. Empty when the model has no skeleton worth keeping.</summary>
        public readonly List<BoneWeight> Weights = new List<BoneWeight>();
        /// <summary>Which node is which bone of a person. Empty if it isn't one.</summary>
        public Dictionary<string, int> Human = new Dictionary<string, int>();

        public bool Person => Models.Human.Complete(Human);

        private Matrix4x4[] _world;

        /// <summary>A node's place as the file has it. Parents may come after their children in the list.</summary>
        public Matrix4x4 World(int node)
        {
            if (_world == null)
            {
                var w = new Matrix4x4[Nodes.Count];
                var done = new bool[Nodes.Count];
                Matrix4x4 Get(int i, int depth)
                {
                    if (done[i]) return w[i];
                    if (depth > 1000) throw new InvalidDataException("its nodes go round in a circle");
                    var n = Nodes[i];
                    var local = Matrix4x4.TRS(n.Position, n.Rotation, n.Scale);
                    w[i] = n.Parent >= 0 ? Get(n.Parent, depth + 1) * local : local;
                    done[i] = true;
                    return w[i];
                }
                for (int i = 0; i < w.Length; i++) Get(i, 0);
                _world = w;
            }
            return _world[node];
        }

        public Part PartFor(int look)
        {
            foreach (var p in Parts) if (p.Look == look) return p;
            var made = new Part { Look = look };
            Parts.Add(made);
            return made;
        }

        /// <summary>The nodes that matter: the ones the mesh or the person's bones use, and those above them.</summary>
        public bool[] NeededNodes()
        {
            var need = new bool[Nodes.Count];
            void Mark(int i) { for (; i >= 0 && !need[i]; i = Nodes[i].Parent) need[i] = true; }
            for (int i = 0; i < Nodes.Count; i++) if (Nodes[i].Skinned) Mark(i);
            foreach (var i in Human.Values) Mark(i);
            return need;
        }

        /// <summary>The checks every kind of file gets.</summary>
        public void Finish()
        {
            Parts.RemoveAll(p => p.Triangles.Count == 0);
            if (Points.Count == 0 || Parts.Count == 0) throw new InvalidDataException("there's no mesh in it");
            foreach (var p in Points) if (float.IsNaN(p.x + p.y + p.z) || float.IsInfinity(p.x + p.y + p.z)) throw new InvalidDataException("its mesh is damaged");
            foreach (var part in Parts)
                foreach (var t in part.Triangles) if (t < 0 || t >= Points.Count) throw new InvalidDataException("its mesh is damaged");
            // both sides visible: add the triangles again, facing the other way, with points of their own for the light
            foreach (var part in Parts)
            {
                if (!Looks[part.Look].DoubleSided) continue;
                var map = new Dictionary<int, int>();
                int n = part.Triangles.Count;
                if (Points.Count + n > MaxPoints) continue;
                int Other(int i)
                {
                    if (map.TryGetValue(i, out var j)) return j;
                    map[i] = j = Points.Count;
                    Points.Add(Points[i]);
                    Normals.Add(-Normals[i]);
                    UVs.Add(UVs[i]);
                    if (Weights.Count > 0) Weights.Add(Weights[i]);
                    return j;
                }
                for (int i = 0; i < n; i += 3)
                {
                    int a = Other(part.Triangles[i]), b = Other(part.Triangles[i + 1]), c = Other(part.Triangles[i + 2]);
                    part.Triangles.Add(a); part.Triangles.Add(c); part.Triangles.Add(b);
                }
            }
        }

        /// <summary>Works out normals for triangles that came without: smooth across shared points.</summary>
        public void MakeNormals(int first, List<int> triangles, int from)
        {
            for (int i = from; i + 2 < triangles.Count; i += 3)
            {
                int a = triangles[i], b = triangles[i + 1], c = triangles[i + 2];
                var n = Vector3.Cross(Points[b] - Points[a], Points[c] - Points[a]);
                Normals[a] += n; Normals[b] += n; Normals[c] += n;
            }
            for (int i = first; i < Normals.Count; i++) Normals[i] = Normals[i].sqrMagnitude > 0f ? Normals[i].normalized : Vector3.up;
        }

        /// <summary>
        /// Colours given per point become a small palette picture: the game's shader has no use for them otherwise. Each
        /// triangle takes the average of its corners.
        /// </summary>
        public void PaintByPoint(Part part, int from, Color32[] colours, int first)
        {
            var look = Looks[part.Look];
            look.Palette ??= new Color32[PaletteSize * PaletteSize];
            var index = new Dictionary<int, int>();
            int used = 0;
            foreach (var c in look.Palette) { if (c.a == 0) break; index[Key(c)] = used++; }
            var points = new Dictionary<long, int>();
            for (int i = from; i + 2 < part.Triangles.Count; i += 3)
            {
                int r = 0, g = 0, b = 0;
                for (int k = 0; k < 3; k++) { var c = colours[part.Triangles[i + k] - first]; r += c.r; g += c.g; b += c.b; }
                var avg = new Color32((byte)(r / 3 & 0xF0 | 8), (byte)(g / 3 & 0xF0 | 8), (byte)(b / 3 & 0xF0 | 8), 255);
                if (!index.TryGetValue(Key(avg), out int slot))
                {
                    index[Key(avg)] = slot = used++; // 16 steps per channel: at most 4096 colours, which is what fits
                    look.Palette[slot] = avg;
                }
                var uv = new Vector2((slot % PaletteSize + 0.5f) / PaletteSize, (slot / PaletteSize + 0.5f) / PaletteSize);
                for (int k = 0; k < 3; k++)
                {
                    int p = part.Triangles[i + k];
                    long key = (long)p << 16 | (uint)slot;
                    if (!points.TryGetValue(key, out int q))
                    {
                        points[key] = q = Points.Count;
                        if (q > MaxPoints) throw new InvalidDataException("it's too detailed");
                        Points.Add(Points[p]);
                        Normals.Add(Normals[p]);
                        UVs.Add(uv);
                        if (Weights.Count > 0) Weights.Add(Weights[p]);
                    }
                    part.Triangles[i + k] = q;
                }
            }
        }

        private static int Key(Color32 c) => c.r << 16 | c.g << 8 | c.b;

        /// <summary>The kind of picture and its size from the file's first bytes, so a huge one is turned down before it's unpacked.</summary>
        public static void CheckPicture(string name, byte[] b)
        {
            int w = 0, h = 0;
            if (b.Length > 24 && b[0] == 0x89 && b[1] == 'P') { w = b[16] << 24 | b[17] << 16 | b[18] << 8 | b[19]; h = b[20] << 24 | b[21] << 16 | b[22] << 8 | b[23]; }
            else if (b.Length > 4 && b[0] == 0xFF && b[1] == 0xD8)
            {
                for (int i = 2; i + 9 < b.Length && b[i] == 0xFF;)
                {
                    int m = b[i + 1];
                    if (m >= 0xC0 && m <= 0xCF && m != 0xC4 && m != 0xC8 && m != 0xCC) { h = b[i + 5] << 8 | b[i + 6]; w = b[i + 7] << 8 | b[i + 8]; break; }
                    i += 2 + (b[i + 2] << 8 | b[i + 3]);
                }
            }
            else throw new InvalidDataException($"its picture \"{name}\" isn't a PNG or JPG");
            if (w > 8192 || h > 8192 || w < 0 || h < 0) throw new InvalidDataException($"its picture \"{name}\" is bigger than 8192 pixels");
        }
    }
}
