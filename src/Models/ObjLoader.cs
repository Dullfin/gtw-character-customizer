using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using UnityEngine;

namespace CharacterCustomizer.Models
{
    /// <summary>Reads .obj models, with the colours and pictures of their .mtl file. They have no skeleton.</summary>
    internal static class ObjLoader
    {
        private static readonly char[] Space = { ' ', '\t' };

        public static ModelData Load(byte[] bytes, Func<string, byte[]> file)
        {
            var d = new ModelData();
            d.Nodes.Add(new ModelData.Node { Name = "root" });
            var looks = new Dictionary<string, int>();
            List<Vector3> v = new List<Vector3>(), vn = new List<Vector3>();
            var vt = new List<Vector2>();
            var points = new Dictionary<(int, int, int, int), int>();
            var bare = new HashSet<int>(); // points without a normal of their own
            int smooth = 0, face = 0;
            ModelData.Part part = null;

            float F(string s) => float.Parse(s, NumberStyles.Float, CultureInfo.InvariantCulture);
            int Look(string name)
            {
                if (looks.TryGetValue(name, out int i)) return i;
                d.Looks.Add(new ModelData.Look { Name = name });
                return looks[name] = d.Looks.Count - 1;
            }

            foreach (var raw in Lines(bytes))
            {
                var line = raw.Trim();
                if (line.Length == 0 || line[0] == '#') continue;
                var w = line.Split(Space, StringSplitOptions.RemoveEmptyEntries);
                switch (w[0])
                {
                    // the file's front is +Z and its right is -X, as in glTF
                    case "v" when w.Length >= 4: v.Add(new Vector3(-F(w[1]), F(w[2]), F(w[3]))); break;
                    case "vn" when w.Length >= 4: vn.Add(new Vector3(-F(w[1]), F(w[2]), F(w[3]))); break;
                    case "vt" when w.Length >= 3: vt.Add(new Vector2(F(w[1]), F(w[2]))); break;
                    case "s": smooth = w.Length > 1 && int.TryParse(w[1], out int g) ? g : 0; break;
                    case "mtllib":
                        var mtl = file(line.Substring(6).Trim());
                        if (mtl != null) ReadLooks(mtl, d, looks, file);
                        break;
                    case "usemtl": part = d.PartFor(Look(line.Substring(6).Trim())); break;
                    case "f" when w.Length >= 4:
                        part ??= d.PartFor(Look(""));
                        face++;
                        var corner = new int[w.Length - 1];
                        for (int i = 1; i < w.Length; i++)
                        {
                            var ids = w[i].Split('/');
                            int a = At(ids, 0, v.Count), t = At(ids, 1, vt.Count), n = At(ids, 2, vn.Count);
                            if (a < 0) throw new InvalidDataException("its mesh is damaged");
                            // without normals, faces outside a smoothing group are flat
                            var key = (a, t, n, n >= 0 ? 0 : smooth > 0 ? -smooth : face);
                            if (!points.TryGetValue(key, out int p))
                            {
                                points[key] = p = d.Points.Count;
                                if (p >= ModelData.MaxPoints) throw new InvalidDataException("it's too detailed");
                                d.Points.Add(v[a]);
                                d.UVs.Add(t >= 0 ? vt[t] : Vector2.zero);
                                d.Normals.Add(n >= 0 ? vn[n].normalized : Vector3.zero);
                                if (n < 0) bare.Add(p);
                            }
                            corner[i - 1] = p;
                        }
                        for (int i = 1; i + 1 < corner.Length; i++)
                        {
                            part.Triangles.Add(corner[0]);
                            part.Triangles.Add(corner[i + 1]);
                            part.Triangles.Add(corner[i]);
                        }
                        break;
                }
            }
            if (bare.Count > 0)
            {
                foreach (var p in d.Parts)
                    for (int i = 0; i < p.Triangles.Count; i += 3)
                    {
                        int a = p.Triangles[i], b = p.Triangles[i + 1], c = p.Triangles[i + 2];
                        var n = Vector3.Cross(d.Points[b] - d.Points[a], d.Points[c] - d.Points[a]);
                        foreach (int k in new[] { a, b, c }) if (bare.Contains(k)) d.Normals[k] += n;
                    }
                foreach (int k in bare) d.Normals[k] = d.Normals[k].sqrMagnitude > 0f ? d.Normals[k].normalized : Vector3.up;
            }
            d.Finish();
            return d;
        }

        /// <summary>An index as the file writes it: from 1, or counting back from the latest. -1 when there's none.</summary>
        private static int At(string[] ids, int k, int count)
        {
            if (k >= ids.Length || ids[k].Length == 0) return -1;
            int i = int.Parse(ids[k], CultureInfo.InvariantCulture);
            i = i > 0 ? i - 1 : count + i;
            if (i < 0 || i >= count) throw new InvalidDataException("its mesh is damaged");
            return i;
        }

        private static IEnumerable<string> Lines(byte[] bytes)
        {
            using (var r = new StreamReader(new MemoryStream(bytes), Encoding.UTF8))
                for (string l; (l = r.ReadLine()) != null;)
                {
                    while (l.EndsWith("\\")) l = l.Substring(0, l.Length - 1) + " " + r.ReadLine();
                    yield return l;
                }
        }

        private static void ReadLooks(byte[] mtl, ModelData d, Dictionary<string, int> looks, Func<string, byte[]> file)
        {
            var pictures = new Dictionary<string, int>();
            ModelData.Look look = null;
            Color C(string[] w) => new Color(P(w[1]), P(w[w.Length > 3 ? 2 : 1]), P(w[w.Length > 3 ? 3 : 1]));
            float P(string s) => float.Parse(s, NumberStyles.Float, CultureInfo.InvariantCulture);
            int Picture(string line)
            {
                var name = PictureName(line);
                if (pictures.TryGetValue(name, out int i)) return i;
                var b = file(name);
                if (b == null) return pictures[name] = -1; // often a path on the author's own computer: show it plain
                ModelData.CheckPicture(name, b);
                d.Pictures.Add(new ModelData.Picture { Name = name, Bytes = b });
                return pictures[name] = d.Pictures.Count - 1;
            }
            foreach (var raw in Lines(mtl))
            {
                var line = raw.Trim();
                var w = line.Split(Space, StringSplitOptions.RemoveEmptyEntries);
                if (w.Length < 2) continue;
                if (w[0] == "newmtl")
                {
                    look = new ModelData.Look { Name = line.Substring(6).Trim() };
                    if (looks.ContainsKey(look.Name)) continue;
                    d.Looks.Add(look);
                    looks[look.Name] = d.Looks.Count - 1;
                    continue;
                }
                if (look == null) continue;
                switch (w[0])
                {
                    case "Kd": { float a = look.Colour.a; look.Colour = C(w); look.Colour.a = a; break; }
                    case "Ke": look.Glow = C(w); break;
                    case "Ns": look.Rough = 1f - Mathf.Sqrt(Mathf.Clamp01(P(w[1]) / 1000f)); break;
                    case "Pr": look.Rough = Mathf.Clamp01(P(w[1])); break;
                    case "Pm": look.Metal = Mathf.Clamp01(P(w[1])); break;
                    case "d": look.Colour.a = Mathf.Clamp01(P(w[w.Length - 1])); look.Transparent |= look.Colour.a < 0.99f; break;
                    case "Tr": look.Colour.a = 1f - Mathf.Clamp01(P(w[1])); look.Transparent |= look.Colour.a < 0.99f; break;
                    case "map_Kd":
                        look.Base = Picture(line);
                        // exporters write black or grey next to a picture and expect only the picture to count
                        if (look.Base >= 0) look.Colour = new Color(1f, 1f, 1f, look.Colour.a);
                        break;
                    case "map_d": look.Transparent = true; break;
                    case "map_Ke": look.GlowMap = Picture(line); if (look.Glow == Color.black) look.Glow = Color.white; break;
                    case "norm": look.Normal = Picture(line); break;
                }
            }
        }

        /// <summary>The file name of a "map_…" line, past its options ("-bm 1.0"), without folders from the author's computer.</summary>
        private static string PictureName(string line)
        {
            var name = line.Substring(line.IndexOfAny(Space)).Trim();
            while (name.StartsWith("-"))
            {
                var w = name.Split(Space, StringSplitOptions.RemoveEmptyEntries);
                int skip = 1;
                while (skip < w.Length - 1 && (float.TryParse(w[skip], NumberStyles.Float, CultureInfo.InvariantCulture, out _) || w[skip] == "on" || w[skip] == "off")) skip++;
                name = string.Join(" ", w.Skip(skip));
                if (w.Length < 2) break;
            }
            name = name.Replace('\\', '/');
            return name.Contains(":") || name.StartsWith("/") ? name.Substring(name.LastIndexOf('/') + 1) : name;
        }

        /// <summary>The .mtl files and pictures an .obj refers to.</summary>
        public static IEnumerable<string> Uris(byte[] bytes, Func<string, byte[]> file)
        {
            foreach (var line in Lines(bytes).Select(l => l.Trim()).Where(l => l.StartsWith("mtllib ")))
            {
                string name = line.Substring(6).Trim();
                yield return name;
                var mtl = file(name);
                if (mtl == null) continue;
                foreach (var m in Lines(mtl).Select(l => l.Trim()).Where(l => l.StartsWith("map_") || l.StartsWith("norm ")))
                    if (m.IndexOfAny(Space) > 0) yield return PictureName(m);
            }
        }
    }
}
