using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Economy;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Domain.Services;
using DarkwoodExtraction.Plugin.Raid;
using DarkwoodExtraction.Plugin.Runtime;
using HarmonyLib;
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
    internal static class WarMap
    {
        private const float PaperShift = -308f;
        private const float WindowWidth = 730f;
        private const float WindowHeight = 700f;
        private const float WindowZ = -2f;
        private const float MaxZoom = 1.95f;
        private const float SheetX = 777f;
        private const float SheetZ = -3f;
        private const float SheetWidth = 642f;
        private const float SheetHeight = 960f;
        private const float SheetLeft = 538f;
        private const float SheetRight = 1044f;
        private const float RowPitch = 153f;
        private const float LineHeight = 31f;
        /// <summary>Of the game's handwriting, in its own pixels. Everything is drawn at twice that, titles at three times.</summary>
        private const float Body = 2f;
        private const float Title = 3f;
        private const float InkY = 9f;
        private const float TextY = 14f;
        private const int MaxJobs = 4;
        private static readonly Color Ink = new Color32(10, 8, 7, 255);
        private static readonly Color RuleInk = new Color32(48, 40, 34, 255);
        private static readonly Color YouInk = new Color(0.78f, 0.05f, 0.04f, 1f);

        private static GameObject _root;
        private static float _scale = 1f;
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
        private static List<Rect> _labels;
        private static string _labelsOf;

        /// <summary>The last state of the raid, for the clock and the jobs.</summary>
        internal static RaidHudSnapshot Snapshot;

        internal static bool IsOpen
        {
            get { return Singleton<Map>.Instance != null && Singleton<Map>.Instance.opened; }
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
            float scale = map.transform.lossyScale.x;
            map.transform.position = new Vector3(Mathf.Round(Screen.width / 2f + PaperShift * scale), map.transform.position.y, Mathf.Round(Screen.height / 2f));
            if (map.biomeName != null)
                map.biomeName.gameObject.SetActive(false);
        }

        internal static void Close()
        {
            if (_root != null)
                UnityEngine.Object.Destroy(_root);
            _root = null;
            foreach (UnityEngine.Object one in _made)
                UnityEngine.Object.Destroy(one);
            _made.Clear();
        }

        private static void Build(Map map, List<AreaFacts> areas)
        {
            RaidDefinition raid = PluginServices.Coordinator.ActiveRaid;
            Transform root = map.transform;
            _scale = root.lossyScale.x;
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
            float zoom = Mathf.Min(MaxZoom, Mathf.Min(WindowWidth / natural.width, WindowHeight / natural.height));
            Func<Vector2, Vector2> place = at => (at - natural.center) * zoom + new Vector2(0f, WindowZ);
            Func<Vector3, Vector2> project = world =>
            {
                Vector3 local = root.InverseTransformPoint(map.iconHolder.transform.TransformPoint(new Vector3(world.x / worldScale, 0f, world.z / worldScale)));
                return place(new Vector2(local.x, local.z));
            };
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
            taken.Add(Around(new Vector2(Mathf.Round(you.x / 16f) * 16f, Mathf.Round(you.y / 16f) * 16f), 28f, 28f));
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
                Vector2 at = project(new Vector3(exit.WorldX, 0f, exit.WorldZ)), way = Outward(at, window);
                if (way == Vector2.zero)
                    continue;
                arrows.Add(new[] { at + way * 20f, at + way * 78f });
                taken.Add(Around(at + way * 49f, 8f + 29f * Mathf.Abs(way.x), 8f + 29f * Mathf.Abs(way.y)));
            }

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
            Func<Rect, int, float> beyond = (room, own) =>
            {
                float bad = 0f;
                for (float x = room.xMin - 10f; x <= room.xMax + 10f; x += cell)
                {
                    for (float y = room.yMin; y <= room.yMax; y += cell)
                    {
                        int column = (int)((x - window.xMin) / cell), row = (int)((window.yMax - y) / cell);
                        int whose = x < window.xMin || y > window.yMax || column >= columns || row >= rows ? -1 : nearest[row * columns + column];
                        bad += whose < 0 ? 1f : whose != own ? 0.012f : 0f;
                    }
                }

                return bad * 64f;
            };
            List<List<string>> texts = areas.Select(LinesOf).ToList();
            string layout = shape + string.Join("|", texts.Select(lines => string.Join("/", lines.ToArray())).ToArray()) + taken[0];
            if (_labels == null || _labelsOf != layout)
            {
                _labels = Arrange(centers, texts.Select(lines => new Vector2(lines.Max(line => WidthOf(line, Body)) + 8f, lines.Count * LineHeight)).ToList(), window, taken, beyond);
                _labelsOf = layout;
            }

            List<Rect> labels = _labels;
            for (int i = 0; i < areas.Count; i++)
            {
                for (int k = 0; k < texts[i].Count; k++)
                    Write(texts[i][k], labels[i].center.x, labels[i].yMax - (k + 0.5f) * LineHeight, Body, TextAnchor.MiddleCenter, Ink);
            }

            string state = shape + string.Join("|", areas.Select((one, i) => one.IsHeld + " " + one.Area.Holder + " " + one.Area.Hold + " " + (one.IsContested ? one.Area.Rival : string.Empty) + " " + labels[i]).ToArray());
            if (_pigment == null || _pigmentOf != state)
            {
                if (_pigment != null)
                    UnityEngine.Object.Destroy(_pigment);
                _pigment = Paint(areas, areas.Select(one => ToPicture(project(one.Center), window)).ToList(),
                    labels.Select(label => new Rect(label.xMin - window.xMin, window.yMax - label.yMax, label.width, label.height)).ToList(), ground, width, height, raid.SectorId);
                _pigmentOf = state;
            }

            Quad("Areas", _pigment, window.center.x, window.center.y, window.width, window.height, paper + 3f, Color.white, new Rect(0f, 0f, 1f, 1f));

            // ---- Everything written on the map ----

            System.Random hand = new System.Random(887);
            Strokes ink = new Strokes(hand);
            Strokes rules = new Strokes(hand);
            float left = -466f + 95f, right = 392f;
            Write(raid.DisplayName, left, 420f, Title, TextAnchor.MiddleLeft, Ink);
            rules.Rule(left - 5f, 393f, WidthOf(raid.DisplayName, Title) + 30f);
            string clock = ClockText();
            if (clock.Length > 0)
                Write(clock, right, 420f, Body, TextAnchor.MiddleRight, Ink);
            AddIcon(map, "gps", you, YouInk);

            foreach (Vector2[] arrow in arrows)
                ink.Arrow(arrow[0], arrow[1]);

            float keyZ = -432f;
            AddIcon(map, "generic_marker", new Vector2(left - 52f, keyZ), Color.white);
            ink.Arrow(new Vector2(left - 34f, keyZ), new Vector2(left + 12f, keyZ));
            Write("EXIT", left + 26f, keyZ, Body, TextAnchor.MiddleLeft, Ink);
            AddIcon(map, "gps", new Vector2(left + 136f, keyZ), YouInk);
            Write("YOU", left + 160f, keyZ, Body, TextAnchor.MiddleLeft, Ink);
            AddSwatch(Crayon.Mutants, left + 280f, keyZ, paper + 3f);
            Write("MUTANTS", left + 328f, keyZ, Body, TextAnchor.MiddleLeft, Ink);
            Write("BARE: UNCLAIMED", left + 500f, keyZ, Body, TextAnchor.MiddleLeft, Ink);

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
            WriteJobs(rules, raid);
            ink.Build("Ink", Ink);
            rules.Build("Rules", RuleInk);
        }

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
                float z = 350f - i * RowPitch;
                AddSwatch(one.FactionId, SheetLeft + 28f, z, paper - 3f);
                Write(WarPolicy.NameOf(one.FactionId), SheetLeft + 78f, z, Body, TextAnchor.MiddleLeft, Ink);
                int standing = FactionStandingPolicy.GetStanding(profile, one.FactionId);
                Write(FactionStandingPolicy.FormatStanceLabel(encounters.GetLiveStance(one.FactionId)) + " " + (standing > 0 ? "+" : string.Empty) + standing,
                    SheetRight, z, Body, TextAnchor.MiddleRight, Ink);

                string rival = "VS " + WarPolicy.NameOf(FactionStandingPolicy.RivalOf(one.FactionId));
                string men = "MEN " + PeopleRoster.CountMen(profile, one.FactionId) + "/" + PeopleRoster.FactionSize;
                string held = "AREAS " + BasePolicy.CountAreas(war, one.FactionId);
                Write(men + "  " + held, SheetLeft - 10f, z - 38f, Body, TextAnchor.MiddleLeft, Ink);
                Write(rival, SheetRight, z - 38f, Body, TextAnchor.MiddleRight, Ink);

                List<Person> friends, enemies;
                PeopleRoster.Known(profile, one.FactionId, out friends, out enemies);
                Write("FRIENDS " + friends.Count + "  ENEMIES " + enemies.Count, SheetLeft - 10f, z - 75f, Body, TextAnchor.MiddleLeft, Ink);
                int truce = DiplomacyPolicy.RaidsOfPeace(war, DiplomacyPolicy.Player, one.FactionId), weaker = BasePolicy.WeakerFor(war, one.FactionId);
                string state = DiplomacyPolicy.IsMember(war, one.FactionId) ? "MEMBER" : truce > 0 ? "TRUCE " + truce : weaker > 0 ? "WEAKER " + weaker : string.Empty;
                if (state.Length > 0)
                    Write(state, SheetRight, z - 75f, Body, TextAnchor.MiddleRight, Ink);
                rules.Rule(SheetLeft, z - 103f, SheetRight - SheetLeft);
            }
        }

        private static void WriteJobs(Strokes rules, RaidDefinition raid)
        {
            List<string> jobs = JobsOf(raid);
            if (jobs.Count == 0)
                return;
            float z = 350f - FactionStandingPolicy.All.Count * RowPitch + 6f;
            Write("JOBS", SheetLeft, z, Title, TextAnchor.MiddleLeft, Ink);
            rules.Rule(SheetLeft - 4f, z - 26f, 120f);
            for (int i = 0; i < jobs.Count && i < MaxJobs; i++)
                Write(Fit("- " + jobs[i], SheetRight - SheetLeft), SheetLeft, z - 54f - i * 36f, Body, TextAnchor.MiddleLeft, Ink);
        }

        private static List<string> JobsOf(RaidDefinition raid)
        {
            CampaignProfile profile = PluginServices.Coordinator.CurrentProfile;
            ContentCatalog catalog = PluginServices.Catalog;
            List<string> jobs = new List<string>();
            foreach (RadioCall call in DiplomacyPolicy.OpenCalls(profile.War).Where(one => one.Accepted).OrderBy(one => one.SectorId == raid.SectorId ? 0 : 1))
                jobs.Add(DiplomacyPolicy.Describe(call, catalog) + (call.Amount > 1 ? "  " + call.Done + "/" + call.Amount : string.Empty));
            foreach (ContractProgressEntry entry in profile.Contracts != null ? profile.Contracts.ActiveContracts : new List<ContractProgressEntry>())
            {
                ContractDefinition contract = entry != null && !entry.Claimed ? catalog.FindContract(entry.ContractId) : null;
                if (contract != null && (string.IsNullOrEmpty(contract.SectorId) || contract.SectorId == raid.SectorId))
                    jobs.Add(contract.Title + "  " + (entry.Completed ? "DONE" : entry.Progress + "/" + entry.Target));
            }

            VaultHudState vault = Snapshot != null && !raid.IsBase ? Snapshot.Vault : null;
            if (vault != null && vault.Present && vault.State == VaultLifecycleState.Locked)
                jobs.Add(vault.DisplayName + (string.IsNullOrEmpty(vault.CardinalHint) ? string.Empty : " / " + vault.CardinalHint) + (vault.PlayerHasKey ? " / KEY READY" : " / NEEDS KEY"));
            return jobs;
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
                        labels[i] = FindRoom(i, centers, sizes[i], window, marks, labels, beyond, out cost);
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

        private static float Away(Rect room, Vector2 at)
        {
            return Vector2.Distance(at, new Vector2(Mathf.Clamp(at.x, room.xMin, room.xMax), Mathf.Clamp(at.y, room.yMin, room.yMax)));
        }

        /// <summary>Around the place, wherever it covers the least and stays inside.</summary>
        private static Rect FindRoom(int own, List<Vector2> centers, Vector2 size, Rect window, List<Rect> marks, Rect[] labels, Func<Rect, int, float> beyond, out float least)
        {
            Vector2 at = centers[own];
            float width = size.x, height = size.y;
            Rect best = Rect.zero;
            least = float.MaxValue;
            float reachX = width / 2f + 110f, reachY = height / 2f + 100f;
            for (float across = -reachX; across <= reachX; across += reachX / 9f)
            {
                for (float up = -reachY; up <= reachY; up += reachY / 9f)
                {
                    Vector2 center = at + new Vector2(across, up);
                    if (center.x < window.xMin + width / 2f || center.x > window.xMax - width / 2f || center.y < window.yMin + height / 2f || center.y > window.yMax - height / 2f)
                        continue;
                    Rect room = Around(center, width / 2f, height / 2f);
                    float cost = Vector2.Distance(center, at) * 8f + Mathf.Abs(across);
                    foreach (Rect other in marks)
                        cost += Covered(room, other) * 20f;
                    // A name next to the picture of another place would be read as that one's.
                    float mine = Away(room, at), straight = Vector2.Distance(center, at);
                    for (int k = 0; k < centers.Count; k++)
                    {
                        if (k == own)
                            continue;
                        cost += Covered(room, labels[k]) * 30f;
                        if (Away(room, centers[k]) < mine + 8f)
                            cost += 9000f;
                        if (Vector2.Distance(center, centers[k]) < straight + 12f)
                            cost += 5000f;
                    }

                    if (cost < least)
                        cost += beyond(room, own) * 8f;
                    if (cost >= least)
                        continue;
                    least = cost;
                    best = room;
                }
            }

            return best;
        }

        private static float Covered(Rect room, Rect other)
        {
            return Mathf.Max(0f, Mathf.Min(room.xMax, other.xMax) - Mathf.Max(room.xMin, other.xMin))
                * Mathf.Max(0f, Mathf.Min(room.yMax, other.yMax) - Mathf.Max(room.yMin, other.yMin));
        }

        /// <summary>The way out of the sector for a point at its edge, or zero for one inside.</summary>
        private static Vector2 Outward(Vector2 at, Rect window)
        {
            float west = at.x - window.xMin, east = window.xMax - at.x, south = at.y - window.yMin, north = window.yMax - at.y;
            float least = Mathf.Min(Mathf.Min(west, east), Mathf.Min(south, north));
            if (least > Mathf.Min(window.width, window.height) * 0.22f)
                return Vector2.zero;
            return least == west ? Vector2.left : least == east ? Vector2.right : least == south ? Vector2.down : Vector2.up;
        }

        // ---- The colors ----

        /// <summary>What lies inside the ink of the border. Without a closed border it is the whole window.</summary>
        private static bool[] GroundOf(Transform root, List<tk2dSprite> borders, Rect window, int width, int height)
        {
            bool[] ink = new bool[width * height];
            foreach (tk2dSprite piece in borders)
                Stamp(root, piece, window, width, height, ink);
            ink = Widen(ink, width, height, 4);
            bool[] outside = new bool[ink.Length];
            Queue<int> open = new Queue<int>();
            Action<int> visit = i =>
            {
                if (ink[i] || outside[i])
                    return;
                outside[i] = true;
                open.Enqueue(i);
            };
            for (int x = 0; x < width; x++)
            {
                visit(x);
                visit((height - 1) * width + x);
            }

            for (int y = 0; y < height; y++)
            {
                visit(y * width);
                visit(y * width + width - 1);
            }

            while (open.Count > 0)
            {
                int i = open.Dequeue(), x = i % width, y = i / width;
                if (x > 0) visit(i - 1);
                if (x < width - 1) visit(i + 1);
                if (y > 0) visit(i - width);
                if (y < height - 1) visit(i + width);
            }

            outside = Widen(outside, width, height, 5);
            int inside = outside.Count(one => !one);
            bool closed = inside > ink.Length * 0.35f;
            if (!closed)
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
            for (int y = 0; y < height; y++)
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
            }

            for (int x = 0; x < width; x++)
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
            }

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
            for (int t = 0; t + 2 < corners.Length; t += 3)
            {
                Vector2 a = at[corners[t]], b = at[corners[t + 1]], c = at[corners[t + 2]];
                float area = (b.x - a.x) * (c.y - a.y) - (c.x - a.x) * (b.y - a.y);
                if (Mathf.Abs(area) < 0.01f)
                    continue;
                int fromX = Mathf.Max(0, Mathf.FloorToInt(Mathf.Min(a.x, Mathf.Min(b.x, c.x)))), toX = Mathf.Min(width - 1, Mathf.CeilToInt(Mathf.Max(a.x, Mathf.Max(b.x, c.x))));
                int fromY = Mathf.Max(0, Mathf.FloorToInt(Mathf.Min(a.y, Mathf.Min(b.y, c.y)))), toY = Mathf.Min(height - 1, Mathf.CeilToInt(Mathf.Max(a.y, Mathf.Max(b.y, c.y))));
                for (int y = fromY; y <= toY; y++)
                {
                    for (int x = fromX; x <= toX; x++)
                    {
                        float s = ((x - a.x) * (c.y - a.y) - (c.x - a.x) * (y - a.y)) / area, r = ((b.x - a.x) * (y - a.y) - (x - a.x) * (b.y - a.y)) / area;
                        if (s < 0f || r < 0f || s + r > 1f || ink[y * width + x])
                            continue;
                        Vector2 from = uv[corners[t]] + (uv[corners[t + 1]] - uv[corners[t]]) * s + (uv[corners[t + 2]] - uv[corners[t]]) * r;
                        if (atlas.GetPixel((int)(from.x * atlas.width), (int)(from.y * atlas.height)).a > 0.35f)
                            ink[y * width + x] = true;
                    }
                }
            }
        }

        private static Texture2D Paint(List<AreaFacts> areas, List<Vector2> centers, List<Rect> labels, bool[] ground, int width, int height, string sectorId)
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

            return Crayon.ToTexture(picture, width, height);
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

        private static void AddSwatch(string side, float x, float z, float y)
        {
            Texture2D swatch;
            if (!_swatches.TryGetValue(side, out swatch) || swatch == null)
                _swatches[side] = swatch = Crayon.Swatch(side, 84, 42);
            Quad("Swatch", swatch, x, z, 84f, 42f, y, Color.white, new Rect(0f, 0f, 1f, 1f));
        }

        /// <summary>One of the map's own pictures. A plain ring for a place that has none.</summary>
        private static void AddIcon(Map map, string name, Vector2 at, Color color)
        {
            tk2dSprite sprite = global::Core.AddPrefab("UI/UIMapElement", Vector3.zero, Quaternion.Euler(90f, 0f, 0f), map.iconHolder).GetComponent<tk2dSprite>();
            sprite.transform.localScale = Vector3.one;
            sprite.transform.position = map.transform.TransformPoint(new Vector3(Mathf.Round(at.x), 11f, Mathf.Round(at.y)));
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

        private static void Show(string name, Mesh mesh, Texture texture, float y)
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
        }

        private static void Quad(string name, Texture texture, float x, float z, float width, float height, float y, Color color, Rect part)
        {
            float left = x - width / 2f, right = x + width / 2f, bottom = z - height / 2f, top = z + height / 2f;
            Mesh mesh = new Mesh
            {
                vertices = new[] { new Vector3(left, 0f, bottom), new Vector3(right, 0f, bottom), new Vector3(left, 0f, top), new Vector3(right, 0f, top) },
                uv = new[] { new Vector2(part.xMin, part.yMin), new Vector2(part.xMax, part.yMin), new Vector2(part.xMin, part.yMax), new Vector2(part.xMax, part.yMax) },
                colors = new[] { color, color, color, color },
                triangles = new[] { 0, 2, 1, 1, 2, 3 }
            };
            Show(name, mesh, texture, y);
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

            internal void Build(string name, Color color)
            {
                if (_corners.Count == 0)
                    return;
                Mesh mesh = new Mesh();
                mesh.SetVertices(_corners);
                mesh.SetUVs(0, _corners.Select(one => new Vector2(0.5f, 0.5f)).ToList());
                mesh.SetColors(_corners.Select(one => color).ToList());
                mesh.SetTriangles(_triangles, 0);
                Show(name, mesh, White, InkY);
            }
        }
    }
}
