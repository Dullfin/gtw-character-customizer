using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace CharacterCustomizer.Look
{
    /// <summary>
    /// Where a model goes in each slot: the bone it hangs from, which way is up and ahead there, and the size and spot
    /// that make it stand in for the game's part without any fiddling. The sliders then move it from there.
    /// </summary>
    internal sealed class Mount
    {
        public string Bone;
        /// <summary>The slot's own axes, in standing space. Mirrored for the left of a pair.</summary>
        public Matrix4x4 Frame;
        /// <summary>The game's part, measured along those axes.</summary>
        public Bounds Box;

        private enum Fit { Centre, OnTop, Face, Behind, Sole }
        private Fit _fit;

        public static Mount For(Rig rig, string slot, string side)
        {
            var s = rig.Shape;
            var head = Box3(s.Points(Regions.IsHead));
            switch (slot)
            {
                case Slots.Head: return new Mount { Bone = "head.x", Frame = Matrix4x4.identity, Box = head, _fit = Fit.Centre };
                case Slots.Hat: return new Mount { Bone = "head.x", Frame = Matrix4x4.identity, Box = head, _fit = Fit.OnTop };
                case Slots.Glasses:
                {
                    var eyes = Box3(s.Points(l => l == Regions.EyeBalls));
                    var box = new Bounds(new Vector3(head.center.x, eyes.center.y, head.center.z), new Vector3(head.size.x, eyes.size.y * 2f, head.size.z));
                    return new Mount { Bone = "head.x", Frame = Matrix4x4.identity, Box = box, _fit = Fit.Face };
                }
                case Slots.Back:
                {
                    float lo = s.Joint("root.x").y, hi = s.Joint("neck.x").y;
                    var torso = Box3(s.Points(l => l == 6).Where(p => p.y > lo && p.y < hi && Mathf.Abs(p.x) < head.size.x * 0.6f));
                    return new Mount { Bone = "spine_02.x", Frame = Matrix4x4.identity, Box = torso, _fit = Fit.Behind };
                }
            }

            // the paired gear: find the game's own piece on this side and work out how it's turned
            var points = new List<Vector3>();
            var wheels = new List<Vector3>();
            string bone = null;
            foreach (var p in rig.Pieces.Where(p => p.Slot == slot && p.Side == side))
            {
                var got = s.Points(p.Renderer, rig.Body.bones, out var b);
                if (got.Count == 0) continue;
                bone ??= b;
                points.AddRange(got);
                if (p.Renderer.name.Contains("wheelMount")) wheels.AddRange(got);
            }
            if (bone == null) return null;
            var all = Box3(points);
            Vector3 ahead, up;
            if (slot == Slots.Skates || slot == Slots.HandSkates)
            {
                // along the row of wheels, towards the toes or the fingers, with the wheels below
                var along = slot == Slots.Skates ? s.Joint("toes_01" + side) - s.Joint("foot" + side) : s.Joint("hand" + side) - s.Joint("forearm_stretch" + side);
                if (wheels.Count == 0) wheels = points;
                ahead = Longest(wheels, along);
                if (Vector3.Dot(ahead, along) < 0f) ahead = -ahead;
                up = all.center - Box3(wheels).center;
                up -= Vector3.Project(up, ahead);
                if (up.sqrMagnitude < 1e-8f) up = Vector3.up - Vector3.Project(Vector3.up, ahead);
            }
            else
            {
                // pads face away from the limb, with their top towards the body
                bool elbow = slot == Slots.Elbow;
                Vector3 a = s.Joint((elbow ? "arm_stretch" : "thigh_stretch") + side), mid = s.Joint((elbow ? "forearm_stretch" : "leg_stretch") + side);
                up = (a - mid).normalized;
                ahead = all.center - mid;
                ahead -= Vector3.Project(ahead, up);
                if (ahead.sqrMagnitude < 1e-8f) ahead = elbow ? Vector3.back : Vector3.forward;
            }
            var frame = Matrix4x4.Rotate(Quaternion.LookRotation(ahead, up));
            if (side == s.Left) frame *= Matrix4x4.Scale(new Vector3(-1f, 1f, 1f));
            var inv = frame.inverse;
            return new Mount { Bone = bone, Frame = frame, Box = Box3(points.Select(p => inv.MultiplyPoint3x4(p))), _fit = slot == Slots.Skates || slot == Slots.HandSkates ? Fit.Sole : Fit.Centre };
        }

        /// <summary>The direction points are most spread out in.</summary>
        private static Vector3 Longest(List<Vector3> points, Vector3 start)
        {
            var mid = Vector3.zero;
            foreach (var p in points) mid += p;
            mid /= points.Count;
            var d = start.normalized;
            for (int n = 0; n < 12; n++)
            {
                var sum = Vector3.zero;
                foreach (var p in points) sum += (p - mid) * Vector3.Dot(p - mid, d);
                if (sum.sqrMagnitude < 1e-12f) return start.normalized;
                d = sum.normalized;
            }
            return d;
        }

        private static Bounds Box3(IEnumerable<Vector3> points)
        {
            bool any = false;
            var b = new Bounds();
            foreach (var p in points) if (any) b.Encapsulate(p); else { b = new Bounds(p, Vector3.zero); any = true; }
            return b;
        }

        /// <summary>The model's place in standing space, for a model whose own box is <paramref name="model"/>.</summary>
        public Matrix4x4 Place(Bounds model, PartLook look, float height)
        {
            var m = model.size;
            float Ratio(float part, float whole) => part / Mathf.Max(whole, 1e-5f);
            float scale;
            Vector3 from = model.center, to = Box.center;
            switch (_fit)
            {
                case Fit.OnTop:
                    scale = Ratio(Mathf.Max(Box.size.x, Box.size.z) * 1.1f, Mathf.Max(m.x, m.z));
                    from.y = model.min.y;
                    to.y = Box.max.y - Box.size.y * 0.16f;
                    break;
                case Fit.Face:
                    scale = Ratio(Box.size.x, m.x);
                    from.z = model.max.z;
                    to.z = Box.max.z;
                    break;
                case Fit.Behind:
                    scale = Ratio(Box.size.y, Mathf.Max(m.x * 0.6f, m.y, m.z));
                    from.z = model.max.z;
                    to.z = Box.min.z;
                    break;
                case Fit.Sole:
                    scale = Ratio(Box.size.z, m.z);
                    from.y = model.min.y;
                    to.y = Box.min.y;
                    break;
                default:
                    scale = Ratio(Mathf.Max(Box.size.x, Box.size.y, Box.size.z), Mathf.Max(m.x, m.y, m.z));
                    break;
            }
            return Frame * Matrix4x4.Translate(to + (Vector3)look.Move * height * 0.1f)
                * Matrix4x4.Rotate(Quaternion.Euler(look.Turn)) * Matrix4x4.Scale(Vector3.one * (scale * look.Size)) * Matrix4x4.Translate(-from);
        }
    }
}
