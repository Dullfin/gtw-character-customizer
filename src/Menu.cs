using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using CharacterCustomizer.Look;
using CharacterCustomizer.Models;
using CharacterCustomizer.UI;
using UnityEngine;

namespace CharacterCustomizer
{
    /// <summary>
    /// The menu, styled like GTW Speedrun Tools and the Practice Mod. By default a full-height panel docked to the right
    /// of the screen (or the left), with the tabs across its top; or a movable, resizable window with the tabs down its
    /// side. While it's open the cursor is free and the player and camera get no input.
    /// </summary>
    internal static class Menu
    {
        public static bool Open;

        /// <summary>Where the menu was last drawn, in screen pixels.</summary>
        public static Rect ScreenRect;
        /// <summary>The frame Esc closed the menu: the game mustn't also see that Esc and open its pause menu.</summary>
        public static int EscClosedAt = -10;

        private static string _tab = "outfits";
        private static Vector2 _scroll;

        // the floating window, in board units (1280×800)
        private const float FloatW = 980f, DefaultH = 717f, MinH = 420f, NavW = 200f;
        private const float MinZoom = 0.6f, Grip = 20f;
        /// <summary>The docked panel has its own size (never as small as the floating window can go, which is unreadable on a big screen).</summary>
        private const float DockMinZoom = 0.6f, DockDefaultZoom = 0.8f;
        private static float LowZoom => Docked ? DockMinZoom : MinZoom;
        private static float Zoom
        {
            get => Docked ? Store.Settings.MenuPanelZoom : Store.Settings.MenuZoom;
            set { if (Docked) Store.Settings.MenuPanelZoom = value; else Store.Settings.MenuZoom = value; }
        }
        // the docked panel
        private const float MinDockW = 400f, DefaultDockW = 460f;

        private const float TabH = 30f;

        private static float _w = FloatW, H = DefaultH, _headerH = 70f, _bodyH, _cw = 715f;
        /// <summary>The content column's width.</summary>
        private static float CW => _cw;
        /// <summary>A narrow column (the docked panel): rows stack their label above their controls.</summary>
        private static bool Narrow => _cw < 600f;
        private static bool Docked => Store.Settings.MenuDock == "right" || Store.Settings.MenuDock == "left";

        private static readonly string[] Tabs = { "outfits", "colours", "models", "binds", "settings" };
        private static readonly string[] TabNames = { "Outfits", "Colours", "Models", "Binds", "Settings" };

        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        private static GUIStyle _rowLabel, _line, _nameBtn, _tabOn, _tabOff, _row, _rowOn, _mini, _miniOn, _miniOutline, _miniListen, _miniLeft, _rowLabelSmall, _fieldSmall, _mono, _note;
        private static string _confirm; // an action waiting for a second click ("delete:<id>")

        // changes that add or remove controls wait for the next layout pass (IMGUI needs the same controls in every event of a frame)
        private static readonly List<Action> _later = new List<Action>();
        private static void Later(Action a) { if (a != null) _later.Add(a); }

        // ---------- opening ----------

        public static void UpdateKeys()
        {
            var b = Store.Settings.Bind(Actions.Menu);
            bool typing = GUIUtility.keyboardControl != 0;
            if (Open && typing && Input.GetKeyDown(KeyCode.Escape)) { GUIUtility.keyboardControl = 0; EscClosedAt = Time.frameCount; return; }
            // while typing in a box, only a menu key that can't be typed (Tab, F1…) closes the menu
            bool keyOk = !typing || (!TypingKey(b.Key.Trigger) && !TypingKey(b.AltKey.Trigger));
            if (keyOk && (b.Key.Pressed() || b.AltKey.Pressed())) { Ui.PadMode = false; Toggle(); return; }
            if (b.Pad.Pressed()) { Ui.PadMode = true; Toggle(); return; }
            if (!Open) return;

            // Esc closes too; the game's own Esc (its pause menu) is held off for that frame, see EscClosedAt
            if (Input.GetKeyDown(KeyCode.Escape)) { Toggle(); EscClosedAt = Time.frameCount; return; }
            // Start (Options) is the pad's Esc, unless the menu's own pad bind uses it
            if (Pad.Down(Pad.Start) && !b.Pad.Keys.Contains(Pad.Key(Pad.Start))) { Toggle(); EscClosedAt = Time.frameCount; return; }
            // B steps back: out of a number being edited, the tab, then closes
            if (Pad.Down(Pad.B) && !Capture.Active)
            {
                if (Ui.TryEndEdit()) { }
                else if (Ui.InContent && _confirm != null) Later(() => _confirm = null);
                else if (Ui.InContent) Ui.BackToNav();
                else Toggle();
            }
        }

        /// <summary>Keys that type something (or move the caret) in a text box.</summary>
        private static bool TypingKey(KeyCode k) =>
            (k >= KeyCode.A && k <= KeyCode.Z) || (k >= KeyCode.Alpha0 && k <= KeyCode.Alpha9) || (k >= KeyCode.Keypad0 && k <= KeyCode.KeypadEquals) ||
            (k >= KeyCode.Space && k <= KeyCode.At) || (k >= KeyCode.LeftBracket && k <= KeyCode.BackQuote) ||
            k == KeyCode.Backspace || k == KeyCode.Delete || k == KeyCode.Return || (k >= KeyCode.UpArrow && k <= KeyCode.End);

        public static void Toggle()
        {
            Open = !Open;
            if (Open)
            {
                Ui.ResetFocus();
                GUIUtility.keyboardControl = 0;
                _tab = Array.IndexOf(Tabs, Store.Settings.MenuTab) >= 0 ? Store.Settings.MenuTab : "outfits";
            }
            else
            {
                Capture.Cancel();
                _capturing = null;
                _confirm = null;
                _moving = _sizing = false;
                _edits.Clear();
                GUIUtility.keyboardControl = 0;
                Store.Flush();
                Outfits.Flush();
            }
        }

        /// <summary>Mouse wheel over the menu (IMGUI doesn't receive wheel events in this game).</summary>
        public static void Wheel()
        {
            if (!Open) return;
            float w = Input.mouseScrollDelta.y;
            if (w != 0f && !ViewCamera.Wheel(w)) _scroll.y = Mathf.Max(0f, _scroll.y - w * 60f);
        }

        /// <summary>The board-to-screen scale every screen of the mod uses.</summary>
        public static float Scale => Mathf.Min(Screen.width / 1280f, Screen.height / 800f);

        // ---------- moving and resizing ----------

        private static bool _moving, _sizing;
        private static Vector2 _grab, _startPx;
        private static float _startZoom, _startH, _startW;
        private static float _lastHeaderClick = -1f;

        private static float MaxZoom => Mathf.Max(MinZoom, Mathf.Min(Screen.width / ((Docked ? MinDockW : FloatW) * Scale), Screen.height / (MinH * Scale)));

        /// <summary>Floating: drag the header to move the window, the corner grip to resize it; double-click the header to reset.</summary>
        private static void MoveAndResize(Rect win, float s)
        {
            var st = Store.Settings;
            var e = Event.current;
            var m = e.mousePosition;
            var grip = new Rect(win.xMax - Grip - 4, win.yMax - Grip - 4, Grip + 4, Grip + 4);
            var header = new Rect(win.x, win.y, win.width, _headerH);
            if (e.type == EventType.MouseDown && e.button == 0)
            {
                if (grip.Contains(m)) { _sizing = true; _startPx = m * s; _startZoom = st.MenuZoom; _startH = H; e.Use(); }
                else if (header.Contains(m))
                {
                    if (Time.unscaledTime - _lastHeaderClick < 0.35f) { st.MenuX = st.MenuY = -1f; st.MenuZoom = 1f; st.MenuHeight = DefaultH; Store.Mark(); _lastHeaderClick = -1f; }
                    else { _moving = true; _grab = m - win.position; _lastHeaderClick = Time.unscaledTime; }
                    e.Use();
                }
            }
            else if (e.type == EventType.MouseDrag && (_moving || _sizing))
            {
                if (_moving)
                {
                    var p = (m - _grab) * s;
                    st.MenuX = Mathf.Clamp01(p.x / Screen.width);
                    st.MenuY = Mathf.Clamp01(p.y / Screen.height);
                }
                else
                {
                    var d = m * s - _startPx;
                    st.MenuZoom = Mathf.Clamp(_startZoom + d.x / (FloatW * Scale), MinZoom, MaxZoom);
                    st.MenuHeight = Mathf.Max(MinH, _startH + d.y / (Scale * st.MenuZoom));
                }
                e.Use();
            }
            else if (e.type == EventType.MouseUp && (_moving || _sizing)) { _moving = _sizing = false; Store.Mark(); e.Use(); }
        }

        /// <summary>Docked: drag the panel's inner edge to change its width.</summary>
        private static void DockResize(Rect win, float s, float maxW)
        {
            var st = Store.Settings;
            var e = Event.current;
            var m = e.mousePosition;
            bool right = st.MenuDock != "left";
            var edge = right ? new Rect(win.x - 5, win.y, 10, win.height) : new Rect(win.xMax - 5, win.y, 10, win.height);
            if (_sizing || edge.Contains(m)) Theme.Fill(new Rect(right ? win.x : win.xMax - 2, win.y, 2, win.height), new Color(1f, 1f, 1f, _sizing ? 0.5f : 0.25f));
            if (e.type == EventType.MouseDown && e.button == 0 && edge.Contains(m)) { _sizing = true; _startPx = m * s; _startW = _w; e.Use(); }
            else if (e.type == EventType.MouseDrag && _sizing)
            {
                float d = (m * s - _startPx).x / s;
                st.MenuDockWidth = Mathf.Clamp(_startW + (right ? -d : d), MinDockW, maxW);
                e.Use();
            }
            else if (e.type == EventType.MouseUp && _sizing) { _sizing = false; Store.Mark(); e.Use(); }
        }

        private static void DrawGrip(Rect win)
        {
            var c = new Color(1f, 1f, 1f, _sizing ? 0.7f : 0.35f);
            for (int i = 1; i <= 3; i++)
            {
                float o = i * 5f;
                Theme.Line(new Vector2(win.xMax - 6 - o, win.yMax - 6), new Vector2(win.xMax - 6, win.yMax - 6 - o), c, 1.4f);
            }
        }

        // ---------- the window ----------

        public static void Draw()
        {
            if (!Open) return;
            var e = Event.current;
            // Tab is the usual menu key: IMGUI would otherwise use it to jump into the next text box
            if (e.type == EventType.KeyDown && (e.keyCode == KeyCode.Tab || e.character == '\t')) { e.Use(); return; }
            if (e.type == EventType.Layout && _later.Count > 0)
            {
                var run = _later.ToArray();
                _later.Clear();
                foreach (var a in run) a();
                if (!Open) return;
            }
            Styles();
            var st = Store.Settings;
            bool docked = Docked;
            Zoom = Mathf.Clamp(Zoom, LowZoom, Mathf.Max(LowZoom, MaxZoom));
            float s = Scale * Zoom;
            var old = GUI.matrix;
            GUI.matrix = Matrix4x4.Scale(new Vector3(s, s, 1f));
            float sw = Screen.width / s, sh = Screen.height / s;
            if (e.type == EventType.ScrollWheel) e.Use(); // handled in Wheel()

            Rect win;
            float tabsH;
            if (docked)
            {
                float maxW = Mathf.Max(MinDockW, sw * 0.6f);
                _w = Mathf.Clamp(st.MenuDockWidth, MinDockW, maxW);
                H = sh;
                _headerH = 34f;
                tabsH = 6 + TabH * 2 + 4 + 6;
                win = new Rect(st.MenuDock == "left" ? 0f : Mathf.Round(sw - _w), 0f, _w, H);
                Theme.Fill(win, Theme.Panel);
                DockResize(win, s, maxW);
            }
            else
            {
                _w = FloatW;
                H = Mathf.Clamp(st.MenuHeight, MinH, Mathf.Max(MinH, sh));
                _headerH = 40f;
                tabsH = 0f;
                float x = st.MenuX < 0f ? sw / 2f - _w / 2f : st.MenuX * sw;
                float y = st.MenuY < 0f ? sh / 2f - H / 2f : st.MenuY * sh;
                win = new Rect(Mathf.Round(Mathf.Clamp(x, 0f, Mathf.Max(0f, sw - _w))), Mathf.Round(Mathf.Clamp(y, 0f, Mathf.Max(0f, sh - H))), _w, H);
                MoveAndResize(win, s);
                Theme.Box(win, Theme.Panel, 12);
            }
            _bodyH = H - _headerH - tabsH - 2f;

            ScreenRect = new Rect(win.x * s, win.y * s, win.width * s, win.height * s);
            Ui.BeginFrame();
            Header(win);
            Theme.Fill(new Rect(win.x, win.y + _headerH, _w, 1), Theme.Divider);

            // tabs: across the top when docked, down the side when floating
            Ui.Region(Ui.Nav);
            if (docked)
            {
                GUILayout.BeginArea(new Rect(win.x + 12, win.y + _headerH + 7, _w - 24, TabH * 2 + 4));
                for (int row = 0; row < 2; row++)
                {
                    // three tabs on the first row, the rest on the second
                    int first = row * 3, count = Mathf.Min(3, Tabs.Length - first);
                    float tw = (_w - 24 - 6 * (count - 1)) / count;
                    GUILayout.BeginHorizontal();
                    for (int col = 0; col < count; col++)
                    {
                        if (col > 0) GUILayout.Space(6);
                        TabButton(first + col, _tabOn, _tabOff, tw);
                    }
                    GUILayout.EndHorizontal();
                    if (row == 0) GUILayout.Space(4);
                }
                GUILayout.EndArea();
                Theme.Fill(new Rect(win.x, win.y + _headerH + tabsH, _w, 1), Theme.Divider);
            }
            else
            {
                GUILayout.BeginArea(new Rect(win.x, win.y + _headerH + 1, NavW, _bodyH));
                GUILayout.Space(14);
                for (int i = 0; i < Tabs.Length; i++)
                {
                    GUILayout.BeginHorizontal(); GUILayout.Space(14);
                    TabButton(i, Theme.TabOn, Theme.TabOff, NavW - 28);
                    GUILayout.EndHorizontal();
                    GUILayout.Space(6);
                }
                GUILayout.EndArea();
                Theme.Fill(new Rect(win.x + NavW, win.y + _headerH + 1, 1, _bodyH), Theme.Divider);
            }

            // content
            Ui.Region(Ui.Content);
            var area = docked
                ? new Rect(win.x, win.y + _headerH + tabsH + 1, _w, _bodyH)
                : new Rect(win.x + NavW + 1, win.y + _headerH + 1, _w - NavW - 1, _bodyH);
            float pad = docked ? 18f : 26f;
            _cw = docked ? _w - pad - 28f : 715f;
            GUILayout.BeginArea(area);
            _scroll = GUILayout.BeginScrollView(_scroll, false, false, GUILayout.Width(area.width), GUILayout.Height(_bodyH));
            GUILayout.Space(docked ? 14 : 20);
            GUILayout.BeginHorizontal(GUILayout.ExpandHeight(false)); GUILayout.Space(pad);
            GUILayout.BeginVertical(GUILayout.Width(CW), GUILayout.ExpandHeight(false));
            switch (_tab)
            {
                case "outfits": OutfitsTab(); break;
                case "colours": ColoursTab(); break;
                case "models": ModelsTab(); break;
                case "binds": BindsTab(); break;
                case "settings": SettingsTab(); break;
            }
            GUILayout.Space(20);
            GUILayout.EndVertical();
            GUILayout.EndHorizontal();
            GUILayout.FlexibleSpace();
            if (Ui.FocusMoved && e.type == EventType.Repaint)
            {
                Ui.FocusMoved = false;
                var fr = Ui.FocusRect;
                if (fr.yMax > _scroll.y + _bodyH - 20) _scroll.y = fr.yMax - _bodyH + 20;
                else if (fr.y < _scroll.y + 10) _scroll.y = Mathf.Max(0, fr.y - 20);
            }
            GUILayout.EndScrollView();
            GUILayout.EndArea();

            Ui.Region(Ui.Header);
            if (!docked) DrawGrip(win);
            Ui.EndFrame();
            GUI.matrix = old;
        }

        private static void TabButton(int i, GUIStyle on, GUIStyle off, float width)
        {
            string id = Tabs[i];
            Ui.Button(TabNames[i], _tab == id ? on : off, () => Later(() =>
            {
                if (_tab != id) Ui.ForgetContent();
                _tab = id;
                _scroll = Vector2.zero;
                _confirm = null;
                Store.Settings.MenuTab = id;
                Store.Mark();
            }), GUILayout.Width(width));
            if (_tab == id) Ui.MarkActive();
        }

        private static void Styles()
        {
            if (_rowLabel != null && _rowLabel.font == Theme.Body.font && _tabOn.normal.background == Theme.TabOn.normal.background) return;
            _rowLabel = new GUIStyle(Theme.Body) { wordWrap = false, alignment = TextAnchor.MiddleLeft, fixedHeight = 40, clipping = TextClipping.Clip };
            _line = new GUIStyle(Theme.Body) { wordWrap = true, alignment = TextAnchor.MiddleLeft };
            _nameBtn = new GUIStyle(Theme.Plain) { alignment = TextAnchor.MiddleLeft, wordWrap = true, fixedHeight = 0, fontSize = 14, padding = new RectOffset(6, 6, 5, 5) };
            // lists: short rows and small buttons
            _row = new GUIStyle(Theme.RowTight) { padding = new RectOffset(6, 6, 3, 3) };
            _rowOn = new GUIStyle(Theme.RowTightOn) { padding = new RectOffset(6, 6, 3, 3) };
            _mini = new GUIStyle(Theme.BtnSmall) { fixedHeight = 30, fontSize = 13, padding = new RectOffset(6, 6, 0, 0), clipping = TextClipping.Clip };
            _miniOn = new GUIStyle(Theme.PrimarySmall) { fixedHeight = 30, fontSize = 13, padding = new RectOffset(6, 6, 0, 0), clipping = TextClipping.Clip };
            _miniOutline = new GUIStyle(Theme.Outline) { fixedHeight = 30, fontSize = 13, padding = new RectOffset(6, 6, 0, 0), clipping = TextClipping.Clip };
            _miniListen = new GUIStyle(Theme.Listening) { fixedHeight = 30, fontSize = 13, padding = new RectOffset(6, 6, 0, 0), clipping = TextClipping.Clip };
            _miniLeft = new GUIStyle(_mini) { alignment = TextAnchor.MiddleLeft, padding = new RectOffset(10, 6, 0, 0) };
            _fieldSmall = new GUIStyle(GUI.skin.textField) { fixedHeight = 30, fontSize = 13, padding = new RectOffset(8, 8, 5, 5) };
            _rowLabelSmall = new GUIStyle(Theme.Body) { fontSize = 14, wordWrap = false, clipping = TextClipping.Clip, alignment = TextAnchor.MiddleLeft, fixedHeight = 30 };
            _mono = new GUIStyle(Theme.MonoSmall) { wordWrap = false, alignment = TextAnchor.MiddleLeft, clipping = TextClipping.Clip };
            _note = new GUIStyle(Theme.Small) { wordWrap = false, alignment = TextAnchor.MiddleLeft, clipping = TextClipping.Clip, fixedHeight = 30 };
            foreach (var x in new[] { _nameBtn.normal, _nameBtn.hover, _nameBtn.active, _nameBtn.focused }) x.textColor = Theme.Text;
            _tabOn = new GUIStyle(Theme.TabOn) { alignment = TextAnchor.MiddleCenter, padding = new RectOffset(4, 4, 0, 0), fixedHeight = TabH, fontSize = 13 };
            _tabOff = new GUIStyle(Theme.TabOff) { alignment = TextAnchor.MiddleCenter, padding = new RectOffset(4, 4, 0, 0), fixedHeight = TabH, fontSize = 13 };
        }

        private static void Header(Rect win)
        {
            float cy = win.y + _headerH / 2f;
            float size = 15;
            const string name = "Character Customizer";
            var t = Theme.Measure(name, size, true);
            float left = win.x + 14;
            Theme.Write(new Rect(left, cy - 11, t.x + 4, 22), name, Theme.Text, size, TextAnchor.MiddleLeft, true);
            Theme.Write(new Rect(left + t.x + 8, cy - 10, 80, 22), "v" + Plugin.Version, Theme.Secondary, 11, TextAnchor.MiddleLeft);
            float titleEnd = left + t.x + 8 + Theme.Measure("v" + Plugin.Version, 11).x + 10;

            // what's worn right now
            string worn = Store.Settings.On ? Outfits.Worn.Name : "Off";
            float right = win.xMax - 14, room = right - titleEnd;
            float w = Mathf.Min(Theme.Measure(worn, 11, true).x + 14, room);
            if (room < 40f) return;
            var r = new Rect(right - w, cy - 10, w, 20);
            Theme.Box(r, Theme.Tint, 8);
            Theme.Write(new Rect(r.x + 7, r.y, r.width - 12, r.height), worn, Theme.Text, 11, TextAnchor.MiddleLeft, true);
        }

        // ---------- layout helpers ----------

        private static void Intro(string text) { Theme.Para(text, Theme.Desc, CW); GUILayout.Space(8); }

        /// <summary>Puts a control in the vertical middle of a fixed-height strip (fixed, so a short tab's spare height can't stretch it).</summary>
        private static void Middle(Action draw, float height = 40f)
        {
            GUILayout.BeginVertical(GUILayout.Height(height)); GUILayout.FlexibleSpace();
            draw();
            GUILayout.FlexibleSpace(); GUILayout.EndVertical();
        }

        private static void Section(string caps)
        {
            GUILayout.Space(10);
            GUILayout.Label(caps, Theme.Caps);
            GUILayout.Space(4);
        }

        private static void Btn(string text, GUIStyle style, Action a, params GUILayoutOption[] opts) => Ui.Button(text, style, () => Later(a), opts);

        // ---------- collapsible groups ----------

        private static readonly HashSet<string> _openGroups = new HashSet<string>();
        private static bool _inGroup;

        /// <summary>
        /// A card with a name, a second line (a summary of its values or a description), an Options button that opens
        /// it, and an optional switch. Returns true when it's open: draw its contents, then call <see cref="EndGroup"/>.
        /// </summary>
        private static bool BeginGroup(string id, string name, string line = null, bool? on = null, Action<bool> set = null, string button = "Options", bool alignToSwitch = false)
        {
            bool open = _openGroups.Contains(id);
            const float BtnW = 86f;
            float textW = CW - 28 - 12 - BtnW - (on.HasValue || alignToSwitch ? 12 + Ui.SwitchW : 0);
            float h = Mathf.Max(40f, NameH(name, textW) + (line != null ? 2 + Theme.ParaHeight(line, Theme.Desc, textW) : 0));
            GUILayout.BeginVertical(Theme.Row);
            GUILayout.BeginHorizontal(GUILayout.Height(h));
            GUILayout.BeginVertical(GUILayout.Width(textW));
            GUILayout.FlexibleSpace();
            Theme.Para(name, Theme.Name, textW);
            if (line != null) { GUILayout.Space(2); Theme.Para(line, Theme.Desc, textW); }
            GUILayout.FlexibleSpace();
            GUILayout.EndVertical();
            GUILayout.FlexibleSpace();
            Middle(() => Btn(open ? "Close" : button, open ? Theme.BtnSmall : Theme.Outline, () => { if (!_openGroups.Remove(id)) _openGroups.Add(id); }, GUILayout.Width(BtnW)), h);
            if (on.HasValue) { GUILayout.Space(12); bool v = on.Value; Middle(() => Ui.Switch(v, x => Later(() => set(x))), h); }
            else if (alignToSwitch) GUILayout.Space(12 + Ui.SwitchW);
            GUILayout.EndHorizontal();
            if (open)
            {
                GUILayout.Space(10);
                Theme.Fill(GUILayoutUtility.GetRect(CW - 28, 1), Theme.Divider);
                GUILayout.Space(12);
                _inGroup = true;
                return true;
            }
            GUILayout.EndVertical();
            GUILayout.Space(8);
            return false;
        }

        private static void EndGroup()
        {
            _inGroup = false;
            GUILayout.EndVertical();
            GUILayout.Space(8);
        }

        /// <summary>A setting with a name, a line of description and a switch (plain inside an open group).</summary>
        private static void SwitchRow(string name, string desc, bool on, Action<bool> set)
        {
            GUILayout.BeginVertical(_inGroup ? GUIStyle.none : Theme.Row);
            float textW = CW - 28 - Ui.SwitchW - 20;
            float h = Mathf.Max(40f, NameH(name, textW) + (desc == null ? 0 : 3 + Theme.ParaHeight(desc, Theme.Desc, textW)));
            GUILayout.BeginHorizontal(GUILayout.Height(h));
            GUILayout.BeginVertical(GUILayout.Width(textW), GUILayout.Height(h));
            GUILayout.FlexibleSpace();
            Theme.Para(name, Theme.Name, textW);
            if (desc != null) { GUILayout.Space(3); Theme.Para(desc, Theme.Desc, textW); }
            GUILayout.FlexibleSpace();
            GUILayout.EndVertical();
            GUILayout.FlexibleSpace();
            Middle(() => Ui.Switch(on, v => Later(() => set(v))), h);
            GUILayout.EndHorizontal();
            GUILayout.EndVertical();
            GUILayout.Space(8);
        }

        private static float NameH(string name, float width) => Theme.ParaHeight(name, Theme.Name, width);

        /// <summary>
        /// A value between <paramref name="min"/> and <paramref name="max"/>: a slider and a typed number, with an
        /// optional reset button behind. In a narrow column the name sits above the controls.
        /// </summary>
        private static void RangeRow(string id, string name, float value, float min, float max, string format, Action<float> set,
            Action reset = null, float def = float.NaN)
        {
            bool narrow = Narrow;
            float inner = CW - 28;
            GUILayout.BeginVertical(_inGroup ? GUIStyle.none : Theme.RowTight);
            if (narrow && name != null)
            {
                GUILayout.BeginHorizontal(GUILayout.Height(34));
                Middle(() => GUILayout.Label(name, _rowLabelSmall, GUILayout.Width(inner)), 34);
                GUILayout.FlexibleSpace();
                GUILayout.EndHorizontal();
            }
            GUILayout.BeginHorizontal(GUILayout.Height(40));
            float used = 0f;
            if (!narrow && name != null)
            {
                GUILayout.Label(name, _rowLabel, GUILayout.Width(190));
                GUILayout.Space(10);
                used += 200;
            }
            float tail = 14 + 90 + (reset != null ? 10 + 70 : 0);
            float sliderW = Mathf.Max(80f, inner - used - tail - 4);
            float span = max - min;
            Middle(() => Ui.Slider(Mathf.InverseLerp(min, max, value), v =>
            {
                float n = min + v * span;
                float step = span <= 0.2f ? 0.001f : span <= 3f ? 0.01f : span <= 30f ? 0.1f : 1f;
                set(Mathf.Clamp(Mathf.Round(n / step) * step, min, max));
            }, span <= 3f ? 0.02f : 0.01f, GUILayout.Width(sliderW)));
            GUILayout.Space(14);
            Middle(() => FloatField(id, value, v => set(Mathf.Max(min, v)), 90, format));
            if (reset != null)
            {
                GUILayout.Space(10);
                bool changed = !float.IsNaN(def) && Mathf.Abs(value - def) > 1e-4f;
                Middle(() => Ui.Button(changed ? "Reset" : "Default", changed ? Theme.Outline : Theme.Plain, () => { if (changed) reset(); }, GUILayout.Width(70)));
            }
            GUILayout.FlexibleSpace();
            GUILayout.EndHorizontal();
            GUILayout.EndVertical();
            GUILayout.Space(6);
        }

        /// <summary>A row of buttons where the chosen one is filled; buttons that don't fit go onto the next line.</summary>
        private static void Segmented(string[] values, string[] labels, string current, Action<string> set, float width = -1f, bool small = false)
        {
            if (width < 0f) width = _inGroup ? CW - 28 : CW;
            float gap = small ? 6f : 8f;
            float x = 0f;
            GUILayout.BeginHorizontal();
            for (int i = 0; i < values.Length; i++)
            {
                string v = values[i];
                var style = v == current ? (small ? _miniOn : Theme.PrimarySmall) : (small ? _mini : Theme.BtnSmall);
                float w = Mathf.Min(width, style.CalcSize(new GUIContent(labels[i])).x);
                if (x > 0f && x + gap + w > width)
                {
                    GUILayout.FlexibleSpace();
                    GUILayout.EndHorizontal();
                    GUILayout.Space(6);
                    GUILayout.BeginHorizontal();
                    x = 0f;
                }
                else if (x > 0f) { GUILayout.Space(gap); x += gap; }
                Btn(labels[i], style, () => set(v), GUILayout.Width(w));
                x += w;
            }
            GUILayout.FlexibleSpace();
            GUILayout.EndHorizontal();
        }

        // typed numbers apply on Enter or when the field loses focus, never mid-typing
        private static readonly Dictionary<string, string> _edits = new Dictionary<string, string>();

        private static void FloatField(string id, float value, Action<float> commit, float width, string format = "0.###")
        {
            var e = Event.current;
            string focused = GUI.GetNameOfFocusedControl();
            bool has = _edits.TryGetValue(id, out var pending);
            if (has && focused != id) { Commit(); has = false; }
            else if (has && e.type == EventType.KeyDown && (e.keyCode == KeyCode.Return || e.keyCode == KeyCode.KeypadEnter)) { Commit(); has = false; GUIUtility.keyboardControl = 0; e.Use(); }
            GUI.SetNextControlName(id);
            string shown = has ? pending : value.ToString(format, Inv);
            string typed = Ui.Field(shown, _fieldSmall, GUILayout.Width(width));
            if (typed != shown) _edits[id] = typed;

            void Commit()
            {
                if (float.TryParse(_edits[id].Replace(',', '.'), NumberStyles.Float, Inv, out float v) && !float.IsNaN(v) && !float.IsInfinity(v)) commit(v);
                _edits.Remove(id);
            }
        }

        // ---------- Outfits ----------

        private static string _renaming, _newName;
        private static List<FileInfo> _shareFiles;
        private static float _shareFilesAt;

        private static void OutfitsTab()
        {
            var s = Store.Settings;
            SwitchRow("Outfit", s.On ? "Only how you look changes, never how you play" : "Off: the character looks as the game made it", s.On, v => { if (v != s.On) Runner.Toggle(); });

            GUILayout.BeginHorizontal(GUILayout.Height(30));
            Btn("New outfit", _miniOn, () => { Outfits.Add(new Outfit { Name = "Outfit" }); WearNow(); });
            GUILayout.Space(6);
            Btn("Copy this one", _mini, () => { var c = Outfits.Worn.Copy(); Outfits.Add(c); WearNow(); });
            GUILayout.FlexibleSpace();
            GUILayout.EndHorizontal();
            GUILayout.Space(8);

            foreach (var o in Outfits.All)
            {
                var it = o;
                bool worn = it == Outfits.Worn;
                float inner = CW - 12;
                GUILayout.BeginVertical(worn ? _rowOn : _row);
                if (_renaming == it.Id) Rename(it, inner);
                else
                {
                    GUILayout.BeginHorizontal();
                    float w = inner - (worn ? 0f : 70f);
                    GUILayout.BeginVertical(GUILayout.Width(w));
                    Ui.Button(it.Name, _nameBtn, () => Later(() => { Outfits.Wear(it); WearNow(); }), GUILayout.Width(w));
                    GUILayout.BeginHorizontal();
                    GUILayout.Space(6);
                    Theme.Para(it.Summary(), Theme.Small, w - 12);
                    GUILayout.EndHorizontal();
                    GUILayout.EndVertical();
                    if (!worn) Middle(() => Btn("Wear", _mini, () => { Outfits.Wear(it); WearNow(); }, GUILayout.Width(64)), 44);
                    GUILayout.EndHorizontal();
                }
                if (worn && _renaming != it.Id)
                {
                    bool sure = _confirm == "delete:" + it.Id;
                    GUILayout.Space(6);
                    GUILayout.BeginHorizontal();
                    GUILayout.Space(6);
                    if (sure)
                    {
                        Btn("Really delete it?", Theme.Clashing, () => { _confirm = null; Outfits.Delete(it); Ui.ForgetContent(); });
                        GUILayout.Space(6);
                        Btn("Keep it", _mini, () => _confirm = null);
                    }
                    else
                    {
                        Btn("Colours", _mini, () => GoTo("colours"));
                        GUILayout.Space(6);
                        Btn("Models", _mini, () => GoTo("models"));
                        GUILayout.Space(6);
                        Btn("Rename", _miniOutline, () => { _renaming = it.Id; _newName = it.Name; });
                        GUILayout.Space(6);
                        Btn("Delete", _miniOutline, () => _confirm = "delete:" + it.Id);
                    }
                    GUILayout.FlexibleSpace();
                    GUILayout.EndHorizontal();
                    GUILayout.Space(4);
                }
                GUILayout.EndVertical();
                GUILayout.Space(4);
            }

            GUILayout.Space(8);
            if (BeginGroup("share", "Share", "Send an outfit to someone, or add one you were sent", null, null, "Open"))
            {
                SharePanel();
                EndGroup();
            }
        }

        /// <summary>Choosing an outfit also turns outfits on: nothing would seem to happen otherwise.</summary>
        private static void WearNow()
        {
            _confirm = null;
            _renaming = null;
            if (!Store.Settings.On) { Store.Settings.On = true; Store.Mark(); Outfits.Redraw(); }
            _edits.Clear();
        }

        private static void GoTo(string tab)
        {
            Ui.ForgetContent();
            _tab = tab;
            _scroll = Vector2.zero;
            Store.Settings.MenuTab = tab;
            Store.Mark();
        }

        private static void Rename(Outfit o, float width)
        {
            var e = Event.current;
            void Done() { o.Name = Outfits.Free(_newName, o); _renaming = null; GUIUtility.keyboardControl = 0; Outfits.Changed(); }
            if (e.type == EventType.KeyDown && (e.keyCode == KeyCode.Return || e.keyCode == KeyCode.KeypadEnter)) { e.Use(); Later(Done); }
            GUILayout.BeginHorizontal(GUILayout.Height(40));
            GUILayout.Space(4);
            Middle(() => _newName = Ui.Field(_newName, _fieldSmall, GUILayout.Width(width - 8 - 70)));
            GUILayout.Space(6);
            Middle(() => Btn("Done", _miniOn, Done, GUILayout.Width(60)));
            GUILayout.EndHorizontal();
        }

        private static void SharePanel()
        {
            if (Event.current.type == EventType.Layout && (_shareFiles == null || Time.unscaledTime > _shareFilesAt))
            {
                _shareFiles = Sharing.Available();
                _shareFilesAt = Time.unscaledTime + 2f; // picks up files dropped into the folder
            }
            Theme.Para($"Exporting makes one file with the outfit and the skin image and models it uses.", Theme.Desc, CW - 28);
            GUILayout.Space(8);
            GUILayout.BeginHorizontal();
            Btn("Export this outfit", _mini, () =>
            {
                var name = Sharing.Export(Outfits.Worn, out var err);
                if (name == null) Toast.Error(err); else Toast.Show("Exported " + name);
                _shareFiles = null;
            });
            GUILayout.Space(6);
            Btn("Open exports folder", _miniOutline, () => Files.Open(Sharing.Folder));
            GUILayout.FlexibleSpace();
            GUILayout.EndHorizontal();
            GUILayout.Space(8);
            var files = _shareFiles ?? new List<FileInfo>();
            Theme.Para(files.Count == 0 ? "Nothing to import yet: put .outfit files in the exports folder." : "Import:", _line, CW - 28);
            foreach (var f in files)
            {
                var path = f.FullName;
                GUILayout.BeginHorizontal(GUILayout.Height(32));
                Middle(() => GUILayout.Label(Path.GetFileNameWithoutExtension(f.Name), _rowLabelSmall, GUILayout.Width(CW - 28 - 70)), 32);
                GUILayout.FlexibleSpace();
                Middle(() => Btn("Import", _miniOn, () =>
                {
                    var o = Sharing.Import(path, out var err);
                    if (o == null) { Toast.Error(err); return; }
                    WearNow();
                    Toast.Show("Imported " + o.Name);
                }, GUILayout.Width(64)), 32);
                GUILayout.EndHorizontal();
            }
        }

        /// <summary>The outfit these changes go to, at the top of the Colours and Models tabs.</summary>
        private static void WornLine()
        {
            var s = Store.Settings;
            if (!s.On)
            {
                GUILayout.BeginVertical(Theme.RowTight);
                GUILayout.BeginHorizontal(GUILayout.Height(34));
                Middle(() => GUILayout.Label("Outfits are off, so changes don't show", _rowLabelSmall, GUILayout.Width(CW - 28 - 90)), 34);
                GUILayout.FlexibleSpace();
                Middle(() => Btn("Turn on", _miniOn, () => { if (!s.On) Runner.Toggle(); }, GUILayout.Width(80)), 34);
                GUILayout.EndHorizontal();
                GUILayout.EndVertical();
                GUILayout.Space(8);
            }
            else if (GameHooks.Player == null)
            {
                Theme.Para("Start a level to see the character while you change it.", Theme.Desc, CW);
                GUILayout.Space(8);
            }
        }

        // ---------- Colours ----------

        private static string _region; // the part whose colour is being edited

        private static void ColoursTab()
        {
            var o = Outfits.Worn;
            WornLine();
            if (BeginGroup("skin", "Skin image", o.Skin ?? "The game's own", null, null, "Choose"))
            {
                Theme.Para("Replaces the texture on the character. To draw your own: save the game's as an image, paint on it in any program, and save. It shows here right away.", Theme.Desc, CW - 28);
                GUILayout.Space(8);
                GUILayout.BeginHorizontal();
                GUI.enabled = Wardrobe.PlayerRig != null;
                Btn("Save as image", _mini, () =>
                {
                    try
                    {
                        var name = Wardrobe.SaveSkinTemplate();
                        if (name != null) { Toast.Show("Saved " + name); Files.Open(Skins.Folder); }
                    }
                    catch (Exception e) { Toast.Error("Couldn't save it: " + e.Message); }
                });
                GUI.enabled = true;
                GUILayout.Space(6);
                Btn("Open skins folder", _miniOutline, () => Files.Open(Skins.Folder));
                GUILayout.FlexibleSpace();
                GUILayout.EndHorizontal();
                GUILayout.Space(8);
                FileList("skin", Skins.List(), o.Skin, "The game's own", n => { o.Skin = n; Outfits.Changed(); });
                EndGroup();
            }

            foreach (var (title, regions) in Regions.Groups)
            {
                Section(title);
                foreach (var r in regions) RegionRow(o, r);
            }

            GUILayout.Space(10);
            bool sure = _confirm == "resetcolours";
            GUILayout.BeginHorizontal();
            GUI.enabled = o.Colours.Values.Any(p => p != null && !p.Plain);
            Btn(sure ? "Really reset every colour?" : "Reset all colours", sure ? Theme.Clashing : _miniOutline, () =>
            {
                if (!sure) { _confirm = "resetcolours"; return; }
                _confirm = null;
                o.Colours.Clear();
                Outfits.Changed();
            });
            GUI.enabled = true;
            if (sure) { GUILayout.Space(8); Btn("Keep them", _mini, () => _confirm = null); }
            GUILayout.FlexibleSpace();
            GUILayout.EndHorizontal();
        }

        private static void RegionRow(Outfit o, Regions.Region r)
        {
            var own = o.Colour(r.Id);
            bool set = own != null && !own.Plain;
            var shown = Regions.PaintOf(o, r);
            bool editing = _region == r.Id;
            var game = Wardrobe.GameColour(o, r);
            var now = shown?.Colour != null ? Theme.Parse(shown.Colour, game) : game;

            GUILayout.BeginVertical(editing ? Theme.RowTightOn : Theme.RowTight);
            GUILayout.BeginHorizontal(GUILayout.Height(34));
            var sw = GUILayoutUtility.GetRect(30, 30, GUILayout.Width(30), GUILayout.Height(30));
            sw.y += 2;
            bool hit = Ui.Hit(sw, out bool hover);
            Theme.Box(sw, now, 6, hover ? new Color(1f, 1f, 1f, 0.6f) : new Color(1f, 1f, 1f, 0.18f));
            void Open() => Later(() => { _region = editing ? null : r.Id; _hex = null; });
            if (hit) Open();
            GUILayout.Space(10);
            const float BtnW = 62f;
            float nameW = 138f, noteW = CW - 28 - 40 - nameW - BtnW - 8;
            Middle(() => GUILayout.Label(r.Name, _rowLabelSmall, GUILayout.Width(nameW)), 34);
            string note = set ? (own.Colour ?? "Game colour") + (own.Finish != Finishes.Game ? ", " + own.Finish : "") + (own.Glow > 0f ? ", glows" : "")
                : shown != null ? "As the " + Regions.Find(r.Follows).Name.ToLowerInvariant() : "As the game";
            Middle(() => GUILayout.Label(note, set ? _mono : _note, GUILayout.Width(noteW)), 34);
            GUILayout.FlexibleSpace();
            Middle(() => Btn(editing ? "Close" : "Edit", editing ? _mini : _miniOutline, Open, GUILayout.Width(BtnW)), 34);
            GUILayout.EndHorizontal();

            if (editing)
            {
                GUILayout.Space(8);
                Theme.Fill(GUILayoutUtility.GetRect(CW - 28, 1), Theme.Divider);
                GUILayout.Space(8);
                ColourSliders("c-" + r.Id, now, v => { o.EditColour(r.Id).Colour = v; Outfits.Changed(); });
                GUILayout.Label("Finish", Theme.Hint);
                GUILayout.Space(2);
                _inGroup = true;
                Segmented(Finishes.All, Finishes.Names, own?.Finish ?? Finishes.Game, v => { Own(o, r).Finish = v; Outfits.Changed(); }, -1f, true);
                GUILayout.Space(8);
                if (!Regions.OnGlasses(r.Id))
                    RangeRow("glow-" + r.Id, "Glow", own?.Glow ?? 0f, 0f, 1f, "0.00", v => Later(() => { Own(o, r).Glow = Mathf.Clamp01(v); Outfits.Changed(); }));
                _inGroup = false;
                GUILayout.BeginHorizontal();
                GUI.enabled = set;
                Btn(r.Follows != null ? "Same as the " + Regions.Find(r.Follows).Name.ToLowerInvariant() : "Back to the game's", _miniOutline, () => { o.Colours.Remove(r.Id); _hex = null; Outfits.Changed(); });
                GUI.enabled = true;
                GUILayout.FlexibleSpace();
                GUILayout.EndHorizontal();
                GUILayout.Space(4);
            }
            GUILayout.EndVertical();
            GUILayout.Space(4);
        }

        /// <summary>A part's own paint, starting from the one it was following so changing its finish doesn't change its colour.</summary>
        private static Paint Own(Outfit o, Regions.Region r)
        {
            var own = o.Colour(r.Id);
            if (own != null && !own.Plain) return own;
            var from = Regions.PaintOf(o, r);
            own = o.EditColour(r.Id);
            if (from != null) { own.Colour = from.Colour; own.Finish = from.Finish; own.Glow = from.Glow; }
            return own;
        }

        private static string _hex, _hsvOf;
        private static Vector3 _hsv;
        private static string _hsvHex;
        private static readonly Texture2D[] _strips = new Texture2D[3];
        private static Vector3 _stripsFor = new Vector3(-1f, 0f, 0f);

        /// <summary>Hue, colour and brightness sliders with a typed colour code, as in GTW Speedrun Tools.</summary>
        private static void ColourSliders(string id, Color now, Action<string> set)
        {
            string hex = Theme.Hex(now);
            if (_hsvOf != id || _hsvHex != hex)
            {
                // a grey has no hue and black no colour: keep the sliders where they were while one of them is dragged
                Color.RGBToHSV(now, out float h, out float s, out float v);
                _hsv = new Vector3(h, s, v);
                _hsvOf = id;
                _hsvHex = hex;
                _hex = null;
            }
            if (Event.current.type == EventType.Repaint) Strips();
            void Set(Vector3 hsv) => Later(() =>
            {
                _hsv = hsv;
                _hsvHex = Theme.Hex(Color.HSVToRGB(hsv.x, hsv.y, hsv.z));
                _hex = null;
                set(_hsvHex);
            });
            void Slider(string label, int i)
            {
                GUILayout.BeginHorizontal(GUILayout.Height(28));
                GUILayout.Label(label, Theme.Hint, GUILayout.Width(80), GUILayout.Height(24));
                Ui.Slider(_hsv[i], n => { var c = _hsv; c[i] = n; Set(c); }, 0.01f, GUILayout.Width(CW - 28 - 84), GUILayout.Height(18));
                if (Event.current.type == EventType.Repaint)
                {
                    var r = GUILayoutUtility.GetLastRect();
                    GUI.DrawTexture(new Rect(r.x + 4, r.y + 11, r.width - 8, 4), _strips[i]);
                }
                GUILayout.EndHorizontal();
                GUILayout.Space(4);
            }
            Slider("Hue", 0);
            Slider("Colour", 1);
            Slider("Brightness", 2);
            GUILayout.BeginHorizontal(GUILayout.Height(34));
            Middle(() => GUILayout.Label("Code", Theme.Hint, GUILayout.Width(80)), 34);
            string shown = _hex ?? hex;
            string typed = shown;
            Middle(() => typed = Ui.Field(shown, _fieldSmall, GUILayout.Width(110)), 34);
            if (typed != shown) _hex = typed;
            if (_hex != null)
            {
                var full = _hex.StartsWith("#") ? _hex : "#" + _hex;
                if (full.Length == 7 && ColorUtility.TryParseHtmlString(full, out _)) { var v = full.ToUpperInvariant(); _hex = null; _hsvOf = null; Later(() => set(v)); }
            }
            GUILayout.Space(8);
            Middle(() => Btn("Copy", _miniOutline, () => { GUIUtility.systemCopyBuffer = hex; Toast.Show("Copied " + hex); }), 34);
            GUILayout.Space(6);
            Middle(() => Btn("Paste", _miniOutline, () =>
            {
                var t = (GUIUtility.systemCopyBuffer ?? "").Trim();
                if (!t.StartsWith("#")) t = "#" + t;
                if (t.Length == 7 && ColorUtility.TryParseHtmlString(t, out _)) { _hsvOf = null; set(t.ToUpperInvariant()); }
                else Toast.Error("There's no colour code on the clipboard");
            }), 34);
            GUILayout.FlexibleSpace();
            GUILayout.EndHorizontal();
            GUILayout.Space(8);
        }

        /// <summary>What each slider would give, drawn under it.</summary>
        private static void Strips()
        {
            if (_stripsFor == _hsv && _strips[0] != null) return;
            _stripsFor = _hsv;
            const int n = 64;
            for (int i = 0; i < 3; i++)
            {
                if (_strips[i] == null) _strips[i] = new Texture2D(n, 1, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave, wrapMode = TextureWrapMode.Clamp };
                for (int x = 0; x < n; x++)
                {
                    float t = x / (n - 1f);
                    _strips[i].SetPixel(x, 0, i == 0 ? Color.HSVToRGB(t, 1f, 1f) : i == 1 ? Color.HSVToRGB(_hsv.x, t, Mathf.Max(_hsv.z, 0.35f)) : Color.HSVToRGB(_hsv.x, _hsv.y, t));
                }
                _strips[i].Apply(false);
            }
        }

        // ---------- Models ----------

        private static void ModelsTab()
        {
            var o = Outfits.Worn;
            WornLine();
            Theme.Para("Put .glb, .gltf, .vrm or .obj files in the models folder, then pick one for the whole character or any part of it.", Theme.Desc, CW);
            GUILayout.Space(8);
            GUILayout.BeginHorizontal();
            Btn("Open models folder", _mini, () => Files.Open(ModelLibrary.Folder));
            GUILayout.FlexibleSpace();
            GUILayout.EndHorizontal();
            GUILayout.Space(10);
            Slot(o, Slots.Character);
            Section("PARTS");
            foreach (var slot in Slots.Parts) Slot(o, slot);
        }

        private static void Slot(Outfit o, string slot)
        {
            var look = o.PeekPart(slot);
            var asset = look.UsesModel ? ModelLibrary.Peek(look.Model) : null;
            string line = look.Show == Shows.Hidden ? "Hidden" : look.Show == Shows.Always ? "Always on" : look.Show == Shows.Model ? look.Model ?? "No model picked yet"
                : slot == Slots.Back ? "Nothing" : slot == Slots.Hat ? "Only the ones the game gives you" : slot == Slots.Glasses ? "Only in the levels that have them" : "As the game";
            string id = "slot-" + slot;
            if (!BeginGroup(id, Slots.Name(slot), line, null, null, "Change")) return;

            PartLook Edit() => o.Part(slot);
            var values = new List<string> { Shows.Game, Shows.Hidden, Shows.Model };
            var names = new List<string> { slot == Slots.Back ? "Nothing" : "As the game", "Hidden", "A model" };
            if (slot == Slots.Back) { values.RemoveAt(1); names.RemoveAt(1); }
            if (slot == Slots.Glasses) { values.Insert(1, Shows.Always); names.Insert(1, "Always on"); }
            Segmented(values.ToArray(), names.ToArray(), look.Show, v => { Edit().Show = v; Outfits.Changed(); }, -1f, true);
            GUILayout.Space(8);
            if (look.Show == Shows.Model)
            {
                FileList(id, ModelLibrary.List(), look.Model, null, n => { var p = Edit(); if (p.Model != n) { p.Model = n; p.Size = 1f; p.Move = p.Turn = default; _edits.Clear(); } Outfits.Changed(); });
                if (asset != null) ModelNote(slot, asset);
                if (look.UsesModel && (asset == null || asset.State != ModelAsset.Stage.Failed))
                {
                    if (slot == Slots.Character && asset?.State == ModelAsset.Stage.Ready && asset.Data.Person)
                        SwitchRow("Fit to the skates", "Stretches its arms and legs so hands and feet stay where the game's are", look.Fit, v => { Edit().Fit = v; Outfits.Changed(); });
                    Place(id, look, Edit);
                }
            }
            EndGroup();
        }

        private static void ModelNote(string slot, ModelAsset a)
        {
            string text = a.State == ModelAsset.Stage.Loading ? "Loading…" : a.State == ModelAsset.Stage.Failed ? "Couldn't load it: " + a.Error
                : (slot != Slots.Character ? "" : a.Data.Person ? "Has a skeleton, so it moves with you. " : "No skeleton that this mod knows, so it's shown as one stiff piece, in place of you and your gear. ")
                  + (a.Triangles > 150000 ? $"{a.Triangles:N0} triangles: that much detail may cost frame rate." : "");
            if (text.Length == 0) return;
            GUILayout.Space(4);
            Theme.Para(text, a.State == ModelAsset.Stage.Failed ? Warning : Theme.Desc, CW - 28);
            GUILayout.Space(8);
        }

        private static GUIStyle _warning;
        private static GUIStyle Warning
        {
            get
            {
                if (_warning == null || _warning.font != Theme.Desc.font) _warning = new GUIStyle(Theme.Desc) { normal = { textColor = Theme.Bad } };
                return _warning;
            }
        }

        private static readonly string[] MoveNames = { "Left / right", "Down / up", "Back / forward" }, TurnNames = { "Tilt", "Turn", "Lean" };

        /// <summary>Size, place, angle and tint of a model.</summary>
        private static void Place(string id, PartLook look, Func<PartLook> edit)
        {
            void Change(Action<PartLook> a) => Later(() => { a(edit()); Outfits.Changed(); });
            RangeRow(id + "size", "Size", look.Size, 0.1f, 3f, "0.00", v => Change(p => p.Size = Mathf.Clamp(v, 0.01f, 100f)), () => { edit().Size = 1f; _edits.Remove(id + "size"); Outfits.Changed(); }, 1f);
            for (int i = 0; i < 3; i++)
            {
                int k = i;
                RangeRow(id + "m" + k, MoveNames[k], ((Vector3)look.Move)[k], -5f, 5f, "0.00", v => Change(p => { Vector3 m = p.Move; m[k] = v; p.Move = m; }),
                    () => { Vector3 m = edit().Move; m[k] = 0f; edit().Move = m; _edits.Remove(id + "m" + k); Outfits.Changed(); }, 0f);
            }
            for (int i = 0; i < 3; i++)
            {
                int k = i;
                RangeRow(id + "t" + k, TurnNames[k], ((Vector3)look.Turn)[k], -180f, 180f, "0", v => Change(p => { Vector3 m = p.Turn; m[k] = v; p.Turn = m; }),
                    () => { Vector3 m = edit().Turn; m[k] = 0f; edit().Turn = m; _edits.Remove(id + "t" + k); Outfits.Changed(); }, 0f);
            }
            SwitchRow("Tint", look.Tint == null ? "The model's own colours" : "Its colours are mixed with this one", look.Tint != null, v => { edit().Tint = v ? "#FFFFFF" : null; Outfits.Changed(); });
            if (look.Tint != null) ColourSliders(id + "tint", Theme.Parse(look.Tint, Color.white), v => { edit().Tint = v; Outfits.Changed(); });
        }

        /// <summary>The files of a folder as buttons, the chosen one filled.</summary>
        private static void FileList(string id, List<string> files, string current, string none, Action<string> pick)
        {
            if (Event.current.type == EventType.Layout) _lists[id] = files.ToList(); // the same rows for every event of a frame
            if (!_lists.TryGetValue(id, out var shown)) shown = files;
            void Row(string text, string value)
            {
                Btn(text, value == current ? _fileOn : _miniLeft, () => pick(value), GUILayout.Width(CW - 28));
                GUILayout.Space(4);
            }
            if (_fileOn == null || _fileOn.font != _miniOn.font) _fileOn = new GUIStyle(_miniOn) { alignment = TextAnchor.MiddleLeft, padding = new RectOffset(10, 6, 0, 0) };
            if (none != null) Row(none, null);
            foreach (var f in shown) Row(f, f);
            if (current != null && !shown.Contains(current)) { Theme.Para($"{current} isn't in the folder any more.", Warning, CW - 28); GUILayout.Space(4); }
            else if (shown.Count == 0 && none == null) { Theme.Para("The models folder is empty.", _line, CW - 28); GUILayout.Space(4); }
        }

        private static readonly Dictionary<string, List<string>> _lists = new Dictionary<string, List<string>>();
        private static GUIStyle _fileOn;

        // ---------- Binds ----------

        private static string _capturing;

        private static string _hintFor; // the action whose bind is being set, as of this frame's layout
        private static GUIStyle _bindBtn, _bindListen, _bindName, _bindHead;

        private static readonly (string title, string[] ids)[] BindGroups =
        {
            ("MENU AND OUTFITS", Actions.All),
        };

        private static void BindsTab()
        {
            var s = Store.Settings;
            if (_bindBtn == null || _bindBtn.font != _mini.font)
            {
                _bindBtn = new GUIStyle(_mini) { fixedHeight = 26, fontSize = 12 };
                _bindListen = new GUIStyle(_miniListen) { fixedHeight = 26, fontSize = 12 };
                _bindName = new GUIStyle(_rowLabelSmall) { fixedHeight = 26, fontSize = 13 };
                _bindHead = new GUIStyle(Theme.Caps) { wordWrap = false, clipping = TextClipping.Clip };
            }
            // the hint row appears under the action being bound; decided once per frame so every event has the same controls
            if (Event.current.type == EventType.Layout) _hintFor = Capture.Active && _capturing != null ? _capturing.Substring(0, _capturing.IndexOf(':')) : null;

            float inner = CW - Theme.RowTight.padding.left - Theme.RowTight.padding.right;
            bool narrow = inner < 520f;
            float nameW = narrow ? 0f : Mathf.Min(190f, inner * 0.34f);
            const float Gap = 6f;
            float col = Mathf.Floor((inner - nameW - (narrow ? 0f : Gap) - Gap * 2) / 3f);

            // binds used by more than one action
            var all = Actions.All.SelectMany(a => s.Bind(a).All().Where(b => !b.Empty).Select(b => (a, b.ToString()))).ToList();
            var twice = new HashSet<string>(all.GroupBy(x => x.Item2).Where(g => g.Select(x => x.a).Distinct().Count() > 1).Select(g => g.Key));

            var groups = BindGroups.ToList();
            var rest = Actions.All.Where(a => !BindGroups.Any(g => g.ids.Contains(a))).ToArray();
            if (rest.Length > 0) groups.Add(("OTHER", rest));

            for (int gi = 0; gi < groups.Count; gi++)
            {
                var (title, ids) = groups[gi];
                if (gi > 0) GUILayout.Space(8);
                GUILayout.BeginVertical(Theme.RowTight);
                // the group's title, with the column names beside the first one
                GUILayout.BeginHorizontal(GUILayout.Height(20));
                if (narrow) GUILayout.Label(title, _bindHead);
                else
                {
                    GUILayout.Label(title, _bindHead, GUILayout.Width(nameW));
                    GUILayout.Space(Gap);
                    if (gi == 0)
                    {
                        GUILayout.Label("KEY", _bindHead, GUILayout.Width(col)); GUILayout.Space(Gap);
                        GUILayout.Label("SECOND KEY", _bindHead, GUILayout.Width(col)); GUILayout.Space(Gap);
                        GUILayout.Label("CONTROLLER", _bindHead, GUILayout.Width(col));
                    }
                }
                GUILayout.FlexibleSpace();
                GUILayout.EndHorizontal();
                GUILayout.Space(2);

                foreach (var id in ids)
                {
                    var ab = s.Bind(id);
                    if (narrow) GUILayout.Label(Actions.Name(id), _bindName, GUILayout.Width(inner));
                    GUILayout.BeginHorizontal(GUILayout.Height(28));
                    if (!narrow) { GUILayout.Label(Actions.Name(id), _bindName, GUILayout.Width(nameW)); GUILayout.Space(Gap); }
                    BindButton(id + ":k", ab.Key, false, b => ab.Key = b, col, twice);
                    GUILayout.Space(Gap);
                    BindButton(id + ":a", ab.AltKey, false, b => ab.AltKey = b, col, twice);
                    GUILayout.Space(Gap);
                    BindButton(id + ":p", ab.Pad, true, b => ab.Pad = b, col, twice);
                    GUILayout.FlexibleSpace();
                    GUILayout.EndHorizontal();
                    if (_hintFor == id)
                        Theme.Para(Capture.Pad ? "Press a button. Delete leaves it unbound, Esc cancels."
                            : "Press a key (Shift, Ctrl or Alt alone work too). Delete leaves it unbound, Esc cancels.", Theme.Small, inner);
                    GUILayout.Space(2);
                }
                GUILayout.EndVertical();
            }

            GUILayout.Space(10);
            if (twice.Count > 0) { Theme.Para("⚠ marks a bind that more than one action uses: pressing it does both.", Theme.Small, CW); GUILayout.Space(6); }
            bool sure = _confirm == "resetbinds";
            GUILayout.BeginHorizontal();
            Btn(sure ? "Really reset every bind?" : "Reset all binds to defaults", sure ? Theme.Clashing : _miniOutline, () =>
            {
                if (!sure) { _confirm = "resetbinds"; return; }
                _confirm = null;
                s.Binds.Clear();
                s.Fill();
                Store.Mark();
                Toast.Show("Binds reset");
            });
            if (sure) { GUILayout.Space(8); Btn("Keep them", _mini, () => _confirm = null); }
            GUILayout.FlexibleSpace();
            GUILayout.EndHorizontal();
        }

        private static void BindButton(string slot, Bind current, bool pad, Action<Bind> set, float width, HashSet<string> twice)
        {
            bool listening = _capturing == slot && Capture.Active;
            string text = listening ? (pad ? "Press a button…" : "Press a key…") : current.Empty ? "—" : current.ToString();
            if (!listening && !current.Empty && twice.Contains(current.ToString())) text = "⚠ " + text;
            Ui.Button(text, listening ? _bindListen : _bindBtn, () =>
            {
                if (listening) { Capture.Cancel(); _capturing = null; return; }
                _capturing = slot;
                Capture.Start(pad, b => { _capturing = null; set(b); Store.Mark(); });
            }, GUILayout.Width(width));
        }

        // ---------- Settings ----------

        private static float _zoomDraft = float.NaN;

        private static void SettingsTab()
        {
            var s = Store.Settings;
            // a size being dragged applies when the mouse is let go: resizing under the cursor moves the slider away from it
            if (!float.IsNaN(_zoomDraft) && !Input.GetMouseButton(0))
            {
                float z = _zoomDraft;
                Later(() => { _zoomDraft = float.NaN; Zoom = z; Store.Mark(); });
            }
            if (BeginGroup("window", "Menu window"))
            {
                if (!Docked)
                {
                    Theme.Para("Drag the title bar to move it and the corner to resize it; double-click the title bar to put it back.", Theme.Desc, CW - 28);
                    GUILayout.Space(8);
                }
                Segmented(new[] { "right", "left", "float" }, new[] { "Docked right", "Docked left", "Floating" }, Docked ? s.MenuDock : "float", v =>
                {
                    s.MenuDock = v;
                    if (v != "float") s.MenuDockWidth = DefaultDockW;
                    _scroll = Vector2.zero;
                    Store.Mark();
                });
                GUILayout.Space(10);
                RangeRow("zoom", "Text size", float.IsNaN(_zoomDraft) ? Zoom : _zoomDraft, LowZoom, Mathf.Max(LowZoom + 0.1f, Mathf.Min(1.6f, MaxZoom)), "0.00",
                    v => { if (Input.GetMouseButton(0)) _zoomDraft = v; else { Zoom = v; Store.Mark(); } },
                    () => { _zoomDraft = float.NaN; Zoom = Docked ? DockDefaultZoom : 1f; Store.Mark(); _edits.Remove("zoom"); }, Docked ? DockDefaultZoom : 1f);
                EndGroup();
            }
            SwitchRow("Pause the game while the menu is open", null, s.PauseWithMenu, v => { s.PauseWithMenu = v; Store.Mark(); });
            SwitchRow("Look around the character", "While the menu is open: drag outside it (or use the right stick) to turn, wheel to come closer", s.ViewCamera, v => { s.ViewCamera = v; Store.Mark(); });
            if (BeginGroup("files", "Files"))
            {
                Theme.Para("Outfits: " + Outfits.FilePath, Theme.Small, CW - 28);
                Theme.Para("Skin images: " + Skins.Folder, Theme.Small, CW - 28);
                Theme.Para("Models: " + ModelLibrary.Folder, Theme.Small, CW - 28);
                Theme.Para("Settings and binds: " + Store.SettingsFile, Theme.Small, CW - 28);
                GUILayout.Space(8);
                GUILayout.BeginHorizontal();
                Btn("Open the folder", Theme.BtnSmall, () => Files.Open(Store.Root));
                GUILayout.FlexibleSpace();
                GUILayout.EndHorizontal();
                EndGroup();
            }
        }
    }
}
