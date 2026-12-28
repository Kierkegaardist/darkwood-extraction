using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using BepInEx.Configuration;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Presentation
{
    using MainMenu = global::MainMenu;

    internal enum ModKey
    {
        Wheel, Case, Help, Adrenaline, ThirdEye, Scream,
        Deploy, Build, Team,
        Turn, TurnLeft, TurnRight, Copy, Scrap, Repair, WholeHouse,
        Diagnostics
    }

    /// <summary>The keys of the mod, two for each action, as the player set them. They live in the BepInEx config file.</summary>
    internal static class ModKeys
    {
        internal const int Slots = 2;
        internal const string Unbound = "---";

        [Flags]
        private enum Place
        {
            Raid = 1, Home = 2, Builder = 4, Everywhere = 7
        }

        internal sealed class Binding
        {
            internal ModKey Key;
            internal string Section;
            internal string Label;
            /// <summary>The buttons of a controller. They are fixed.</summary>
            internal Func<string> Pad;
            internal readonly KeyCode[] Defaults = new KeyCode[Slots];
            internal readonly KeyCode[] Now = new KeyCode[Slots];
            internal readonly ConfigEntry<KeyCode>[] Stored = new ConfigEntry<KeyCode>[Slots];
            internal int Where;
        }

        private static readonly Dictionary<ModKey, Binding> Bindings = new Dictionary<ModKey, Binding>();
        private static readonly List<ConfigEntry<bool>> Switches = new List<ConfigEntry<bool>>();
        private static readonly KeyCode[] Bindable = ((KeyCode[])Enum.GetValues(typeof(KeyCode))).Distinct()
            .Where(key => key > KeyCode.None && key <= KeyCode.Mouse6 && key != KeyCode.Escape && key != KeyCode.Mouse0 && key != KeyCode.Mouse1).ToArray();
        private static ConfigFile _file;

        /// <summary>Goes up with every change, for labels that are only written once.</summary>
        internal static int Version { get; private set; }

        internal static ConfigEntry<bool> ShowCompass { get; private set; }
        internal static ConfigEntry<bool> ShowNotice { get; private set; }
        internal static ConfigEntry<bool> ShowMarks { get; private set; }
        internal static ConfigEntry<bool> ShowHint { get; private set; }

        internal static IEnumerable<Binding> All
        {
            get { return Bindings.Values; }
        }

        static ModKeys()
        {
            const string raid = "Raid", home = "Hideout", builder = "Build mode", other = "Other";
            Add(ModKey.Wheel, raid, "Command wheel", Place.Raid, KeyCode.Mouse3, KeyCode.Mouse4, () => PadChords.OrdersLabel);
            Add(ModKey.Case, raid, "Secure case", Place.Raid | Place.Home, KeyCode.V, KeyCode.None, () => RaidPresentationController.SecureCasePadLabel);
            Add(ModKey.Help, raid, "Bandage / Clean", Place.Raid | Place.Home, KeyCode.E, KeyCode.None, () => CleanInput.PadLabel);
            Add(ModKey.Adrenaline, raid, "Adrenaline Surge", Place.Raid, KeyCode.Z, KeyCode.None, null);
            Add(ModKey.ThirdEye, raid, "Third Eye", Place.Raid, KeyCode.X, KeyCode.None, null);
            Add(ModKey.Scream, raid, "Dread Scream", Place.Raid, KeyCode.C, KeyCode.None, null);
            Add(ModKey.Deploy, home, "Deploy", Place.Home, KeyCode.M, KeyCode.None, () => PadChords.OrdersLabel);
            Add(ModKey.Build, home, "Build mode", Place.Home | Place.Builder, KeyCode.B, KeyCode.None, () => PadChords.HoldLabel);
            Add(ModKey.Team, home, "Team", Place.Home, KeyCode.T, KeyCode.None, () => PadChords.PickLabel);
            Add(ModKey.Turn, builder, "Rotate", Place.Builder, KeyCode.R, KeyCode.None, () => "RB");
            Add(ModKey.TurnLeft, builder, "Rotate 15 left", Place.Builder, KeyCode.Q, KeyCode.None, null);
            Add(ModKey.TurnRight, builder, "Rotate 15 right", Place.Builder, KeyCode.E, KeyCode.None, null);
            Add(ModKey.Copy, builder, "Copy", Place.Builder, KeyCode.C, KeyCode.None, () => "Y");
            Add(ModKey.Scrap, builder, "Scrap / Reset", Place.Builder, KeyCode.X, KeyCode.Delete, () => "X");
            Add(ModKey.Repair, builder, "Repair / Own bed", Place.Builder, KeyCode.F, KeyCode.None, () => "RB");
            Add(ModKey.WholeHouse, builder, "Whole house", Place.Builder, KeyCode.Space, KeyCode.None, null);
            Add(ModKey.Diagnostics, other, "Diagnostics", Place.Everywhere, KeyCode.F9, KeyCode.None, null);
        }

        private static void Add(ModKey key, string section, string label, Place where, KeyCode first, KeyCode second, Func<string> pad)
        {
            Binding one = new Binding { Key = key, Section = section, Label = label, Where = (int)where, Pad = pad };
            one.Defaults[0] = one.Now[0] = first;
            one.Defaults[1] = one.Now[1] = second;
            Bindings[key] = one;
        }

        internal static void Load(ConfigFile file)
        {
            _file = file;
            foreach (Binding one in Bindings.Values)
            {
                for (int slot = 0; slot < Slots; slot++)
                {
                    one.Stored[slot] = file.Bind("Keys", one.Key + (slot == 0 ? string.Empty : "2"), one.Defaults[slot], one.Label);
                    KeyCode key = one.Stored[slot].Value;
                    one.Now[slot] = key == KeyCode.None || Bindable.Contains(key) ? key : one.Defaults[slot];
                }
            }

            ShowCompass = Switch("Compass");
            ShowNotice = Switch("Territory notice");
            ShowMarks = Switch("Squad marks");
            ShowHint = Switch("Command hint");
            Version++;
        }

        private static ConfigEntry<bool> Switch(string name)
        {
            ConfigEntry<bool> one = _file.Bind("Display", name, true, name);
            Switches.Add(one);
            return one;
        }

        internal static bool IsOn(ConfigEntry<bool> one)
        {
            return one == null || one.Value;
        }

        // ---- Asking ----

        internal static bool Down(ModKey key)
        {
            return !ModSettingsPage.IsAssigning && Bindings[key].Now.Any(IsDown);
        }

        internal static bool Held(ModKey key)
        {
            return !ModSettingsPage.IsAssigning && Bindings[key].Now.Any(IsHeld);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool IsDown(KeyCode key)
        {
            return key != KeyCode.None && Input.GetKeyDown(key);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool IsHeld(KeyCode key)
        {
            return key != KeyCode.None && Input.GetKey(key);
        }

        /// <summary>Whatever the player presses in this frame that a key can be set to.</summary>
        internal static KeyCode Pressed()
        {
            return Bindable.FirstOrDefault(IsDown);
        }

        // ---- Names ----

        internal static string NameOf(KeyCode key)
        {
            if (key == KeyCode.None)
                return Unbound;
            if (key >= KeyCode.Mouse0 && key <= KeyCode.Mouse6)
                return "MOUSE " + (key - KeyCode.Mouse0 + 1);
            if (key >= KeyCode.Alpha0 && key <= KeyCode.Alpha9)
                return ((int)(key - KeyCode.Alpha0)).ToString();
            string name = key.ToString().Replace("Keypad", "Num").Replace("Control", "Ctrl").Replace("BackQuote", "`").Replace("Return", "Enter");
            return Regex.Replace(name, "(?<=[a-z])(?=[A-Z0-9])", " ").ToUpperInvariant();
        }

        /// <summary>For hints: the key, or both.</summary>
        internal static string Label(ModKey key)
        {
            List<string> names = Bindings[key].Now.Where(one => one != KeyCode.None).Select(NameOf).ToList();
            if (names.Count == 0)
                return Unbound;
            if (names.Count == 2 && names.All(name => name.StartsWith("MOUSE ", StringComparison.Ordinal)))
                return names[0] + "/" + names[1].Substring(6);
            return string.Join("/", names.ToArray());
        }

        /// <summary>For the smallest places.</summary>
        internal static string Short(ModKey key)
        {
            KeyCode first = Bindings[key].Now.FirstOrDefault(one => one != KeyCode.None);
            string name = NameOf(first).Replace("MOUSE ", "M");
            return name.Length <= 4 ? name : new string(name.Split(' ').SelectMany(word => word.Take(name.IndexOf(' ') < 0 ? 4 : 2)).ToArray());
        }

        /// <summary>The key alone in brackets. The first one is enough here.</summary>
        internal static string Tag(ModKey key)
        {
            return "[" + NameOf(Bindings[key].Now.FirstOrDefault(one => one != KeyCode.None)) + "]";
        }

        /// <summary>A key of the game itself, as set on its own page.</summary>
        internal static string NativeTag(string action, string fallback)
        {
            string name = null;
            if (MainMenu.Instance != null && MainMenu.Instance.ControlsMenu != null && MainMenu.Instance.ControlsMenu.loadedMaps)
                name = MainMenu.Instance.ControlsMenu.getButtonName(action);
            return "[" + (string.IsNullOrEmpty(name) ? fallback : name.ToUpperInvariant()) + "]";
        }

        /// <summary>Texts of the build mode name the default keys. This puts in the real ones.</summary>
        internal static string Builder(string text)
        {
            return string.IsNullOrEmpty(text) ? text : Regex.Replace(text, @"\[(R|Q/E|C|X|F|SPACE)\]", found =>
            {
                switch (found.Groups[1].Value)
                {
                    case "R": return Tag(ModKey.Turn);
                    case "Q/E": return "[" + Tag(ModKey.TurnLeft).Trim('[', ']') + "/" + Tag(ModKey.TurnRight).Trim('[', ']') + "]";
                    case "C": return Tag(ModKey.Copy);
                    case "X": return Tag(ModKey.Scrap);
                    case "F": return Tag(ModKey.Repair);
                    default: return Tag(ModKey.WholeHouse);
                }
            });
        }

        /// <summary>The same for texts about the active skills.</summary>
        internal static string Skills(string text)
        {
            return string.IsNullOrEmpty(text) ? text : Regex.Replace(text, @"\[(Z|X|C)\]", found =>
                Tag(found.Groups[1].Value == "Z" ? ModKey.Adrenaline : found.Groups[1].Value == "X" ? ModKey.ThirdEye : ModKey.Scream));
        }

        // ---- Changing ----

        /// <summary>Where the key already does something else, that action gets the old key in exchange.</summary>
        internal static void Set(ModKey key, int slot, KeyCode to)
        {
            Binding mine = Bindings[key];
            KeyCode old = mine.Now[slot];
            if (to == old)
                return;
            if (to != KeyCode.None)
            {
                foreach (Binding other in Bindings.Values.Where(one => (one.Where & mine.Where) != 0))
                {
                    for (int i = 0; i < Slots; i++)
                    {
                        if (other.Now[i] == to && (other != mine || i != slot))
                            Store(other, i, old);
                    }
                }
            }

            Store(mine, slot, to);
            Version++;
        }

        private static void Store(Binding one, int slot, KeyCode to)
        {
            one.Now[slot] = to;
            if (one.Stored[slot] != null)
                one.Stored[slot].Value = to;
        }

        internal static void Reset()
        {
            foreach (Binding one in Bindings.Values)
            {
                for (int slot = 0; slot < Slots; slot++)
                    Store(one, slot, one.Defaults[slot]);
            }

            foreach (ConfigEntry<bool> one in Switches)
                one.Value = true;
            Version++;
        }

        /// <summary>
        /// What the game itself does with this key, or nothing. The build mode takes all keys for itself, and what the
        /// mod shares with the game by default gets along with it.
        /// </summary>
        internal static string ClashOf(Binding one, int slot)
        {
            KeyCode key = one.Now[slot];
            global::ControlsMenu menu = MainMenu.Instance != null ? MainMenu.Instance.ControlsMenu : null;
            if (key == KeyCode.None || one.Where == (int)Place.Builder || menu == null || menu.keyboardMap == null || menu.mouseMap == null)
                return string.Empty;
            bool isMouse = key >= KeyCode.Mouse0 && key <= KeyCode.Mouse6;
            // Rewired counts the axes of a mouse first: the left button is its element 3.
            Rewired.ActionElementMap taken = (isMouse ? menu.mouseMap : menu.keyboardMap).AllMaps.FirstOrDefault(map =>
                isMouse ? map.elementType == Rewired.ControllerElementType.Button && map.elementIdentifierId == key - KeyCode.Mouse0 + 3 : map.keyCode == key);
            Rewired.InputAction action = taken != null ? Rewired.ReInput.mapping.GetAction(taken.actionId) : null;
            if (action == null || key == one.Defaults[slot] && (action.name == "Cycle" || action.name == "Map"))
                return string.Empty;
            return action.descriptiveName;
        }
    }
}
