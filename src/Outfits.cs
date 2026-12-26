using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using CharacterCustomizer.Look;
using CharacterCustomizer.Models;
using Newtonsoft.Json;
using UnityEngine;

namespace CharacterCustomizer
{
    public struct V3
    {
        public float X, Y, Z;
        public V3(float x, float y, float z) { X = x; Y = y; Z = z; }
        public static implicit operator Vector3(V3 v) => new Vector3(v.X, v.Y, v.Z);
        public static implicit operator V3(Vector3 v) => new V3(v.x, v.y, v.z);
    }

    /// <summary>How one coloured part looks. Anything left alone stays as the game has it.</summary>
    public class Paint
    {
        /// <summary>"#RRGGBB", or null for the game's own colour.</summary>
        public string Colour;
        /// <summary>See <see cref="Finishes"/>.</summary>
        public string Finish = Finishes.Game;
        /// <summary>0 (none) to 1.</summary>
        public float Glow;

        [JsonIgnore] public bool Plain => Colour == null && Finish == Finishes.Game && Glow <= 0f;
    }

    internal static class Finishes
    {
        public const string Game = "game", Matte = "matte", Glossy = "glossy", Metal = "metal";
        public static readonly string[] All = { Game, Matte, Glossy, Metal };
        public static readonly string[] Names = { "As the game", "Matte", "Glossy", "Metal" };
    }

    internal static class Shows
    {
        public const string Game = "game", Hidden = "hidden", Always = "always", Model = "model";
    }

    /// <summary>What a slot of the character shows: the game's own part, nothing, or a model file.</summary>
    public class PartLook
    {
        public string Show = Shows.Game;
        /// <summary>The file's name in the models folder.</summary>
        public string Model;
        public float Size = 1f;
        /// <summary>Right, up and forward, in tenths of the character's height.</summary>
        public V3 Move;
        /// <summary>Degrees.</summary>
        public V3 Turn;
        /// <summary>"#RRGGBB" the model's own colours are multiplied by, or null.</summary>
        public string Tint;
        /// <summary>A whole character: stretch its limbs so its joints sit on the game character's.</summary>
        public bool Fit = true;

        [JsonIgnore] public bool Plain => Show == Shows.Game;
        [JsonIgnore] public bool UsesModel => Show == Shows.Model && !string.IsNullOrEmpty(Model);
    }

    /// <summary>One saved look: colours, a skin image, and which parts are hidden or replaced.</summary>
    public class Outfit
    {
        public string Id = Guid.NewGuid().ToString("N");
        public string Name = "Outfit";
        /// <summary>An image in the skins folder that takes the place of the game's texture, or null.</summary>
        public string Skin;
        public Dictionary<string, Paint> Colours = new Dictionary<string, Paint>();
        public Dictionary<string, PartLook> Parts = new Dictionary<string, PartLook>();

        public Paint Colour(string region) => Colours.TryGetValue(region, out var p) && p != null ? p : null;

        public Paint EditColour(string region)
        {
            if (!Colours.TryGetValue(region, out var p) || p == null) Colours[region] = p = new Paint();
            return p;
        }

        public PartLook Part(string slot)
        {
            if (!Parts.TryGetValue(slot, out var p) || p == null) Parts[slot] = p = new PartLook();
            return p;
        }

        /// <summary>The slot without adding it to the outfit when it isn't there.</summary>
        public PartLook PeekPart(string slot) => Parts.TryGetValue(slot, out var p) && p != null ? p : Untouched;
        private static readonly PartLook Untouched = new PartLook();

        public void Fill()
        {
            Id ??= Guid.NewGuid().ToString("N");
            if (string.IsNullOrWhiteSpace(Name)) Name = "Outfit";
            Colours ??= new Dictionary<string, Paint>();
            Parts ??= new Dictionary<string, PartLook>();
            foreach (var p in Colours.Values.Where(p => p != null))
            {
                if (p.Colour != null && !ColorUtility.TryParseHtmlString(p.Colour, out _)) p.Colour = null;
                if (Array.IndexOf(Finishes.All, p.Finish) < 0) p.Finish = Finishes.Game;
                p.Glow = Finite(p.Glow, 0f, 0f, 1f);
            }
            foreach (var p in Parts.Values.Where(p => p != null))
            {
                p.Show ??= Shows.Game;
                p.Size = Finite(p.Size, 1f, 0.01f, 100f);
                p.Move = Finite(p.Move, 100f);
                p.Turn = Finite(p.Turn, 360f);
                if (p.Tint != null && !ColorUtility.TryParseHtmlString(p.Tint, out _)) p.Tint = null;
            }
        }

        private static float Finite(float v, float def, float min, float max) => float.IsNaN(v) || float.IsInfinity(v) ? def : Mathf.Clamp(v, min, max);
        private static V3 Finite(V3 v, float max) => new V3(Finite(v.X, 0f, -max, max), Finite(v.Y, 0f, -max, max), Finite(v.Z, 0f, -max, max));

        public Outfit Copy()
        {
            var o = JsonConvert.DeserializeObject<Outfit>(JsonConvert.SerializeObject(this, Store.Json), Store.Json);
            o.Id = Guid.NewGuid().ToString("N");
            return o;
        }

        /// <summary>A line for the list: "4 colours, 2 models".</summary>
        public string Summary()
        {
            int colours = Colours.Count(c => c.Value != null && !c.Value.Plain);
            int models = Parts.Count(p => p.Value != null && p.Value.UsesModel), hidden = Parts.Count(p => p.Value != null && p.Value.Show == Shows.Hidden);
            var bits = new List<string>();
            if (Skin != null) bits.Add("skin image");
            if (colours > 0) bits.Add(colours == 1 ? "1 colour" : colours + " colours");
            if (models > 0) bits.Add(models == 1 ? "1 model" : models + " models");
            if (hidden > 0) bits.Add(hidden + " hidden");
            return bits.Count == 0 ? "As the game" : string.Join(", ", bits);
        }
    }

    /// <summary>The outfits file and which outfit is worn: <c>outfits.json</c>, with the previous save kept as a backup.</summary>
    internal static class Outfits
    {
        private sealed class FileData
        {
            public int Version = 1;
            public string Worn;
            public List<Outfit> Outfits = new List<Outfit>();
        }

        public static string FilePath => Path.Combine(Store.Root, "outfits.json");

        public static readonly List<Outfit> All = new List<Outfit>();
        public static Outfit Worn { get; private set; }

        /// <summary>Goes up with every change to what the character should look like.</summary>
        public static int Revision { get; private set; }

        private static bool _dirty;
        private static float _nextWrite;

        public static void Load()
        {
            All.Clear();
            FileData data = null;
            bool damaged = false;
            foreach (var path in new[] { FilePath, FilePath + ".bak" })
            {
                if (!File.Exists(path)) continue;
                try { data = JsonConvert.DeserializeObject<FileData>(File.ReadAllText(path), Store.Json); if (data?.Outfits != null) break; }
                catch (Exception e)
                {
                    Plugin.Log.LogError($"Could not read {Path.GetFileName(path)}: {e.Message}");
                    damaged = true;
                }
            }
            if (damaged) try { File.Copy(FilePath, FilePath + ".damaged", true); } catch { }
            if (data?.Outfits != null) All.AddRange(data.Outfits.Where(o => o != null));
            foreach (var o in All) o.Fill();
            if (All.Count == 0) All.Add(new Outfit { Name = "My outfit" });
            Worn = All.FirstOrDefault(o => o.Id == data?.Worn) ?? All[0];
            Revision++;
        }

        /// <summary>The worn outfit (or the list) changed: redraw the character and save soon.</summary>
        public static void Changed() { Revision++; _dirty = true; }
        /// <summary>Draw the character again without anything to save (a file it uses changed or finished loading).</summary>
        public static void Redraw() => Revision++;

        public static void Wear(Outfit o)
        {
            if (o == null || o == Worn) return;
            Worn = o;
            Changed();
        }

        public static void Step(int d)
        {
            if (All.Count < 2) return;
            Wear(All[(All.IndexOf(Worn) + d + All.Count) % All.Count]);
            Toast.Show("Wearing " + Worn.Name);
        }

        public static Outfit Add(Outfit o)
        {
            o.Name = Free(o.Name);
            All.Add(o);
            Worn = o;
            Changed();
            return o;
        }

        public static void Delete(Outfit o)
        {
            int i = All.IndexOf(o);
            if (i < 0) return;
            All.RemoveAt(i);
            if (All.Count == 0) All.Add(new Outfit { Name = "My outfit" });
            if (Worn == o) Worn = All[Mathf.Min(i, All.Count - 1)];
            Changed();
        }

        /// <summary>The name, with a number after it if another outfit already has it.</summary>
        public static string Free(string name, Outfit except = null)
        {
            name = string.IsNullOrWhiteSpace(name) ? "Outfit" : name.Trim();
            bool Taken(string n) => All.Any(o => o != except && string.Equals(o.Name, n, StringComparison.OrdinalIgnoreCase));
            if (!Taken(name)) return name;
            for (int i = 2; ; i++) if (!Taken($"{name} {i}")) return $"{name} {i}";
        }

        public static void Tick(float now)
        {
            if (!_dirty || now < _nextWrite) return;
            _nextWrite = now + 1f;
            Save();
        }

        public static void Flush() { if (_dirty) Save(); }

        private static void Save()
        {
            _dirty = false;
            try
            {
                Directory.CreateDirectory(Store.Root);
                SafeFile.Write(FilePath, JsonConvert.SerializeObject(new FileData { Worn = Worn?.Id, Outfits = All }, Store.Json), FilePath + ".bak");
            }
            catch (Exception e) { Plugin.Log.LogError("Could not save outfits: " + e.Message); }
        }
    }

    /// <summary>
    /// Export and import: an outfit goes into one .outfit file (a zip) in exports/, with the skin image and model files it
    /// uses. Importing adds it as a new outfit; files that are already there under the same name are kept, and a
    /// different file with the same name comes in under a new one.
    /// </summary>
    internal static class Sharing
    {
        public const string Extension = ".outfit";
        private const string Entry = "outfit.json";
        private const long MaxFile = 300L * 1024 * 1024;

        public static string Folder => Path.Combine(Store.Root, "exports");

        public static string Export(Outfit o, out string error)
        {
            error = null;
            string path = null;
            try
            {
                Directory.CreateDirectory(Folder);
                string name = Safe(o.Name);
                path = Path.Combine(Folder, name + Extension);
                for (int i = 2; File.Exists(path); i++) path = Path.Combine(Folder, $"{name} ({i}){Extension}");
                using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
                {
                    using (var w = new StreamWriter(zip.CreateEntry(Entry).Open())) w.Write(JsonConvert.SerializeObject(o, Store.Json));
                    if (o.Skin != null) Put(zip, Skins.Folder, o.Skin, "skins/");
                    foreach (var m in o.Parts.Values.Where(p => p != null && p.UsesModel).Select(p => p.Model).Distinct())
                        foreach (var f in ModelLibrary.FilesOf(m)) Put(zip, ModelLibrary.Folder, f, "models/");
                }
                return Path.GetFileName(path);
            }
            catch (Exception e)
            {
                error = "Couldn't export: " + e.Message;
                try { if (path != null && File.Exists(path)) File.Delete(path); } catch { } // the half-written export only
                return null;
            }
        }

        private static void Put(ZipArchive zip, string folder, string file, string prefix)
        {
            var full = Files.Inside(folder, file);
            if (full != null && File.Exists(full)) zip.CreateEntryFromFile(full, prefix + file.Replace('\\', '/'));
        }

        /// <summary>The export files there are to import, newest first.</summary>
        public static List<FileInfo> Available()
        {
            try
            {
                var d = new DirectoryInfo(Folder);
                return d.Exists ? d.GetFiles("*" + Extension).OrderByDescending(f => f.LastWriteTimeUtc).ToList() : new List<FileInfo>();
            }
            catch { return new List<FileInfo>(); }
        }

        public static Outfit Import(string path, out string error)
        {
            error = null;
            try
            {
                using (var zip = ZipFile.OpenRead(path))
                {
                    var main = zip.GetEntry(Entry);
                    if (main == null || main.Length > 4 * 1024 * 1024) { error = "That isn't an outfit file."; return null; }
                    Outfit o;
                    using (var r = new StreamReader(main.Open())) o = JsonConvert.DeserializeObject<Outfit>(r.ReadToEnd(), Store.Json);
                    if (o == null) { error = "That isn't an outfit file."; return null; }
                    o.Id = null;
                    o.Fill();

                    // a model that is several files (.gltf, .obj) refers to them by name, so those come in as one set in a folder of their own
                    var models = zip.Entries.Where(e => e.FullName.StartsWith("models/") && e.Name.Length > 0).ToList();
                    foreach (var part in o.Parts.Values.Where(p => p != null && p.Model != null))
                    {
                        string to = null;
                        var entry = models.FirstOrDefault(e => e.FullName == "models/" + part.Model.Replace('\\', '/'));
                        if (entry == null || !ModelLibrary.CanRead(part.Model)) continue; // not packed: the player may have it
                        if (ModelLibrary.IsSingleFile(part.Model)) to = Take(entry, ModelLibrary.Folder, Path.GetFileName(part.Model));
                        else
                        {
                            string from = entry.FullName.Substring(0, entry.FullName.LastIndexOf('/') + 1);
                            string dir = Path.Combine(Safe(Path.GetFileNameWithoutExtension(path)), Safe(Path.GetFileNameWithoutExtension(part.Model)));
                            var set = models.Where(e => e.FullName.StartsWith(from) && ModelLibrary.CanBelong(e.Name)).ToList();
                            // someone else's outfit with the same name mustn't end up with this one's files
                            string free = dir;
                            for (int i = 2; set.Any(e => Differs(e, ModelLibrary.Folder, Path.Combine(free, e.FullName.Substring(from.Length)))); i++) free = $"{dir} ({i})";
                            foreach (var e in set)
                            {
                                var got = Take(e, ModelLibrary.Folder, Path.Combine(free, e.FullName.Substring(from.Length)));
                                if (e == entry) to = got;
                            }
                        }
                        if (to != null) part.Model = to;
                    }
                    if (o.Skin != null)
                    {
                        var skin = zip.GetEntry("skins/" + o.Skin);
                        if (skin != null && Skins.CanRead(o.Skin)) o.Skin = Take(skin, Skins.Folder, Path.GetFileName(o.Skin)) ?? o.Skin;
                    }
                    ModelLibrary.Rescan();
                    Skins.Rescan();
                    return Outfits.Add(o);
                }
            }
            catch (Exception e) when (e is JsonException || e is InvalidDataException) { error = "That isn't an outfit file."; return null; }
            catch (Exception e) { error = "That file can't be read: " + e.Message; return null; }
        }

        /// <summary>
        /// Unpacks one file into a folder and returns its name there. The path is checked to stay inside the folder,
        /// nothing that exists is overwritten, and a file with the same name but other contents gets a number.
        /// </summary>
        private static string Take(ZipArchiveEntry e, string folder, string name)
        {
            var full = Files.Inside(folder, name);
            if (full == null) throw new IOException("it has a file with an unsafe name");
            var bytes = Bytes(e);
            Directory.CreateDirectory(Path.GetDirectoryName(full));
            string target = full;
            for (int i = 2; File.Exists(target); i++)
            {
                if (Same(bytes, target)) return Files.Relative(folder, target);
                target = Path.Combine(Path.GetDirectoryName(full), $"{Path.GetFileNameWithoutExtension(full)} ({i}){Path.GetExtension(full)}");
            }
            File.WriteAllBytes(target, bytes);
            return Files.Relative(folder, target);
        }

        private static bool Same(byte[] bytes, string file) => new FileInfo(file).Length == bytes.Length && File.ReadAllBytes(file).SequenceEqual(bytes);

        /// <summary>There's already a file by this name with something else in it.</summary>
        private static bool Differs(ZipArchiveEntry e, string folder, string name)
        {
            var full = Files.Inside(folder, name);
            if (full == null) throw new IOException("it has a file with an unsafe name");
            return File.Exists(full) && !Same(Bytes(e), full);
        }

        private static byte[] Bytes(ZipArchiveEntry e)
        {
            if (e.Length > MaxFile) throw new IOException($"{e.Name} is too big");
            using (var s = e.Open())
            using (var m = new MemoryStream())
            {
                var buffer = new byte[81920];
                int n;
                while ((n = s.Read(buffer, 0, buffer.Length)) > 0)
                {
                    m.Write(buffer, 0, n);
                    if (m.Length > MaxFile) throw new IOException($"{e.Name} is too big");
                }
                return m.ToArray();
            }
        }

        private static string Safe(string name)
        {
            foreach (var c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
            name = name.Trim().TrimEnd('.');
            return name.Length == 0 ? "Outfit" : name.Length > 60 ? name.Substring(0, 60) : name;
        }
    }

    /// <summary>File names that come from outfits, kept inside the mod's own folders.</summary>
    internal static class Files
    {
        /// <summary>The full path of <paramref name="name"/> in <paramref name="folder"/>, or null if it would land outside it.</summary>
        public static string Inside(string folder, string name)
        {
            if (string.IsNullOrEmpty(name)) return null;
            try
            {
                string root = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
                string full = Path.GetFullPath(Path.Combine(root, name));
                return full.StartsWith(root, StringComparison.OrdinalIgnoreCase) ? full : null;
            }
            catch { return null; }
        }

        public static string Relative(string folder, string full) =>
            full.Substring(Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Length + 1).Replace('\\', '/');

        public static void Open(string folder)
        {
            try { Directory.CreateDirectory(folder); Application.OpenURL("file:///" + folder.Replace('\\', '/')); }
            catch (Exception e) { Toast.Error("Couldn't open the folder: " + e.Message); }
        }
    }
}
