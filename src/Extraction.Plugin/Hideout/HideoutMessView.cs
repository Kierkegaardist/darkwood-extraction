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
    /// The dirt on the floors of the house, and cleaning it. Seamless floor boards lie underneath, and a single grime
    /// mesh darkens the floor organically around each remaining spot.
    /// </summary>
    internal sealed class HideoutMessView
    {
        private const string LogTag = "[Mess] ";
        // Above NewFloorY (-79.5) and StyledFloorY (-78.5), below ShadeY (-78.05) and PileY (-70).
        private const float DirtOverlayY = -78.25f;
        /// <summary>On every floor, and below everything that stands on it.</summary>
        private const float PileY = -70f;
        private const int Subdivisions = 2;
        private const float GrimeInner = 42f;
        private const float GrimeFade = 130f;
        private const float GrimeStrength = 0.52f;
        private const float RevealPerSecond = 1.4f;
        private const float PlayerReach = 85f;
        private const float StandStill = 25f;
        private const float RetrySeconds = 2f;
        private const float SweepSeconds = 0.55f;
        private static readonly Color GrimeColor = new Color(0.14f, 0.12f, 0.06f, 0f);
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

        private sealed class GrimeOverlay
        {
            internal GameObject Go;
            internal Mesh Mesh;
            internal Vector2[] Points;
            internal float[] Shown;
            internal float[] Wanted;
            internal Color[] Colors;
            internal bool Moving;
            internal int CellCount;
            internal int CellHash;
        }

        private readonly IDiagnosticsService _diagnostics;
        private readonly List<Pile> _piles = new List<Pile>();
        private readonly List<GameObject> _owned = new List<GameObject>();
        private GrimeOverlay _overlay;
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

        /// <summary>Rebuilds the grime mesh when the floor plan changes.</summary>
        internal void OnPlanChanged(CampaignProfile profile)
        {
            if (!_active || profile == null)
                return;
            var wanted = HideoutMessPolicy.Of(profile).Where(m => m != null).ToList();
            var rebuilt = EnsureOverlay();
            if (_overlay != null)
                Aim(_overlay, wanted, rebuilt);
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
            var rebuilt = EnsureOverlay();
            if (first)
                _diagnostics?.LogInfo(LogTag + _piles.Count + " spots, " + HideoutMessPolicy.PercentClean(Config, profile) + "% clean");
            if (_overlay != null)
                Aim(_overlay, wanted, first || rebuilt);
            CheckHouseTree(wanted);
        }

        internal void Cleanup()
        {
            DestroyOverlay();
            foreach (var go in _owned.Where(g => g != null))
                UObject.Destroy(go);
            _owned.Clear();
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
            if (_overlay != null && _overlay.Moving)
                Reveal(_overlay, Time.deltaTime);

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

        // ---- grime overlay ---------------------------------------------------------------

        private void DestroyOverlay()
        {
            if (_overlay == null)
                return;
            if (_overlay.Mesh != null)
                UObject.Destroy(_overlay.Mesh);
            if (_overlay.Go != null)
                UObject.Destroy(_overlay.Go);
            _overlay = null;
        }

        private bool EnsureOverlay()
        {
            var view = PluginServices.StructureView;
            if (view == null || !view.IsActive)
                return false;
            var cells = view.Grid.Cells().OrderBy(c => c[0]).ThenBy(c => c[1]).ToList();
            var hash = 17;
            foreach (var c in cells)
            {
                hash = unchecked(hash * 31 + c[0]);
                hash = unchecked(hash * 31 + c[1]);
            }
            if (_overlay != null && _overlay.Go != null && _overlay.CellCount == cells.Count && _overlay.CellHash == hash)
                return false;

            DestroyOverlay();
            if (cells.Count == 0)
                return true;

            Guard("grime overlay", () =>
            {
                var prefab = Resources.Load<GameObject>("Prefabs/" + PluginServices.Catalog?.HideoutVisuals?.FloorPrefab);
                var sprite = prefab != null ? prefab.GetComponent<tk2dBaseSprite>() : null;
                var definition = sprite != null && sprite.Collection != null ? sprite.Collection.spriteDefinitions[sprite.spriteId] : null;
                if (definition == null || definition.material == null)
                    return;
                var middle = definition.uvs.Aggregate(Vector2.zero, (sum, uv) => sum + uv) / definition.uvs.Length;
                const float step = HideoutPlanGrid.CellSize / Subdivisions;
                var vertices = new List<Vector3>(cells.Count * (Subdivisions + 1) * (Subdivisions + 1));
                var points = new List<Vector2>(vertices.Capacity);
                var triangles = new List<int>(cells.Count * Subdivisions * Subdivisions * 6);
                foreach (var cell in cells)
                {
                    float x = HideoutPlanGrid.ToWorld(cell[0]), z = HideoutPlanGrid.ToWorld(cell[1]);
                    var first = vertices.Count;
                    for (var row = 0; row <= Subdivisions; row++)
                    {
                        for (var col = 0; col <= Subdivisions; col++)
                        {
                            float px = x + col * step, pz = z + row * step;
                            vertices.Add(new Vector3(px, 0f, pz));
                            points.Add(new Vector2(px, pz));
                            if (row == Subdivisions || col == Subdivisions)
                                continue;
                            int at = first + row * (Subdivisions + 1) + col;
                            int above = at + Subdivisions + 1;
                            triangles.AddRange(new[] { at, above, at + 1, at + 1, above, above + 1 });
                        }
                    }
                }
                var uvs = Enumerable.Repeat(middle, vertices.Count).ToList();
                var go = HideoutStructureView.CreateMesh("Grime", prefab.layer, vertices, uvs, triangles, GrimeColor, definition.material, DirtOverlayY);
                var mesh = go.GetComponent<MeshFilter>().sharedMesh;
                _overlay = new GrimeOverlay
                {
                    Go = go,
                    Mesh = mesh,
                    Points = points.ToArray(),
                    Shown = new float[points.Count],
                    Wanted = new float[points.Count],
                    Colors = Enumerable.Repeat(GrimeColor, points.Count).ToArray(),
                    CellCount = cells.Count,
                    CellHash = hash
                };
            });
            return true;
        }

        private static void Aim(GrimeOverlay overlay, List<HideoutMessRecord> wanted, bool atOnce)
        {
            for (var i = 0; i < overlay.Points.Length; i++)
            {
                var p = overlay.Points[i];
                var best = 0f;
                for (var s = 0; s < wanted.Count; s++)
                {
                    var m = wanted[s];
                    float dx = p.x - m.X, dz = p.y - m.Z;
                    var dist = Mathf.Sqrt(dx * dx + dz * dz);
                    var t = Mathf.Clamp01(1f - (dist - GrimeInner) / GrimeFade);
                    var smooth = t * t * (3f - 2f * t);
                    if (smooth > best)
                        best = smooth;
                }
                overlay.Wanted[i] = best * GrimeStrength;
            }
            Reveal(overlay, atOnce ? 1000f : 0f);
        }

        private void CheckHouseTree(List<HideoutMessRecord> wanted)
        {
            if (_treeFelled || wanted.Exists(m => m.Id != null && m.Id.StartsWith("ruin/", StringComparison.OrdinalIgnoreCase)))
                return;
            _treeFelled = true;
            PluginServices.StructureView?.FellHouseTree();
        }

        private static void Reveal(GrimeOverlay overlay, float elapsed)
        {
            overlay.Moving = false;
            for (var i = 0; i < overlay.Shown.Length; i++)
            {
                overlay.Shown[i] = Mathf.MoveTowards(overlay.Shown[i], overlay.Wanted[i], elapsed * RevealPerSecond);
                overlay.Moving |= overlay.Shown[i] != overlay.Wanted[i];
                overlay.Colors[i].a = overlay.Shown[i];
            }
            if (overlay.Mesh != null)
                overlay.Mesh.colors = overlay.Colors;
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
