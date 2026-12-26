using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace CharacterCustomizer.Models
{
    /// <summary>
    /// Reads glTF 2.0: .glb, .gltf (with its .bin and pictures next to it, or inside it) and .vrm avatars. Files may come
    /// from anyone, so every size is checked against the data that's really there, and a .gltf can only name files next
    /// to it in the models folder.
    /// </summary>
    internal sealed class GlbLoader
    {
        private const uint Magic = 0x46546C67, JsonChunk = 0x4E4F534A, BinChunk = 0x004E4942;

        private readonly ModelData _d = new ModelData();
        private readonly Func<string, byte[]> _file;
        private JObject _json;
        private byte[] _bin;
        private readonly Dictionary<int, byte[]> _buffers = new Dictionary<int, byte[]>();
        private readonly Dictionary<int, int> _pictures = new Dictionary<int, int>();
        private readonly List<Mapping> _maps = new List<Mapping>();

        /// <summary>How a material's picture is laid over the mesh.</summary>
        private struct Mapping { public int Set; public Vector2 Offset, Scale; public float Turn; }

        private GlbLoader(Func<string, byte[]> file) { _file = file; }

        /// <summary><paramref name="file"/> gives the contents of a file named next to this one, or null.</summary>
        public static ModelData Load(byte[] bytes, Func<string, byte[]> file) => new GlbLoader(file).Read(bytes);

        /// <summary>The files a .gltf refers to.</summary>
        public static IEnumerable<string> Uris(byte[] bytes)
        {
            var j = Json(bytes, out _);
            foreach (var list in new[] { "buffers", "images" })
                foreach (var e in Arr(j, list))
                {
                    var uri = (string)e["uri"];
                    if (uri != null && !uri.StartsWith("data:")) yield return Uri.UnescapeDataString(uri);
                }
        }

        private static JObject Json(byte[] b, out byte[] bin)
        {
            bin = null;
            if (b.Length < 20 || BitConverter.ToUInt32(b, 0) != Magic) return JObject.Parse(Encoding.UTF8.GetString(b).TrimStart('\uFEFF'));
            JObject json = null;
            for (long at = 12; at + 8 <= b.Length;)
            {
                long size = BitConverter.ToUInt32(b, (int)at);
                uint kind = BitConverter.ToUInt32(b, (int)at + 4);
                at += 8;
                if (at + size > b.Length) throw new InvalidDataException("the file is cut short");
                if (kind == JsonChunk && json == null) json = JObject.Parse(Encoding.UTF8.GetString(b, (int)at, (int)size));
                else if (kind == BinChunk && bin == null) { bin = new byte[size]; Buffer.BlockCopy(b, (int)at, bin, 0, (int)size); }
                at += size;
            }
            return json ?? throw new InvalidDataException("the file is damaged");
        }

        private static JArray Arr(JToken t, string name) => t?[name] as JArray ?? new JArray();
        private static int Int(JToken t, int def) => t == null || t.Type == JTokenType.Null ? def : (int)t;
        private static float Num(JToken t, float def) => t == null || t.Type == JTokenType.Null ? def : (float)t;

        private ModelData Read(byte[] bytes)
        {
            _json = Json(bytes, out _bin);
            foreach (string e in Arr(_json, "extensionsRequired").Select(t => (string)t))
            {
                if (e == "KHR_draco_mesh_compression" || e == "EXT_meshopt_compression" || e == "KHR_meshopt_compression")
                    throw new InvalidDataException("its mesh is compressed (" + (e.Contains("draco") ? "Draco" : "meshopt") + "): export it again without compression");
                if (e == "KHR_texture_basisu" || e == "EXT_texture_webp" || e == "EXT_texture_avif")
                    throw new InvalidDataException("its pictures are in a format the game can't read: export it with PNG or JPG ones");
            }
            ReadNodes();
            foreach (JObject m in Arr(_json, "materials")) ReadLook(m);
            ReadMeshes();
            ReadHuman();
            _d.Finish();
            return _d;
        }

        // ---------- nodes ----------

        private void ReadNodes()
        {
            var nodes = Arr(_json, "nodes");
            foreach (var n in nodes)
            {
                var node = new ModelData.Node { Name = (string)n["name"] ?? "" };
                if (n["matrix"] is JArray mx && mx.Count == 16)
                {
                    var m = new Matrix4x4();
                    for (int i = 0; i < 16; i++) m[i] = (float)mx[i];
                    m = Flip(m);
                    node.Position = m.GetColumn(3);
                    node.Scale = new Vector3(m.GetColumn(0).magnitude, m.GetColumn(1).magnitude, m.GetColumn(2).magnitude);
                    if (m.determinant < 0f) node.Scale.x = -node.Scale.x;
                    if (node.Scale.y > 0f && node.Scale.z > 0f) node.Rotation = Quaternion.LookRotation(m.GetColumn(2), m.GetColumn(1));
                }
                else
                {
                    if (n["translation"] is JArray t && t.Count == 3) node.Position = new Vector3(-(float)t[0], (float)t[1], (float)t[2]);
                    if (n["rotation"] is JArray r && r.Count == 4) node.Rotation = Unit(new Quaternion((float)r[0], -(float)r[1], -(float)r[2], (float)r[3]));
                    if (n["scale"] is JArray s && s.Count == 3) node.Scale = new Vector3((float)s[0], (float)s[1], (float)s[2]);
                }
                _d.Nodes.Add(node);
            }
            for (int i = 0; i < nodes.Count; i++)
                foreach (var c in Arr(nodes[i], "children"))
                {
                    int k = (int)c;
                    if (k >= 0 && k < _d.Nodes.Count && k != i && _d.Nodes[k].Parent < 0) _d.Nodes[k].Parent = i;
                }
            if (_d.Nodes.Count > 0) _d.World(0); // finds a circle before anything walks up the tree
        }

        private static Quaternion Unit(Quaternion q)
        {
            float l = Mathf.Sqrt(q.x * q.x + q.y * q.y + q.z * q.z + q.w * q.w);
            return l > 1e-6f ? new Quaternion(q.x / l, q.y / l, q.z / l, q.w / l) : Quaternion.identity;
        }

        /// <summary>glTF's X points the other way.</summary>
        private static Matrix4x4 Flip(Matrix4x4 m)
        {
            m.m01 = -m.m01; m.m02 = -m.m02; m.m03 = -m.m03; m.m10 = -m.m10; m.m20 = -m.m20; m.m30 = -m.m30;
            return m;
        }

        // ---------- data ----------

        private byte[] BufferAt(int i)
        {
            if (_buffers.TryGetValue(i, out var b)) return b;
            var j = Arr(_json, "buffers")[i];
            var uri = (string)j["uri"];
            b = uri == null ? _bin : FromUri(uri);
            return _buffers[i] = b ?? throw new InvalidDataException(uri == null ? "the file is damaged" : $"\"{uri}\" is missing: it belongs next to the model");
        }

        private byte[] FromUri(string uri)
        {
            if (!uri.StartsWith("data:")) return _file(Uri.UnescapeDataString(uri));
            int comma = uri.IndexOf(',');
            return comma < 0 ? null : Convert.FromBase64String(uri.Substring(comma + 1));
        }

        private void View(int view, out byte[] data, out int start, out int length, out int stride)
        {
            var v = Arr(_json, "bufferViews")[view];
            data = BufferAt(Int(v["buffer"], 0));
            start = Int(v["byteOffset"], 0);
            length = Int(v["byteLength"], 0);
            stride = Int(v["byteStride"], 0);
            if (start < 0 || length < 0 || stride < 0 || (long)start + length > data.Length) throw new InvalidDataException("the file is damaged");
        }

        private static int Width(string type)
        {
            switch (type)
            {
                case "SCALAR": return 1;
                case "VEC2": return 2;
                case "VEC3": return 3;
                case "VEC4": return 4;
                case "MAT4": return 16;
                default: throw new InvalidDataException("the file is damaged");
            }
        }

        /// <summary>An accessor's numbers, <paramref name="width"/> to an item. Whole numbers that stand for 0..1 are scaled.</summary>
        private float[] Floats(int accessor, out int width, out int count)
        {
            var a = Arr(_json, "accessors")[accessor];
            width = Width((string)a["type"]);
            count = Int(a["count"], 0);
            if (count < 0 || count > ModelData.MaxPoints * 3) throw new InvalidDataException("it's too detailed");
            int type = Int(a["componentType"], 5126);
            bool unit = a["normalized"] != null && (bool)a["normalized"];
            int w = width;
            var to = new float[count * w];
            if (a["bufferView"] != null)
            {
                View((int)a["bufferView"], out var data, out int start, out int length, out int stride);
                Copy(data, start, length, Int(a["byteOffset"], 0), stride, type, unit, width, count, (i, k, f) => to[i * w + k] = f, width);
            }
            if (a["sparse"] is JObject sparse)
            {
                int n = Int(sparse["count"], 0);
                if (n < 0 || n > count) throw new InvalidDataException("the file is damaged");
                var at = new int[n];
                View((int)sparse["indices"]["bufferView"], out var d1, out int s1, out int l1, out _);
                Copy(d1, s1, l1, Int(sparse["indices"]["byteOffset"], 0), 0, Int(sparse["indices"]["componentType"], 5125), false, 1, n, (i, k, f) => at[i] = (int)f, 1);
                View((int)sparse["values"]["bufferView"], out var d2, out int s2, out int l2, out _);
                Copy(d2, s2, l2, Int(sparse["values"]["byteOffset"], 0), 0, type, unit, width, n, (i, k, f) => to[at[i] * w + k] = f, width);
            }
            return to;
        }

        private static void Copy(byte[] data, int start, int length, int offset, int stride, int type, bool unit, int width, int count, Action<int, int, float> put, int parts)
        {
            int size = type == 5120 || type == 5121 ? 1 : type == 5122 || type == 5123 ? 2 : type == 5125 || type == 5126 ? 4 : throw new InvalidDataException("the file is damaged");
            if (stride == 0) stride = size * width;
            if (count > 0 && (offset < 0 || offset + (long)(count - 1) * stride + size * width > length)) throw new InvalidDataException("the file is damaged");
            for (int i = 0; i < count; i++)
            {
                int at = start + offset + i * stride;
                for (int k = 0; k < parts; k++, at += size)
                {
                    float f;
                    switch (type)
                    {
                        case 5126: f = BitConverter.ToSingle(data, at); break;
                        case 5125: f = BitConverter.ToUInt32(data, at); break;
                        case 5123: f = BitConverter.ToUInt16(data, at); if (unit) f /= 65535f; break;
                        case 5122: f = BitConverter.ToInt16(data, at); if (unit) f = Mathf.Max(f / 32767f, -1f); break;
                        case 5121: f = data[at]; if (unit) f /= 255f; break;
                        default: f = (sbyte)data[at]; if (unit) f = Mathf.Max(f / 127f, -1f); break;
                    }
                    put(i, k, f);
                }
            }
        }

        private int[] Indices(int accessor)
        {
            // whole numbers up to 16 million fit a float exactly, far past the most points a model may have
            var f = Floats(accessor, out int width, out int count);
            if (width != 1) throw new InvalidDataException("the file is damaged");
            var to = new int[count];
            for (int i = 0; i < count; i++) to[i] = (int)f[i];
            return to;
        }

        // ---------- materials ----------

        private void ReadLook(JObject m)
        {
            var look = new ModelData.Look { Name = (string)m["name"] ?? "" };
            var pbr = m["pbrMetallicRoughness"];
            var ext = m["extensions"];
            var spec = ext?["KHR_materials_pbrSpecularGlossiness"]; // the older way some sites still export
            var factor = spec?["diffuseFactor"] as JArray ?? pbr?["baseColorFactor"] as JArray;
            var map = spec?["diffuseTexture"] ?? pbr?["baseColorTexture"];
            if (factor != null && factor.Count >= 3)
            {
                look.Colour = new Color((float)factor[0], (float)factor[1], (float)factor[2]).gamma;
                look.Colour.a = factor.Count > 3 ? (float)factor[3] : 1f;
            }
            look.Metal = spec != null ? 0f : Num(pbr?["metallicFactor"], 1f);
            look.Rough = spec != null ? 1f - Num(spec["glossinessFactor"], 1f) : Num(pbr?["roughnessFactor"], 1f);
            look.Base = PictureOf(map);
            look.Surface = spec != null ? -1 : PictureOf(pbr?["metallicRoughnessTexture"]);
            look.Normal = PictureOf(m["normalTexture"]);
            look.GlowMap = PictureOf(m["emissiveTexture"]);
            if (m["emissiveFactor"] is JArray e && e.Count == 3) look.Glow = new Color((float)e[0], (float)e[1], (float)e[2]).gamma;
            look.GlowStrength = Mathf.Clamp(Num(ext?["KHR_materials_emissive_strength"]?["emissiveStrength"], 1f), 0f, 20f);
            if (ext?["KHR_materials_unlit"] != null || ext?["VRMC_materials_mtoon"] != null) { look.Metal = 0f; look.Rough = 0.9f; look.Surface = -1; }
            string alpha = (string)m["alphaMode"];
            look.Transparent = alpha == "MASK" || alpha == "BLEND";
            look.DoubleSided = m["doubleSided"] != null && (bool)m["doubleSided"];
            _d.Looks.Add(look);

            var move = map?["extensions"]?["KHR_texture_transform"];
            var o = move?["offset"] as JArray;
            var s = move?["scale"] as JArray;
            _maps.Add(new Mapping
            {
                Set = Int(move?["texCoord"], Int(map?["texCoord"], 0)),
                Offset = o != null && o.Count == 2 ? new Vector2((float)o[0], (float)o[1]) : Vector2.zero,
                Scale = s != null && s.Count == 2 ? new Vector2((float)s[0], (float)s[1]) : Vector2.one,
                Turn = Num(move?["rotation"], 0f),
            });
        }

        private int PictureOf(JToken map)
        {
            if (map?["index"] == null) return -1;
            var textures = Arr(_json, "textures");
            int t = (int)map["index"];
            if (t < 0 || t >= textures.Count) return -1;
            int source = Int(textures[t]["source"], -1);
            var images = Arr(_json, "images");
            if (source < 0 || source >= images.Count) return -1;
            if (_pictures.TryGetValue(source, out int at)) return at;
            var image = images[source];
            string name = (string)image["name"] ?? (string)image["uri"] ?? source.ToString();
            if (name.StartsWith("data:")) name = source.ToString();
            byte[] bytes;
            if (image["bufferView"] != null)
            {
                View((int)image["bufferView"], out var data, out int start, out int length, out _);
                bytes = new byte[length];
                Buffer.BlockCopy(data, start, bytes, 0, length);
            }
            else bytes = FromUri((string)image["uri"] ?? "") ?? throw new InvalidDataException($"its picture \"{name}\" is missing: it belongs next to the model");
            ModelData.CheckPicture(name, bytes);
            _d.Pictures.Add(new ModelData.Picture { Name = name, Bytes = bytes });
            return _pictures[source] = _d.Pictures.Count - 1;
        }

        // ---------- meshes ----------

        private void ReadMeshes()
        {
            var meshes = Arr(_json, "meshes");
            var nodes = Arr(_json, "nodes");
            var shown = Shown(nodes);
            bool skins = Arr(_json, "skins").Count > 0;
            for (int n = 0; n < nodes.Count; n++)
            {
                if (nodes[n]["mesh"] == null || !shown[n]) continue;
                Matrix4x4[] bind = null;
                int[] joints = null;
                if (nodes[n]["skin"] != null) ReadSkin((int)nodes[n]["skin"], out joints, out bind);
                foreach (JObject p in Arr(meshes[(int)nodes[n]["mesh"]], "primitives")) ReadPart(p, n, joints, bind, skins);
            }
        }

        /// <summary>Only what the file's main scene shows (some keep spare things outside it).</summary>
        private bool[] Shown(JArray nodes)
        {
            var on = new bool[nodes.Count];
            var scenes = Arr(_json, "scenes");
            if (scenes.Count == 0) { for (int i = 0; i < on.Length; i++) on[i] = true; return on; }
            var todo = new Stack<int>(Arr(scenes[Mathf.Clamp(Int(_json["scene"], 0), 0, scenes.Count - 1)], "nodes").Select(t => (int)t));
            while (todo.Count > 0)
            {
                int i = todo.Pop();
                if (i < 0 || i >= on.Length || on[i]) continue;
                on[i] = true;
                foreach (var c in Arr(nodes[i], "children")) todo.Push((int)c);
            }
            return on;
        }

        private void ReadSkin(int skin, out int[] joints, out Matrix4x4[] bind)
        {
            var s = Arr(_json, "skins")[skin];
            joints = Arr(s, "joints").Select(t => (int)t).ToArray();
            foreach (int j in joints) if (j < 0 || j >= _d.Nodes.Count) throw new InvalidDataException("its skeleton is damaged");
            bind = new Matrix4x4[joints.Length];
            float[] f = null;
            if (s["inverseBindMatrices"] != null)
            {
                f = Floats((int)s["inverseBindMatrices"], out int width, out int count);
                if (width != 16 || count < joints.Length) throw new InvalidDataException("its skeleton is damaged");
            }
            for (int j = 0; j < joints.Length; j++)
            {
                var m = Matrix4x4.identity;
                if (f != null) for (int k = 0; k < 16; k++) m[k] = f[j * 16 + k];
                bind[j] = Flip(m);
            }
        }

        private void ReadPart(JObject p, int node, int[] joints, Matrix4x4[] bind, bool skins)
        {
            int mode = Int(p["mode"], 4);
            if (mode < 4 || mode > 6) return; // points and lines
            var at = p["attributes"];
            if (at?["POSITION"] == null)
            {
                if (p["extensions"]?["KHR_draco_mesh_compression"] != null) throw new InvalidDataException("its mesh is compressed (Draco): export it again without compression");
                return;
            }
            var pos = Floats((int)at["POSITION"], out int pw, out int count);
            if (pw != 3) throw new InvalidDataException("the file is damaged");
            if (_d.Points.Count + count > ModelData.MaxPoints) throw new InvalidDataException("it's too detailed");
            float[] Get(string name, int least, out int width)
            {
                width = 0;
                if (at[name] == null) return null;
                var f = Floats((int)at[name], out width, out int n);
                return n >= count && width >= least ? f : null;
            }

            int lookAt = Int(p["material"], -1);
            if (lookAt < 0 || lookAt >= _maps.Count) lookAt = PlainLook();
            var map = _maps[lookAt];
            var nor = Get("NORMAL", 3, out _);
            var uvs = Get("TEXCOORD_" + map.Set, 2, out int uw) ?? Get("TEXCOORD_0", 2, out uw);
            var col = Get("COLOR_0", 3, out int cw);
            float[] ji = joints != null ? Get("JOINTS_0", 4, out _) : null, jw = joints != null ? Get("WEIGHTS_0", 4, out _) : null;
            if (ji == null || jw == null) joints = null;

            int first = _d.Points.Count;
            var world = _d.World(node);
            var pose = joints != null ? joints.Select((j, i) => _d.World(j) * bind[i]).ToArray() : null;
            float cos = Mathf.Cos(map.Turn), sin = Mathf.Sin(map.Turn);
            for (int i = 0; i < count; i++)
            {
                var v = new Vector3(-pos[i * 3], pos[i * 3 + 1], pos[i * 3 + 2]);
                var n = nor != null ? new Vector3(-nor[i * 3], nor[i * 3 + 1], nor[i * 3 + 2]) : Vector3.zero;
                var weight = new BoneWeight { boneIndex0 = node, weight0 = 1f };
                if (joints != null)
                {
                    float sum = 0f;
                    for (int k = 0; k < 4; k++) sum += jw[i * 4 + k];
                    if (sum > 1e-5f)
                    {
                        Vector3 vv = Vector3.zero, nn = Vector3.zero;
                        for (int k = 0; k < 4; k++)
                        {
                            float w = jw[i * 4 + k] / sum;
                            int j = (int)ji[i * 4 + k];
                            if (w <= 0f) j = 0;
                            if (j < 0 || j >= joints.Length) throw new InvalidDataException("its skeleton is damaged");
                            if (w > 0f) { vv += pose[j].MultiplyPoint3x4(v) * w; nn += pose[j].MultiplyVector(n) * w; _d.Nodes[joints[j]].Skinned = true; }
                            switch (k)
                            {
                                case 0: weight.boneIndex0 = joints[j]; weight.weight0 = w; break;
                                case 1: weight.boneIndex1 = joints[j]; weight.weight1 = w; break;
                                case 2: weight.boneIndex2 = joints[j]; weight.weight2 = w; break;
                                default: weight.boneIndex3 = joints[j]; weight.weight3 = w; break;
                            }
                        }
                        v = vv;
                        n = nn;
                    }
                }
                else { v = world.MultiplyPoint3x4(v); n = world.MultiplyVector(n); }
                _d.Points.Add(v);
                _d.Normals.Add(nor != null ? n.normalized : Vector3.zero);
                var uv = Vector2.zero;
                if (uvs != null)
                {
                    float x = uvs[i * uw] * map.Scale.x, y = uvs[i * uw + 1] * map.Scale.y;
                    uv = new Vector2(cos * x + sin * y + map.Offset.x, 1f - (cos * y - sin * x + map.Offset.y));
                }
                _d.UVs.Add(uv);
                _d.Weights.Add(weight);
            }
            if (joints == null) _d.Nodes[node].Skinned = true;

            var idx = p["indices"] != null ? Indices((int)p["indices"]) : Enumerable.Range(0, count).ToArray();
            foreach (int i in idx) if (i < 0 || i >= count) throw new InvalidDataException("its mesh is damaged");
            var part = _d.PartFor(lookAt);
            int from = part.Triangles.Count;
            // the axis flip turns the triangles inside out, and so does a mirrored node
            bool turn = joints != null || world.determinant >= 0f;
            void Tri(int a, int b, int c)
            {
                part.Triangles.Add(first + a);
                part.Triangles.Add(first + (turn ? c : b));
                part.Triangles.Add(first + (turn ? b : c));
            }
            if (mode == 4) for (int i = 0; i + 2 < idx.Length; i += 3) Tri(idx[i], idx[i + 1], idx[i + 2]);
            else if (mode == 5) for (int i = 0; i + 2 < idx.Length; i++) Tri(idx[i], idx[i + 1 + i % 2], idx[i + 2 - i % 2]);
            else for (int i = 1; i + 1 < idx.Length; i++) Tri(idx[0], idx[i], idx[i + 1]);

            if (nor == null) _d.MakeNormals(first, part.Triangles, from);
            if (col != null && _d.Looks[lookAt].Base < 0)
            {
                var c = new Color32[count];
                for (int i = 0; i < count; i++) c[i] = new Color(col[i * cw], col[i * cw + 1], col[i * cw + 2]).gamma;
                _d.PaintByPoint(part, from, c, first);
            }
        }

        private int _plain = -1;
        private int PlainLook()
        {
            if (_plain >= 0) return _plain;
            _d.Looks.Add(new ModelData.Look { Name = "plain" });
            _maps.Add(new Mapping { Scale = Vector2.one });
            return _plain = _d.Looks.Count - 1;
        }

        // ---------- the person ----------

        private void ReadHuman()
        {
            if (Arr(_json, "skins").Count == 0) return;
            var ext = _json["extensions"];
            if (ext?["VRMC_vrm"]?["humanoid"]?["humanBones"] is JObject one)
                _d.Human = Human.FromVrm(one.Properties().Select(p => new KeyValuePair<string, int>(p.Name, Int(p.Value["node"], -1))), _d.Nodes.Count);
            else if (ext?["VRM"]?["humanoid"]?["humanBones"] is JArray zero)
                _d.Human = Human.FromVrm(zero.Select(b => new KeyValuePair<string, int>((string)b["bone"], Int(b["node"], -1))), _d.Nodes.Count);
            if (!Human.Complete(_d.Human)) _d.Human = Human.FromNames(_d);
        }
    }
}
