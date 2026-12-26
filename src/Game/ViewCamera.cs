using CharacterCustomizer.Look;
using CharacterCustomizer.UI;
using UnityEngine;

namespace CharacterCustomizer
{
    /// <summary>
    /// While the menu is open the camera circles the character, so the outfit can be seen from all sides: drag anywhere
    /// outside the menu (or use the right stick) to turn, the wheel to come closer. It only moves the game's camera after
    /// the game has placed it for the frame, so closing the menu leaves the game's own view as it was.
    /// </summary>
    internal static class ViewCamera
    {
        public static bool Active { get; private set; }

        private static float _yaw, _pitch, _zoom = 1f;
        private static bool _dragging;
        private static Transform _cam;
        private static Vector3 _homePos, _setPos;
        private static Quaternion _homeRot, _setRot;

        /// <summary>The mouse is over the level, not the menu.</summary>
        private static bool OverLevel
        {
            get
            {
                var m = Input.mousePosition;
                return !Menu.ScreenRect.Contains(new Vector2(m.x, Screen.height - m.y));
            }
        }

        /// <summary>The wheel comes closer while the mouse is off the menu. True if it was used.</summary>
        public static bool Wheel(float amount)
        {
            if (!Active || !OverLevel) return false;
            _zoom = Mathf.Clamp(_zoom * Mathf.Pow(0.88f, amount), 0.35f, 3f);
            return true;
        }

        public static void LateUpdate()
        {
            var rig = Wardrobe.PlayerRig;
            var main = Camera.main;
            bool want = Menu.Open && Store.Settings.ViewCamera && rig != null && rig.Alive && main != null && !GameHooks.Loading;
            if (!want)
            {
                // the game may not place its camera again while it's paused, so hand it back where we found it
                if (Active && _cam != null && _cam.position == _setPos) _cam.SetPositionAndRotation(_homePos, _homeRot);
                Active = _dragging = false;
                return;
            }

            var spine = rig.Bones["spine_01.x"];
            float size = rig.Shape.Height * rig.Shape.Unit * spine.lossyScale.x;
            if (!Active || _cam != main.transform)
            {
                Active = true;
                _cam = main.transform;
                _zoom = 1f;
                _pitch = 8f;
                // from the front, a little to the side (it leans so far forward that its chest is no guide)
                var ahead = GameHooks.Player != null ? GameHooks.Player.PlayerModelController.transform.forward : rig.Container.forward;
                _yaw = Mathf.Atan2(ahead.x, ahead.z) * Mathf.Rad2Deg + 180f + 25f;
                _homePos = _cam.position;
                _homeRot = _cam.rotation;
            }
            else if (_cam.position != _setPos || _cam.rotation != _setRot) { _homePos = _cam.position; _homeRot = _cam.rotation; }

            if (Input.GetMouseButtonDown(0) && OverLevel && !Ui.PadMode) _dragging = true;
            if (!Input.GetMouseButton(0)) _dragging = false;
            if (_dragging)
            {
                _yaw += Input.GetAxisRaw("Mouse X") * 6f;
                _pitch -= Input.GetAxisRaw("Mouse Y") * 6f;
            }
            var stick = Pad.RightStick();
            _yaw += stick.x * 140f * Time.unscaledDeltaTime;
            _pitch -= stick.y * 90f * Time.unscaledDeltaTime;
            _pitch = Mathf.Clamp(_pitch, -35f, 80f);

            var rot = Quaternion.Euler(_pitch, _yaw, 0f);
            float tan = Mathf.Tan(main.fieldOfView * Mathf.Deg2Rad / 2f);
            float dist = size * 0.68f / tan * _zoom;
            // the middle of what the menu leaves free, so the character isn't behind it
            float side = 0f;
            var menu = Menu.ScreenRect;
            if (Store.Settings.MenuDock == "right") side = menu.width / Screen.width;
            else if (Store.Settings.MenuDock == "left") side = -menu.width / Screen.width;
            var focus = spine.position;
            var to = focus - rot * Vector3.forward * dist;
            float free = Clear(focus, to, size);
            to = focus + (to - focus) * free + rot * Vector3.right * (tan * main.aspect * side * dist * free);
            _setPos = to;
            _setRot = rot;
            _cam.SetPositionAndRotation(to, rot);
            _setPos = _cam.position;
            _setRot = _cam.rotation;
        }

        /// <summary>How far along the camera can go before a wall gets in the way (the player's own colliders don't count).</summary>
        private static float Clear(Vector3 from, Vector3 to, float size)
        {
            var d = to - from;
            float length = d.magnitude, best = length;
            var player = GameHooks.Player != null ? GameHooks.Player.transform : null;
            foreach (var hit in Physics.SphereCastAll(from, size * 0.08f, d / length, length, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
            {
                if (hit.distance <= 0f || player != null && hit.collider.transform.IsChildOf(player)) continue;
                best = Mathf.Min(best, hit.distance);
            }
            return Mathf.Max(best / length, 0.25f);
        }
    }
}
