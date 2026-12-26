using System.Collections.Generic;
using System.Linq;
using CharacterCustomizer.Models;
using Isto.GTW.Player;
using UnityEngine;

namespace CharacterCustomizer.Look
{
    /// <summary>Something of ours that's shown on a character and moved along with it every frame.</summary>
    internal abstract class Worn
    {
        public ModelInstance Model;
        /// <summary>After the game posed the character.</summary>
        public abstract void Follow(Rig rig);
        public void Destroy() => Model?.Destroy();
    }

    /// <summary>A model hanging from one bone (a hat, a skate).</summary>
    internal sealed class Attached : Worn
    {
        private readonly Transform _bone;
        private readonly Mount _mount;
        private Matrix4x4 _toBone;
        private Vector3 _pos, _scale;
        private Quaternion _rot;

        public Attached(Rig rig, Mount mount, ModelInstance model)
        {
            Model = model;
            _mount = mount;
            _bone = rig.Bones[mount.Bone];
            _toBone = rig.Shape.ToBone(mount.Bone);
        }

        /// <summary>The sliders moved.</summary>
        public void Set(PartLook look, float height)
        {
            var m = _toBone * _mount.Place(Model.Source.Box, look, height);
            _pos = m.GetColumn(3);
            Vector3 x = m.GetColumn(0), y = m.GetColumn(1), z = m.GetColumn(2);
            _rot = Quaternion.LookRotation(z, y);
            // the left of a pair is mirrored, which a rotation can't say: it goes in the scale's sign
            _scale = new Vector3(Mathf.Sign(Vector3.Dot(x, _rot * Vector3.right)) * x.magnitude, y.magnitude, z.magnitude);
        }

        public override void Follow(Rig rig)
        {
            if (_bone == null) return;
            var t = Model.Root;
            t.SetPositionAndRotation(_bone.TransformPoint(_pos), _bone.rotation * _rot);
            t.localScale = _scale * _bone.lossyScale.x;
        }
    }

    /// <summary>
    /// A whole custom character with a skeleton, posed after the game's own. Each of its bones turns the way the matching
    /// game bone has turned from standing. Limbs that rest at another angle (arms straight out, say) are first lined up
    /// with the game character's. With "Fit" on, its joints are also put exactly where the game character's are, so hands
    /// and feet stay on the skates whatever the model's proportions.
    /// </summary>
    internal sealed class Puppet : Worn
    {
        /// <summary>Our name for each bone -> the game's (two-sided ones without their ending).</summary>
        public static readonly Dictionary<string, string> GameBones = new Dictionary<string, string>
        {
            { Human.Hips, "root.x" }, { Human.Spine, "spine_01.x" }, { Human.Chest, "spine_02.x" }, { Human.Neck, "neck.x" }, { Human.Head, "head.x" },
            { Human.Shoulder, "shoulder" }, { Human.UpperArm, "arm_stretch" }, { Human.LowerArm, "forearm_stretch" }, { Human.Hand, "hand" },
            { Human.UpperLeg, "thigh_stretch" }, { Human.LowerLeg, "leg_stretch" }, { Human.Foot, "foot" }, { Human.Toes, "toes_01" },
        };

        private sealed class Link
        {
            public Transform Mine, Game;
            public Quaternion Turn;  // game bone -> mine
            public bool Pin;         // put the joint where the game's is
        }

        private readonly List<Link> _links = new List<Link>();
        private readonly Transform _hips, _gameHips, _thighL, _thighR;
        private readonly Quaternion _hipsTurn;
        private readonly Vector3 _hipsFromLegs; // from between the legs to the hips joint, in the hips' own axes, model size
        private readonly float _baseScale, _height;
        private PartLook _look = new PartLook();
        private float _scale;

        private Puppet(Rig rig, ModelInstance model)
        {
            Model = model;
            var s = rig.Shape;
            _height = s.Height;
            var human = model.Source.Data.Human;
            Matrix4x4 Rest(string b) => model.Source.Data.World(human[b]);
            Vector3 At(string b) => Rest(b).GetColumn(3);
            string Game(string b) => Human.Sided(b, out var bare, out bool left) ? GameBones[bare] + (left ? s.Left : s.Right) : GameBones[b];
            bool Has(string b) => human.ContainsKey(b);

            // the model may face any way: turn it to look ahead, going by which side its legs are on
            var up = Vector3.up;
            var right = At(Human.R(Human.UpperLeg)) - At(Human.L(Human.UpperLeg));
            right.y = 0f;
            var face = Quaternion.Inverse(Quaternion.LookRotation(Vector3.Cross(right.normalized, up), up));

            // as tall as the game's: along the legs and up to the head, since neither has to stand straight
            float Tall(System.Func<string, Vector3> at)
            {
                float legs = 0f;
                foreach (var side in new[] { Human.Left, Human.Right })
                    legs += (at(side + Human.UpperLeg) - at(side + Human.LowerLeg)).magnitude + (Has(side + Human.Foot) ? (at(side + Human.LowerLeg) - at(side + Human.Foot)).magnitude : 0f);
                return legs / 2f + (at(Human.Head) - (at(Human.L(Human.UpperLeg)) + at(Human.R(Human.UpperLeg))) / 2f).magnitude;
            }
            _baseScale = Tall(b => s.Joint(Game(b))) / Mathf.Max(Tall(At), 1e-4f);

            // parents before children, so turning a bone never moves one that's already placed
            foreach (var b in human.OrderBy(h => Depth(model.Source.Data, h.Value)).Select(h => h.Key))
            {
                string game = Game(b);
                if (!rig.Bones.TryGetValue(game, out var g) || !s.Has(game)) continue;
                var align = Quaternion.identity;
                string next = Human.Next(b), prev = Human.Previous(b);
                // the last bone of a limb follows the angle of the one before it
                string from = next != null && Has(next) ? b : prev, to = next != null && Has(next) ? next : b;
                if (from != null && Has(from) && Human.IsLimb(b))
                {
                    var d = face * (At(to) - At(from));
                    var gd = s.Joint(Game(to)) - s.Joint(Game(from));
                    // no toes to tell where a foot points: it stands flat on the ground
                    if (b.EndsWith(Human.Foot) && from != b) { d = new Vector3(0f, -0.45f, 0.9f); gd = s.Joint(Game(b).Replace("foot", "toes_01")) - s.Joint(Game(b)); }
                    if (d.sqrMagnitude > 1e-10f && gd.sqrMagnitude > 1e-10f) align = Quaternion.FromToRotation(d, gd);
                }
                var link = new Link
                {
                    Mine = model.Nodes[human[b]],
                    Game = g,
                    Turn = Rotation(s.ToBone(game)) * align * face * Rotation(Rest(b)),
                    Pin = b == Human.Head || Human.IsLimb(b) && !b.EndsWith(Human.Shoulder) && !b.EndsWith(Human.Toes),
                };
                if (b == Human.Hips) { _hips = link.Mine; _gameHips = g; _hipsTurn = link.Turn; }
                _links.Add(link);
            }
            _thighL = rig.Bones["thigh_stretch.l"];
            _thighR = rig.Bones["thigh_stretch.r"];
            var legs = (At(Human.R(Human.UpperLeg)) + At(Human.L(Human.UpperLeg))) / 2f;
            _hipsFromLegs = Quaternion.Inverse(Rotation(Rest(Human.Hips))) * (At(Human.Hips) - legs);
        }

        /// <summary>Null when the model has no skeleton this can use.</summary>
        public static Puppet Make(Rig rig, ModelInstance model) => Human.Complete(model.Source.Data.Human) ? new Puppet(rig, model) : null;

        private static int Depth(ModelData d, int node) { int n = 0; while (node >= 0) { node = d.Nodes[node].Parent; n++; } return n; }

        private static Quaternion Rotation(Matrix4x4 m) => Quaternion.LookRotation(m.GetColumn(2), m.GetColumn(1));

        public void Set(PartLook look) { _look = look; _scale = _baseScale * look.Size; }

        public override void Follow(Rig rig)
        {
            if (_hips == null || _gameHips == null || _thighL == null) return;
            float world = _gameHips.lossyScale.x * rig.Shape.Unit;
            var root = Model.Root;
            root.localScale = Vector3.one * (_scale * world);

            var turn = _gameHips.rotation * _hipsTurn;
            var hips = (_thighL.position + _thighR.position) / 2f + turn * _hipsFromLegs * (_scale * world);
            // the move sliders go along the body: right, towards the back, towards the head
            var standing = _gameHips.rotation * Rotation(rig.Shape.ToBone("root.x"));
            var move = standing * ((Vector3)_look.Move * (_height * 0.1f * world));
            var spin = standing * Quaternion.Euler(_look.Turn) * Quaternion.Inverse(standing);
            var pivot = hips;
            bool turned = (Vector3)_look.Turn != Vector3.zero;

            foreach (var l in _links)
            {
                if (l.Mine == null || l.Game == null) continue;
                l.Mine.rotation = turned ? spin * l.Game.rotation * l.Turn : l.Game.rotation * l.Turn;
                if (l.Mine == _hips) l.Mine.position = hips + move;
                else if (l.Pin && _look.Fit) l.Mine.position = (turned ? pivot + spin * (l.Game.position - pivot) : l.Game.position) + move;
            }
        }
    }

    /// <summary>
    /// A whole-character model without a skeleton (a shopping cart, a statue): it stands where the character is, faces the
    /// way it's going, and tumbles with it when it ragdolls.
    /// </summary>
    internal sealed class Statue : Worn
    {
        private readonly Transform _spine;
        private readonly float _height;
        private PartLook _look = new PartLook();
        private Vector3 _pos;     // relative to the spine, kept from before a ragdoll
        private Quaternion _rot = Quaternion.identity;

        public Statue(Rig rig, ModelInstance model)
        {
            Model = model;
            _spine = rig.Bones["spine_01.x"];
            _height = rig.Shape.Height;
        }

        public void Set(PartLook look) => _look = look;

        public override void Follow(Rig rig)
        {
            if (_spine == null) return;
            var box = Model.Source.Box;
            float world = _spine.lossyScale.x * rig.Shape.Unit, scale = _height * 0.6f / Mathf.Max(box.size.x, box.size.y, box.size.z, 1e-5f) * _look.Size * world;
            if (!Ragdolling(rig.Player))
            {
                var p = rig.Player;
                var frame = p != null ? p.PlayerModelController.transform : rig.Container;
                var ground = p != null ? frame.position - frame.up * p.BallRadius : frame.position;
                var rot = frame.rotation * Quaternion.Euler(_look.Turn);
                var pos = ground + frame.rotation * ((Vector3)_look.Move * (_height * 0.1f * world)) - rot * (new Vector3(box.center.x, box.min.y, box.center.z) * scale);
                _rot = Quaternion.Inverse(_spine.rotation) * rot;
                _pos = Quaternion.Inverse(_spine.rotation) * (pos - _spine.position);
            }
            Model.Root.SetPositionAndRotation(_spine.position + _spine.rotation * _pos, _spine.rotation * _rot);
            Model.Root.localScale = Vector3.one * scale;
        }

        private static bool Ragdolling(PlayerController p)
        {
            var doll = p != null && p.PlayerModelController != null && p.PlayerModelController.PlayerIkController != null ? p.PlayerModelController.PlayerIkController.PlayerRagdoll : null;
            return doll != null && doll.IsRagdollEnabled;
        }
    }
}
