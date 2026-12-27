using System;
using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Contracts;
using DarkwoodExtraction.Domain.Services;
using DarkwoodExtraction.Plugin.Presentation;
using DarkwoodExtraction.Plugin.Raid;
using DarkwoodExtraction.Plugin.Runtime;
using UnityEngine;
using UObject = UnityEngine.Object;

namespace DarkwoodExtraction.Plugin.Hideout
{
    /// <summary>
    /// The dirt on the floors of the house, and cleaning it. Dirt, cables and debris of the native rooms are painted into one
    /// picture, so clean native boards are laid over it, which come into view around every spot that has been cleaned.
    /// </summary>
    internal sealed class HideoutMessView
    {
        private const string LogTag = "[Mess] ";
        private const float CleanFloorY = -79f;
        /// <summary>On every floor, and below everything that stands on it.</summary>
        private const float PileY = -70f;
        private const float MeshStep = 32f;
        private const float EdgeSoftness = 90f;
        private const string ShadeName = "Level_ao_med_cottage_tree_01";
        /// <summary>This far from the walls their own shading is gone in a restored room.</summary>
        private const float WallShade = 40f;
        private const float RevealPerSecond = 0.9f;
        private const float PlayerReach = 85f;
        private const float StandStill = 25f;
        private const float RetrySeconds = 2f;
        private const float SweepSeconds = 0.55f;
        private static readonly string[] SweepSounds = { "footstep_branches_add", "walk_clothes_noises", "hit_carfulStep" };

        internal sealed class Pile
        {
            internal HideoutMessRecord Record;
            internal MessKind Kind;
            internal GameObject Go;
            internal tk2dBaseSprite[] Sprites;
            internal Color[] Colors;
            internal Vector3 Scale;
            /// <summary>From 0 to 1. Not saved: a spot that is left half done is dirty again on the next visit.</summary>
            internal float Done;
            internal float RetryAt;
            internal TeamMate Cleaner;

            internal Vector3 Position
            {
                get { return new Vector3(Record.X, 0f, Record.Z); }
            }
        }

        private sealed class Floor
        {
            internal MessRoom Room;
            internal HideoutRoomRestoration Rects;
            internal Mesh Mesh;
            internal Vector2[] Points;
            internal float[] Shown;
            internal float[] Wanted;
            internal Color[] Colors;
            internal bool Moving;
        }

        /// <summary>The native shading over the whole house. The gaps of the ruin are painted into it.</summary>
        private sealed class Shade
        {
            internal Renderer Native;
            internal Floor Over;
            internal Mesh Mesh;
            internal Vector2[] Points;
            /// <summary>For each point the closest one of the floor below.</summary>
            internal int[] Nearest;
            internal Color[] Colors;
            internal float Alpha;
        }

        private readonly IDiagnosticsService _diagnostics;
        private readonly List<Pile> _piles = new List<Pile>();
        private readonly List<Floor> _floors = new List<Floor>();
        private readonly List<GameObject> _owned = new List<GameObject>();
        private Shade _shade;
        private bool _active;
        private bool _treeFelled;
        private float _nextSweep;
        private Vector3 _playerWas;

        internal HideoutMessView(IDiagnosticsService diagnostics)
        {
            _diagnostics = diagnostics;
        }

        internal IReadOnlyList<Pile> Piles
        {
            get { return _piles; }
        }

        /// <summary>The spot the player could clean from where he stands, or null.</summary>
        internal Pile InReach { get; private set; }
        internal bool PlayerCleans { get; private set; }

        private static MessConfig Config
        {
            get { return PluginServices.Catalog?.Mess ?? new MessConfig(); }
        }

        /// <summary>Brings the floors in line with the campaign. The first time at once, later ones bit by bit.</summary>
        internal void Show(CampaignProfile profile)
        {
            var first = !_active;
            _active = true;
            var wanted = HideoutMessPolicy.Of(profile).Where(m => m != null).ToList();
            foreach (var pile in _piles.Where(p => !wanted.Exists(m => m.Id == p.Record.Id)).ToList())
                Remove(pile);
            foreach (var record in wanted.Where(m => !_piles.Exists(p => p.Record.Id == m.Id)))
                Guard("pile " + record.Id, () => Add(record));
            if (first)
            {
                foreach (var room in PluginServices.Catalog?.HideoutVisuals?.Rooms ?? new List<HideoutRoomRestoration>())
                    Guard("floor " + room.Room, () => Lay(room));
                Guard("shading", LayShade);
                _diagnostics?.LogInfo(LogTag + _piles.Count + " spots, " + HideoutMessPolicy.PercentClean(Config, profile) + "% clean");
            }
            var dirty = new HashSet<string>(wanted.Select(m => m.Id));
            foreach (var floor in _floors)
                Aim(floor, dirty, first);
            DrawShade();
        }

        internal void Cleanup()
        {
            foreach (var floor in _floors.Where(f => f.Mesh != null))
                UObject.Destroy(floor.Mesh);
            if (_shade != null)
            {
                UObject.Destroy(_shade.Mesh);
                if (_shade.Native != null)
                    _shade.Native.enabled = true;
                _shade = null;
            }
            foreach (var go in _owned.Where(g => g != null))
                UObject.Destroy(go);
            _owned.Clear();
            _floors.Clear();
            _piles.Clear();
            _active = false;
            _treeFelled = false;
            InReach = null;
            PlayerCleans = false;
        }

        // ---- piles -----------------------------------------------------------------------

        private void Add(HideoutMessRecord record)
        {
            var kind = Config.Find(record.Kind);
            if (kind == null || kind.Looks.Count == 0)
                return;
            var look = kind.Looks[Mathf.Clamp(record.Look, 0, kind.Looks.Count - 1)];
            // Overlapping pictures at the same height would flicker.
            var y = PileY + _piles.Count % 40 * 0.1f;
            var go = (PluginServices.HideoutProjection as HideoutProjectionService)?.SpawnPicture(_owned, look.Prefab, "Mess_" + record.Id, new Vector2(record.X, record.Z), y, record.Yaw, look.Size);
            if (go == null)
                return;
            var sprites = go.GetComponentsInChildren<tk2dBaseSprite>(true);
            _piles.Add(new Pile { Record = record, Kind = kind, Go = go, Sprites = sprites, Colors = sprites.Select(s => s.color).ToArray(), Scale = go.transform.localScale });
        }

        private void Remove(Pile pile)
        {
            _piles.Remove(pile);
            if (InReach == pile)
                InReach = null;
            if (pile.Go == null)
                return;
            _owned.Remove(pile.Go);
            UObject.Destroy(pile.Go);
        }

        private static void Draw(Pile pile)
        {
            if (pile.Go == null)
                return;
            // A pile gets smaller, and both piles and stains fade away.
            pile.Go.transform.localScale = pile.Scale * Mathf.Lerp(1f, 0.55f, pile.Done);
            HideoutProjectionService.CenterOn(pile.Go, new Vector2(pile.Record.X, pile.Record.Z));
            for (var i = 0; i < pile.Sprites.Length; i++)
            {
                if (pile.Sprites[i] == null)
                    continue;
                var color = pile.Colors[i];
                color.a *= Mathf.Lerp(1f, 0.25f, pile.Done);
                pile.Sprites[i].color = color;
            }
        }

        /// <summary>The closest spot that nobody else is busy with.</summary>
        internal Pile FindFor(TeamMate mate)
        {
            return _piles.Where(p => p.Done < 1f && (p.Cleaner == null || p.Cleaner == mate || p.Cleaner.Mess != p || !p.Cleaner.IsUp) && !(PlayerCleans && p == InReach))
                .OrderBy(p => RaidWorldUtil.FlatDistance(p.Position, mate.transform.position)).FirstOrDefault();
        }

        /// <summary>Works on a spot. True once it is clean.</summary>
        internal bool Work(Pile pile, float seconds, bool byPlayer)
        {
            if (!_piles.Contains(pile))
                return true;
            pile.Done = Mathf.Min(1f, pile.Done + seconds / Mathf.Max(0.1f, pile.Kind.Seconds));
            Draw(pile);
            if (pile.Done < 1f || Time.time < pile.RetryAt)
                return false;
            pile.RetryAt = Time.time + RetrySeconds;
            return (PluginServices.Coordinator as RaidCoordinator)?.RequestCleanMess(pile.Record.Id, byPlayer) == true;
        }

        // ---- the player ------------------------------------------------------------------

        /// <param name="free">The player is up and no panel is open.</param>
        internal void Tick(bool free)
        {
            if (!_active)
                return;
            foreach (var floor in _floors.Where(f => f.Moving))
            {
                Reveal(floor, Time.deltaTime);
                if (_shade != null && _shade.Over == floor)
                    DrawShade();
            }

            var helper = Config.HelperSpeed;
            foreach (var mate in TeamMate.All)
            {
                if (mate == null || !mate.CleansNow || mate.Mess == null)
                    continue;
                if (Time.time >= mate.NextSweepAt)
                {
                    mate.NextSweepAt = Time.time + SweepSeconds * 1.4f;
                    PlaySweep(mate.transform.position, 0.4f);
                }
                if (Work(mate.Mess, Time.deltaTime * helper, false))
                    mate.StopCleaning();
            }

            var player = Player.Instance;
            var wasCleaning = PlayerCleans;
            PlayerCleans = false;
            if (!free || player == null)
            {
                InReach = null;
                return;
            }
            var here = player.transform.position;
            var speed = Time.deltaTime > 0f ? RaidWorldUtil.FlatDistance(here, _playerWas) / Time.deltaTime : 0f;
            _playerWas = here;
            var closest = _piles.Where(p => p.Go != null).OrderBy(p => RaidWorldUtil.FlatDistance(p.Position, here)).FirstOrDefault();
            // The one he is at stays chosen until he is done with it or walks off.
            if (!wasCleaning || InReach == null || RaidWorldUtil.FlatDistance(InReach.Position, here) > PlayerReach)
                InReach = closest != null && RaidWorldUtil.FlatDistance(closest.Position, here) <= PlayerReach ? closest : null;
            if (InReach == null || !CleanInput.Held || speed > StandStill || Time.deltaTime <= 0f)
                return;
            PlayerCleans = true;
            Sweep(here);
            Work(InReach, Time.deltaTime, true);
        }

        private void Sweep(Vector3 at)
        {
            if (Time.time < _nextSweep)
                return;
            _nextSweep = Time.time + SweepSeconds;
            PlaySweep(at, 0.8f);
        }

        internal static void PlaySweep(Vector3 at, float volume)
        {
            RaidWorldUtil.PlayFirstValid(at, volume, SweepSounds);
        }

        // ---- floors ----------------------------------------------------------------------

        /// <summary>Cuts a side at every line of a fine grid, on which the picture may also start again.</summary>
        private static List<Vector2> Cuts(float from, float to)
        {
            var cuts = new List<Vector2>();
            while (from < to - 0.01f)
            {
                var next = Mathf.Min(to, (Mathf.Floor(from / MeshStep + 0.001f) + 1f) * MeshStep);
                cuts.Add(new Vector2(from, next));
                from = next;
            }
            return cuts;
        }

        /// <summary>Where a point of one cut lies in the native picture, which is clear along its edges. The same as in the new rooms.</summary>
        private static float InPicture(float at, Vector2 cut)
        {
            const float size = 1024f, inset = HideoutPlanGrid.CellSize, period = size - 2f * inset;
            var middle = (cut.x + cut.y) / 2f;
            return (inset + Mathf.Repeat(middle - HideoutPlanGrid.Offset, period) + at - middle) / size;
        }

        /// <summary>The boards are cut from another native floor by world position and therefore run on from room to room.</summary>
        private void Lay(HideoutRoomRestoration room)
        {
            var visuals = PluginServices.Catalog.HideoutVisuals;
            var mess = Config.Rooms.Find(r => string.Equals(r.Room, room.Room, StringComparison.OrdinalIgnoreCase));
            if (mess == null)
                return;
            var prefab = Resources.Load<GameObject>("Prefabs/" + visuals.FloorPrefab);
            var sprite = prefab != null ? prefab.GetComponent<tk2dBaseSprite>() : null;
            var definition = sprite != null && sprite.Collection != null ? sprite.Collection.spriteDefinitions[sprite.spriteId] : null;
            if (definition == null || definition.material == null || definition.positions.Length != 4 || definition.uvs.Length != 4)
                throw new InvalidOperationException("no usable floor picture " + visuals.FloorPrefab);

            var tint = visuals.FloorTint != null && visuals.FloorTint.Count >= 3 ? new Color(visuals.FloorTint[0], visuals.FloorTint[1], visuals.FloorTint[2], 1f) : Color.white;

            var vertices = new List<Vector3>();
            var uvs = new List<Vector2>();
            var triangles = new List<int>();
            foreach (var rect in room.Rects)
            {
                foreach (var x in Cuts(rect.X0, rect.X1))
                {
                    foreach (var z in Cuts(rect.Z0, rect.Z1))
                    {
                        var first = vertices.Count;
                        for (var i = 0; i < 4; i++)
                        {
                            float px = (i & 1) == 0 ? x.x : x.y, pz = i >> 1 == 0 ? z.x : z.y;
                            float u = InPicture(px, x), v = InPicture(pz, z);
                            vertices.Add(new Vector3(px, 0f, pz));
                            uvs.Add(definition.uvs[0] + (definition.uvs[1] - definition.uvs[0]) * u + (definition.uvs[2] - definition.uvs[0]) * v);
                        }
                        triangles.AddRange(new[] { first, first + 2, first + 1, first + 1, first + 2, first + 3 });
                    }
                }
            }
            var go = HideoutStructureView.CreateMesh("Clean_" + room.Room, prefab.layer, vertices, uvs, triangles, new Color(tint.r, tint.g, tint.b, 0f), definition.material, CleanFloorY);
            _owned.Add(go);
            _floors.Add(new Floor
            {
                Room = mess, Rects = room, Mesh = go.GetComponent<MeshFilter>().sharedMesh, Points = vertices.Select(v => new Vector2(v.x, v.z)).ToArray(),
                Shown = new float[vertices.Count], Wanted = new float[vertices.Count], Colors = Enumerable.Repeat(tint, vertices.Count).ToArray()
            });
        }

        /// <summary>Lays the native shading again as a fine grid, so that it can fade over the ruin alone.</summary>
        private void LayShade()
        {
            var over = _floors.Find(f => f.Rects.ClearBranches);
            var sprite = UObject.FindObjectsOfType<tk2dBaseSprite>().FirstOrDefault(s => s.name.StartsWith(ShadeName, StringComparison.Ordinal));
            var native = sprite != null ? sprite.GetComponent<Renderer>() : null;
            if (over == null || native == null || !native.enabled)
                return;
            var definition = sprite.CurrentSprite;
            if (definition.positions.Length != 4 || definition.uvs.Length != 4)
                return;
            var corners = definition.positions.Select(p => sprite.transform.TransformPoint(Vector3.Scale(p, sprite.scale))).ToArray();
            Vector3 along = corners[1] - corners[0], up = corners[2] - corners[0];
            int columns = Mathf.CeilToInt(along.magnitude / (MeshStep / 2f)), rows = Mathf.CeilToInt(up.magnitude / (MeshStep / 2f));
            var vertices = new List<Vector3>();
            var uvs = new List<Vector2>();
            var triangles = new List<int>();
            for (var row = 0; row <= rows; row++)
            {
                for (var column = 0; column <= columns; column++)
                {
                    float s = (float)column / columns, t = (float)row / rows;
                    var at = corners[0] + along * s + up * t;
                    vertices.Add(new Vector3(at.x, 0f, at.z));
                    uvs.Add(definition.uvs[0] + (definition.uvs[1] - definition.uvs[0]) * s + (definition.uvs[2] - definition.uvs[0]) * t);
                    if (row == rows || column == columns)
                        continue;
                    var first = row * (columns + 1) + column;
                    var above = first + columns + 1;
                    triangles.AddRange(new[] { first, above, first + 1, first + 1, above, above + 1 });
                }
            }
            var go = HideoutStructureView.CreateMesh("Shade", native.gameObject.layer, vertices, uvs, triangles, sprite.color, native.sharedMaterial, corners[0].y);
            var copy = go.GetComponent<Renderer>();
            copy.sortingLayerID = native.sortingLayerID;
            copy.sortingOrder = native.sortingOrder;
            _owned.Add(go);
            _shade = new Shade
            {
                Native = native, Over = over, Mesh = go.GetComponent<MeshFilter>().sharedMesh, Alpha = sprite.color.a,
                Points = vertices.Select(v => new Vector2(v.x, v.z)).ToArray(), Colors = Enumerable.Repeat(sprite.color, vertices.Count).ToArray()
            };
            _shade.Nearest = _shade.Points.Select(p => Closest(over.Points, p)).ToArray();
            native.enabled = false;
        }

        private static int Closest(Vector2[] points, Vector2 to)
        {
            var best = 0;
            for (var i = 1; i < points.Length; i++)
            {
                if ((points[i] - to).sqrMagnitude < (points[best] - to).sqrMagnitude)
                    best = i;
            }
            return best;
        }

        private void DrawShade()
        {
            if (_shade == null || _shade.Mesh == null)
                return;
            var room = _shade.Over.Rects.Rects[0];
            for (var i = 0; i < _shade.Points.Length; i++)
            {
                var point = _shade.Points[i];
                var inside = Mathf.Min(Mathf.Min(point.x - room.X0, room.X1 - point.x), Mathf.Min(point.y - room.Z0, room.Z1 - point.y));
                if (inside <= 0f)
                    continue;
                // Goes along with the floor coming into view.
                _shade.Colors[i].a = _shade.Alpha * (1f - _shade.Over.Shown[_shade.Nearest[i]] * Mathf.SmoothStep(0f, 1f, inside / WallShade));
            }
            _shade.Mesh.colors = _shade.Colors;
        }

        private void Aim(Floor floor, HashSet<string> dirty, bool atOnce)
        {
            for (var i = 0; i < floor.Points.Length; i++)
                floor.Wanted[i] = HideoutMessPolicy.CleannessAt(floor.Room, dirty, floor.Points[i].x, floor.Points[i].y, EdgeSoftness);
            Reveal(floor, atOnce ? 1000f : 0f);
            if (!floor.Rects.ClearBranches || _treeFelled || Enumerable.Range(0, floor.Room.Spots.Count).Any(i => dirty.Contains(HideoutMessPolicy.IdOf(floor.Room, i))))
                return;
            _treeFelled = true;
            PluginServices.StructureView?.FellHouseTree();
        }

        private static void Reveal(Floor floor, float elapsed)
        {
            floor.Moving = false;
            for (var i = 0; i < floor.Shown.Length; i++)
            {
                floor.Shown[i] = Mathf.MoveTowards(floor.Shown[i], floor.Wanted[i], elapsed * RevealPerSecond);
                floor.Moving |= floor.Shown[i] != floor.Wanted[i];
                floor.Colors[i].a = floor.Shown[i];
            }
            if (floor.Mesh != null)
                floor.Mesh.colors = floor.Colors;
        }

        private void Guard(string what, Action action)
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                _diagnostics?.LogError(LogTag + what + " failed: " + ex);
            }
        }
    }
}
