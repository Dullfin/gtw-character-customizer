using System;
using System.Collections.Generic;
using System.IO;
using BepInEx;
using CharacterCustomizer.UI;
using Newtonsoft.Json;
using Newtonsoft.Json.Converters;
using UnityEngine;

namespace CharacterCustomizer
{
    /// <summary>Everything the mod's keys and buttons can do.</summary>
    internal static class Actions
    {
        public const string Menu = "menu", Toggle = "toggle", Next = "next", Previous = "previous";

        /// <summary>In the order the binds table lists them.</summary>
        public static readonly string[] All = { Menu, Toggle, Next, Previous };

        public static string Name(string id)
        {
            switch (id)
            {
                case Menu: return "Open / close this menu";
                case Toggle: return "Outfit on / off";
                case Next: return "Next outfit";
                case Previous: return "Previous outfit";
                default: return id;
            }
        }

        /// <summary>F3 is free next to Speedrun Tools (F1) and the Practice Mod (Tab); the rest start unbound.</summary>
        public static ActionBinds Default(string id) => id == Menu ? ActionBinds.Of(KeyCode.F3) : new ActionBinds();
    }

    /// <summary>An action's binds: a key, a second key, and a controller button (each may be a chord).</summary>
    public class ActionBinds
    {
        public Bind Key = new Bind();
        public Bind AltKey = new Bind();
        public Bind Pad = new Bind();

        public static ActionBinds Of(KeyCode key) => new ActionBinds { Key = Bind.Of(key) };

        public IEnumerable<Bind> All() { yield return Key; yield return AltKey; yield return Pad; }

        public bool Pressed() => Key.Pressed() | AltKey.Pressed() | Pad.Pressed();
    }

    public class Settings
    {
        public int Version = 1;
        public Dictionary<string, ActionBinds> Binds = new Dictionary<string, ActionBinds>();

        /// <summary>Off: the character looks as the game made it, whatever the outfits say.</summary>
        public bool On = true;

        // the menu window: top-left as a fraction of the screen (-1: centred), size multiplier, height in board units
        public bool PauseWithMenu = true;
        /// <summary>While the menu is open the camera circles the character.</summary>
        public bool ViewCamera = true;
        /// <summary>"right" / "left": a full-height panel on that side; "float": a movable window.</summary>
        public string MenuDock = "right";
        /// <summary>The docked panel's width in board units.</summary>
        public float MenuDockWidth = 460f;
        /// <summary>The docked panel's size multiplier (the floating window has MenuZoom).</summary>
        public float MenuPanelZoom = 0.8f;
        public float MenuX = -1f, MenuY = -1f, MenuZoom = 1f, MenuHeight = 717f;
        public string MenuTab = "outfits";

        public ActionBinds Bind(string action)
        {
            if (!Binds.TryGetValue(action, out var b) || b == null) Binds[action] = b = Actions.Default(action);
            b.Key ??= new Bind(); b.AltKey ??= new Bind(); b.Pad ??= new Bind();
            return b;
        }

        public void Fill()
        {
            Binds ??= new Dictionary<string, ActionBinds>();
            foreach (var a in Actions.All) Bind(a);
        }
    }

    /// <summary>The settings file, <c>BepInEx/config/GTWCharacterCustomizer/settings.json</c>, saved half a second after a change.</summary>
    internal static class Store
    {
        public static string Root => Path.Combine(Paths.ConfigPath, "GTWCharacterCustomizer");
        public static string SettingsFile => Path.Combine(Root, "settings.json");

        public static Settings Settings = new Settings();

        internal static readonly JsonSerializerSettings Json = new JsonSerializerSettings
        {
            Formatting = Formatting.Indented,
            ObjectCreationHandling = ObjectCreationHandling.Replace,
            NullValueHandling = NullValueHandling.Ignore,
            Converters = { new StringEnumConverter() },
        };

        private static bool _dirty;
        private static float _nextWrite;

        public static void Load()
        {
            try
            {
                if (File.Exists(SettingsFile)) Settings = JsonConvert.DeserializeObject<Settings>(File.ReadAllText(SettingsFile), Json) ?? new Settings();
            }
            catch (Exception e)
            {
                Plugin.Log.LogError("Could not read settings.json, using defaults: " + e.Message);
                try { File.Copy(SettingsFile, SettingsFile + ".damaged", true); } catch { }
                Settings = new Settings();
            }
            Settings.Fill();
        }

        public static void Mark() => _dirty = true;

        public static void Tick(float now)
        {
            if (!_dirty || now < _nextWrite) return;
            _nextWrite = now + 0.5f;
            Save();
        }

        public static void Flush() { if (_dirty) Save(); }

        public static void Save()
        {
            _dirty = false;
            try
            {
                Directory.CreateDirectory(Root);
                SafeFile.Write(SettingsFile, JsonConvert.SerializeObject(Settings, Json));
            }
            catch (Exception e) { Plugin.Log.LogError("Could not save settings: " + e.Message); }
        }
    }

    /// <summary>Writes through a temporary file, so a crash mid-write never leaves half a file behind.</summary>
    internal static class SafeFile
    {
        public static void Write(string path, string text, string backup = null)
        {
            string tmp = path + ".tmp";
            File.WriteAllText(tmp, text, new System.Text.UTF8Encoding(false));
            if (File.Exists(path)) File.Replace(tmp, path, backup);
            else File.Move(tmp, path);
        }
    }
}
