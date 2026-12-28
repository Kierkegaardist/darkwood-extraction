using System;
using System.Collections.Generic;
using System.Linq;
using BepInEx.Configuration;
using DarkwoodExtraction.Plugin.Runtime;
using HarmonyLib;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Presentation
{
    using Button = global::Button;
    using Controller = global::Controller;
    using ControlsMenu = global::ControlsMenu;
    using InputScript = global::InputScript;
    using MainMenu = global::MainMenu;

    /// <summary>
    /// A fourth page in the options of the game, for the keys and displays of the mod. It is the controls page of the game
    /// with other rows: same list, same slider, same lettering.
    /// </summary>
    internal sealed class ModSettingsPage : MonoBehaviour
    {
        private const float RowHeight = 32f;
        private const float NativeTravel = 550f;
        private const int VisibleRows = 12;
        private const float Away = 6000f;
        private const int SettleFrames = 5;
        private static readonly string[] NativeParts =
        {
            "Keyboard", "Mouse", "Gamepad", "RelativeControlsBtn", "RelativeControlsName", "MouseScrollHotbarName", "MouseScrollHotbarBtn",
            "ControllerModeName", "ControllerModeBtn", "DisableControllerModeBtn", "DisableControllerModeName", "AimAssistBtn", "AimAssistName"
        };
        private static readonly Color Clash = new Color(0.78f, 0.30f, 0.24f);
        private static readonly AccessTools.FieldRef<ControlsSlider, float> Travel = AccessTools.FieldRefAccess<ControlsSlider, float>("float4");

        private static ModSettingsPage _instance;
        private static int _assigningUntil = -1;

        private ControlsMenu _menu;
        private Button _tab;
        private MeshRenderer _tabDim;
        private MeshRenderer _tabLit;
        private GameObject _extras;
        private readonly Dictionary<Transform, Vector3> _moved = new Dictionary<Transform, Vector3>();
        private readonly List<Button> _switches = new List<Button>();
        private ModKeys.Binding _assigning;
        private int _slot;
        private int _since;
        private int _shownAt;

        /// <summary>The player asked for this page and not for that of the game.</summary>
        internal static bool Wanted;

        internal static bool IsShown
        {
            get { return _instance != null && _instance._extras != null; }
        }

        /// <summary>Also a moment longer, so that the new key does not act at once.</summary>
        internal static bool IsAssigning
        {
            get { return _instance != null && _instance._assigning != null || Time.frameCount <= _assigningUntil; }
        }

        internal static void Install(MainMenu menu)
        {
            if (menu == null || menu.ControlsMenu == null || menu.OptionsMenu == null || menu.OptionsMenu.GetComponent<ModSettingsPage>() != null)
                return;
            try
            {
                _instance = menu.OptionsMenu.AddComponent<ModSettingsPage>();
                _instance._menu = menu.ControlsMenu;
                _instance.BuildTab(menu);
            }
            catch (Exception ex)
            {
                PluginServices.Diagnostics?.LogError("[Settings] " + ex);
            }
        }

        // ---- The tab ----

        private void BuildTab(MainMenu menu)
        {
            Transform row = menu.OptionsMenu.transform.Find("Buttons");
            Place(row.Find("VideoBtn"), -270f);
            Place(row.Find("AudioBtn"), -136f);
            Transform controls = row.Find("ControlsBtn");
            Place(controls, 34f);
            GameObject tab = new GameObject("ExtractionBtn") { layer = controls.gameObject.layer };
            tab.transform.SetParent(row, false);
            tab.transform.localPosition = new Vector3(232f, 0f, 0f);
            BoxCollider area = tab.AddComponent<BoxCollider>();
            area.size = new Vector3(184f, 10f, 50f);
            _tab = tab.AddComponent<Button>();
            _tab.function = string.Empty;
            _tab.OnFire = () =>
            {
                if (IsShown)
                    return;
                Wanted = true;
                MainMenu.Instance.tryToShowControlsOptions();
            };
            Texture2D dim, lit;
            TabLettering.Draw(out dim, out lit);
            _tabDim = Picture(tab.transform, "Dim", dim);
            _tabLit = Picture(tab.transform, "Lit", lit);
        }

        private static void Place(Transform one, float x)
        {
            if (one != null)
                one.localPosition = new Vector3(x, one.localPosition.y, one.localPosition.z);
        }

        private static MeshRenderer Picture(Transform parent, string name, Texture2D texture)
        {
            GameObject one = new GameObject(name) { layer = parent.gameObject.layer };
            one.transform.SetParent(parent, false);
            float w = texture.width, h = texture.height;
            Mesh mesh = new Mesh
            {
                vertices = new[] { new Vector3(-w, 0f, -h), new Vector3(w, 0f, -h), new Vector3(-w, 0f, h), new Vector3(w, 0f, h) },
                uv = new[] { Vector2.zero, Vector2.right, Vector2.up, Vector2.one },
                colors = new[] { Color.white, Color.white, Color.white, Color.white },
                triangles = new[] { 0, 2, 1, 1, 2, 3 },
                hideFlags = HideFlags.HideAndDontSave
            };
            one.AddComponent<MeshFilter>().sharedMesh = mesh;
            MeshRenderer renderer = one.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = new Material(Shader.Find("tk2d/BlendVertexColor") ?? Shader.Find("Sprites/Default")) { mainTexture = texture, hideFlags = HideFlags.HideAndDontSave };
            return renderer;
        }

        // ---- Switching ----

        /// <summary>The controls page has just been opened, for itself or for this one.</summary>
        internal static void Sync()
        {
            if (_instance == null || Wanted == IsShown)
                return;
            _instance.Show(Wanted);
            _instance._menu.populate();
        }

        /// <summary>After everything went back to its default.</summary>
        internal static void Rebuild()
        {
            _instance.Show(true);
            _instance.Fill();
        }

        private void Show(bool shown)
        {
            StopAssigning();
            foreach (KeyValuePair<Transform, Vector3> one in _moved)
            {
                if (one.Key != null)
                    one.Key.localPosition = one.Value;
            }

            _moved.Clear();
            _switches.Clear();
            if (_extras != null)
                Destroy(_extras);
            _extras = null;
            _shownAt = Time.frameCount;
            if (_menu == null)
                return;
            _menu.Button.selected = !shown && _menu.gameObject.activeInHierarchy;
            if (shown)
                _menu.Button.rollout();
            else if (_menu.Button.selected)
                _menu.Button.rollover();
            if (shown)
            {
                BuildExtras();
                // Out of the picture and not switched off: the game switches some of them itself.
                foreach (string name in NativeParts)
                {
                    Transform part = _menu.transform.Find(name);
                    if (part == null)
                        continue;
                    _moved[part] = part.localPosition;
                    part.localPosition += new Vector3(Away, 0f, 0f);
                }
            }

            int rows = ModKeys.All.Count() + ModKeys.All.Select(one => one.Section).Distinct().Count();
            Travel(_menu.controlsSlider) = shown ? Mathf.Max(0, rows - VisibleRows) * RowHeight : NativeTravel;
            _menu.controlsSlider.positionButton(0f);
        }

        private void BuildExtras()
        {
            _extras = new GameObject("ExtractionExtras") { layer = _menu.gameObject.layer };
            _extras.transform.SetParent(_menu.transform, false);
            Copy("Keyboard", "KEY 1", -231f, 175f);
            Copy("Keyboard", "KEY 2", -11f, 175f);
            Copy("Keyboard", "GAMEPAD", 208f, 175f);
            AddSwitch(ModKeys.ShowCompass, -61f, -300f);
            AddSwitch(ModKeys.ShowNotice, -61f, -330f);
            AddSwitch(ModKeys.ShowMarks, 266f, -300f);
            AddSwitch(ModKeys.ShowHint, 266f, -330f);
        }

        private tk2dTextMesh Copy(string part, string text, float x, float z)
        {
            Transform source = _menu.transform.Find(part);
            Vector3 at = new Vector3(x, source.localPosition.y, z);
            GameObject one = Instantiate(source.gameObject, _extras.transform);
            foreach (Component gone in one.GetComponents<Component>().Where(c => c is global::LocalizedText || c is global::ControllerModeDependent).ToArray())
                DestroyImmediate(gone);
            one.name = text;
            one.transform.localPosition = at;
            one.SetActive(true);
            tk2dTextMesh mesh = one.GetComponent<tk2dTextMesh>();
            Write(mesh, text);
            return mesh;
        }

        private void AddSwitch(ConfigEntry<bool> what, float x, float z)
        {
            if (what == null)
                return;
            Copy("RelativeControlsName", what.Definition.Key, x, z);
            tk2dTextMesh state = Copy("RelativeControlsBtn", YesNo(what.Value), x + 29f, z);
            Button button = state.GetComponent<Button>();
            button.function = string.Empty;
            button.OnFire = () =>
            {
                what.Value = !what.Value;
                Write(state, YesNo(what.Value));
            };
            _switches.Add(button);
        }

        private static string YesNo(bool on)
        {
            return global::Language.Get(on ? "Yes" : "No", "UI");
        }

        private static void Write(tk2dTextMesh mesh, string text)
        {
            if (mesh.maxChars < text.Length)
                mesh.maxChars = text.Length;
            mesh.text = text;
            mesh.ForceBuild();
        }

        // ---- The rows ----

        internal static void Populate()
        {
            if (_instance != null && _instance._menu.gameObject.activeInHierarchy)
                _instance.Fill();
        }

        private void Fill()
        {
            _menu.gamepadButtons.Clear();
            Controller.Instance.KillChildren(_menu.inputs.transform);
            MainMenu.Instance.populateControlsButtons();
            int row = 0;
            string section = null;
            foreach (ModKeys.Binding one in ModKeys.All)
            {
                if (section != one.Section)
                {
                    section = one.Section;
                    AddText("UI/MainMenu/controls_name", section.ToUpperInvariant(), -260f, row++).color = new Color(0.86f, 0.84f, 0.78f);
                }

                AddText("UI/MainMenu/controls_name", one.Label, -260f, row);
                for (int slot = 0; slot < ModKeys.Slots; slot++)
                    AddField(one, slot, row);
                if (one.Pad != null)
                {
                    tk2dTextMesh pad = AddText("UI/MainMenu/controls_input", one.Pad(), 210f, row);
                    DestroyImmediate(pad.GetComponent<Button>());
                    pad.color = new Color(pad.color.r * 0.6f, pad.color.g * 0.6f, pad.color.b * 0.6f, pad.color.a);
                }

                row++;
            }
        }

        private tk2dTextMesh AddText(string prefab, string text, float x, int row)
        {
            GameObject one = global::Core.AddPrefab(prefab, new Vector3(x, 0f, -row * RowHeight), Quaternion.Euler(90f, 0f, 0f), _menu.inputs);
            foreach (Component gone in one.GetComponents<Component>().Where(c => c is global::LocalizedText || c is global::ControlsInput).ToArray())
                DestroyImmediate(gone);
            one.name = text;
            tk2dTextMesh mesh = one.GetComponent<tk2dTextMesh>();
            Write(mesh, text);
            return mesh;
        }

        private void AddField(ModKeys.Binding one, int slot, int row)
        {
            string clash = ModKeys.ClashOf(one, slot);
            tk2dTextMesh mesh = AddText("UI/MainMenu/controls_input", ModKeys.NameOf(one.Now[slot]) + (clash.Length > 0 ? " = " + clash : string.Empty), -230f + slot * 220f, row);
            if (clash.Length > 0)
                mesh.color = Clash;
            Button button = mesh.GetComponent<Button>();
            button.localized = false;
            button.function = string.Empty;
            button.OnFire = () =>
            {
                if (IsAssigning || _menu.assigningMapping)
                    return;
                _assigning = one;
                _slot = slot;
                _since = Time.frameCount;
                _menu.assigningMapping = true;
                Write(mesh, "KEY, DEL = NONE");
            };
        }

        // ---- Setting a key ----

        private void Update()
        {
            bool lit = IsShown || _tab != null && _tab.rolledOver;
            if (_tabLit != null && _tabLit.enabled != lit)
            {
                _tabLit.enabled = lit;
                _tabDim.enabled = !lit;
            }

            if (_menu == null || !_menu.gameObject.activeInHierarchy)
            {
                _shownAt = Time.frameCount;
                if (IsShown)
                    Show(false);
                return;
            }

            if (_assigning == null)
            {
                if (!IsShown && !_menu.assigningMapping && Time.frameCount > _shownAt + 1 && UiInput.ControllerMode && UiInput.PadDown("RB"))
                    _tab.OnFire();
                return;
            }

            // Escape comes through the game: it calls stop() on the page.
            if (Time.frameCount <= _since + 1)
                return;
            KeyCode pressed = ModKeys.Pressed();
            if (pressed == KeyCode.None)
                return;
            ModKeys.Set(_assigning.Key, _slot, pressed == KeyCode.Delete || pressed == KeyCode.Backspace ? KeyCode.None : pressed);
            StopAssigning();
            Fill();
        }

        internal static void Stop()
        {
            if (_instance == null)
                return;
            _instance.StopAssigning();
            Populate();
        }

        private void StopAssigning()
        {
            if (_assigning == null)
                return;
            _assigning = null;
            _assigningUntil = Time.frameCount + SettleFrames;
            ControlsMenu menu = _menu;
            Controller.Instance.waitFramesAndRun(() => menu.assigningMapping = false, SettleFrames);
        }

        /// <summary>With a controller only the switches can be reached: its own buttons are fixed.</summary>
        internal static void FillPadList()
        {
            if (!UiInput.ControllerMode)
                return;
            MainMenu menu = MainMenu.Instance;
            Controller.Instance.waitFramesAndRun(() =>
            {
                if (!IsShown)
                    return;
                menu.rolloutControllerButtons();
                menu.controllerButtons = new List<Button>(_instance._switches);
                menu.currentlySelectedControllerButton = 0;
                menu.selectMenuOption(0);
            }, 1);
        }

        private void OnDisable()
        {
            Wanted = false;
            if (IsShown)
                Show(false);
        }
    }

    /// <summary>The word on the tab, put together from the letters of the other buttons of the menu.</summary>
    internal static class TabLettering
    {
        private const int Height = 14;
        private const int Glow = 5;

        private struct Letter
        {
            internal string Sprite;
            internal int From, To, Top;

            internal Letter(string sprite, int from, int to, int top)
            {
                Sprite = sprite;
                From = from;
                To = to;
                Top = top;
            }
        }

        internal static void Draw(out Texture2D dim, out Texture2D lit)
        {
            const string exit = "exit_0_EN", controls = "controls_0_EN", audio = "sound_0_EN";
            // The I is the stem of the T.
            Letter t = new Letter(controls, 29, 35, 6), x = new Letter(exit, 11, 17, 3);
            Letter[] word =
            {
                new Letter(exit, 4, 9, 3), x, t, new Letter(controls, 37, 43, 6), new Letter(audio, 6, 12, 6),
                new Letter(controls, 5, 11, 6), t, new Letter(controls, 31, 33, 6), new Letter(controls, 13, 19, 6), new Letter(controls, 21, 27, 6)
            };
            int width = word.Sum(one => one.To - one.From + 2) - 1 + Glow * 2, height = Height + Glow * 2;
            float[] ink = new float[width * height], shade = new float[width * height];
            int at = Glow;
            foreach (Letter one in word)
            {
                for (int column = one.From; column <= one.To; column++, at++)
                {
                    for (int row = 0; row < Height; row++)
                    {
                        Color pixel = DarkwoodAssetBridge.MenuPixel(one.Sprite, column, one.Top + row);
                        int i = (height - 1 - Glow - row) * width + at;
                        ink[i] = pixel.a > 0.78f ? 1f : 0f;
                        shade[i] = pixel.r;
                    }
                }

                at++;
            }

            float[] glow = Soften(Soften(ink, width, height), width, height);
            dim = Paint(ink, shade, glow, width, height, 1f, 0.35f, 0.33f);
            lit = Paint(ink, shade, glow, width, height, 1.75f, 0.6f, 0.62f);
        }

        private static float[] Soften(float[] from, int width, int height)
        {
            float[] to = new float[from.Length];
            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    float sum = 0f;
                    for (int dy = -2; dy <= 2; dy++)
                    {
                        for (int dx = -2; dx <= 2; dx++)
                        {
                            if (x + dx >= 0 && x + dx < width && y + dy >= 0 && y + dy < height)
                                sum += from[(y + dy) * width + x + dx];
                        }
                    }

                    to[y * width + x] = sum / 25f;
                }
            }

            return to;
        }

        private static Texture2D Paint(float[] ink, float[] shade, float[] glow, int width, int height, float light, float halo, float haloShade)
        {
            Color[] picture = new Color[ink.Length];
            for (int i = 0; i < picture.Length; i++)
            {
                float value = ink[i] > 0f ? Mathf.Clamp01(shade[i] * light) : haloShade;
                picture[i] = new Color(value, value, value, ink[i] > 0f ? 1f : glow[i] * halo);
            }

            Texture2D texture = new Texture2D(width, height, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
            texture.SetPixels(picture);
            texture.Apply(false, true);
            return texture;
        }
    }

    [HarmonyPatch(typeof(ControlsMenu), "populate")]
    internal static class ControlsPopulatePatch
    {
        private static bool Prefix()
        {
            if (!ModSettingsPage.IsShown)
                return true;
            ModSettingsPage.Populate();
            return false;
        }
    }

    [HarmonyPatch(typeof(ControlsMenu), "stop")]
    internal static class ControlsStopPatch
    {
        private static bool Prefix()
        {
            if (!ModSettingsPage.IsShown)
                return true;
            ModSettingsPage.Stop();
            return false;
        }
    }

    [HarmonyPatch(typeof(ControlsMenu), "revertControls")]
    internal static class ControlsRevertPatch
    {
        private static bool Prefix()
        {
            if (!ModSettingsPage.IsShown)
                return true;
            ModKeys.Reset();
            ModSettingsPage.Rebuild();
            return false;
        }
    }

    [HarmonyPatch(typeof(MainMenu), "showControlsOptions")]
    internal static class ShowControlsPatch
    {
        private static void Prefix(MainMenu __instance)
        {
            ModSettingsPage.Install(__instance);
        }

        private static void Postfix()
        {
            ModSettingsPage.Sync();
        }
    }

    [HarmonyPatch(typeof(MainMenu), "goToOptionsMenu")]
    internal static class GoToOptionsPatch
    {
        private static void Prefix(MainMenu __instance)
        {
            ModSettingsPage.Install(__instance);
        }
    }

    [HarmonyPatch(typeof(MainMenu), "populateControlsButtons")]
    internal static class PadControlsPatch
    {
        private static bool Prefix()
        {
            if (!ModSettingsPage.IsShown)
                return true;
            ModSettingsPage.FillPadList();
            return false;
        }
    }

    /// <summary>The button of the game's own page.</summary>
    [HarmonyPatch(typeof(Button), "controlsOptions")]
    internal static class ControlsTabPatch
    {
        private static void Prefix()
        {
            ModSettingsPage.Wanted = false;
        }
    }

    /// <summary>From this page, the left shoulder button goes to the page of the game first.</summary>
    [HarmonyPatch(typeof(MainMenu), "tryToShowAudioOptions")]
    internal static class PadBackPatch
    {
        private static bool Prefix(MainMenu __instance)
        {
            if (!ModSettingsPage.IsShown || !UiInput.ControllerMode || !UiInput.PadDown("LB"))
                return true;
            ModSettingsPage.Wanted = false;
            __instance.showControlsOptions();
            return false;
        }
    }

    [HarmonyPatch(typeof(MainMenu), "showVideoOptions")]
    internal static class ShowVideoPatch
    {
        private static void Prefix()
        {
            ModSettingsPage.Wanted = false;
        }
    }

    [HarmonyPatch(typeof(MainMenu), "showAudioOptions")]
    internal static class ShowAudioPatch
    {
        private static void Prefix()
        {
            ModSettingsPage.Wanted = false;
        }
    }
}
