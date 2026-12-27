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

        private readonly IDiagnosticsService _diagnostics;
        private readonly List<Pile> _piles = new List<Pile>();
        private readonly List<Floor> _floors = new List<Floor>();
        private readonly List<GameObject> _owned = new List<GameObject>();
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
                _diagnostics?.LogInfo(LogTag + _piles.Count + " spots, " + HideoutMessPolicy.PercentClean(Config, profile) + "% clean");
            }
            var dirty = new HashSet<string>(wanted.Select(m => m.Id));
            foreach (var floor in _floors)
                Aim(floor, dirty, first);
        }

        internal void Cleanup()
        {
            foreach (var floor in _floors.Where(f => f.Mesh != null))
                UObject.Destroy(floor.Mesh);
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

        /// <summary>The boards are cut from another native floor by world position and therefore run on from room to room.</summary>
        private void Lay(HideoutRoomRestoration room)
        {
            var visuals = PluginServices.Catalog.HideoutVisuals;
            var mess = Config.Rooms.Find(r => string.Equals(r.Room, room.Room, StringComparison.OrdinalIgnoreCase));
            if (mess == null)
                return;
            var tint = visuals.FloorTint != null && visuals.FloorTint.Count >= 3 ? new Color(visuals.FloorTint[0], visuals.FloorTint[1], visuals.FloorTint[2], 1f) : Color.white;

            var boxes = room.Rects.Select(r => new PlanBox { X0 = r.X0, Z0 = r.Z0, X1 = r.X1, Z1 = r.Z1 }).ToList();
            var go = HideoutStructureView.CreateFloor("Clean_" + room.Room, boxes, new Color(tint.r, tint.g, tint.b, 0f), CleanFloorY, null, MeshStep);
            var vertices = go.GetComponent<MeshFilter>().sharedMesh.vertices;
            _owned.Add(go);
            _floors.Add(new Floor
            {
                Room = mess, Rects = room, Mesh = go.GetComponent<MeshFilter>().sharedMesh, Points = vertices.Select(v => new Vector2(v.x, v.z)).ToArray(),
                Shown = new float[vertices.Length], Wanted = new float[vertices.Length], Colors = Enumerable.Repeat(tint, vertices.Length).ToArray()
            });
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
