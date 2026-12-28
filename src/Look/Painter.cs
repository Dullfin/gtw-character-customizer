using System;
using System.IO;
using System.Threading.Tasks;
using Unity.Collections.LowLevel.Unsafe;
using UnityEngine;

namespace CharacterCustomizer.Look
{
    /// <summary>
    /// Paints an outfit's colours onto a copy of the character's material. The game's own texture (or a skin image) is
    /// read once; each part's pixels then go through a small table that gives them the chosen colour and keeps the light
    /// and dark detail that was painted on. One texture for the whole character means the meshes, the number of draw
    /// calls and the game's own scripts are left as they were. The work runs on other threads and only touches the parts
    /// that changed, so a colour can be dragged while the game keeps its frame rate.
    /// </summary>
    internal sealed class Painter
    {
        private const int Size = 2048;
        private static readonly int BaseMap = Shader.PropertyToID("_BaseMap"), MetalMap = Shader.PropertyToID("_MetallicGlossMap"),
            EmissionMap = Shader.PropertyToID("_EmissionMap"), EmissionColor = Shader.PropertyToID("_EmissionColor"),
            Metallic = Shader.PropertyToID("_Metallic"), Smoothness = Shader.PropertyToID("_Smoothness");

        public readonly Material Original;
        /// <summary>The painted copy, or null while the outfit changes nothing here.</summary>
        public Material Result { get; private set; }

        private readonly Layer _albedo = new Layer(false), _metal = new Layer(true), _glow = new Layer(false);
        private Color32[] _source, _metalSource;
        private string _sourceKey, _averagesKey;
        private Averages _averages;
        private int _averagesFor = -1;
        private Outfit _askedFor; // the menu wants to know this outfit's own colours

        private Task _job;
        private int _jobRevision, _done = -1;
        private bool _wantMetal, _wantGlow;

        public Painter(Material original) { Original = original; }

        /// <summary>One texture being painted, and what each part of it was last painted with.</summary>
        private sealed class Layer
        {
            public Texture2D Texture;
            public readonly bool Linear;
            /// <summary>What each label was painted with; null: not painted yet.</summary>
            public readonly string[] Painted = new string[Regions.Count];
            /// <summary>The texture's own memory, which the painting thread writes to.</summary>
            public IntPtr[] Mips;
            public bool Changed;

            public Layer(bool linear) { Linear = linear; }

            /// <summary>Main thread, before painting.</summary>
            public unsafe void Open()
            {
                if (Texture != null && Texture.isReadable) return;
                Painter.Free(ref _old);
                _old = Texture; // still on the character until the new one is ready
                Array.Clear(Painted, 0, Painted.Length);
                Texture = new Texture2D(Size, Size, TextureFormat.RGBA32, true, Linear) { hideFlags = HideFlags.HideAndDontSave, anisoLevel = 4, wrapMode = TextureWrapMode.Repeat };
                Mips = new IntPtr[Texture.mipmapCount];
                for (int m = 0; m < Mips.Length; m++) Mips[m] = (IntPtr)NativeArrayUnsafeUtility.GetUnsafePtr(Texture.GetPixelData<Color32>(m));
            }

            /// <summary>Main thread, after painting.</summary>
            public void Upload()
            {
                if (Changed) Texture.Apply(false);
                Changed = false;
                Painter.Free(ref _old);
            }
            private Texture2D _old;

            /// <summary>Nothing more to paint for now: keep it on the graphics card only.</summary>
            public void Seal() { if (Texture != null && Texture.isReadable) Texture.Apply(false, true); Array.Clear(Painted, 0, Painted.Length); Mips = null; }

            public void Free() { Painter.Free(ref Texture); Painter.Free(ref _old); Array.Clear(Painted, 0, Painted.Length); Mips = null; }
        }

        /// <summary>The average colour of each label, and of the hair.</summary>
        private sealed class Averages
        {
            public readonly Vector3[] Label = new Vector3[Regions.Count];
            public Vector3 Hair = new Vector3(0.17f, 0.13f, 0.11f);
        }

        /// <summary>Called every frame: starts painting when the outfit changed, and shows the result when it's ready.</summary>
        public void Update(Outfit o, int revision)
        {
            if (_job != null)
            {
                if (!_job.IsCompleted) return;
                var job = _job;
                _job = null;
                if (job.IsFaulted) { Plugin.Log.LogError("Painting the outfit failed: " + job.Exception?.GetBaseException()); Drop(); }
                else if (o != null) Show();
                _done = _jobRevision;
            }
            if (_askedFor != null && (Read(_askedFor, out bool notYet) || !notYet)) _askedFor = null;
            if (_done == revision) return;
            if (o == null || Unpainted(o)) { Drop(); _done = revision; return; }

            if (!Read(o, out bool wait))
            {
                if (wait) return; // the game is still bringing the texture in
                Drop();
                _done = revision;
                return;
            }
            var plan = new Plan(o, _averages);
            if (plan.AnyFinish && _metalSource == null)
            {
                var t = Original.HasProperty(MetalMap) ? Original.GetTexture(MetalMap) : null;
                if (t != null && !Streamed.Ready(t)) return;
                _metalSource = ReadMetal(t);
            }
            _albedo.Open();
            _wantMetal = plan.AnyFinish;
            _wantGlow = plan.AnyGlow;
            if (_wantMetal) _metal.Open();
            if (_wantGlow) _glow.Open();
            _jobRevision = revision;
            Color32[] src = _source, metal = _metalSource;
            _job = Task.Run(() =>
            {
                Paint(_albedo, plan.AlbedoKey, (Color32[])src, (label, c) => plan.Albedo(label, c));
                if (plan.AnyFinish) Paint(_metal, plan.FinishKey, metal, null, plan, src);
                if (plan.AnyGlow) Paint(_glow, plan.GlowKey, src, (label, c) => plan.Glow(label, c));
            });
        }

        private static bool Unpainted(Outfit o)
        {
            if (o.Skin != null) return false;
            foreach (var p in o.Colours) if (!Regions.OnGlasses(p.Key) && p.Value != null && !p.Value.Plain) return false;
            return true;
        }

        // ---------- reading ----------

        /// <summary>Reads the texture to paint on, unless it's the one already in memory.</summary>
        private bool Read(Outfit o, out bool wait)
        {
            wait = false;
            Texture tex = null;
            string key = null;
            if (o?.Skin != null) tex = Skins.Load(o.Skin, out key);
            if (tex == null) { tex = Original.HasProperty(BaseMap) ? Original.GetTexture(BaseMap) : null; key = "game"; }
            if (tex == null) return false;
            if (_source != null && key == _sourceKey) return true;
            if (!Streamed.Ready(tex)) { wait = true; return false; }
            _source = Pixels(tex, false);
            Streamed.Done(tex);
            if (key != _sourceKey) Array.Clear(_albedo.Painted, 0, _albedo.Painted.Length);
            _sourceKey = key;
            if (_averagesKey != key) { _averages = Measure(_source); _averagesKey = key; }
            return true;
        }

        private Color32[] ReadMetal(Texture t)
        {
            float m = Original.GetFloat(Metallic), s = Original.GetFloat(Smoothness);
            var px = t != null ? Pixels(t, true) : new Color32[Size * Size];
            if (t != null) Streamed.Done(t);
            byte[] ms = new byte[256], ss = new byte[256];
            for (int i = 0; i < 256; i++) { ms[i] = (byte)(i * m); ss[i] = (byte)(i * s); }
            if (t != null) for (int i = 0; i < px.Length; i++) px[i] = new Color32(ms[px[i].r], 0, 0, ss[px[i].a]);
            else for (int i = 0; i < px.Length; i++) px[i] = new Color32(ms[255], 0, 0, ss[255]);
            return px;
        }

        /// <summary>A texture's pixels at the working size. The game's are compressed and unreadable, so they go through the graphics card.</summary>
        internal static Color32[] Pixels(Texture tex, bool linear, int size = Size)
        {
            var rt = RenderTexture.GetTemporary(size, size, 0, RenderTextureFormat.ARGB32, linear ? RenderTextureReadWrite.Linear : RenderTextureReadWrite.sRGB);
            var prev = RenderTexture.active;
            // while the menu is being drawn Unity has this off, and the copy would come out far too dark
            bool srgb = GL.sRGBWrite;
            GL.sRGBWrite = !linear;
            Graphics.Blit(tex, rt);
            GL.sRGBWrite = srgb;
            RenderTexture.active = rt;
            var t = new Texture2D(size, size, TextureFormat.RGBA32, false, linear);
            t.ReadPixels(new Rect(0, 0, size, size), 0, 0);
            RenderTexture.active = prev;
            RenderTexture.ReleaseTemporary(rt);
            var px = t.GetPixels32();
            UnityEngine.Object.Destroy(t);
            return px;
        }

        internal static float Light(Color32 c) => (c.r * 0.299f + c.g * 0.587f + c.b * 0.114f) / 255f;

        /// <summary>How much of a head pixel is hair (0 to 255), by its brightness: it's painted onto the skin, so it's told apart by how dark it is.</summary>
        private static readonly byte[] HairAmount = MakeHair();
        private static byte[] MakeHair()
        {
            var t = new byte[256];
            for (int i = 0; i < 256; i++) { float x = Mathf.Clamp01((0.40f - i / 255f) / 0.14f); t[i] = (byte)(x * x * (3f - 2f * x) * 255f); }
            return t;
        }

        private static int Bright(Color32 c) => (c.r * 77 + c.g * 150 + c.b * 29) >> 8;

        private static Averages Measure(Color32[] src)
        {
            var a = new Averages();
            var map = Regions.Map(out int n);
            if (map == null) return a;
            var sum = new Vector3[Regions.Count];
            var count = new int[Regions.Count];
            Vector3 hair = Vector3.zero;
            int hairs = 0, step = Size / n;
            for (int y = 0; y < n; y += 3)
            for (int x = 0; x < n; x += 3)
            {
                int label = map[y * n + x];
                if (label == 0 || label >= Regions.Count) continue;
                var c = src[y * step * Size + x * step];
                var v = new Vector3(c.r, c.g, c.b) / 255f;
                if (label == Regions.Head && HairAmount[Bright(c)] > 127) { hair += v; hairs++; continue; }
                sum[label] += v;
                count[label]++;
            }
            for (int i = 0; i < Regions.Count; i++) a.Label[i] = count[i] > 0 ? sum[i] / count[i] : Vector3.one * 0.5f;
            if (hairs > 0) a.Hair = hair / hairs;
            return a;
        }

        // ---------- colour ----------

        /// <summary>What to do to each label, worked out before painting so the work can run off the main thread.</summary>
        private sealed class Plan
        {
            private readonly Step[] _steps = new Step[Regions.Count];
            private readonly Step _hair;
            public readonly bool AnyFinish, AnyGlow;
            /// <summary>Tells whether a label has to be painted again.</summary>
            public readonly string[] AlbedoKey = new string[Regions.Count], FinishKey = new string[Regions.Count], GlowKey = new string[Regions.Count];

            public Plan(Outfit o, Averages avg)
            {
                foreach (var r in Regions.All)
                {
                    var p = Regions.PaintOf(o, r);
                    if (p == null || Regions.OnGlasses(r.Id)) continue;
                    foreach (var l in r.Labels) _steps[l] = new Step(p, avg.Label[l], r.Tones);
                    if (r.Id == Regions.Hair) _hair = new Step(p, avg.Hair, false);
                    AnyFinish |= p.Finish != Finishes.Game;
                    AnyGlow |= p.Glow > 0f;
                }
                for (int l = 0; l < Regions.Count; l++)
                {
                    var s = _steps[l];
                    var h = l == Regions.Head ? _hair : null;
                    AlbedoKey[l] = s?.ColourKey + "/" + h?.ColourKey;
                    FinishKey[l] = s?.FinishKey + "/" + h?.FinishKey;
                    GlowKey[l] = s?.GlowKey + "/" + h?.GlowKey;
                }
            }

            public Color32 Albedo(int label, Color32 c)
            {
                var s = _steps[label];
                if (label != Regions.Head) return s != null ? s.On(c) : c;
                var to = s != null ? s.On(c) : c;
                int h = HairAmount[Bright(c)];
                if (h == 0 || s == null && _hair == null) return to;
                // hair that keeps its own colour mustn't take the skin's
                var hair = _hair != null ? _hair.On(c) : c;
                return new Color32((byte)(to.r + (hair.r - to.r) * h / 255), (byte)(to.g + (hair.g - to.g) * h / 255), (byte)(to.b + (hair.b - to.b) * h / 255), c.a);
            }

            /// <summary>The step that decides a pixel's shine and glow.</summary>
            private Step Top(int label, Color32 c) => label == Regions.Head && HairAmount[Bright(c)] > 127 ? _hair : _steps[label];

            public Color32 Finish(int label, Color32 colour, Color32 metal)
            {
                var s = Top(label, colour);
                return s != null && s.Finish ? new Color32(s.Metal, 0, 0, s.Smooth) : metal;
            }

            public Color32 Glow(int label, Color32 c)
            {
                var s = Top(label, c);
                if (s == null || s.Glow <= 0f) return new Color32(0, 0, 0, 255);
                var to = Albedo(label, c);
                return new Color32((byte)(to.r * s.Glow), (byte)(to.g * s.Glow), (byte)(to.b * s.Glow), 255);
            }
        }

        /// <summary>One part's colour as tables: by brightness, or per colour channel where the texture's own tones are kept.</summary>
        internal sealed class Step
        {
            public readonly bool Colour, Tones;
            private readonly byte[] _r, _g, _b;
            public readonly float Glow;
            public readonly bool Finish;
            public readonly byte Metal, Smooth;
            public readonly string ColourKey, FinishKey, GlowKey;

            public Step(Paint p, Vector3 avg, bool tones)
            {
                Tones = tones;
                Glow = Mathf.Clamp01(p.Glow);
                Finish = p.Finish != Finishes.Game;
                // full metal shows nothing but reflections, and the levels have few: it would look black
                Metal = (byte)(p.Finish == Finishes.Metal ? 165 : 0);
                Smooth = (byte)(p.Finish == Finishes.Matte ? 20 : p.Finish == Finishes.Glossy ? 225 : 175);
                ColourKey = p.Colour + (tones ? "t" : "") + avg;
                FinishKey = p.Finish;
                GlowKey = Glow > 0f ? Glow + ColourKey : "";
                if (p.Colour == null || !ColorUtility.TryParseHtmlString(p.Colour, out var c)) return;
                Colour = true;
                float light = avg.x * 0.299f + avg.y * 0.587f + avg.z * 0.114f;
                _r = Table(c.r, tones ? avg.x : light);
                _g = Table(c.g, tones ? avg.y : light);
                _b = Table(c.b, tones ? avg.z : light);
            }

            /// <summary>
            /// The part's average becomes exactly the chosen colour; lighter and darker spots stay lighter and darker by the
            /// same proportion. Very dark parts are held back, or their faint noise would turn into blotches.
            /// </summary>
            private static byte[] Table(float to, float from)
            {
                var t = new byte[256];
                float div = Mathf.Max(from, 0.35f);
                for (int i = 0; i < 256; i++)
                    t[i] = (byte)Mathf.RoundToInt(Mathf.Clamp01(to * Mathf.Max(0f, 1f + (i / 255f - from) / div)) * 255f);
                return t;
            }

            public Color32 On(Color32 c)
            {
                if (!Colour) return c;
                if (Tones) return new Color32(_r[c.r], _g[c.g], _b[c.b], c.a);
                int l = Bright(c);
                return new Color32(_r[l], _g[l], _b[l], c.a);
            }
        }

        // ---------- painting (not on the main thread) ----------

        /// <summary>Leaves the game most of the processor.</summary>
        private static readonly ParallelOptions Threads = new ParallelOptions { MaxDegreeOfParallelism = Mathf.Clamp(Environment.ProcessorCount / 2, 1, 6) };
        private const int Bands = 32;

        private static unsafe void Paint(Layer to, string[] keys, Color32[] src, Func<int, Color32, Color32> on, Plan plan = null, Color32[] colours = null)
        {
            var map = Regions.Map(out int n);
            if (map == null) { map = new byte[1]; n = 1; }
            var dirty = new bool[256];
            bool any = false;
            for (int l = 0; l < keys.Length; l++) if (to.Painted[l] != keys[l]) { dirty[l] = any = true; to.Painted[l] = keys[l]; }
            if (!any) return;
            for (int l = keys.Length; l < 256; l++) dirty[l] = dirty[0];

            int step = Size / n, rows = Math.Max(1, n / Bands);
            var p = (Color32*)to.Mips[0];
            var touched = new bool[Bands];
            Parallel.For(0, Math.Min(Bands, n), Threads, band =>
            {
                for (int my = band * rows; my < (band + 1) * rows; my++)
                for (int mx = 0; mx < n; mx++)
                {
                    int label = map[my * n + mx];
                    if (!dirty[label]) continue;
                    touched[band] = true;
                    if (label >= Regions.Count) label = 0;
                    for (int y = my * step; y < (my + 1) * step; y++)
                    for (int i = y * Size + mx * step, end = i + step; i < end; i++)
                        p[i] = on != null ? on(label, src[i]) : plan.Finish(label, colours[i], src[i]);
                }
            });

            // the smaller copies for seeing it from further away, only where something changed
            for (int m = 1; m < to.Mips.Length; m++)
            {
                int size = Size >> m;
                var from = (Color32*)to.Mips[m - 1];
                var into = (Color32*)to.Mips[m];
                if (size < Bands * 2) { Shrink(from, into, size, 0, size); continue; }
                int h = size / Bands;
                Parallel.For(0, Bands, Threads, band => { if (touched[band] || n == 1) Shrink(from, into, size, band * h, (band + 1) * h); });
            }
            to.Changed = true;
        }

        private static unsafe void Shrink(Color32* from, Color32* into, int size, int y0, int y1)
        {
            for (int y = y0; y < y1; y++)
            {
                var a = from + y * 2 * size * 2;
                var b = a + size * 2;
                var t = into + y * size;
                for (int x = 0; x < size; x++, a += 2, b += 2, t++)
                {
                    t->r = (byte)((a[0].r + a[1].r + b[0].r + b[1].r + 2) >> 2);
                    t->g = (byte)((a[0].g + a[1].g + b[0].g + b[1].g + 2) >> 2);
                    t->b = (byte)((a[0].b + a[1].b + b[0].b + b[1].b + 2) >> 2);
                    t->a = (byte)((a[0].a + a[1].a + b[0].a + b[1].a + 2) >> 2);
                }
            }
        }

        // ---------- the material ----------

        /// <summary>How bright a full glow is, over the lit colour.</summary>
        private const float GlowStrength = 2.2f;

        private void Show()
        {
            if (Result == null) Result = new Material(Original) { name = Original.name + " (painted)", hideFlags = HideFlags.HideAndDontSave };
            _albedo.Upload();
            Result.SetTexture(BaseMap, _albedo.Texture);
            if (_wantMetal) _metal.Upload();
            Result.SetTexture(MetalMap, _wantMetal ? _metal.Texture : Original.GetTexture(MetalMap));
            Result.SetFloat(Metallic, _wantMetal ? 1f : Original.GetFloat(Metallic));
            Result.SetFloat(Smoothness, _wantMetal ? 1f : Original.GetFloat(Smoothness));
            if (_wantGlow) _glow.Upload();
            Result.SetTexture(EmissionMap, _wantGlow ? _glow.Texture : Original.GetTexture(EmissionMap));
            Result.SetColor(EmissionColor, _wantGlow ? Color.white * GlowStrength : Original.GetColor(EmissionColor));
            if (!_wantMetal) _metal.Free();
            if (!_wantGlow) _glow.Free();
        }

        internal static Texture2D Upload(ref Texture2D t, Color32[] px, bool linear, int size)
        {
            if (t == null) t = new Texture2D(size, size, TextureFormat.RGBA32, true, linear) { hideFlags = HideFlags.HideAndDontSave, anisoLevel = 4 };
            t.SetPixels32(px);
            t.Apply(true);
            return t;
        }

        internal static void Free(ref Texture2D t) { if (t != null) UnityEngine.Object.Destroy(t); t = null; }

        /// <summary>The colour a part has before any painting, for the menu. Null until the next Update has read the texture.</summary>
        public Color? Before(Outfit o, Regions.Region r)
        {
            if (_averagesFor != Outfits.Revision)
            {
                _averagesFor = Outfits.Revision;
                string key = null;
                if (o?.Skin != null) Skins.Load(o.Skin, out key);
                if (_averagesKey != (key ?? "game")) _askedFor = o;
            }
            if (_averages == null) return null;
            var c = r.Id == Regions.Hair ? _averages.Hair : _averages.Label[r.Labels[0]];
            return new Color(c.x, c.y, c.z);
        }

        /// <summary>The menu is closed and the painting done: let go of what's only needed to change it (up to 100 MB).</summary>
        public void Rest()
        {
            if (_job != null || _source == null && _metalSource == null) return;
            _source = _metalSource = null;
            _sourceKey = null;
            _albedo.Seal(); _metal.Seal(); _glow.Seal();
        }

        /// <summary>Nothing uses the original any more.</summary>
        public void Forget() => Drop();

        private void Drop()
        {
            // the thread writes straight into the textures, so it has to be done with them first (a few milliseconds)
            try { _job?.Wait(); } catch { }
            _job = null;
            if (Result != null) UnityEngine.Object.Destroy(Result);
            Result = null;
            _albedo.Free(); _metal.Free(); _glow.Free();
        }

        /// <summary>Saves what the character is wearing now (the game's texture, or the painted one) as an image to draw on.</summary>
        public string SaveTemplate(string name)
        {
            var tex = Result != null ? _albedo.Texture : Original.GetTexture(BaseMap);
            if (!Streamed.Ready(tex)) throw new IOException("the game is still loading it, try again in a moment");
            var t = new Texture2D(Size, Size, TextureFormat.RGB24, false);
            t.SetPixels32(Pixels(tex, false));
            t.Apply();
            try
            {
                Directory.CreateDirectory(Skins.Folder);
                string path = Path.Combine(Skins.Folder, name + ".png");
                for (int i = 2; File.Exists(path); i++) path = Path.Combine(Skins.Folder, $"{name} {i}.png");
                File.WriteAllBytes(path, t.EncodeToPNG());
                Skins.Rescan();
                return Path.GetFileName(path);
            }
            finally { UnityEngine.Object.Destroy(t); }
        }
    }

    /// <summary>
    /// The game loads its textures blurry first and sharpens them when they're seen up close. Copying one before that
    /// would keep it blurry for good, so the sharp version is asked for and waited for.
    /// </summary>
    internal static class Streamed
    {
        private static readonly System.Collections.Generic.Dictionary<Texture, float> Since = new System.Collections.Generic.Dictionary<Texture, float>();

        public static bool Ready(Texture tex)
        {
            if (!(tex is Texture2D t) || !t.streamingMipmaps) return true;
            // a low texture quality setting never loads the sharpest ones
            if (t.loadedMipmapLevel <= Mathf.Max(QualitySettings.globalTextureMipmapLimit, 0)) return true;
            if (!Since.TryGetValue(t, out float at)) Since[t] = at = Time.unscaledTime;
            t.requestedMipmapLevel = 0;
            return Time.unscaledTime - at > 5f; // take what there is rather than never paint
        }

        public static void Done(Texture tex)
        {
            if (!Since.Remove(tex) || !(tex is Texture2D t)) return;
            t.ClearRequestedMipmapLevel();
        }
    }
}
