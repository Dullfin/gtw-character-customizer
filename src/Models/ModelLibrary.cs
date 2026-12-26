using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using CharacterCustomizer.Look;
using UnityEngine;
using UnityEngine.Rendering;

namespace CharacterCustomizer.Models
{
    /// <summary>The files in the models folder, and the ones that are loaded.</summary>
    internal static class ModelLibrary
    {
        public static string Folder => Path.Combine(Store.Root, "models");

        private static readonly string[] Types = { ".glb", ".gltf", ".vrm", ".obj" };
        private static readonly string[] Companions = { ".bin", ".mtl", ".png", ".jpg", ".jpeg" };

        private static string Ext(string name) => Path.GetExtension(name ?? "").ToLowerInvariant();
        public static bool CanRead(string name) => Types.Contains(Ext(name));
        /// <summary>Everything is in the one file.</summary>
        public static bool IsSingleFile(string name) => Ext(name) == ".glb" || Ext(name) == ".vrm";
        /// <summary>A file that can be part of a model (nothing else is unpacked from a shared outfit).</summary>
        public static bool CanBelong(string name) => Types.Contains(Ext(name)) || Companions.Contains(Ext(name));

        private static List<string> _files;
        private static float _at;
        public static void Rescan() => _files = null;

        /// <summary>Looked up again every couple of seconds, so files dropped into the folder turn up.</summary>
        public static List<string> List()
        {
            if (_files != null && Time.unscaledTime < _at) return _files;
            _at = Time.unscaledTime + 2f;
            _files = new List<string>();
            try
            {
                Directory.CreateDirectory(Folder);
                Scan(Folder, 0);
                _files.Sort(StringComparer.OrdinalIgnoreCase);
            }
            catch { }
            return _files;
        }

        private static void Scan(string dir, int depth)
        {
            foreach (var f in Directory.GetFiles(dir)) if (CanRead(f)) _files.Add(Files.Relative(Folder, f));
            if (depth < 4) foreach (var d in Directory.GetDirectories(dir)) Scan(d, depth + 1);
        }

        /// <summary>Reads files named by a model, next to it and never outside the models folder.</summary>
        private static Func<string, byte[]> Beside(string model) => name =>
        {
            var full = Files.Inside(Folder, Path.Combine(Path.GetDirectoryName(model) ?? "", name));
            return full != null && CanBelong(full) && File.Exists(full) ? File.ReadAllBytes(full) : null;
        };

        /// <summary>All files a model needs, named from the models folder.</summary>
        public static IEnumerable<string> FilesOf(string model)
        {
            var list = new List<string> { model.Replace('\\', '/') };
            var full = Files.Inside(Folder, model);
            if (IsSingleFile(model) || full == null || !File.Exists(full)) return list;
            try
            {
                var bytes = File.ReadAllBytes(full);
                foreach (var name in Ext(model) == ".obj" ? ObjLoader.Uris(bytes, Beside(model)) : GlbLoader.Uris(bytes))
                {
                    var f = Files.Inside(Folder, Path.Combine(Path.GetDirectoryName(model) ?? "", name));
                    if (f != null && CanBelong(f) && File.Exists(f)) list.Add(Files.Relative(Folder, f));
                }
            }
            catch (Exception e) { Plugin.Log.LogWarning($"Couldn't list the files of {model}: {e.Message}"); }
            return list.Distinct().ToList();
        }

        // ---------- loaded ----------

        private static readonly Dictionary<string, ModelAsset> Loaded = new Dictionary<string, ModelAsset>();
        private static float _checkAt;

        /// <summary>The model, loading it if needed. It may still be on its way, or have failed: see its State.</summary>
        public static ModelAsset Get(string name)
        {
            if (string.IsNullOrEmpty(name)) return null;
            if (!Loaded.TryGetValue(name, out var a)) Loaded[name] = a = new ModelAsset(name, Files.Inside(Folder, name), Beside(name), Ext(name) == ".obj");
            a.UsedAt = Time.unscaledTime;
            return a;
        }

        /// <summary>Whether it's loaded or being loaded, without starting it.</summary>
        public static ModelAsset Peek(string name) => name != null && Loaded.TryGetValue(name, out var a) ? a : null;

        /// <summary>Moves loading along a little each frame, picks up changed files and lets go of models nobody wears.</summary>
        public static void Update()
        {
            foreach (var a in Loaded.Values) if (a.Step()) break; // one slow step per frame at most
            if (Time.unscaledTime < _checkAt) return;
            _checkAt = Time.unscaledTime + 1f;
            foreach (var pair in Loaded.ToList())
            {
                var a = pair.Value;
                bool unused = a.State != ModelAsset.Stage.Loading && a.Users == 0 && Time.unscaledTime - a.UsedAt > 20f;
                if (!unused && !a.FileChanged()) continue;
                Loaded.Remove(pair.Key);
                a.Retire();
                if (!unused) Outfits.Redraw();
            }
        }
    }

    /// <summary>One model file in memory: read on another thread, then made into a mesh and textures piece by piece.</summary>
    internal sealed class ModelAsset
    {
        internal enum Stage { Loading, Ready, Failed }

        public readonly string Name;
        public Stage State { get; private set; }
        /// <summary>Why it failed, to follow "Couldn't load x: ".</summary>
        public string Error { get; private set; }
        public ModelData Data { get; private set; }
        public Mesh Mesh { get; private set; }
        public Bounds Box { get; private set; }
        /// <summary>The nodes the mesh's bone numbers stand for.</summary>
        public int[] BoneNodes { get; private set; }
        public int Triangles { get; private set; }

        public float UsedAt;
        public int Users;
        /// <summary>The player has been told it failed.</summary>
        public bool Told;
        private bool _retired;

        private readonly string _path;
        private readonly DateTime _time;
        private readonly Task<ModelData> _read;
        private Texture2D[] _pictures;
        private readonly Dictionary<int, Texture2D> _surfaces = new Dictionary<int, Texture2D>(), _palettes = new Dictionary<int, Texture2D>();
        private int _next;

        public ModelAsset(string name, string path, Func<string, byte[]> beside, bool obj)
        {
            Name = name;
            _path = path;
            _time = Stamp();
            if (path == null || !File.Exists(path)) { Fail("the file isn't in the models folder"); return; }
            _read = Task.Run(() =>
            {
                if (new FileInfo(path).Length > 500L * 1024 * 1024) throw new InvalidDataException("the file is too big");
                var bytes = File.ReadAllBytes(path);
                return obj ? ObjLoader.Load(bytes, beside) : GlbLoader.Load(bytes, beside);
            });
        }

        private DateTime Stamp() { try { return _path != null && File.Exists(_path) ? File.GetLastWriteTimeUtc(_path) : default; } catch { return _time; } }
        public bool FileChanged() => State != Stage.Loading && Stamp() != _time;

        private void Fail(string why)
        {
            State = Stage.Failed;
            Error = why;
            Plugin.Log.LogWarning($"Couldn't load {Name}: {why}");
            Free();
        }

        /// <summary>True if it did something slow.</summary>
        public bool Step()
        {
            if (State != Stage.Loading || _read == null || !_read.IsCompleted) return false;
            try
            {
                if (Data == null)
                {
                    if (_read.IsFaulted) { Fail(Why(_read.Exception.GetBaseException())); return false; }
                    Data = _read.Result;
                    _pictures = new Texture2D[Data.Pictures.Count];
                    BuildMesh();
                    return true;
                }
                if (_next < _pictures.Length) { LoadPicture(_next++); return true; }
                for (int i = 0; i < Data.Looks.Count; i++)
                    if (Data.Looks[i].Palette != null)
                    {
                        var t = Own(new Texture2D(ModelData.PaletteSize, ModelData.PaletteSize, TextureFormat.RGBA32, false) { filterMode = FilterMode.Point });
                        t.SetPixels32(Data.Looks[i].Palette);
                        t.Apply();
                        _palettes[i] = t;
                    }
                // what was only needed to get here
                foreach (var p in Data.Pictures) p.Bytes = null;
                Data.Points.Clear(); Data.Points.TrimExcess();
                Data.Normals.Clear(); Data.Normals.TrimExcess();
                Data.UVs.Clear(); Data.UVs.TrimExcess();
                Data.Weights.Clear(); Data.Weights.TrimExcess();
                foreach (var p in Data.Parts) { p.Triangles.Clear(); p.Triangles.TrimExcess(); }
                State = Stage.Ready;
                Outfits.Redraw();
            }
            catch (Exception e) { Plugin.Log.LogDebug(e); Fail(Why(e)); }
            return true;
        }

        private static string Why(Exception e)
        {
            switch (e)
            {
                case InvalidDataException _:
                case IOException _: return e.Message;
                case OutOfMemoryException _: return "it's too big";
                default: Plugin.Log.LogDebug(e); return "the file is damaged, or isn't what its name says";
            }
        }

        private static T Own<T>(T o) where T : UnityEngine.Object { o.hideFlags = HideFlags.HideAndDontSave; return o; }

        private void BuildMesh()
        {
            var m = Own(new Mesh { name = Name });
            Mesh = m;
            m.indexFormat = Data.Points.Count > 65000 ? IndexFormat.UInt32 : IndexFormat.UInt16;
            m.SetVertices(Data.Points);
            m.SetNormals(Data.Normals);
            m.SetUVs(0, Data.UVs);
            m.subMeshCount = Data.Parts.Count;
            for (int i = 0; i < Data.Parts.Count; i++) { m.SetTriangles(Data.Parts[i].Triangles, i, false); Triangles += Data.Parts[i].Triangles.Count / 3; }
            if (Data.Looks.Any(l => l.Normal >= 0)) m.RecalculateTangents();
            if (Data.Person && Data.Weights.Count == Data.Points.Count)
            {
                var index = new Dictionary<int, int>();
                int Bone(int node) { if (!index.TryGetValue(node, out int i)) index[node] = i = index.Count; return i; }
                var w = new BoneWeight[Data.Weights.Count];
                for (int i = 0; i < w.Length; i++)
                {
                    var b = Data.Weights[i];
                    b.boneIndex0 = Bone(b.boneIndex0);
                    b.boneIndex1 = b.weight1 > 0f ? Bone(b.boneIndex1) : 0;
                    b.boneIndex2 = b.weight2 > 0f ? Bone(b.boneIndex2) : 0;
                    b.boneIndex3 = b.weight3 > 0f ? Bone(b.boneIndex3) : 0;
                    w[i] = b;
                }
                m.boneWeights = w;
                BoneNodes = index.OrderBy(p => p.Value).Select(p => p.Key).ToArray();
                m.bindposes = BoneNodes.Select(n => Data.World(n).inverse).ToArray();
            }
            m.RecalculateBounds();
            Box = m.bounds;
            m.UploadMeshData(true);
        }

        private void LoadPicture(int i)
        {
            bool flat = Data.Looks.Any(l => l.Normal == i || l.Surface == i); // numbers, not colours
            var t = Own(new Texture2D(2, 2, TextureFormat.RGBA32, true, flat) { name = Data.Pictures[i].Name, anisoLevel = 4 });
            _pictures[i] = t;
            if (!ImageConversion.LoadImage(t, Data.Pictures[i].Bytes)) throw new InvalidDataException($"its picture \"{Data.Pictures[i].Name}\" is damaged");
            if (Data.Looks.Any(l => l.Surface == i)) _surfaces[i] = Surface(t);
            if (!flat && t.width % 4 == 0 && t.height % 4 == 0) t.Compress(false);
            t.Apply(false, true);
        }

        /// <summary>glTF keeps roughness in green and metal in blue; the game's shader wants metal in red and smoothness in alpha.</summary>
        private static Texture2D Surface(Texture2D from)
        {
            const int n = 512;
            var px = Painter.Pixels(from, true, n);
            for (int i = 0; i < px.Length; i++) px[i] = new Color32(px[i].b, 0, 0, (byte)(255 - px[i].g));
            var t = Own(new Texture2D(n, n, TextureFormat.RGBA32, true, true));
            t.SetPixels32(px);
            t.Apply(true, true);
            return t;
        }

        /// <summary>A one-pixel surface picture.</summary>
        private Texture2D Shine(float metal, float smooth)
        {
            var c = new Color32((byte)(metal * 255f), 0, 0, (byte)(smooth * 255f));
            int key = -1 - (c.r << 8 | c.a);
            if (_surfaces.TryGetValue(key, out var t)) return t;
            t = Own(new Texture2D(1, 1, TextureFormat.RGBA32, false, true));
            t.SetPixels32(new[] { c });
            t.Apply();
            return _surfaces[key] = t;
        }

        // ---------- materials ----------

        private static readonly int BaseMap = Shader.PropertyToID("_BaseMap"), BaseColor = Shader.PropertyToID("_BaseColor"), MetalMap = Shader.PropertyToID("_MetallicGlossMap"),
            Metallic = Shader.PropertyToID("_Metallic"), Smoothness = Shader.PropertyToID("_Smoothness"), BumpMap = Shader.PropertyToID("_BumpMap"),
            Occlusion = Shader.PropertyToID("_OcclusionMap"), EmissionMap = Shader.PropertyToID("_EmissionMap"), EmissionColor = Shader.PropertyToID("_EmissionColor");

        private Texture2D Picture(int i) => i >= 0 && i < _pictures.Length ? _pictures[i] : null;

        /// <summary>
        /// The model's materials, made from the game's own character material so the level's light falls on it the same
        /// way. See-through ones are made from the glasses' material.
        /// </summary>
        public Material[] MakeMaterials(Material body, Material glass) => Data.Parts.Select(p =>
        {
            var l = Data.Looks[p.Look];
            bool clear = l.Transparent && glass != null;
            var m = Own(new Material(clear ? glass : body) { name = Name + " " + l.Name });
            var picture = Picture(l.Base) ?? (_palettes.TryGetValue(p.Look, out var pal) ? pal : null) ?? Texture2D.whiteTexture;
            m.SetTexture(BaseMap, picture);
            m.SetTextureScale(BaseMap, Vector2.one);
            m.SetTextureOffset(BaseMap, Vector2.zero);
            var surface = l.Surface >= 0 && _surfaces.TryGetValue(l.Surface, out var s) ? s : null;
            m.SetFloat(Metallic, l.Metal);
            m.SetFloat(Smoothness, surface != null ? 1f : 1f - l.Rough);
            if (clear)
            {
                m.SetTexture(BumpMap, null);
                m.SetTexture("_EmissionMap", null);
                // this one takes both from the picture alone
                m.SetTexture(MetalMap, surface != null ? surface : Shine(l.Metal, 1f - l.Rough));
                m.SetFloat(Smoothness, 1f);
                // hair and clothes hide what's behind them; without this their layers show through each other
                m.SetFloat("_ZWrite", l.Colour.a > 0.95f ? 1f : 0f);
            }
            else
            {
                m.SetTexture(MetalMap, surface != null ? surface : Texture2D.whiteTexture);
                m.SetTexture(BumpMap, Picture(l.Normal) ?? Texture2D.normalTexture);
                m.SetTexture(Occlusion, Texture2D.whiteTexture);
                m.SetTexture(EmissionMap, Picture(l.GlowMap) ?? Texture2D.whiteTexture);
                m.SetColor(EmissionColor, l.Glow.linear * l.GlowStrength);
            }
            return m;
        }).ToArray();

        /// <summary>Each material's own colour, that a tint is laid over.</summary>
        public Color ColourOf(int part) => Data.Looks[Data.Parts[part].Look].Colour;
        public static void SetColour(Material m, Color c) => m.SetColor(BaseColor, c);

        /// <summary>Out of the library: let go of it once nothing shows it any more.</summary>
        public void Retire() { _retired = true; if (Users == 0) Free(); }
        public void Release() { Users--; if (_retired && Users <= 0) Free(); }

        private void Free()
        {
            if (Mesh != null) UnityEngine.Object.Destroy(Mesh);
            if (_pictures != null) foreach (var t in _pictures) if (t != null) UnityEngine.Object.Destroy(t);
            foreach (var t in _surfaces.Values.Concat(_palettes.Values)) if (t != null) UnityEngine.Object.Destroy(t);
        }
    }

    /// <summary>A model as it stands in the world, on one character.</summary>
    internal sealed class ModelInstance
    {
        public readonly ModelAsset Source;
        public readonly Transform Root;
        public readonly Renderer Renderer;
        /// <summary>For a character with a skeleton: its nodes (null where nothing needs one).</summary>
        public readonly Transform[] Nodes;
        private readonly Material[] _materials;

        /// <param name="skeleton">Give it its bones, to be posed. Otherwise it's one fixed piece.</param>
        public ModelInstance(ModelAsset source, string name, SkinnedMeshRenderer like, Material body, Material glass, bool skeleton)
        {
            Source = source;
            source.Users++;
            // on its own in the scene rather than under the player, where other mods (and the game) count the parts
            var go = new GameObject("CharacterCustomizer " + name) { layer = like.gameObject.layer };
            UnityEngine.Object.DontDestroyOnLoad(go);
            Root = go.transform;
            _materials = source.MakeMaterials(body, glass);
            if (skeleton)
            {
                var data = source.Data;
                var need = data.NeededNodes();
                Nodes = new Transform[data.Nodes.Count];
                for (int i = 0; i < Nodes.Length; i++) if (need[i]) Nodes[i] = new GameObject(data.Nodes[i].Name).transform;
                for (int i = 0; i < Nodes.Length; i++)
                {
                    if (Nodes[i] == null) continue;
                    var n = data.Nodes[i];
                    Nodes[i].SetParent(n.Parent >= 0 ? Nodes[n.Parent] : Root, false);
                    Nodes[i].localPosition = n.Position;
                    Nodes[i].localRotation = n.Rotation;
                    Nodes[i].localScale = n.Scale;
                }
                var skin = go.AddComponent<SkinnedMeshRenderer>();
                skin.sharedMesh = source.Mesh;
                skin.bones = source.BoneNodes.Select(n => Nodes[n]).ToArray();
                skin.rootBone = Nodes[data.Human[Human.Hips]];
                skin.updateWhenOffscreen = true;
                Renderer = skin;
            }
            else
            {
                go.AddComponent<MeshFilter>().sharedMesh = source.Mesh;
                Renderer = go.AddComponent<MeshRenderer>();
            }
            Renderer.sharedMaterials = _materials;
            Renderer.shadowCastingMode = like.shadowCastingMode;
            Renderer.receiveShadows = like.receiveShadows;
            Renderer.lightProbeUsage = like.lightProbeUsage;
            Renderer.reflectionProbeUsage = like.reflectionProbeUsage;
            Renderer.renderingLayerMask = like.renderingLayerMask;
            Tint(null);
        }

        public void Tint(string hex)
        {
            var tint = hex != null && ColorUtility.TryParseHtmlString(hex, out var c) ? c : Color.white;
            for (int i = 0; i < _materials.Length; i++) ModelAsset.SetColour(_materials[i], Source.ColourOf(i) * tint);
        }

        public void Destroy()
        {
            if (Root != null) UnityEngine.Object.Destroy(Root.gameObject);
            foreach (var m in _materials) if (m != null) UnityEngine.Object.Destroy(m);
            Source.Release();
        }
    }
}
