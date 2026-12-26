using System.Collections.Generic;
using System.Linq;
using CharacterCustomizer.Models;
using CharacterCustomizer.UI;
using Isto.GTW.Player;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace CharacterCustomizer.Look
{
    /// <summary>
    /// Puts the worn outfit on the character, and on the stand-ins the game uses in its cutscenes. It only changes how
    /// things look: materials are swapped for painted copies, hidden parts are told not to draw, and models live on
    /// their own in the scene and follow the character. Nothing is added to or switched off in the player itself, so the
    /// physics, the game's scripts and other mods find it as it always was.
    /// </summary>
    internal static class Wardrobe
    {
        private static readonly List<Dressed> All = new List<Dressed>();
        private static readonly Dictionary<Material, Painter> Painters = new Dictionary<Material, Painter>();
        private static readonly Dictionary<Material, GlassPainter> GlassPainters = new Dictionary<Material, GlassPainter>();
        private static PlayerController _player;
        private static SkinnedMeshRenderer _tried;
        private static readonly List<Scene> _new = new List<Scene>();
        private static float _skinAt, _sweepAt, _restAt;
        private static string _skinKey;

        /// <summary>The player's own character, or null (on the title screen, or while a level loads).</summary>
        public static Rig PlayerRig { get; private set; }

        /// <summary>The see-through material, which only a character with glasses has: remembered for the others.</summary>
        public static Material Glass { get; private set; }

        public static void Start() => SceneManager.sceneLoaded += (s, m) => _new.Add(s);

        /// <summary>Last thing in the frame, once the game has posed the character.</summary>
        public static void LateUpdate()
        {
            Find();
            var outfit = Store.Settings.On ? Outfits.Worn : null;
            if (outfit != null) foreach (var p in outfit.Parts.Values) if (p != null && p.UsesModel) ModelLibrary.Get(p.Model);
            ModelLibrary.Update();
            WatchSkin(outfit);

            int rev = Outfits.Revision;
            // stand-ins wait their turn: most are never seen, and they'd double the work
            foreach (var pair in Painters) if (pair.Key != null && All.Any(d => d.Shown && d.Uses(pair.Key))) pair.Value.Update(outfit, rev);
            foreach (var pair in GlassPainters) if (pair.Key != null && All.Any(d => d.Shown && d.Uses(pair.Key))) pair.Value.Update(outfit, rev);
            if (Menu.Open) _restAt = Time.unscaledTime + 2f;
            else if (Time.unscaledTime > _restAt) { _restAt = Time.unscaledTime + 2f; foreach (var p in Painters.Values) p.Rest(); }
            foreach (var d in All) if (d.Shown) d.Update(outfit, rev);
        }

        private static void Find()
        {
            var p = GameHooks.Player;
            if (!ReferenceEquals(p, _player)) { _player = p; _tried = null; }
            for (int i = All.Count - 1; i >= 0; i--)
                if (!All[i].Rig.Alive)
                {
                    if (All[i].Rig == PlayerRig) PlayerRig = null;
                    All[i].Leave();
                    All.RemoveAt(i);
                }
            if (p != null && PlayerRig == null && p.PlayerModelController != null && p.PlayerModelController.ModelRoot != null)
            {
                // older versions of the character are still in there, switched off
                var body = p.PlayerModelController.ModelRoot.GetComponentsInChildren<SkinnedMeshRenderer>(true)
                    .Where(r => r.name == Rig.BodyName).OrderByDescending(r => r.gameObject.activeInHierarchy).FirstOrDefault();
                if (body != null && body != _tried)
                {
                    _tried = body;
                    var known = All.FirstOrDefault(d => d.Rig.Body == body);
                    PlayerRig = (known ?? Add(body, p))?.Rig;
                }
            }
            if (_new.Count > 0)
            {
                // only the ones a level brings along: copies made later belong to other mods (a ghost, a race opponent)
                foreach (var body in Object.FindObjectsByType<SkinnedMeshRenderer>(FindObjectsInactive.Include, FindObjectsSortMode.None))
                    if (body.name == Rig.BodyName && _new.Contains(body.gameObject.scene) && !All.Any(d => d.Rig.Body == body) && body.GetComponentInParent<PlayerController>(true) == null) Add(body, null);
                _new.Clear();
            }
            if (Time.unscaledTime < _sweepAt) return;
            _sweepAt = Time.unscaledTime + 5f;
            // painted copies of materials no character uses any more (the other levels' suit) are only taking up memory
            foreach (var m in Painters.Keys.Where(m => m == null || !All.Any(d => d.Uses(m))).ToList()) { Painters[m].Forget(); Painters.Remove(m); }
            foreach (var m in GlassPainters.Keys.Where(m => m == null || !All.Any(d => d.Uses(m))).ToList()) { GlassPainters[m].Forget(); GlassPainters.Remove(m); }
        }

        private static Dressed Add(SkinnedMeshRenderer body, PlayerController player)
        {
            var rig = Rig.Of(body, player);
            if (rig == null) return null;
            var d = new Dressed(rig);
            All.Add(d);
            if (d.Glass != null) Glass = d.Glass;
            return d;
        }

        /// <summary>A skin image that's saved again in a paint program shows up on the character within a second.</summary>
        private static void WatchSkin(Outfit o)
        {
            if (o?.Skin == null || Time.unscaledTime < _skinAt) return;
            _skinAt = Time.unscaledTime + 1f;
            var path = Files.Inside(Skins.Folder, o.Skin);
            var key = path != null && System.IO.File.Exists(path) ? path + System.IO.File.GetLastWriteTimeUtc(path).Ticks : null;
            if (key == _skinKey) return;
            _skinKey = key;
            Outfits.Redraw();
        }

        public static Painter PainterFor(Material m)
        {
            if (!Painters.TryGetValue(m, out var p)) Painters[m] = p = new Painter(m);
            return p;
        }

        public static GlassPainter GlassFor(Material m)
        {
            if (!GlassPainters.TryGetValue(m, out var p)) GlassPainters[m] = p = new GlassPainter(m);
            return p;
        }

        /// <summary>The game's own material behind one of ours.</summary>
        public static Material OriginalOf(Material m) =>
            Painters.Values.FirstOrDefault(p => p.Result == m)?.Original ?? GlassPainters.Values.FirstOrDefault(p => p.Result == m)?.Original ?? m;

        /// <summary>A part's colour before any painting (grey while there's no character to ask).</summary>
        public static Color GameColour(Outfit o, Regions.Region r)
        {
            var d = All.FirstOrDefault(x => x.Rig == PlayerRig);
            if (Regions.OnGlasses(r.Id))
            {
                var g = d?.Glass != null ? d.Glass : Glass;
                if (g == null) return new Color(0.15f, 0.15f, 0.15f);
                return r.Id == Regions.Lenses ? GlassFor(g).Lenses : GlassFor(g).Frame;
            }
            return (d != null ? PainterFor(d.Body).Before(o, r) : null) ?? new Color(0.5f, 0.5f, 0.5f);
        }

        /// <summary>Saves the texture the character is wearing as an image to draw on.</summary>
        public static string SaveSkinTemplate()
        {
            var d = All.FirstOrDefault(x => x.Rig == PlayerRig);
            if (d == null) return null;
            return PainterFor(d.Body).SaveTemplate(Store.Settings.On && PainterFor(d.Body).Result != null ? "My skin" : "Game skin");
        }
    }

    /// <summary>The glasses in other colours: frame and lenses share one small texture, told apart by how see-through it is.</summary>
    internal sealed class GlassPainter
    {
        private const int Size = 1024;
        private const byte Lens = 128;
        private static readonly int BaseMap = Shader.PropertyToID("_BaseMap"), MetalMap = Shader.PropertyToID("_MetallicGlossMap"), Smoothness = Shader.PropertyToID("_Smoothness");
        public readonly Material Original;
        public Material Result { get; private set; }
        /// <summary>The average colours before painting.</summary>
        public Color Frame { get; private set; } = new Color(0.15f, 0.13f, 0.13f);
        public Color Lenses { get; private set; } = new Color(0.64f, 0.64f, 0.64f);

        private Color32[] _albedo, _metal;
        private Texture2D _albedoTo, _metalTo;
        private int _done = -1;
        private string _painted = "";

        public GlassPainter(Material original) { Original = original; }

        private bool Read()
        {
            if (_albedo != null) return true;
            var tex = Original.GetTexture(BaseMap);
            if (tex == null || !Streamed.Ready(tex)) return false;
            _albedo = Painter.Pixels(tex, false, Size);
            Vector3 frame = Vector3.zero, lens = Vector3.zero;
            int frames = 0, lenses = 0;
            for (int i = 0; i < _albedo.Length; i += 7)
            {
                var c = _albedo[i];
                var v = new Vector3(c.r, c.g, c.b) / 255f;
                if (c.a >= Lens) { frame += v; frames++; } else { lens += v; lenses++; }
            }
            if (frames > 0) { frame /= frames; Frame = new Color(frame.x, frame.y, frame.z); }
            if (lenses > 0) { lens /= lenses; Lenses = new Color(lens.x, lens.y, lens.z); }
            Streamed.Done(tex);
            return true;
        }

        public void Update(Outfit o, int revision)
        {
            if (_done == revision || !Read()) return;
            _done = revision;
            Paint frame = o?.Colour(Regions.Glasses), lens = o?.Colour(Regions.Lenses);
            string now = Key(frame) + "/" + Key(lens);
            if (now == _painted) return;
            _painted = now;
            if (now == "/") { Forget(); return; }

            var to = new Color32[_albedo.Length];
            var step = frame != null ? new Painter.Step(frame, new Vector3(Frame.r, Frame.g, Frame.b), false) : null;
            bool tint = lens?.Colour != null && ColorUtility.TryParseHtmlString(lens.Colour, out _);
            Color32 glass = tint ? (Color32)Theme.Parse(lens.Colour, Color.black) : default;
            for (int i = 0; i < to.Length; i++)
            {
                var c = _albedo[i];
                if (c.a >= Lens) to[i] = step != null ? step.On(c) : c;
                // tinted like sunglasses: dark enough to see the colour, and the eyes still show a little
                else to[i] = tint ? new Color32(glass.r, glass.g, glass.b, 200) : c;
            }
            if (Result == null) Result = new Material(Original) { name = Original.name + " (painted)", hideFlags = HideFlags.HideAndDontSave };
            Result.SetTexture(BaseMap, Painter.Upload(ref _albedoTo, to, false, Size));

            bool finish = frame != null && frame.Finish != Finishes.Game || lens != null && lens.Finish != Finishes.Game;
            if (finish)
            {
                var map = Original.GetTexture(MetalMap);
                float s = Original.GetFloat(Smoothness);
                _metal ??= map != null ? Painter.Pixels(map, true, Size) : new Color32[Size * Size];
                var step2 = lens != null ? new Painter.Step(lens, Vector3.one, false) : null;
                for (int i = 0; i < to.Length; i++)
                {
                    var f = _albedo[i].a >= Lens ? step : step2;
                    var m = _metal[i];
                    to[i] = f != null && f.Finish ? new Color32(f.Metal, f.Metal, f.Metal, f.Smooth) : new Color32(m.r, m.g, m.b, (byte)(m.a * s));
                }
                Result.SetTexture(MetalMap, Painter.Upload(ref _metalTo, to, true, Size));
                Result.SetFloat(Smoothness, 1f);
            }
            else
            {
                Result.SetTexture(MetalMap, Original.GetTexture(MetalMap));
                Result.SetFloat(Smoothness, Original.GetFloat(Smoothness));
            }
        }

        private static string Key(Paint p) => p == null || p.Plain ? "" : p.Colour + p.Finish;

        public void Forget()
        {
            if (Result != null) Object.Destroy(Result);
            Result = null;
            Painter.Free(ref _albedoTo);
            Painter.Free(ref _metalTo);
            _metal = null;
            _painted = "";
        }
    }

    /// <summary>One character with the outfit on.</summary>
    internal sealed class Dressed
    {
        public readonly Rig Rig;
        /// <summary>The game's materials for the body and (if this one has them) the glasses.</summary>
        public readonly Material Body, Glass;

        private sealed class Place
        {
            public string Slot, Side;
            public Mount Mount;
            public Worn Worn;
        }

        private readonly List<Place> _places = new List<Place>();
        private readonly HashSet<Renderer> _hidden = new HashSet<Renderer>();
        private readonly HashSet<Material> _originals = new HashSet<Material>();
        private readonly Transform _hats;
        private readonly List<Material> _mats = new List<Material>();
        private readonly List<Renderer> _found = new List<Renderer>();
        private readonly MaterialPropertyBlock _block = new MaterialPropertyBlock();
        private SpareGlasses _glasses;
        private int _done = -1;
        private bool _hideHats;

        // the body without its head is the same mesh for every copy of the character
        private static readonly Dictionary<Mesh, Mesh> Headless = new Dictionary<Mesh, Mesh>();

        public Dressed(Rig rig)
        {
            Rig = rig;
            Body = Wardrobe.OriginalOf(rig.Body.sharedMaterial);
            var glasses = rig.Pieces.FirstOrDefault(p => p.Slot == Slots.Glasses);
            if (glasses != null) Glass = Wardrobe.OriginalOf(glasses.Renderer.sharedMaterial);
            foreach (var p in rig.Pieces)
            {
                var m = p.Renderer.sharedMaterial;
                if (m == null) continue;
                m = Wardrobe.OriginalOf(m);
                _originals.Add(m);
                if (p.Slot == Slots.Glasses) Wardrobe.GlassFor(m); else Wardrobe.PainterFor(m);
            }
            _hats = rig.Hats;
            _places.Add(new Place { Slot = Slots.Character, Side = "" });
            foreach (var slot in Slots.Parts)
                foreach (var side in Slots.Paired(slot) ? new[] { ".l", ".r" } : new[] { "" })
                    _places.Add(new Place { Slot = slot, Side = side });
        }

        public bool Uses(Material m) => _originals.Contains(m);
        /// <summary>The player, or a stand-in while the game shows it.</summary>
        public bool Shown => Rig.Player != null || Rig.Visible;

        public void Update(Outfit o, int revision)
        {
            if (_done != revision) { _done = revision; Sync(o); }
            Paint();
            if (_hideHats && _hats != null && _hats.childCount > 0)
            {
                _hats.GetComponentsInChildren(true, _found); // the game may hand out a new one at any time
                foreach (var r in _found) Hide(r, true);
            }

            bool visible = Rig.Visible, block = false;
            foreach (var p in _places)
            {
                if (p.Worn == null) continue;
                var r = p.Worn.Model.Renderer;
                r.enabled = visible;
                if (!visible) continue;
                p.Worn.Follow(Rig);
                // the main game lights the character through values set on its renderers: pass them on
                if (!block) { Rig.Body.GetPropertyBlock(_block); block = true; }
                r.SetPropertyBlock(_block.isEmpty ? null : _block);
            }
            _glasses?.Update(visible);
        }

        // ---------- colours ----------

        private void Paint()
        {
            foreach (var p in Rig.Pieces)
            {
                if (p.Renderer == null) continue;
                p.Renderer.GetSharedMaterials(_mats);
                bool changed = false;
                for (int i = 0; i < _mats.Count; i++)
                {
                    // others on the same renderer (the game's outline adds two) stay as they are
                    var m = _mats[i];
                    if (i > 0 && !_originals.Contains(m)) continue;
                    var want = Wanted(p, i);
                    if (want == null || want == m) continue;
                    _mats[i] = want;
                    changed = true;
                }
                if (changed) p.Renderer.SetSharedMaterials(_mats);
            }
        }

        private readonly Dictionary<Renderer, Material> _first = new Dictionary<Renderer, Material>();
        private Material Wanted(Rig.Piece p, int slot)
        {
            if (slot > 0) return null;
            if (!_first.TryGetValue(p.Renderer, out var original)) _first[p.Renderer] = original = Wardrobe.OriginalOf(p.Renderer.sharedMaterial);
            if (original == null) return null;
            return (p.Slot == Slots.Glasses ? Wardrobe.GlassFor(original).Result : Wardrobe.PainterFor(original).Result) ?? original;
        }

        // ---------- parts ----------

        private void Hide(Renderer r, bool hide)
        {
            if (r == null || hide == _hidden.Contains(r)) return;
            // not "enabled", which the game and other mods read and set
            r.forceRenderingOff = hide;
            if (hide) _hidden.Add(r); else _hidden.Remove(r);
        }

        private void Sync(Outfit o)
        {
            var gone = new HashSet<string>(); // slots whose own part doesn't show
            foreach (var p in _places)
            {
                var look = o?.PeekPart(p.Slot);
                if (look != null && look.Show == Shows.Hidden) gone.Add(p.Slot);
                var asset = look != null && look.UsesModel ? ModelLibrary.Get(look.Model) : null;
                if (asset != null && asset.State == ModelAsset.Stage.Failed)
                {
                    if (!asset.Told) { asset.Told = true; Toast.Error($"Couldn't load {asset.Name}: {asset.Error}"); }
                    asset = null;
                }
                // a model that's still loading (or being saved again) leaves what was there
                if (asset != null && asset.State == ModelAsset.Stage.Loading) { if (p.Worn != null && p.Worn.Model.Source.Name == asset.Name) { Adjust(p, look); gone.Add(p.Slot); } else Drop(p); continue; }
                if (asset == null) { Drop(p); continue; }
                if (p.Worn == null || p.Worn.Model.Source != asset) { Drop(p); Make(p, asset); }
                if (p.Worn == null) continue;
                Adjust(p, look);
                gone.Add(p.Slot);
            }

            bool body = gone.Contains(Slots.Character), head = gone.Contains(Slots.Head);
            // a stiff model takes the place of everything: pads and skates moving about on their own look broken
            if (_places[0].Worn is Statue) foreach (var gear in new[] { Slots.Elbow, Slots.Knee, Slots.Skates, Slots.HandSkates }) gone.Add(gear);
            bool glasses = gone.Contains(Slots.Glasses) || body || head;
            foreach (var piece in Rig.Pieces)
                Hide(piece.Renderer, piece.Slot == Slots.Body || piece.Slot == Slots.Belt ? body : piece.Slot == Slots.Glasses ? glasses : gone.Contains(piece.Slot));
            var mesh = head && !body ? WithoutHead() : Rig.BodyMesh;
            if (Rig.Body.sharedMesh != mesh) Rig.Body.sharedMesh = mesh;

            bool hideHats = gone.Contains(Slots.Hat);
            if (_hideHats && !hideHats) foreach (var r in _hidden.Where(r => r == null || _hats != null && r.transform.IsChildOf(_hats)).ToList()) { if (r != null) Hide(r, false); _hidden.Remove(r); }
            _hideHats = hideHats;

            bool spare = o != null && !glasses && o.PeekPart(Slots.Glasses).Show == Shows.Always;
            var own = Rig.Pieces.FirstOrDefault(p => p.Slot == Slots.Glasses);
            if (spare && own != null) _glasses ??= new SpareGlasses(own.Renderer, Wardrobe.OriginalOf(own.Renderer.sharedMaterial));
            else { _glasses?.Destroy(); _glasses = null; }
        }

        private void Make(Place p, ModelAsset asset)
        {
            var glass = Glass != null ? Glass : Wardrobe.Glass;
            if (p.Slot == Slots.Character)
            {
                var m = new ModelInstance(asset, p.Slot, Rig.Body, Body, glass, asset.Data.Person);
                p.Worn = asset.Data.Person ? Puppet.Make(Rig, m) : (Worn)new Statue(Rig, m);
                return;
            }
            p.Mount ??= Mount.For(Rig, p.Slot, p.Side);
            if (p.Mount != null) p.Worn = new Attached(Rig, p.Mount, new ModelInstance(asset, p.Slot + p.Side, Rig.Body, Body, glass, false));
        }

        private void Adjust(Place p, PartLook look)
        {
            switch (p.Worn)
            {
                case Attached a: a.Set(look, Rig.Shape.Height); break;
                case Puppet c: c.Set(look); break;
                case Statue s: s.Set(look); break;
            }
            p.Worn.Model.Tint(look.Tint);
        }

        private static void Drop(Place p) { p.Worn?.Destroy(); p.Worn = null; }

        /// <summary>The character is gone from the level: take our things out of the scene.</summary>
        public void Leave()
        {
            foreach (var p in _places) Drop(p);
            _glasses?.Destroy();
            _glasses = null;
        }

        private Mesh WithoutHead()
        {
            if (Headless.TryGetValue(Rig.BodyMesh, out var made) && made != null) return made;
            var mesh = Object.Instantiate(Rig.BodyMesh);
            mesh.name = Rig.BodyMesh.name;
            mesh.hideFlags = HideFlags.HideAndDontSave;
            var uv = mesh.uv;
            for (int s = 0; s < mesh.subMeshCount; s++)
            {
                var from = mesh.GetTriangles(s);
                var to = new List<int>(from.Length);
                for (int i = 0; i < from.Length; i += 3)
                {
                    if (Regions.IsHead(Regions.At((uv[from[i]] + uv[from[i + 1]] + uv[from[i + 2]]) / 3f))) continue;
                    to.Add(from[i]); to.Add(from[i + 1]); to.Add(from[i + 2]);
                }
                mesh.SetTriangles(to, s, false);
            }
            return Headless[Rig.BodyMesh] = mesh;
        }
    }

    /// <summary>
    /// The game's own glasses for the levels where the character goes without: a copy, since switching on the ones on
    /// the character would change it for the game and other mods.
    /// </summary>
    internal sealed class SpareGlasses
    {
        private readonly Renderer _from;
        private readonly Material _original;
        private readonly MeshRenderer _r;

        public SpareGlasses(Renderer from, Material original)
        {
            _from = from;
            _original = original;
            var go = new GameObject("CharacterCustomizer glasses") { layer = from.gameObject.layer };
            Object.DontDestroyOnLoad(go);
            go.AddComponent<MeshFilter>().sharedMesh = from.GetComponent<MeshFilter>().sharedMesh;
            _r = go.AddComponent<MeshRenderer>();
            _r.shadowCastingMode = from.shadowCastingMode;
            _r.renderingLayerMask = from.renderingLayerMask;
        }

        public void Update(bool visible)
        {
            if (_from == null || _r == null) return;
            _r.enabled = visible && !(_from.enabled && _from.gameObject.activeInHierarchy);
            if (!_r.enabled) return;
            var t = _from.transform;
            _r.transform.SetPositionAndRotation(t.position, t.rotation);
            _r.transform.localScale = t.lossyScale;
            _r.sharedMaterial = Wardrobe.GlassFor(_original).Result ?? _original;
        }

        public void Destroy() { if (_r != null) Object.Destroy(_r.gameObject); }
    }
}
