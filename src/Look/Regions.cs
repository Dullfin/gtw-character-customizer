using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;

namespace CharacterCustomizer.Look
{
    /// <summary>
    /// The coloured parts of the character. The game draws nearly all of it (body, clothes, skates, pads) with one
    /// texture, laid out the same for the blue suit of the main game and the brown one of the Doinkler levels.
    /// <c>assets/regions.png</c> labels which part each spot of that texture belongs to, so a part can be coloured on
    /// its own. It holds only those labels, none of the game's art.
    /// </summary>
    internal static class Regions
    {
        // the labels in regions.png
        public const byte Head = 1, Lashes = 2, EyeBalls = 3, Hands = 4, Neck = 5;
        public const int Count = 19;

        internal sealed class Region
        {
            public string Id, Name;
            /// <summary>The labels it covers.</summary>
            public byte[] Labels;
            /// <summary>Takes this part's paint while it has none of its own.</summary>
            public string Follows;
            /// <summary>Keep the texture's own colour differences (lips and ears on skin), not just light and dark.</summary>
            public bool Tones;
        }

        public const string Hair = "hair", Skin = "skin", Glasses = "glasses", Lenses = "lenses";
        /// <summary>The glasses have a see-through texture of their own.</summary>
        public static bool OnGlasses(string id) => id == Glasses || id == Lenses;

        public static readonly (string title, Region[] regions)[] Groups =
        {
            ("HEAD", new[]
            {
                new Region { Id = Skin, Name = "Skin", Labels = new[] { Head, Hands, Neck }, Tones = true },
                new Region { Id = Hair, Name = "Hair and eyebrows", Labels = new[] { Lashes } },
                new Region { Id = "eyes", Name = "Eyes", Labels = new[] { EyeBalls }, Tones = true },
                new Region { Id = Glasses, Name = "Glasses", Labels = new byte[0] },
                new Region { Id = Lenses, Name = "Lenses", Labels = new byte[0] },
            }),
            ("CLOTHES", new[]
            {
                new Region { Id = "jacket", Name = "Jacket", Labels = new byte[] { 6 } },
                new Region { Id = "lapels", Name = "Lapels", Labels = new byte[] { 7 }, Follows = "jacket" },
                new Region { Id = "shirt", Name = "Shirt", Labels = new byte[] { 8 } },
                new Region { Id = "tie", Name = "Tie", Labels = new byte[] { 9 } },
                new Region { Id = "trousers", Name = "Trousers", Labels = new byte[] { 10 } },
                new Region { Id = "belt", Name = "Belt", Labels = new byte[] { 12 } },
                new Region { Id = "socks", Name = "Socks", Labels = new byte[] { 11 } },
            }),
            ("GEAR", new[]
            {
                new Region { Id = "skates", Name = "Skates", Labels = new byte[] { 16 } },
                new Region { Id = "handskates", Name = "Hand skates", Labels = new byte[] { 15 }, Follows = "skates" },
                new Region { Id = "wheels", Name = "Wheels", Labels = new byte[] { 18 } },
                new Region { Id = "frames", Name = "Wheel frames", Labels = new byte[] { 17 } },
                new Region { Id = "elbow", Name = "Elbow pads", Labels = new byte[] { 13 } },
                new Region { Id = "knee", Name = "Knee pads", Labels = new byte[] { 14 }, Follows = "elbow" },
            }),
        };

        public static readonly Region[] All = Groups.SelectMany(g => g.regions).ToArray();
        public static Region Find(string id) => All.FirstOrDefault(r => r.Id == id);

        /// <summary>The paint a part ends up with: its own, or that of the part it follows.</summary>
        public static Paint PaintOf(Outfit o, Region r)
        {
            var own = o.Colour(r.Id);
            if (own != null && !own.Plain) return own;
            return r.Follows != null ? PaintOf(o, Find(r.Follows)) : null;
        }

        private static byte[] _map;
        private static int _size;

        /// <summary>The labels, bottom row first like Unity's textures. Null if they couldn't be read.</summary>
        public static byte[] Map(out int size)
        {
            if (_map == null)
            {
                _map = new byte[0];
                try
                {
                    byte[] png;
                    using (var s = typeof(Regions).Assembly.GetManifestResourceStream("regions.png"))
                    using (var m = new MemoryStream()) { s.CopyTo(m); png = m.ToArray(); }
                    var t = new Texture2D(2, 2, TextureFormat.RGBA32, false, true);
                    if (ImageConversion.LoadImage(t, png))
                    {
                        _size = t.width;
                        _map = t.GetPixels32().Select(c => c.r).ToArray();
                    }
                    UnityEngine.Object.Destroy(t);
                }
                catch (Exception e) { Plugin.Log.LogError("Couldn't read the region map: " + e); }
            }
            size = _size;
            return _map.Length > 0 ? _map : null;
        }

        /// <summary>The label at a texture coordinate.</summary>
        public static byte At(Vector2 uv)
        {
            var map = Map(out int n);
            if (map == null) return 0;
            int x = Mathf.Clamp((int)(uv.x * n), 0, n - 1), y = Mathf.Clamp((int)(uv.y * n), 0, n - 1);
            return map[y * n + x];
        }

        public static bool IsHead(byte label) => label == Head || label == Lashes || label == EyeBalls;
    }

    /// <summary>The images in the skins folder.</summary>
    internal static class Skins
    {
        public static string Folder => Path.Combine(Store.Root, "skins");

        private static readonly string[] Types = { ".png", ".jpg", ".jpeg" };
        public static bool CanRead(string name) => Types.Contains(Path.GetExtension(name ?? "").ToLowerInvariant());

        private static List<string> _files;
        private static float _at;

        public static void Rescan() => _files = null;

        /// <summary>Looked up again every couple of seconds, so files dropped into the folder turn up.</summary>
        public static List<string> List()
        {
            if (_files != null && Time.unscaledTime < _at) return _files;
            _at = Time.unscaledTime + 2f;
            try
            {
                Directory.CreateDirectory(Folder);
                _files = new DirectoryInfo(Folder).GetFiles().Where(f => CanRead(f.Name)).Select(f => f.Name).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
            }
            catch { _files = new List<string>(); }
            return _files;
        }

        private static Texture2D _loaded;
        private static string _loadedKey, _failedKey;

        /// <summary>The skin image as a texture, loaded again when the file changes (so edits show up at once). Null if there's none.</summary>
        public static Texture2D Load(string name, out string key)
        {
            key = null;
            var path = Files.Inside(Folder, name);
            if (path == null || !File.Exists(path)) return null;
            key = name + "|" + File.GetLastWriteTimeUtc(path).Ticks;
            if (key == _loadedKey && _loaded != null) return _loaded;
            if (key == _failedKey) { key = null; return null; }
            try
            {
                var t = new Texture2D(2, 2, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave };
                if (!ImageConversion.LoadImage(t, File.ReadAllBytes(path))) { UnityEngine.Object.Destroy(t); throw new IOException("it isn't a PNG or JPG image"); }
                if (_loaded != null) UnityEngine.Object.Destroy(_loaded);
                _loaded = t;
                _loadedKey = key;
                return t;
            }
            catch (Exception e)
            {
                // half-saved by a paint program, or not an image: say so once, try again when it changes
                _failedKey = key;
                key = null;
                Toast.Error($"Couldn't read {name}: {e.Message}");
                return null;
            }
        }
    }
}
