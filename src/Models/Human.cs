using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace CharacterCustomizer.Models
{
    /// <summary>
    /// The bones of a person, named the way VRM names them. Finds which node of a model is which: from the file itself
    /// when it says (VRM), or else from the names common tools give them (Mixamo, Blender's Rigify, Unreal, VRoid,
    /// 3ds Max Biped, VRChat avatars) and how they hang together.
    /// </summary>
    internal static class Human
    {
        public const string Hips = "hips", Spine = "spine", Chest = "chest", Neck = "neck", Head = "head",
            Shoulder = "Shoulder", UpperArm = "UpperArm", LowerArm = "LowerArm", Hand = "Hand",
            UpperLeg = "UpperLeg", LowerLeg = "LowerLeg", Foot = "Foot", Toes = "Toes";
        public const string Left = "left", Right = "right";

        public static string L(string bone) => Left + bone;
        public static string R(string bone) => Right + bone;

        /// <summary>Splits "leftHand" into its side and "Hand".</summary>
        public static bool Sided(string bone, out string bare, out bool left)
        {
            left = bone.StartsWith(Left);
            bool right = !left && bone.StartsWith(Right);
            bare = left ? bone.Substring(Left.Length) : right ? bone.Substring(Right.Length) : bone;
            return left || right;
        }

        private static readonly string[] Arm = { Shoulder, UpperArm, LowerArm, Hand }, Leg = { UpperLeg, LowerLeg, Foot, Toes };
        private static readonly string[] Sides = { Shoulder, UpperArm, LowerArm, Hand, UpperLeg, LowerLeg, Foot, Toes };

        private static string Along(string bone, int d)
        {
            if (!Sided(bone, out var bare, out bool left)) return null;
            foreach (var chain in new[] { Arm, Leg })
            {
                int i = Array.IndexOf(chain, bare);
                if (i >= 0 && i + d >= 0 && i + d < chain.Length) return (left ? Left : Right) + chain[i + d];
            }
            return null;
        }

        /// <summary>The next bone along an arm or leg.</summary>
        public static string Next(string bone) => Along(bone, 1);
        public static string Previous(string bone) => Along(bone, -1);

        /// <summary>An arm or leg bone, whose direction can differ from model to model.</summary>
        public static bool IsLimb(string bone) => Sided(bone, out _, out _);

        /// <summary>Enough of a person to pose.</summary>
        public static bool Complete(Dictionary<string, int> h)
        {
            if (h == null || !h.ContainsKey(Hips) || !h.ContainsKey(Head)) return false;
            foreach (var b in new[] { UpperArm, LowerArm, UpperLeg, LowerLeg }) if (!h.ContainsKey(L(b)) || !h.ContainsKey(R(b))) return false;
            return true;
        }

        // ---------- from the file ----------

        /// <summary>From a VRM's own list. It names an upper chest too: that one carries the arms, so it's our chest.</summary>
        public static Dictionary<string, int> FromVrm(IEnumerable<KeyValuePair<string, int>> bones, int nodes)
        {
            var all = new Dictionary<string, int>();
            foreach (var b in bones) if (b.Key != null && b.Value >= 0 && b.Value < nodes) all[b.Key] = b.Value;
            if (all.TryGetValue("upperChest", out int upper)) all[Chest] = upper;
            var known = new HashSet<string>(new[] { Hips, Spine, Chest, Neck, Head }.Concat(Sides.Select(L)).Concat(Sides.Select(R)));
            return all.Where(b => known.Contains(b.Key)).ToDictionary(b => b.Key, b => b.Value);
        }

        // ---------- from the names ----------

        private static readonly Regex Words = new Regex(@"[A-Z]+(?![a-z])|[A-Z]?[a-z]+|[0-9]+");
        private static readonly HashSet<string> Noise = new HashSet<string>
        {
            "j", "bip", "def", "valve", "biped", "cc", "base", "mixamorig", "armature", "bone", "bn", "jnt", "joint", "character", "rig", "sk", "c", "m", "human", "avatar", "stretch", "x",
        };
        /// <summary>Helpers and fingers, never the bone itself.</summary>
        private static readonly HashSet<string> Never = new HashSet<string>
        {
            "twist", "ik", "fk", "roll", "end", "nub", "helper", "pole", "target", "tip", "mch", "org", "vis", "ctrl", "control", "thumb", "index", "middle", "ring", "pinky", "little", "finger",
            "metacarpal", "palm", "eye", "jaw", "hair", "top", "effector", "socket", "attach", "weapon", "prop", "heel", "corrective", "share", "bend", "sleeve", "skirt", "cloth", "jacket",
        };
        private static readonly Dictionary<string, string> Known = new Dictionary<string, string>
        {
            { "hips", Hips }, { "hip", Hips }, { "pelvis", Hips },
            { "neck", Neck }, { "head", Head },
            { "shoulder", Shoulder }, { "clavicle", Shoulder }, { "collar", Shoulder }, { "collarbone", Shoulder },
            { "upperarm", UpperArm }, { "uparm", UpperArm }, { "arm", UpperArm }, { "bicep", UpperArm },
            { "lowerarm", LowerArm }, { "forearm", LowerArm }, { "elbow", LowerArm }, { "loarm", LowerArm },
            { "hand", Hand }, { "wrist", Hand },
            { "upperleg", UpperLeg }, { "upleg", UpperLeg }, { "thigh", UpperLeg },
            { "lowerleg", LowerLeg }, { "leg", LowerLeg }, { "calf", LowerLeg }, { "shin", LowerLeg }, { "knee", LowerLeg }, { "loleg", LowerLeg },
            { "foot", Foot }, { "ankle", Foot }, { "feet", Foot },
            { "toe", Toes }, { "toes", Toes }, { "ball", Toes },
        };

        public static Dictionary<string, int> FromNames(ModelData d)
        {
            var found = new Dictionary<string, int>();
            var depth = new int[d.Nodes.Count];
            for (int i = 0; i < depth.Length; i++) for (int p = d.Nodes[i].Parent, n = 0; p >= 0 && n < 1000; p = d.Nodes[p].Parent, n++) depth[i]++;
            // bones that carry some of the mesh first, then the ones nearest the top (the end of a chain often repeats its name)
            foreach (int i in Enumerable.Range(0, depth.Length).OrderBy(i => d.Nodes[i].Skinned ? 0 : 1).ThenBy(i => depth[i]))
            {
                var bone = Match(d.Nodes[i].Name);
                if (bone != null && !found.ContainsKey(bone)) found[bone] = i;
            }

            bool Above(int a, int b) { for (int n = 0; b >= 0 && n < 1000; b = d.Nodes[b].Parent, n++) if (a == b) return true; return false; }
            // the hips are whatever both legs hang from; names for it vary too much ("root", "spine")
            if (found.TryGetValue(L(UpperLeg), out int lt) && found.TryGetValue(R(UpperLeg), out int rt) && (!found.TryGetValue(Hips, out int hip) || !Above(hip, lt) || !Above(hip, rt)))
            {
                found.Remove(Hips);
                for (int a = d.Nodes[lt].Parent; a >= 0; a = d.Nodes[a].Parent) if (Above(a, rt)) { found[Hips] = a; break; }
            }
            // Rigify calls everything from the hips to the head "spine"
            if (!found.ContainsKey(Head))
                for (int i = 0; i < d.Nodes.Count; i++) if (Regex.IsMatch(d.Nodes[i].Name, @"spine[._]?006$")) found[Head] = i;

            // the back: the first bone above the hips, and the one the arms hang from
            if (found.TryGetValue(Hips, out int hips) && found.TryGetValue(Head, out int head) && Above(hips, head))
            {
                var path = new List<int>();
                for (int a = d.Nodes[head].Parent; a >= 0 && a != hips; a = d.Nodes[a].Parent) path.Insert(0, a);
                if (found.TryGetValue(L(UpperArm), out int arm))
                {
                    var back = path.Where(p => Above(p, arm)).ToList();
                    if (back.Count > 0) found[Spine] = back[0];
                    if (back.Count > 1) found[Chest] = back[back.Count - 1];
                    if (!found.ContainsKey(Neck) && path.Count > back.Count) found[Neck] = path[back.Count];
                }
                if (found.TryGetValue(Neck, out int neck) && !path.Contains(neck)) found.Remove(Neck);
            }

            // each limb has to hang together, or it's some other thing with a familiar name
            foreach (var side in new[] { Left, Right })
                foreach (var chain in new[] { Arm, Leg })
                    for (int i = 1; i < chain.Length; i++)
                        if (found.TryGetValue(side + chain[i], out int b) && found.TryGetValue(side + chain[i - 1], out int a) && !Above(a, b))
                            found.Remove(side + (chain[i - 1] == Shoulder ? Shoulder : chain[i]));
            return Complete(found) ? found : new Dictionary<string, int>();
        }

        private static string Match(string name)
        {
            int colon = name.LastIndexOf(':');
            if (colon >= 0) name = name.Substring(colon + 1);
            string side = null, key = "";
            foreach (Match m in Words.Matches(name))
            {
                string w = m.Value.ToLowerInvariant();
                if (w == "l" || w == "left" || w == "lf") { side = Left; continue; }
                if (w == "r" || w == "right" || w == "rt") { side = Right; continue; }
                if (Never.Contains(w)) return null;
                if (char.IsDigit(w[0]) || Noise.Contains(w)) continue;
                key += w;
            }
            // "leftarm" and the like, run together
            if (side == null && key.StartsWith(Left)) { side = Left; key = key.Substring(4); }
            else if (side == null && key.StartsWith(Right)) { side = Right; key = key.Substring(5); }
            if (key.StartsWith("mixamorig")) key = key.Substring(9);
            if (!Known.TryGetValue(key, out var bone)) return null;
            bool sided = Array.IndexOf(Sides, bone) >= 0;
            return sided ? side != null ? side + bone : null : side == null ? bone : null;
        }
    }
}
