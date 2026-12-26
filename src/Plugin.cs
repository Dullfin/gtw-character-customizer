using System;
using BepInEx;
using BepInEx.Logging;
using CharacterCustomizer.Look;
using CharacterCustomizer.UI;
using HarmonyLib;
using UnityEngine;

namespace CharacterCustomizer
{
    [BepInPlugin(Guid, "Character Customizer", Version)]
    public class Plugin : BaseUnityPlugin
    {
        public const string Guid = "com.Dullfin.CharacterCustomizer";
        public const string Version = "1.0.0";

        internal static ManualLogSource Log;

        private void Awake()
        {
            Log = Logger;
            Store.Load();
            Outfits.Load();
            Wardrobe.Start();

            var host = new GameObject("GTWCharacterCustomizer") { hideFlags = HideFlags.HideAndDontSave };
            DontDestroyOnLoad(host);
            host.AddComponent<Runner>();
            host.AddComponent<LateRunner>();

            var harmony = new Harmony(Guid);
            try { harmony.PatchAll(typeof(Plugin).Assembly); }
            catch (Exception e) { Log.LogError("Patching failed (some features won't work): " + e); }

            Log.LogInfo($"Character Customizer {Version} loaded: {Outfits.All.Count} outfit{(Outfits.All.Count == 1 ? "" : "s")}, wearing \"{Outfits.Worn.Name}\"{(Store.Settings.On ? "" : " (off)")}. " +
                        $"{Store.Settings.Bind(Actions.Menu).Key} opens the menu.");
        }
    }

    /// <summary>
    /// Dresses the character and places the camera after everything else in the frame, or models would trail a frame
    /// behind the game's animation.
    /// </summary>
    [DefaultExecutionOrder(31000)]
    internal sealed class LateRunner : MonoBehaviour
    {
        private void LateUpdate()
        {
            try { Wardrobe.LateUpdate(); }
            catch (Exception e) { Plugin.Log.LogError(e); }
            try { ViewCamera.LateUpdate(); }
            catch (Exception e) { Plugin.Log.LogError(e); }
        }
    }

    /// <summary>Runs the keys and draws the menu.</summary>
    internal sealed class Runner : MonoBehaviour
    {
        private bool _cursorTaken, _oldVisible;
        private CursorLockMode _oldLock;

        private void Update()
        {
            try
            {
                bool wasCapturing = Capture.Active; // the key that ends a rebind mustn't also do its usual job
                Ui.UpdateInput(Menu.Open);
                Capture.Update();
                Bind.Track();
                if (!wasCapturing && !Capture.Active)
                {
                    Menu.UpdateKeys();
                    Hotkeys();
                }

                GameHooks.BlockGameInput = Menu.Open || Time.frameCount <= Menu.EscClosedAt + 1;
                GameHooks.SyncPadMode(GameHooks.BlockGameInput, Ui.PadMode);
                PauseGameUi(GameHooks.BlockGameInput);
                Pause.Update(Menu.Open, Store.Settings.PauseWithMenu);
                Menu.Wheel();
                Store.Tick(Time.unscaledTime);
                Outfits.Tick(Time.unscaledTime);
            }
            catch (Exception e) { Plugin.Log.LogError(e); }
        }

        private static void Hotkeys()
        {
            if (Menu.Open || GUIUtility.keyboardControl != 0) return;
            var s = Store.Settings;
            if (s.Bind(Actions.Toggle).Pressed()) Toggle();
            if (s.Bind(Actions.Next).Pressed()) { s.On = true; Outfits.Step(1); Store.Mark(); }
            if (s.Bind(Actions.Previous).Pressed()) { s.On = true; Outfits.Step(-1); Store.Mark(); }
        }

        public static void Toggle()
        {
            var s = Store.Settings;
            s.On = !s.On;
            Store.Mark();
            Outfits.Redraw();
            Toast.Show(s.On ? "Wearing " + Outfits.Worn.Name : "Outfit off");
        }

        private void LateUpdate()
        {
            // the game locks the cursor while playing; free it while the menu needs the mouse
            if (Menu.Open)
            {
                if (!_cursorTaken) { _oldLock = Cursor.lockState; _oldVisible = Cursor.visible; _cursorTaken = true; }
                if (Ui.PadMode) Cursor.visible = false;
                else { Cursor.lockState = CursorLockMode.None; Cursor.visible = true; }
            }
            else if (_cursorTaken)
            {
                Cursor.lockState = _oldLock;
                Cursor.visible = _oldVisible;
                _cursorTaken = false;
            }
        }

        private void OnGUI()
        {
            if (!Menu.Open && !Toast.Showing) return;
            try
            {
                Theme.Ensure();
                var old = GUI.skin;
                GUI.skin = Theme.Skin;
                GUI.depth = -109; // above GTW Speedrun Tools' overlays (-100)
                Menu.Draw();
                Toast.Draw();
                GUI.skin = old;
            }
            catch (Exception e) { Plugin.Log.LogError(e); }
        }

        private void OnApplicationQuit()
        {
            Store.Flush();
            Outfits.Flush();
        }

        private static UnityEngine.EventSystems.EventSystem _pausedUi;

        /// <summary>Runs <paramref name="a"/> with the game's UI switched back on (closing its menu needs EventSystem.current).</summary>
        public static void WithGameUi(Action a)
        {
            var es = _pausedUi;
            if (es != null) es.enabled = true;
            try { a(); }
            finally { if (es != null && ReferenceEquals(_pausedUi, es)) es.enabled = false; }
        }

        /// <summary>Clicks on the menu would also land on the game's menus underneath; its UI is off meanwhile.</summary>
        private static void PauseGameUi(bool pause)
        {
            if (pause)
            {
                var es = UnityEngine.EventSystems.EventSystem.current;
                if (es != null && es.enabled) { es.enabled = false; _pausedUi = es; }
            }
            else if (!ReferenceEquals(_pausedUi, null))
            {
                if (_pausedUi != null) _pausedUi.enabled = true;
                _pausedUi = null;
            }
        }
    }
}
