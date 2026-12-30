using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Economy;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Domain.Services;
using DarkwoodExtraction.Plugin.Raid;
using DarkwoodExtraction.Plugin.Runtime;
using HarmonyLib;
using Unity.Collections;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Presentation
{
    using Map = global::Map;
    using Player = global::Player;

    [HarmonyPatch(typeof(Map), "open")]
    internal static class MapOpenPatch
    {
        [HarmonyPostfix]
        private static void Postfix(Map __instance)
        {
            WarMap.Open(__instance);
        }
    }

    /// <summary>At home the game's map is an empty sheet.</summary>
    [HarmonyPatch(typeof(Map), "tryOpenClose")]
    internal static class MapAtHomePatch
    {
        [HarmonyPrefix]
        private static bool Prefix(Map __instance)
        {
            return __instance.opened || !PluginServices.IsInExtractionHideout;
        }
    }

    [HarmonyPatch(typeof(Map), "Update")]
    internal static class MapUpdatePatch
    {
        [HarmonyPostfix]
        private static void Postfix(Map __instance)
        {
            WarMap.Hold(__instance);
        }
    }

    [HarmonyPatch(typeof(Map), "close")]
    internal static class MapClosePatch
    {
        [HarmonyPrefix]
        private static void Prefix(Map __instance)
        {
            WarMap.Close();
        }
    }

    /// <summary>
    /// The raid's map: the game's own paper with the areas in the colors of who holds them, and beside it a page about
    /// the factions. All of it hangs on the game's map, in its sprites and handwriting. Lengths are pixels at 1080p,
    /// from the middle of the paper, x to the right and z up.
    /// </summary>
    internal static partial class WarMap
    {
        private const float PaperShift = -308f;
        /// <summary>Both sheets with a margin.</summary>
        private const float SpreadWidth = 1640f;
        private const float WindowWidth = 730f;
        private const float WindowHeight = 700f;
        private const float WindowZ = -2f;
        private const float MaxZoom = 1.95f;
        /// <summary>A base is a single piece of the map.</summary>
        private const float MaxBaseZoom = 3.9f;
        private const float SheetX = 777f;
        private const float SheetZ = -3f;
        private const float SheetWidth = 642f;
        private const float SheetHeight = 960f;
        private const float SheetLeft = 538f;
        private const float SheetRight = 1044f;
        private const float RowPitch = 110f;
        private const float LineHeight = 31f;
        /// <summary>Of the game's handwriting, in its own pixels. Everything is drawn at twice that, titles at three times.</summary>
        private const float Body = 2f;
        private const float Title = 3f;
        private const float InkY = 9f;
        private const float TextY = 14f;
        private static readonly Color Ink = new Color32(10, 8, 7, 255);
        private static readonly Color RuleInk = new Color32(48, 40, 34, 255);
        private static readonly Color YouInk = new Color(0.78f, 0.05f, 0.04f, 1f);

        private static readonly HashSet<Type> _compiled = new HashSet<Type>();
        private static GameObject _root;
        /// <summary>The map while it is made to fit the screen, and its own size.</summary>
        private static Map _fitted;
        private static Vector3 _nativeSize;
        private static readonly List<UnityEngine.Object> _made = new List<UnityEngine.Object>();
        private static readonly Dictionary<string, Texture2D> _swatches = new Dictionary<string, Texture2D>(StringComparer.Ordinal);
        private static tk2dFontData _font;
        private static Shader _shader;
        private static Texture2D _white;
        private static Texture2D _soft;
        private static bool[] _ground;
        private static string _groundOf;
        private static Texture2D _pigment;
        private static string _pigmentOf;
        private static GameObject _colors;
        /// <summary>The colors while they are drawn in the background, and what they are for.</summary>
        private static Task<Color32[]> _painting;
        private static string _paintingOf;
        private static int _paintingWidth;
        private static int _paintingHeight;
        private static Rect _paper;
        private static float _paperY;
        private static List<Rect> _labels;
        private static string _labelsOf;

        /// <summary>The last state of the raid, for the clock and the jobs.</summary>
        internal static RaidHudSnapshot Snapshot;

        internal static bool IsOpen
        {
            get { return Singleton<Map>.Instance != null && Singleton<Map>.Instance.opened; }
        }

        /// <summary>Everything the first look would have to wait for, done while the raid is still loading.</summary>
        internal static void Prepare()
        {
            foreach (FactionDescriptor one in FactionStandingPolicy.All)
                SwatchOf(one.FactionId);
            Texture2D white = White, soft = Soft;
            tk2dFontData font = Font;
            DarkwoodAssetBridge.FindMapSprite("journal_04_pages_01");
            Compile(typeof(WarMap));
            Compile(typeof(Crayon));
            Rect window = new Rect(0f, 0f, 200f, 200f);
            GroundOf(null, new List<tk2dSprite>(), window, 200, 200, false);
            List<Vector2> places = new List<Vector2> { new Vector2(60f, 60f), new Vector2(140f, 140f) };
            Arrange(places, new List<Vector2> { new Vector2(40f, 20f), new Vector2(40f, 20f) }, window, new List<Rect> { new Rect(50f, 50f, 20f, 20f) }, (room, own) => 0f);
        }

        /// <summary>
        /// Opens and closes the map within one frame, before the raid is on screen. The border, the places of the names
        /// and the colors are ready then when the player looks at it.
        /// </summary>
        internal static void OpenUnseen()
        {
            const string shown = "player_shownMapPopup";
            Map map = Singleton<Map>.Instance;
            if (map == null || map.opened || Player.Instance == null)
                return;
            // The game explains the map when it is opened for the first time, and that is not now.
            Flags flags = Singleton<Flags>.Instance;
            bool explained = flags.isFlagTrue(shown);
            if (!explained)
                flags.setFlag(shown, true);
            try
            {
                map.open();
            }
            finally
            {
                map.close(true);
                if (!explained)
                    flags.setFlag(shown, false);
            }
        }

        /// <summary>Code is compiled when it first runs. This does it ahead of time.</summary>
        internal static void Compile(Type type)
        {
            if (type.ContainsGenericParameters || !_compiled.Add(type))
                return;
            const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly;
            foreach (MethodInfo method in type.GetMethods(all).Where(one => !one.IsAbstract && !one.ContainsGenericParameters))
                method.MethodHandle.GetFunctionPointer();
            foreach (Type inner in type.GetNestedTypes(all))
                Compile(inner);
        }

        internal static void Open(Map map)
        {
            Close();
            EncounterDirector encounters = PluginServices.Encounters as EncounterDirector;
            SessionPhase phase = PluginServices.Coordinator != null ? PluginServices.Coordinator.Phase : SessionPhase.Hideout;
            if (!map.opened || phase != SessionPhase.InRaid || encounters == null || PluginServices.Coordinator.ActiveRaid == null)
                return;
            try
            {
                List<AreaFacts> areas = encounters.Areas().ToList();
                if (areas.Count == 0)
                    return;
                _root = new GameObject("ExtractionWarMap");
                _root.layer = map.iconHolder.layer;
                _root.transform.SetParent(map.transform, false);
                _fitted = map;
                _nativeSize = map.transform.localScale;
                map.transform.localScale = _nativeSize * Mathf.Min(Screen.width / SpreadWidth, Screen.height / 1080f);
                Build(map, areas);
                Hold(map);
            }
            catch (Exception ex)
            {
                PluginServices.Diagnostics?.LogError("[WarMap] " + ex);
                Close();
            }
        }

        /// <summary>The map stays where it is: all of the sector is on the paper, and the page beside it would cover what moves.</summary>
        internal static void Hold(Map map)
        {
            if (_root == null || !map.opened)
                return;
            FinishPaint();
            float scale = map.transform.lossyScale.x;
            map.transform.position = new Vector3(Mathf.Round(Screen.width / 2f + PaperShift * scale), map.transform.position.y, Mathf.Round(Screen.height / 2f));
            if (map.biomeName != null)
                map.biomeName.gameObject.SetActive(false);
        }

        private static void ShowPigment()
        {
            if (_colors != null)
                UnityEngine.Object.Destroy(_colors);
            _colors = Quad("Areas", _pigment, _paper.center.x, _paper.center.y, _paper.width, _paper.height, _paperY, Color.white, new Rect(0f, 0f, 1f, 1f));
        }

        private static void FinishPaint()
        {
            Task<Color32[]> done = _painting;
            if (done == null || !done.IsCompleted)
                return;
            _painting = null;
            if (done.IsFaulted)
            {
                PluginServices.Diagnostics?.LogError("[WarMap] " + done.Exception);
                return;
            }

            if (_pigment != null)
                UnityEngine.Object.Destroy(_pigment);
            _pigment = Crayon.ToTexture(done.Result, _paintingWidth, _paintingHeight);
            _pigmentOf = _paintingOf;
            ShowPigment();
        }

        internal static void Close()
        {
            if (_root != null)
                UnityEngine.Object.Destroy(_root);
            _root = null;
            if (_fitted != null)
                _fitted.transform.localScale = _nativeSize;
            _fitted = null;
            foreach (UnityEngine.Object one in _made)
                UnityEngine.Object.Destroy(one);
            _made.Clear();
        }

        private static void Build(Map map, List<AreaFacts> areas)
        {
            RaidDefinition raid = PluginServices.Coordinator.ActiveRaid;
            Transform root = map.transform;
            float paper = map.transform.Find("Background").localPosition.y;
            float worldScale = 50f;
            foreach (Map.Type type in map.types)
            {
                if (type.name == "World" && type.scale > 0f)
                    worldScale = type.scale;
            }

            // ---- The sector, as large as the paper allows ----

            List<tk2dSprite> pieces = map.iconHolder.GetComponentsInChildren<tk2dSprite>(true).ToList();
            List<tk2dSprite> borders = pieces.Where(one => IsBorder(one)).ToList();
            Rect natural = BoundsOf(root, borders);
            if (borders.Count == 0)
                natural = Rect.MinMaxRect(-200f, -200f, 200f, 200f);
            float zoom = Mathf.Min(raid.IsBase ? MaxBaseZoom : MaxZoom, Mathf.Min(WindowWidth / natural.width, WindowHeight / natural.height));
            Func<Vector2, Vector2> place = at => (at - natural.center) * zoom + new Vector2(0f, WindowZ);
            Func<Vector3, Vector2> project = world =>
            {
                Vector3 local = root.InverseTransformPoint(map.iconHolder.transform.TransformPoint(new Vector3(world.x / worldScale, 0f, world.z / worldScale)));
                return place(new Vector2(local.x, local.z));
            };
            // Around a base there is nothing to go to.
            foreach (tk2dSprite tree in pieces.Where(one => raid.IsBase && NameOf(one).StartsWith("gridObj_", StringComparison.OrdinalIgnoreCase)).ToList())
            {
                tree.GetComponent<Renderer>().enabled = false;
                pieces.Remove(tree);
            }

            foreach (tk2dSprite piece in pieces)
            {
                Vector3 local = root.InverseTransformPoint(piece.transform.position);
                Vector2 to = place(new Vector2(local.x, local.z));
                piece.transform.position = root.TransformPoint(new Vector3(Mathf.Round(to.x), local.y, Mathf.Round(to.y)));
                if (IsBorder(piece) || IsGround(piece))
                    piece.transform.localScale *= zoom;
                else if (NameOf(piece).StartsWith("mini_", StringComparison.OrdinalIgnoreCase))
                    piece.transform.localScale *= 2f;
            }

            // ---- What has to stay readable ----

            Rect window = Rect.MinMaxRect(-natural.width * zoom / 2f, WindowZ - natural.height * zoom / 2f, natural.width * zoom / 2f, WindowZ + natural.height * zoom / 2f);
            List<Rect> taken = new List<Rect>();
            Vector2 you = project(Player.Instance.transform.position);
            // In steps, so that a few paces do not move every name.
            taken.Add(Around(new Vector2(Mathf.Round(you.x / 16f) * 16f, Mathf.Round(you.y / 16f) * 16f), 22f, 22f));
            foreach (tk2dSprite piece in pieces.Where(one => !IsBorder(one) && !IsGround(one)))
            {
                Vector3 local = root.InverseTransformPoint(piece.transform.position);
                taken.Add(Around(new Vector2(local.x, local.z), 32f, 26f));
            }

            foreach (AreaFacts one in areas)
            {
                Vector2 at = project(one.Center);
                if (!pieces.Any(piece => !IsBorder(piece) && !IsGround(piece) && Vector2.Distance(Flat(root, piece.transform), at) < 24f))
                {
                    AddIcon(map, one.Area.LandmarkId, at, Color.white);
                    taken.Add(Around(at, 34f, 30f));
                }
            }

            List<Vector2[]> arrows = new List<Vector2[]>();
            foreach (ExtractionPointInfo exit in PluginServices.Extracts != null ? PluginServices.Extracts.Points : new List<ExtractionPointInfo>())
            {
                Vector2 at = project(new Vector3(exit.WorldX, 0f, exit.WorldZ)), way = Outward(at, window, raid.IsBase ? 0.5f : 0.22f);
                if (way == Vector2.zero)
                    continue;
                arrows.Add(new[] { at + way * 20f, at + way * 78f });
                taken.Add(Around(at + way * 49f, 8f + 29f * Mathf.Abs(way.x), 8f + 29f * Mathf.Abs(way.y)));
            }

            // ---- Bosses, the vault and jobs ----

            EncounterDirector encounters = (EncounterDirector)PluginServices.Encounters;
            IReadOnlyList<BossRecord> bosses = encounters.Bosses;
            int more;
            List<Job> jobs = JobsOf(raid, areas, bosses.Count, out more);
            List<Mark> marks = MarksOf(raid, bosses, jobs, project, taken.Skip(1).ToList());
            taken.AddRange(marks.Where(one => one.HasPost).Select(one => one.Anchor));

            // ---- Areas ----

            int width = Mathf.RoundToInt(window.width), height = Mathf.RoundToInt(window.height);
            string shape = raid.SectorId + " " + PluginServices.Coordinator.SessionGenerationId + " " + width + "x" + height;
            if (_ground == null || _groundOf != shape)
            {
                _ground = GroundOf(root, borders, window, width, height);
                _groundOf = shape;
            }

            bool[] ground = _ground;
            List<Vector2> centers = areas.Select(one => project(one.Center)).ToList();
            const int cell = 8;
            int columns = width / cell + 1, rows = height / cell + 1;
            int[] nearest = new int[columns * rows];
            for (int row = 0; row < rows; row++)
            {
                for (int column = 0; column < columns; column++)
                {
                    int x = Mathf.Min(column * cell, width - 1), y = Mathf.Min(row * cell, height - 1);
                    Vector2 at = new Vector2(window.xMin + x, window.yMax - y);
                    float least = float.MaxValue;
                    nearest[row * columns + column] = -1;
                    for (int k = 0; ground[y * width + x] && k < centers.Count; k++)
                    {
                        float away = (centers[k] - at).sqrMagnitude;
                        if (away >= least)
                            continue;
                        least = away;
                        nearest[row * columns + column] = k;
                    }
                }
            }

            // Off the ground is bad, on the ground of others only a little.
            int[][] sums = SumsOf(nearest, columns, rows, centers.Count);
            Func<Rect, int, float> beyond = (room, own) =>
            {
                int left = Mathf.FloorToInt((room.xMin - 10f - window.xMin) / cell), top = Mathf.FloorToInt((window.yMax - room.yMax) / cell);
                int right = left + (int)((room.width + 20f) / cell), bottom = top + (int)(room.height / cell);
                int all = (right - left + 1) * (bottom - top + 1), mine = CountIn(sums[own], left, top, right, bottom, columns, rows);
                int grounded = CountIn(sums[centers.Count], left, top, right, bottom, columns, rows);
                return (all - grounded + (grounded - mine) * 0.012f) * 64f;
            };
            List<List<string>> texts = areas.Select(LinesOf).ToList();
            string layout = shape + string.Join("|", texts.Select(lines => string.Join("/", lines.ToArray())).ToArray()) + taken[0]
                + string.Join("|", marks.Select(one => one.Target + one.Room + one.Anchor).ToArray());
            if (_labels == null || _markPlaces == null || _labelsOf != layout)
            {
                List<Vector2> sizes = texts.Select(lines => new Vector2(lines.Max(line => WidthOf(line, Body)) + 8f, lines.Count * LineHeight)).ToList();
                _labels = Arrange(centers, sizes, window, taken, beyond);
                float first = PlaceMarks(marks, taken, _labels, centers, window, beyond);
                if (first >= Crossing)
                {
                    // No good room between the names. The other way round, the names make some.
                    List<Rect> names = _labels;
                    List<Vector2> places = marks.Select(one => one.At).ToList();
                    PlaceMarks(marks, taken, new Rect[0], centers, window, beyond);
                    _labels = Arrange(centers, sizes, window, taken.Concat(marks.Select(one => one.Taken)).Concat(marks.SelectMany(LeadOf)).ToList(), beyond);
                    if (PlaceMarks(marks, taken, _labels, centers, window, beyond) > first)
                    {
                        _labels = names;
                        for (int i = 0; i < marks.Count; i++)
                            marks[i].At = places[i];
                    }
                }

                _markPlaces = marks.Select(one => one.At).ToList();
                _labelsOf = layout;
            }

            for (int i = 0; i < marks.Count; i++)
                marks[i].At = _markPlaces[i];

            List<Rect> labels = _labels;
            for (int i = 0; i < areas.Count; i++)
            {
                for (int k = 0; k < texts[i].Count; k++)
                    Write(texts[i][k], labels[i].center.x, labels[i].yMax - (k + 0.5f) * LineHeight, Body, TextAnchor.MiddleCenter, Ink);
            }

            string state = shape + string.Join("|", areas.Select((one, i) => one.IsHeld + " " + one.Area.Holder + " " + one.Area.Hold + " " + (one.IsContested ? one.Area.Rival : string.Empty) + " " + labels[i]).ToArray())
                + string.Join("|", marks.Select(one => one.Taken.ToString()).ToArray());
            if (_pigment != null && _pigmentOf == state)
            {
                _painting = null;
            }
            else
            {
                // Takes too long for one frame. The old colors stay until the new ones are done.
                List<Vector2> spots = areas.Select(one => ToPicture(project(one.Center), window)).ToList();
                List<Rect> rooms = labels.Concat(marks.Select(one => one.Taken)).Select(label => new Rect(label.xMin - window.xMin, window.yMax - label.yMax, label.width, label.height)).ToList();
                string sectorId = raid.SectorId;
                if (_painting == null || _paintingOf != state)
                {
                    _paintingOf = state;
                    _paintingWidth = width;
                    _paintingHeight = height;
                    _painting = Task.Run(() => Paint(areas, spots, rooms, ground, width, height, sectorId));
                }

                if (_pigment != null && !(_pigmentOf ?? string.Empty).StartsWith(shape, StringComparison.Ordinal))
                {
                    UnityEngine.Object.Destroy(_pigment);
                    _pigment = null;
                }
            }

            _paper = window;
            _paperY = paper + 3f;

            if (_pigment != null)
                ShowPigment();

            // ---- Everything written on the map ----

            System.Random hand = new System.Random(887);
            Strokes ink = new Strokes(hand);
            Strokes red = new Strokes(hand);
            Strokes rules = new Strokes(hand);
            float left = -466f + 95f, right = 392f;
            Write(raid.DisplayName, left, 420f, Title, TextAnchor.MiddleLeft, Ink);
            rules.Rule(left - 5f, 393f, WidthOf(raid.DisplayName, Title) + 30f);
            string clock = ClockText();
            if (clock.Length > 0)
                Write(clock, right, 420f, Body, TextAnchor.MiddleRight, Ink);
            if (Snapshot != null && ConditionText.IsSpecial(Snapshot.ActiveConditionName))
                Write(Snapshot.ActiveConditionName, right, 386f, Body, TextAnchor.MiddleRight, Ink);
            AddIcon(map, "gps", you, YouInk, YouY);

            foreach (Vector2[] arrow in arrows)
                ink.Arrow(arrow[0], arrow[1]);

            string vault;
            WriteLegend(map, ink, red, arrows.Count > 0, bosses.Count > 0, HasVault(raid, out vault) ? vault : string.Empty);

            // ---- The page beside it ----

            Quad("Dim", White, -PaperShift, 0f, 4200f, 2400f, paper - 8f, new Color(0f, 0f, 0f, 0.56f), new Rect(0f, 0f, 1f, 1f));
            Quad("SheetShadow", Soft, SheetX + 4f, SheetZ - 10f, SheetWidth + 60f, SheetHeight + 60f, paper - 6f, new Color(0f, 0f, 0f, 0.92f), new Rect(0f, 0f, 1f, 1f));
            Sprite page = DarkwoodAssetBridge.FindMapSprite("journal_04_pages_01");
            if (page != null)
            {
                Rect part = new Rect(248f / 489f, 1f - (9f + 360f) / 390f, 241f / 489f, 360f / 390f);
                Quad("Sheet", page.texture, SheetX, SheetZ, SheetWidth, SheetHeight, paper - 4f, new Color(0.81f, 0.81f, 0.81f, 1f), part);
            }
            else
            {
                Quad("Sheet", White, SheetX, SheetZ, SheetWidth, SheetHeight, paper - 4f, new Color(0.6f, 0.59f, 0.57f, 1f), new Rect(0f, 0f, 1f, 1f));
            }

            Quad("MapShadow", Soft, 4f, -10f, 1050f, 1044f, paper - 2f, new Color(0f, 0f, 0f, 0.92f), new Rect(0f, 0f, 1f, 1f));
            WriteFactions(rules, paper);
            WriteBosses(rules, ink, red, bosses);
            WriteJobs(rules, red, jobs, more, bosses.Count);
            DrawMarks(marks, hand);
            ink.Build("Ink", Ink, InkY);
            red.Build("Red", MarkRed, InkY);
            rules.Build("Rules", RuleInk, InkY);        }

        private static void WriteFactions(Strokes rules, float paper)
        {
            CampaignProfile profile = PluginServices.Coordinator.CurrentProfile;
            WarState war = profile.War;
            EncounterDirector encounters = (EncounterDirector)PluginServices.Encounters;
            Write("FACTIONS", SheetLeft, 420f, Title, TextAnchor.MiddleLeft, Ink);
            rules.Rule(SheetLeft - 4f, 393f, 221f);
            for (int i = 0; i < FactionStandingPolicy.All.Count; i++)
            {
                FactionDescriptor one = FactionStandingPolicy.All[i];
                float z = 361f - i * RowPitch;
                AddSwatch(one.FactionId, SheetLeft + 26f, z, paper - 3f);
                Write(WarPolicy.NameOf(one.FactionId), SheetLeft + 74f, z, Body, TextAnchor.MiddleLeft, Ink);
                int standing = FactionStandingPolicy.GetStanding(profile, one.FactionId);
                Write(FactionStandingPolicy.FormatStanceLabel(encounters.GetLiveStance(one.FactionId)) + " " + (standing > 0 ? "+" : string.Empty) + standing,
                    SheetRight, z, Body, TextAnchor.MiddleRight, Ink);

                string rival = "VS " + WarPolicy.NameOf(FactionStandingPolicy.RivalOf(one.FactionId));
                string men = "MEN " + PeopleRoster.CountMen(profile, one.FactionId) + "/" + PeopleRoster.FactionSize;
                string held = "AREAS " + BasePolicy.CountAreas(war, one.FactionId);
                Write(men + "  " + held, SheetLeft - 13f, z - 32f, Body, TextAnchor.MiddleLeft, Ink);
                Write(rival, SheetRight, z - 32f, Body, TextAnchor.MiddleRight, Ink);

                List<Person> friends, enemies;
                PeopleRoster.Known(profile, one.FactionId, out friends, out enemies);
                Write("FRIENDS " + friends.Count + "  ENEMIES " + enemies.Count, SheetLeft - 13f, z - 64f, Body, TextAnchor.MiddleLeft, Ink);
                int truce = DiplomacyPolicy.RaidsOfPeace(war, DiplomacyPolicy.Player, one.FactionId), weaker = BasePolicy.WeakerFor(war, one.FactionId);
                WarOffensive offensive = WarPolicy.OffensiveOf(war);
                bool attacks = offensive != null && offensive.FactionId == one.FactionId && string.Equals(offensive.SectorId, profile.ActiveRun?.SectorId, StringComparison.OrdinalIgnoreCase);
                string state = attacks ? "OFFENSIVE " + offensive.RaidsLeft : DiplomacyPolicy.IsMember(war, one.FactionId) ? "MEMBER" : truce > 0 ? "TRUCE " + truce : weaker > 0 ? "WEAKER " + weaker : string.Empty;
                if (state.Length > 0)
                    Write(state, SheetRight, z - 64f, Body, TextAnchor.MiddleRight, Ink);
                rules.Rule(SheetLeft, z - 88f, SheetRight - SheetLeft);
            }
        }

        private static List<string> LinesOf(AreaFacts one)
        {
            List<string> lines = new List<string> { one.Area.DisplayName };
            lines.Add(!one.IsHeld ? "UNCLAIMED" : WarPolicy.NameOf(one.Area.Holder) + " " + one.Area.Hold + "%" + (one.Area.IsBase ? " HOME" : string.Empty));
            if (one.IsContested)
                lines.Add("VS " + WarPolicy.NameOf(one.Area.Rival));
            else if (!string.IsNullOrEmpty(one.Area.TakenFrom))
                lines.Add("FROM " + WarPolicy.NameOf(one.Area.TakenFrom));
            return lines;
        }

        private static string ClockText()
        {
            if (Snapshot == null || PluginServices.Coordinator.LightPhase == LightPhase.Night)
                return Snapshot == null ? string.Empty : "NIGHT";
            return "NIGHTFALL  " + SovietUiStyle.Clock(Mathf.Max(0f, Snapshot.RemainingDaylightSeconds));
        }

        // ---- Where things go ----

        private static string NameOf(tk2dSprite piece)
        {
            return piece.CurrentSprite != null ? piece.CurrentSprite.name ?? string.Empty : string.Empty;
        }

        private static bool IsBorder(tk2dSprite piece)
        {
            return NameOf(piece).StartsWith("border", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsGround(tk2dSprite piece)
        {
            return NameOf(piece).StartsWith("biome", StringComparison.OrdinalIgnoreCase);
        }

        private static Vector2 Flat(Transform root, Transform one)
        {
            Vector3 local = root.InverseTransformPoint(one.position);
            return new Vector2(local.x, local.z);
        }

        private static Rect Around(Vector2 at, float halfWidth, float halfHeight)
        {
            return Rect.MinMaxRect(at.x - halfWidth, at.y - halfHeight, at.x + halfWidth, at.y + halfHeight);
        }

        private static Vector2 ToPicture(Vector2 at, Rect window)
        {
            return new Vector2(at.x - window.xMin, window.yMax - at.y);
        }

        private static Rect BoundsOf(Transform root, List<tk2dSprite> pieces)
        {
            Vector2 least = new Vector2(float.MaxValue, float.MaxValue), most = -least;
            foreach (tk2dSprite piece in pieces)
            {
                Mesh mesh = piece.GetComponent<MeshFilter>().sharedMesh;
                if (mesh == null)
                    continue;
                foreach (Vector3 vertex in mesh.vertices)
                {
                    Vector3 local = root.InverseTransformPoint(piece.transform.TransformPoint(vertex));
                    least = Vector2.Min(least, new Vector2(local.x, local.z));
                    most = Vector2.Max(most, new Vector2(local.x, local.z));
                }
            }

            return Rect.MinMaxRect(least.x, least.y, most.x, most.y);
        }

        /// <summary>Whoever comes first gets the best place, so several orders are tried and the best outcome counts.</summary>
        private static List<Rect> Arrange(List<Vector2> centers, List<Vector2> sizes, Rect window, List<Rect> marks, Func<Rect, int, float> beyond)
        {
            // What a place costs whatever the other names do, the cheapest first.
            List<KeyValuePair<Rect, float>>[] rooms = new List<KeyValuePair<Rect, float>>[centers.Count];
            Parallel.For(0, centers.Count, i => rooms[i] = RoomsFor(i, centers, sizes[i], window, marks, beyond));
            System.Random rng = new System.Random(5);
            List<Rect> best = null;
            float least = float.MaxValue;
            for (int attempt = 0; attempt < 8; attempt++)
            {
                List<int> order = Enumerable.Range(0, centers.Count).ToList();
                if (attempt > 0)
                    RaidWorldUtil.Shuffle(order, rng);
                Rect[] labels = new Rect[centers.Count];
                float total = 0f;
                for (int round = 0; round < 3; round++)
                {
                    total = 0f;
                    foreach (int i in order)
                    {
                        float cost;
                        labels[i] = FindRoom(i, rooms[i], labels, out cost);
                        total += cost;
                    }
                }

                if (total >= least)
                    continue;
                least = total;
                best = labels.ToList();
            }

            return best;
        }

        /// <summary>For each place how many of its cells lie above and to the left of a cell, and last the same for all of them.</summary>
        private static int[][] SumsOf(int[] nearest, int columns, int rows, int places)
        {
            int[][] sums = new int[places + 1][];
            for (int k = 0; k <= places; k++)
            {
                int[] sum = sums[k] = new int[(columns + 1) * (rows + 1)];
                for (int row = 0; row < rows; row++)
                {
                    int line = 0;
                    for (int column = 0; column < columns; column++)
                    {
                        int whose = nearest[row * columns + column];
                        if (k == places ? whose >= 0 : whose == k)
                            line++;
                        sum[(row + 1) * (columns + 1) + column + 1] = sum[row * (columns + 1) + column + 1] + line;
                    }
                }
            }

            return sums;
        }

        private static int CountIn(int[] sum, int left, int top, int right, int bottom, int columns, int rows)
        {
            left = Mathf.Clamp(left, 0, columns);
            right = Mathf.Clamp(right + 1, left, columns);
            top = Mathf.Clamp(top, 0, rows);
            bottom = Mathf.Clamp(bottom + 1, top, rows);
            int wide = columns + 1;
            return sum[bottom * wide + right] - sum[top * wide + right] - sum[bottom * wide + left] + sum[top * wide + left];
        }

        private static float Away(Rect room, Vector2 at)
        {
            return Vector2.Distance(at, new Vector2(Mathf.Clamp(at.x, room.xMin, room.xMax), Mathf.Clamp(at.y, room.yMin, room.yMax)));
        }

        /// <summary>Around the place, inside the window, with what each one covers of the pictures and the ground.</summary>
        private static List<KeyValuePair<Rect, float>> RoomsFor(int own, List<Vector2> centers, Vector2 size, Rect window, List<Rect> marks, Func<Rect, int, float> beyond)
        {
            List<KeyValuePair<Rect, float>> rooms = new List<KeyValuePair<Rect, float>>();
            Vector2 at = centers[own];
            float width = size.x, height = size.y;
            float reachX = width / 2f + 110f, reachY = height / 2f + 100f;
            for (float across = -reachX; across <= reachX; across += reachX / 9f)
            {
                for (float up = -reachY; up <= reachY; up += reachY / 9f)
                {
                    Vector2 center = at + new Vector2(across, up);
                    if (center.x < window.xMin + width / 2f || center.x > window.xMax - width / 2f || center.y < window.yMin + height / 2f || center.y > window.yMax - height / 2f)
                        continue;
                    Rect room = Around(center, width / 2f, height / 2f);
                    float mine = Away(room, at), straight = Vector2.Distance(center, at);
                    float cost = straight * 8f + Mathf.Abs(across) + beyond(room, own) * 8f;
                    for (int k = 0; k < marks.Count; k++)
                        cost += Covered(room, marks[k]) * 12f;
                    // A name next to the picture of another place would be read as that one's.
                    for (int k = 0; k < centers.Count; k++)
                    {
                        if (k == own)
                            continue;
                        if (Away(room, centers[k]) < mine + 8f)
                            cost += 9000f;
                        if (Vector2.Distance(center, centers[k]) < straight + 12f)
                            cost += 5000f;
                    }

                    rooms.Add(new KeyValuePair<Rect, float>(room, cost));
                }
            }

            return rooms.OrderBy(one => one.Value).ToList();
        }

        /// <summary>The one that costs least with the other names where they are.</summary>
        private static Rect FindRoom(int own, List<KeyValuePair<Rect, float>> rooms, Rect[] labels, out float least)
        {
            Rect best = Rect.zero;
            least = float.MaxValue;
            for (int i = 0; i < rooms.Count && rooms[i].Value < least; i++)
            {
                Rect room = rooms[i].Key;
                float cost = rooms[i].Value;
                for (int k = 0; k < labels.Length && cost < least; k++)
                {
                    if (k != own)
                        cost += Covered(room, labels[k]) * 30f;
                }

                if (cost >= least)
                    continue;
                least = cost;
                best = room;
            }

            return best;
        }

        private static float Covered(Rect room, Rect other)
        {
            float wide = Math.Min(room.xMax, other.xMax) - Math.Max(room.xMin, other.xMin);
            if (wide <= 0f)
                return 0f;
            float high = Math.Min(room.yMax, other.yMax) - Math.Max(room.yMin, other.yMin);
            return high <= 0f ? 0f : wide * high;
        }

        /// <summary>The way out of the sector for a point at its edge, or zero for one inside.</summary>
        private static Vector2 Outward(Vector2 at, Rect window, float reach)
        {
            float west = at.x - window.xMin, east = window.xMax - at.x, south = at.y - window.yMin, north = window.yMax - at.y;
            float least = Mathf.Min(Mathf.Min(west, east), Mathf.Min(south, north));
            if (least > Mathf.Min(window.width, window.height) * reach)
                return Vector2.zero;
            return least == west ? Vector2.left : least == east ? Vector2.right : least == south ? Vector2.down : Vector2.up;
        }

        // ---- The colors ----

        /// <summary>What lies inside the ink of the border. Without a closed border it is the whole window.</summary>
        private static bool[] GroundOf(Transform root, List<tk2dSprite> borders, Rect window, int width, int height, bool report = true)
        {
            bool[] ink = new bool[width * height];
            foreach (tk2dSprite piece in borders)
                Stamp(root, piece, window, width, height, ink);
            ink = Widen(ink, width, height, 4);
            bool[] outside = new bool[ink.Length];
            int[] open = new int[ink.Length];
            int count = 0;
            for (int i = 0; i < ink.Length; i++)
            {
                int x = i % width;
                if (ink[i] || (x > 0 && x < width - 1 && i >= width && i < ink.Length - width))
                    continue;
                outside[i] = true;
                open[count++] = i;
            }

            while (count > 0)
            {
                int i = open[--count], x = i % width;
                for (int way = 0; way < 4; way++)
                {
                    int next = way == 0 ? i - 1 : way == 1 ? i + 1 : way == 2 ? i - width : i + width;
                    if ((way == 0 && x == 0) || (way == 1 && x == width - 1) || next < 0 || next >= ink.Length || ink[next] || outside[next])
                        continue;
                    outside[next] = true;
                    open[count++] = next;
                }
            }

            outside = Widen(outside, width, height, 5);
            int inside = outside.Count(one => !one);
            bool closed = inside > ink.Length * 0.35f;
            if (!closed && report)
                PluginServices.Diagnostics?.LogInfo("[WarMap] The border has a gap: " + borders.Count + " pieces, " + inside * 100 / ink.Length + "% inside.");
            bool[] ground = new bool[ink.Length];
            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                    ground[y * width + x] = closed ? !outside[y * width + x] : x > 40 && y > 40 && x < width - 40 && y < height - 40;
            }

            return ground;
        }

        private static bool[] Widen(bool[] from, int width, int height, int reach)
        {
            bool[] rows = new bool[from.Length], all = new bool[from.Length];
            Parallel.For(0, height, y =>
            {
                int last = -1000;
                for (int x = 0; x < width; x++)
                {
                    if (from[y * width + x]) last = x;
                    if (x - last <= reach) rows[y * width + x] = true;
                }

                last = 100000;
                for (int x = width - 1; x >= 0; x--)
                {
                    if (from[y * width + x]) last = x;
                    if (last - x <= reach) rows[y * width + x] = true;
                }
            });

            Parallel.For(0, width, x =>
            {
                int last = -1000;
                for (int y = 0; y < height; y++)
                {
                    if (rows[y * width + x]) last = y;
                    if (y - last <= reach) all[y * width + x] = true;
                }

                last = 100000;
                for (int y = height - 1; y >= 0; y--)
                {
                    if (rows[y * width + x]) last = y;
                    if (last - y <= reach) all[y * width + x] = true;
                }
            });

            return all;
        }

        /// <summary>Marks where a sprite has ink.</summary>
        private static void Stamp(Transform root, tk2dSprite piece, Rect window, int width, int height, bool[] ink)
        {
            Mesh mesh = piece.GetComponent<MeshFilter>().sharedMesh;
            Texture source = piece.GetComponent<Renderer>().sharedMaterial.mainTexture;
            Texture2D atlas = mesh != null && source != null ? DarkwoodAssetBridge.GetReadableAtlas(source) : null;
            if (atlas == null)
                return;
            Vector2[] at = mesh.vertices.Select(vertex =>
            {
                Vector3 local = root.InverseTransformPoint(piece.transform.TransformPoint(vertex));
                return ToPicture(new Vector2(local.x, local.z), window);
            }).ToArray();
            Vector2[] uv = mesh.uv;
            int[] corners = mesh.triangles;
            NativeArray<Color32> pixels = atlas.GetRawTextureData<Color32>();
            int wide = atlas.width, high = atlas.height;
            for (int t = 0; t + 2 < corners.Length; t += 3)
            {
                Vector2 a = at[corners[t]], b = at[corners[t + 1]], c = at[corners[t + 2]];
                float area = (b.x - a.x) * (c.y - a.y) - (c.x - a.x) * (b.y - a.y);
                if (Mathf.Abs(area) < 0.01f)
                    continue;
                int fromX = Mathf.Max(0, Mathf.FloorToInt(Mathf.Min(a.x, Mathf.Min(b.x, c.x)))), toX = Mathf.Min(width - 1, Mathf.CeilToInt(Mathf.Max(a.x, Mathf.Max(b.x, c.x))));
                int fromY = Mathf.Max(0, Mathf.FloorToInt(Mathf.Min(a.y, Mathf.Min(b.y, c.y)))), toY = Mathf.Min(height - 1, Mathf.CeilToInt(Mathf.Max(a.y, Mathf.Max(b.y, c.y))));
                Vector2 corner = uv[corners[t]], alongS = uv[corners[t + 1]] - corner, alongR = uv[corners[t + 2]] - corner;
                Parallel.For(fromY, toY + 1, y =>
                {
                    for (int x = fromX; x <= toX; x++)
                    {
                        float s = ((x - a.x) * (c.y - a.y) - (c.x - a.x) * (y - a.y)) / area, r = ((b.x - a.x) * (y - a.y) - (x - a.x) * (b.y - a.y)) / area;
                        if (s < 0f || r < 0f || s + r > 1f || ink[y * width + x])
                            continue;
                        int column = Mathf.Clamp((int)((corner.x + alongS.x * s + alongR.x * r) * wide), 0, wide - 1);
                        int row = Mathf.Clamp((int)((corner.y + alongS.y * s + alongR.y * r) * high), 0, high - 1);
                        if (pixels[row * wide + column].a > 89)
                            ink[y * width + x] = true;
                    }
                });
            }
        }

        private static Color32[] Paint(List<AreaFacts> areas, List<Vector2> centers, List<Rect> labels, bool[] ground, int width, int height, string sectorId)
        {
            int seed = EncounterDropService.StableHash(sectorId ?? string.Empty);
            System.Random rng = new System.Random(seed);
            float[] coarse = Crayon.Noise(width, height, 15f, rng), fine = Crayon.Noise(width, height, 3f, rng), rub = Crayon.Noise(width, height, 11f, rng);
            int[] owner = new int[width * height];
            float[] strength = new float[width * height];
            Parallel.For(0, height, y =>
            {
                for (int x = 0; x < width; x++)
                {
                    int i = y * width + x, nearest = 0;
                    if (!ground[i])
                        continue;
                    float first = float.MaxValue, second = float.MaxValue;
                    for (int k = 0; k < centers.Count; k++)
                    {
                        float dx = centers[k].x - x, dy = centers[k].y - y, away = Mathf.Sqrt(dx * dx + dy * dy);
                        if (away < first)
                        {
                            second = first;
                            first = away;
                            nearest = k;
                        }
                        else if (away < second)
                        {
                            second = away;
                        }
                    }

                    owner[i] = nearest;
                    float value = centers.Count < 2 ? 1f : Mathf.Clamp01((second - first - 7f + coarse[i] * 6f + fine[i] * 3f) / 21f);
                    foreach (Rect label in labels)
                    {
                        float across = (x - label.center.x) / (label.width / 2f + 14f), down = (y - label.center.y) / (label.height / 2f + 8f);
                        if (Mathf.Abs(across) > 1.6f || Mathf.Abs(down) > 1.6f)
                            continue;
                        across *= across;
                        down *= down;
                        float r = Mathf.Sqrt(Mathf.Sqrt(across * across + down * down));
                        value *= Mathf.Clamp((r + rub[i] * 0.055f - 0.88f) * 2.3f, 0.03f, 1f);
                    }

                    strength[i] = value;
                }
            });

            Color[] picture = new Color[width * height];
            // No two areas share a spot, so they can be drawn at the same time.
            Parallel.For(0, areas.Count, k =>
            {
                AreaFacts one = areas[k];
                if (!one.IsHeld)
                    return;
                float[] mask = new float[width * height];
                for (int i = 0; i < mask.Length; i++)
                    mask[i] = owner[i] == k ? strength[i] : 0f;
                Crayon.Lay(picture, width, height, one.Area.Holder, one.Area.Hold, mask, 1f, seed + 10 + k);
                if (one.IsContested)
                    Crayon.Lay(picture, width, height, one.Area.Rival, 31, mask, 0.73f, seed + 90 + k);
            });

            return Crayon.RowsOf(picture, width, height);
        }

        // ---- Pieces ----

        private static Texture2D White
        {
            get
            {
                if (_white == null)
                {
                    _white = new Texture2D(2, 2, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave };
                    _white.SetPixels32(Enumerable.Repeat(new Color32(255, 255, 255, 255), 4).ToArray());
                    _white.Apply(false, true);
                }

                return _white;
            }
        }

        private static Texture2D Soft
        {
            get
            {
                if (_soft != null)
                    return _soft;
                const int size = 128;
                Color32[] pixels = new Color32[size * size];
                for (int y = 0; y < size; y++)
                {
                    for (int x = 0; x < size; x++)
                    {
                        float edge = Mathf.Min(Mathf.Min(x, size - 1 - x), Mathf.Min(y, size - 1 - y)) / 8f;
                        pixels[y * size + x] = new Color32(255, 255, 255, (byte)(255f * Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(edge))));
                    }
                }

                _soft = new Texture2D(size, size, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave, wrapMode = TextureWrapMode.Clamp };
                _soft.SetPixels32(pixels);
                _soft.Apply(false, true);
                return _soft;
            }
        }

        private static Texture2D SwatchOf(string side)
        {
            Texture2D swatch;
            if (!_swatches.TryGetValue(side, out swatch) || swatch == null)
                _swatches[side] = swatch = Crayon.Swatch(side, 84, 42);
            return swatch;
        }

        private static void AddSwatch(string side, float x, float z, float y)
        {
            Quad("Swatch", SwatchOf(side), x, z, 84f, 42f, y, Color.white, new Rect(0f, 0f, 1f, 1f));
        }

        /// <summary>One of the map's own pictures. A plain ring for a place that has none.</summary>
        private static void AddIcon(Map map, string name, Vector2 at, Color color, float y = 11f)
        {
            tk2dSprite sprite = global::Core.AddPrefab("UI/UIMapElement", Vector3.zero, Quaternion.Euler(90f, 0f, 0f), map.iconHolder).GetComponent<tk2dSprite>();
            sprite.transform.localScale = Vector3.one;
            sprite.transform.position = map.transform.TransformPoint(new Vector3(Mathf.Round(at.x), y, Mathf.Round(at.y)));
            sprite.SetSprite(sprite.Collection.GetSpriteDefinition(name + "_M") != null ? name + "_M" : "generic_marker");
            sprite.color = color;
            if (name.StartsWith("mini_", StringComparison.OrdinalIgnoreCase))
                sprite.transform.localScale = Vector3.one * 2f;
            // Nothing to point at: its name is written beside it.
            Collider area = sprite.GetComponent<Collider>();
            if (area != null)
                area.enabled = false;
        }

        private static Material MaterialOf(Texture texture)
        {
            if (_shader == null)
                _shader = Shader.Find("tk2d/BlendVertexColor") ?? Shader.Find("Sprites/Default");
            Material material = new Material(_shader) { mainTexture = texture, hideFlags = HideFlags.HideAndDontSave };
            _made.Add(material);
            return material;
        }

        private static GameObject Show(string name, Mesh mesh, Texture texture, float y)
        {
            GameObject one = new GameObject(name);
            one.layer = _root.layer;
            one.transform.SetParent(_root.transform, false);
            one.transform.localPosition = new Vector3(0f, y, 0f);
            mesh.hideFlags = HideFlags.HideAndDontSave;
            mesh.RecalculateBounds();
            _made.Add(mesh);
            one.AddComponent<MeshFilter>().sharedMesh = mesh;
            one.AddComponent<MeshRenderer>().sharedMaterial = MaterialOf(texture);
            return one;
        }

        private static GameObject Quad(string name, Texture texture, float x, float z, float width, float height, float y, Color color, Rect part)
        {
            float left = x - width / 2f, right = x + width / 2f, bottom = z - height / 2f, top = z + height / 2f;
            Mesh mesh = new Mesh
            {
                vertices = new[] { new Vector3(left, 0f, bottom), new Vector3(right, 0f, bottom), new Vector3(left, 0f, top), new Vector3(right, 0f, top) },
                uv = new[] { new Vector2(part.xMin, part.yMin), new Vector2(part.xMax, part.yMin), new Vector2(part.xMin, part.yMax), new Vector2(part.xMax, part.yMax) },
                colors = new[] { color, color, color, color },
                triangles = new[] { 0, 2, 1, 1, 2, 3 }
            };
            return Show(name, mesh, texture, y);
        }

        // ---- Handwriting ----

        private static tk2dFontData Font
        {
            get
            {
                if (_font == null)
                {
                    // The one the journal is written in. Another of the same type does not fit its own picture.
                    GameObject entry = Resources.Load("Prefabs/UI/Journal/JournalEntryText") as GameObject;
                    _font = entry != null ? entry.GetComponent<tk2dTextMesh>().font : null;
                    if (_font == null)
                        _font = Resources.FindObjectsOfTypeAll<tk2dFontData>().First(one => one.material != null && one.useDictionary);
                    _font.inst.InitDictionary();
                }

                return _font;
            }
        }

        private static tk2dFontChar Glyph(char letter)
        {
            tk2dFontData font = Font.inst;
            if (font.useDictionary)
            {
                tk2dFontChar found;
                return font.charDict != null && font.charDict.TryGetValue(letter, out found) ? found : null;
            }

            return font.chars != null && letter < font.chars.Length ? font.chars[letter] : null;
        }

        private static string Clean(string text)
        {
            return new string((text ?? string.Empty).ToUpperInvariant().Replace('\u2019', '\'').Where(letter => letter == ' ' || Glyph(letter) != null && Glyph(letter).advance > 0f).ToArray());
        }

        private static float WidthOf(string text, float size)
        {
            return Clean(text).Sum(letter => Glyph(letter) != null ? Glyph(letter).advance + 1f : 5f) * size;
        }

        private static string Fit(string text, float width)
        {
            while (text.Length > 4 && WidthOf(text, Body) > width)
                text = text.Substring(0, text.Length - 3).TrimEnd(' ', '/', ':', '.') + ".";
            return text;
        }

        private static void Write(string text, float x, float z, float size, TextAnchor anchor, Color color)
        {
            text = Clean(text);
            // Twice, half a stroke apart: the thin lettering has to stand out on top of the colors.
            for (int pass = 0; pass < 2; pass++)
            {
                GameObject one = new GameObject("Text");
                one.SetActive(false);
                one.layer = _root.layer;
                one.transform.SetParent(_root.transform, false);
                one.transform.localPosition = new Vector3(Mathf.Round(x) + pass * 0.8f, TextY + pass * 0.1f, Mathf.Round(z));
                one.transform.localRotation = Quaternion.Euler(90f, 0f, 0f);
                one.AddComponent<MeshFilter>();
                one.AddComponent<MeshRenderer>();
                tk2dTextMesh mesh = one.AddComponent<tk2dTextMesh>();
                mesh.dontChangeForZH = true;
                mesh.font = Font;
                mesh.maxChars = Mathf.Max(1, text.Length);
                mesh.anchor = anchor;
                mesh.scale = new Vector3(size, size, 1f);
                mesh.Spacing = 1f;
                mesh.color = color;
                mesh.text = text;
                one.SetActive(true);
                mesh.ForceBuild();
            }
        }

        /// <summary>Lines drawn by hand, all in one mesh.</summary>
        private sealed class Strokes
        {
            private readonly List<Vector3> _corners = new List<Vector3>();
            private readonly List<int> _triangles = new List<int>();
            private readonly System.Random _rng;

            internal Strokes(System.Random rng)
            {
                _rng = rng;
            }

            private void Line(Vector2 from, Vector2 to, float width)
            {
                Vector2 along = (to - from).normalized, side = new Vector2(-along.y, along.x) * width / 2f;
                from -= along * width * 0.3f;
                to += along * width * 0.3f;
                int first = _corners.Count;
                foreach (Vector2 corner in new[] { from - side, to - side, from + side, to + side })
                    _corners.Add(new Vector3(corner.x, 0f, corner.y));
                // Seen from both sides, whichever way the line runs.
                _triangles.AddRange(new[] { first, first + 2, first + 1, first + 1, first + 2, first + 3, first, first + 1, first + 2, first + 1, first + 3, first + 2 });
            }

            internal void Rule(float x, float z, float width)
            {
                for (int pass = 0; pass < 2; pass++)
                {
                    float slope = (pass - 0.5f) * 0.009f;
                    Vector2 last = Vector2.zero;
                    for (float at = pass * 12f; at <= width - pass * 8f; at += 12f)
                    {
                        Vector2 next = new Vector2(x + at, z + Crayon.Range(_rng, -1f, 1f) - pass + at * slope);
                        if (at > pass * 12f)
                            Line(last, next, 2f - pass * 0.7f);
                        last = next;
                    }
                }
            }

            internal void Arrow(Vector2 from, Vector2 to)
            {
                for (int pass = 0; pass < 2; pass++)
                {
                    Vector2 middle = Vector2.Lerp(from, to, 0.55f) + new Vector2(Crayon.Range(_rng, -3f, 3f), Crayon.Range(_rng, -3f, 3f));
                    Line(from, middle, 3f);
                    Line(middle, to, 3f);
                }

                float angle = Mathf.Atan2(to.y - from.y, to.x - from.x);
                foreach (float turn in new[] { -0.53f, 0.47f })
                    Line(to, to - new Vector2(Mathf.Cos(angle + turn), Mathf.Sin(angle + turn)) * 19f, 3f);
            }

            /// <summary>Pairs of x and y from a middle, y down.</summary>
            internal void Path(Vector2 at, float width, params float[] points)
            {
                for (int i = 2; i + 1 < points.Length; i += 2)
                    Line(at + new Vector2(points[i - 2], -points[i - 1]), at + new Vector2(points[i], -points[i + 1]), width);
            }

            internal void Build(string name, Color color, float y)
            {
                if (_corners.Count == 0)
                    return;
                Mesh mesh = new Mesh();
                mesh.SetVertices(_corners);
                mesh.SetUVs(0, _corners.Select(one => new Vector2(0.5f, 0.5f)).ToList());
                mesh.SetColors(_corners.Select(one => color).ToList());
                mesh.SetTriangles(_triangles, 0);
                Show(name, mesh, White, y);
            }
        }
    }
}
