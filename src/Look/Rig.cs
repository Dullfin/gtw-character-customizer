using System.Collections.Generic;
using System.Linq;
using Isto.GTW.Player;
using UnityEngine;

namespace CharacterCustomizer.Look
{
    /// <summary>The slots of the character that can be hidden or given a model.</summary>
    internal static class Slots
    {
        public const string Character = "character", Head = "head", Hat = "hat", Glasses = "glasses", Back = "back",
            Elbow = "elbow", Knee = "knee", Skates = "skates", HandSkates = "handskates";
        /// <summary>Not a slot of its own: the belt goes with the body.</summary>
        public const string Belt = "belt", Body = "body";

        /// <summary>In the order the Models tab lists them.</summary>
        public static readonly string[] Parts = { Head, Hat, Glasses, Back, Skates, HandSkates, Elbow, Knee };

        public static string Name(string slot)
        {
            switch (slot)
            {
                case Character: return "Whole character";
                case Head: return "Head";
                case Hat: return "Hat";
                case Glasses: return "Glasses";
                case Back: return "On the back";
                case Elbow: return "Elbow pads";
                case Knee: return "Knee pads";
                case Skates: return "Skates";
                case HandSkates: return "Hand skates";
                default: return slot;
            }
        }

        public static bool Paired(string slot) => slot == Elbow || slot == Knee || slot == Skates || slot == HandSkates;
    }

    /// <summary>
    /// The character's body as it was modelled, with where every bone and part sits: upright, arms reaching forward and
    /// toes pointing down. Measured in the "standing" space: X to its right, Y up, Z the way it faces, from the lowest
    /// point below it. Shared by every copy of the character, since they use the same meshes.
    /// </summary>
    internal sealed class Shape
    {
        public readonly Matrix4x4 ToMesh, FromMesh;
        public readonly Quaternion Rotation; // of ToMesh
        public readonly float Height;
        /// <summary>From the mesh's units to the bones' own.</summary>
        public readonly float Unit;
        public readonly string Left, Right; // the bone name endings, by where the bones really are
        private readonly Dictionary<string, Matrix4x4> _bind = new Dictionary<string, Matrix4x4>(); // mesh space -> bone
        private readonly Vector3[] _verts;
        private readonly byte[] _labels;

        public Shape(SkinnedMeshRenderer body)
        {
            var mesh = body.sharedMesh;
            var bones = body.bones;
            var binds = mesh.bindposes;
            for (int i = 0; i < bones.Length && i < binds.Length; i++) if (bones[i] != null) _bind[bones[i].name] = binds[i];

            Vector3 P(string b) => _bind[b].inverse.MultiplyPoint3x4(Vector3.zero);
            var up = Axis(P("head.x") - P("root.x"));
            _verts = mesh.vertices;
            _labels = mesh.uv.Select(Regions.At).ToArray();
            // the feet point down and back, so the face tells which way is ahead
            Vector3 eyes = Vector3.zero, head = Vector3.zero;
            int eyeCount = 0, headCount = 0;
            for (int i = 0; i < _verts.Length; i++)
            {
                if (_labels[i] == Regions.EyeBalls) { eyes += _verts[i]; eyeCount++; }
                else if (_labels[i] == Regions.Head) { head += _verts[i]; headCount++; }
            }
            var look = eyes / Mathf.Max(eyeCount, 1) - head / Mathf.Max(headCount, 1);
            var ahead = Axis(look - up * Vector3.Dot(look, up));
            var right = Vector3.Cross(up, ahead);
            Rotation = Quaternion.LookRotation(ahead, up);
            Left = Vector3.Dot(P("thigh_stretch.l") - P("thigh_stretch.r"), right) < 0f ? ".l" : ".r";
            Right = Left == ".l" ? ".r" : ".l";

            float lo = float.MaxValue, hi = float.MinValue;
            foreach (var v in _verts) { float h = Vector3.Dot(v, up); if (h < lo) lo = h; if (h > hi) hi = h; }
            Height = hi - lo;
            var root = P("root.x");
            ToMesh = Matrix4x4.TRS(root + up * (lo - Vector3.Dot(root, up)), Rotation, Vector3.one);
            FromMesh = ToMesh.inverse;
            Unit = _bind["root.x"].GetColumn(0).magnitude;
            for (int i = 0; i < _verts.Length; i++) _verts[i] = FromMesh.MultiplyPoint3x4(_verts[i]);
        }

        private static Vector3 Axis(Vector3 v)
        {
            float x = Mathf.Abs(v.x), y = Mathf.Abs(v.y), z = Mathf.Abs(v.z);
            return x > y && x > z ? new Vector3(Mathf.Sign(v.x), 0, 0) : y > z ? new Vector3(0, Mathf.Sign(v.y), 0) : new Vector3(0, 0, Mathf.Sign(v.z));
        }

        public bool Has(string bone) => _bind.ContainsKey(bone);
        /// <summary>Standing space -> the bone's own space.</summary>
        public Matrix4x4 ToBone(string bone) => _bind[bone] * ToMesh;
        /// <summary>A bone's joint, standing.</summary>
        public Vector3 Joint(string bone) => FromMesh.MultiplyPoint3x4(_bind[bone].inverse.MultiplyPoint3x4(Vector3.zero));

        /// <summary>The body's own points with one of these labels.</summary>
        public IEnumerable<Vector3> Points(System.Func<byte, bool> label)
        {
            for (int i = 0; i < _verts.Length; i++) if (label(_labels[i])) yield return _verts[i];
        }

        /// <summary>A separate piece's points, standing. Every piece hangs off one bone; <paramref name="bone"/> is it.</summary>
        public List<Vector3> Points(Renderer r, Transform[] skeletonBones, out string bone)
        {
            var list = new List<Vector3>();
            bone = null;
            if (r is SkinnedMeshRenderer s && s.sharedMesh != null && s.sharedMesh.isReadable)
            {
                if (s.sharedMesh.bounds.extents.magnitude < 0.004f) return list; // empty leftovers of the game's export
                var weights = s.sharedMesh.boneWeights;
                var verts = s.sharedMesh.vertices;
                var binds = s.sharedMesh.bindposes;
                var bones = s.bones;
                if (weights.Length != verts.Length) return list;
                for (int i = 0; i < verts.Length; i++)
                {
                    int b = weights[i].boneIndex0;
                    if (b >= bones.Length || bones[b] == null || !_bind.TryGetValue(bones[b].name, out var bind)) continue;
                    bone ??= bones[b].name;
                    list.Add(FromMesh.MultiplyPoint3x4(bind.inverse.MultiplyPoint3x4(binds[b].MultiplyPoint3x4(verts[i]))));
                }
            }
            else
            {
                // a plain mesh hanging off a bone (the glasses): the corners of its box
                var mf = r.GetComponent<MeshFilter>();
                var t = r.transform;
                while (t != null && !_bind.ContainsKey(t.name)) t = t.parent;
                if (mf == null || mf.sharedMesh == null || t == null) return list;
                bone = t.name;
                var m = FromMesh * _bind[t.name].inverse * t.worldToLocalMatrix * r.transform.localToWorldMatrix;
                var box = mf.sharedMesh.bounds;
                for (int i = 0; i < 8; i++)
                    list.Add(m.MultiplyPoint3x4(box.center + Vector3.Scale(box.extents, new Vector3((i & 1) * 2 - 1, (i & 2) - 1, (i & 4) / 2 - 1))));
            }
            return list;
        }
    }

    /// <summary>One copy of the character: the player's, or a stand-in the game uses in a cutscene.</summary>
    internal sealed class Rig
    {
        public const string BodyName = "model_RIG_UPDATED";

        internal sealed class Piece
        {
            public Renderer Renderer;
            public string Slot;
            public string Side; // ".l", ".r" or ""
        }

        public readonly SkinnedMeshRenderer Body;
        public readonly PlayerController Player;
        public readonly List<Piece> Pieces = new List<Piece>();
        public readonly Shape Shape;
        public readonly Dictionary<string, Transform> Bones = new Dictionary<string, Transform>();
        public readonly Mesh BodyMesh;
        public readonly Transform Container;

        private static readonly Dictionary<Mesh, Shape> Shapes = new Dictionary<Mesh, Shape>();

        public bool Alive => Body != null;
        /// <summary>The game is showing this character (it hides it in some states, and the Practice Mod can too).</summary>
        public bool Visible => Body != null && Body.enabled && Body.gameObject.activeInHierarchy;

        private Rig(SkinnedMeshRenderer body, PlayerController player)
        {
            Body = body;
            Player = player;
            BodyMesh = body.sharedMesh;
            Container = body.transform.parent;
            foreach (var b in body.bones) if (b != null) Bones[b.name] = b;
            if (!Shapes.TryGetValue(BodyMesh, out Shape)) Shapes[BodyMesh] = Shape = new Shape(body);
            foreach (var r in Container.GetComponentsInChildren<Renderer>(true))
            {
                var slot = SlotOf(r.name);
                if (slot == null || !(r is SkinnedMeshRenderer || r is MeshRenderer)) continue;
                // "shoe-wheelMount_LOW" has no side in its name: it's the right one
                string side = r.name.Contains(".L") ? ".l" : r.name.Contains(".R") || slot == Slots.Skates ? ".r" : "";
                Pieces.Add(new Piece { Renderer = r, Slot = slot, Side = side });
            }
        }

        /// <summary>Null if this isn't the character this mod knows (a game update might change it).</summary>
        public static Rig Of(SkinnedMeshRenderer body, PlayerController player)
        {
            if (body == null || body.sharedMesh == null || !body.sharedMesh.isReadable || body.transform.parent == null) return null;
            var names = new HashSet<string>(body.bones.Where(b => b != null).Select(b => b.name));
            foreach (var need in Puppet.GameBones.Values)
                foreach (var side in need.EndsWith(".x") ? new[] { "" } : new[] { ".l", ".r" })
                    if (!names.Contains(need + side)) { Plugin.Log.LogWarning($"The character has no \"{need + side}\" bone, so it can't be customised."); return null; }
            return new Rig(body, player);
        }

        private static string SlotOf(string name)
        {
            if (name == BodyName) return Slots.Body;
            if (name.StartsWith("belt")) return Slots.Belt;
            if (name.StartsWith("elbowPad")) return Slots.Elbow;
            if (name.StartsWith("kneepad")) return Slots.Knee;
            // the skating boots are on its hands; on its feet are its own shoes with wheels under them
            if (name.StartsWith("rollerblade")) return Slots.HandSkates;
            if (name.StartsWith("shoe")) return Slots.Skates;
            if (name.IndexOf("glasses", System.StringComparison.OrdinalIgnoreCase) >= 0) return Slots.Glasses;
            return null;
        }

        private Transform _hats;
        /// <summary>Where the game hangs the dunce hats.</summary>
        public Transform Hats
        {
            get
            {
                if (_hats == null && Bones.TryGetValue("head.x", out var head)) _hats = head.Find("PlayerHatTarget");
                return _hats;
            }
        }
    }
}
