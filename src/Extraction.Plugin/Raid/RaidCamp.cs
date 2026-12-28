using System;
using System.Collections.Generic;
using System.Text;
using DarkwoodExtraction.Domain.Contracts;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Raid
{
    using Character = global::Character;
    using Core = global::Core;
    using PosType = global::PosType;
    using Waypoint = global::Waypoint;

    /// <summary>
    /// A faction's camp: fire, tents and logs from the game's own art, and the men who stay there. They stand around
    /// the fire, and now and then one of them keeps watch at the edge of the camp.
    /// </summary>
    internal sealed class RaidCamp
    {
        public const int SeatCount = 5;
        /// <summary>The first seats belong to the men who stay.</summary>
        public const int ResidentSeats = 2;
        /// <summary>This much open ground around the fire.</summary>
        public const float Radius = 300f;

        private const string FlamesPrefab = "Prefabs/Particles/fire_flamesV2_campFire";
        private const string FireLoopId = "fire_loop_01";
        private static readonly Color Glow = new Color(1f, 0.62f, 0.26f, 1f);
        private const int SolidLayer = 22;
        private const float SeatRadius = 125f;
        private const float RuinLost = 0.3f;
        private const float MinBlaze = 60f;
        private const float MaxBlaze = 150f;
        private static readonly Color Burning = new Color(0.55f, 0.45f, 0.4f, 1f);
        private const float RuinTurn = 40f;
        private static readonly Color Charred = new Color(0.4f, 0.36f, 0.34f, 1f);
        private const float WatchReach = 60f;
        private const float WalkSpeed = 2f;
        private const float TickSeconds = 0.25f;
        private const float CalmSeconds = 8f;
        private const float MinSeatSeconds = 20f;
        private const float MaxSeatSeconds = 45f;
        private const float MinWatchSeconds = 12f;
        private const float MaxWatchSeconds = 22f;
        private const float MaxWalkSeconds = 25f;

        /// <summary>Degrees around the fire, 90 is up. The kettle hangs above it, so nobody stands there.</summary>
        private static readonly float[] SeatAngles = { 200f, 340f, 250f, 290f, 20f };

        private sealed class Resident
        {
            public Character Character;
            public Waypoint Waypoint;
            public int Seat;
            public bool OnWatch;
            public bool Settled;
            public float CalmFor = CalmSeconds;
            public float TimeLeft;
            public float WalkingFor;
            public Vector3 WatchSpot;
        }

        private readonly List<Resident> _residents = new List<Resident>();
        private readonly List<Vector3> _watchSpots;
        private readonly System.Random _rng;
        private readonly bool _mirrored;
        private readonly string _label;
        private readonly string _factionId;
        private GameObject _root;
        private AudioObject _loop;
        private float _timer;

        public RaidCamp(string label, string factionId, Vector3 fire, List<Vector3> watchSpots, System.Random rng)
        {
            _label = label;
            _factionId = factionId;
            Fire = fire;
            _watchSpots = watchSpots;
            _rng = rng;
            _mirrored = rng.Next(2) == 0;
        }

        public Vector3 Fire { get; private set; }

        public Vector3 SeatPosition(int seat)
        {
            float angle = SeatAngles[seat % SeatCount] * Mathf.Deg2Rad;
            float side = _mirrored ? -1f : 1f;
            return new Vector3(Fire.x + side * Mathf.Cos(angle) * SeatRadius, Core.getYpos(PosType.character, false), Fire.z + Mathf.Sin(angle) * SeatRadius);
        }

        /// <param name="bare">Only the fire itself.</param>
        /// <param name="lit">Somebody is there to keep it burning.</param>
        /// <param name="ruined">Overrun: burned, scattered, and partly gone.</param>
        public void Build(IDiagnosticsService diagnostics, bool bare = false, bool lit = true, bool ruined = false)
        {
            try
            {
                _root = new GameObject("ExtractionCamp");
                _root.transform.position = Core.getYPos(Fire, PosType.objects, false);
                // The pit is not in the middle of its picture.
                Place(new CampLook.Piece { Prefab = "Prefabs/Objects/camp_fire", X = _mirrored ? -17f : 17f, Z = 9f }, 0, ruined);
                int order = 1;
                foreach (CampLook.Piece piece in bare ? new CampLook.Piece[0] : CampLook.Of(_factionId))
                {
                    if (ruined && _rng.NextDouble() < RuinLost)
                        continue;
                    try
                    {
                        Place(piece, order++, ruined);
                    }
                    catch (Exception ex)
                    {
                        diagnostics?.LogWarning("Camp: " + piece.Prefab + " failed: " + ex.Message);
                    }
                }

                if (ruined || !lit)
                    return;
                SignalBeacon.Attach(_root, Glow, 300f, 1.4f, 1.3f, 0.2f);
                GameObject flames = Resources.Load<GameObject>(FlamesPrefab);
                if (flames != null)
                {
                    GameObject copy = UnityEngine.Object.Instantiate(flames, _root.transform.position, flames.transform.rotation, _root.transform);
                    foreach (Collider collider in copy.GetComponentsInChildren<Collider>(true))
                        collider.enabled = false;
                }

                _loop = RaidWorldUtil.PlayFirstValid(_root.transform.position, 0.6f, FireLoopId);
            }
            catch (Exception ex)
            {
                diagnostics?.LogWarning("Camp: building it failed: " + ex.Message);
            }
        }

        /// <summary>Only the picture: the originals can be searched, lit or slept in.</summary>
        private void Place(CampLook.Piece piece, int order, bool ruined)
        {
            GameObject prefab = Resources.Load<GameObject>(piece.Prefab);
            if (prefab == null)
                throw new InvalidOperationException("missing");
            float side = _mirrored ? -1f : 1f;
            float yaw = piece.Yaw * side + (ruined ? RaidWorldUtil.Range(_rng, -RuinTurn, RuinTurn) : 0f);
            bool solid = piece.Width > 0f;
            GameObject copy = Hideout.HideoutProjectionService.CreateGhost(prefab, "Camp");
            foreach (Collider collider in copy.GetComponentsInChildren<Collider>(true))
                UnityEngine.Object.DestroyImmediate(collider);
            copy.transform.localScale *= piece.Scale;
            Vector3 at = Fire + new Vector3(piece.X * side, 0f, piece.Z);
            FactionCompound.PutCentered(copy, prefab.transform.rotation, at.x, at.z, yaw, _root.transform.position.y + order * 0.01f - (solid ? 0f : 3f));
            if (ruined)
            {
                foreach (tk2dBaseSprite sprite in copy.GetComponentsInChildren<tk2dBaseSprite>(true))
                    sprite.color *= Charred;
            }

            copy.transform.SetParent(_root.transform, true);
            if (!solid)
                return;
            GameObject body = new GameObject(prefab.name + "_solid") { layer = SolidLayer };
            body.transform.SetParent(_root.transform, false);
            body.transform.position = at;
            body.transform.rotation = Quaternion.Euler(0f, yaw, 0f);
            body.AddComponent<BoxCollider>().size = new Vector3(piece.Width, 200f, piece.Depth);
        }

        internal Hideout.ExtractionInteractable Prompt { get; set; }

        public bool Burned { get; private set; }

        /// <summary>The player has rested here.</summary>
        public bool Rested { get; set; }

        /// <summary>The player has paid for more men and supplies here.</summary>
        public bool Reinforced { get; set; }

        public int GuardsWithin(float reach)
        {
            return _residents.FindAll(man => man.Character != null && man.Character.alive && !man.Character.dying
                && RaidWorldUtil.FlatDistance(man.Character.transform.position, Fire) < reach).Count;
        }

        /// <summary>Everything catches fire, and what is left is black.</summary>
        public void Burn(IDiagnosticsService diagnostics)
        {
            if (Burned || _root == null)
                return;
            Burned = true;
            if (Prompt != null)
                UnityEngine.Object.Destroy(Prompt.gameObject);
            Prompt = null;
            try
            {
                foreach (tk2dBaseSprite sprite in _root.GetComponentsInChildren<tk2dBaseSprite>(true))
                    sprite.color *= Burning;
                GameObject flames = Resources.Load<GameObject>(FlamesPrefab);
                float side = _mirrored ? -1f : 1f;
                foreach (CampLook.Piece piece in CampLook.Of(_factionId))
                {
                    GameObject host = new GameObject("ExtractionBlaze");
                    host.transform.position = Core.getYPos(Fire + new Vector3(piece.X * side, 0f, piece.Z), PosType.objects, false);
                    host.transform.SetParent(_root.transform, true);
                    if (piece.Width > 0f)
                        SignalBeacon.Attach(host, Glow, 260f, 1.3f, 1.6f, 0.3f);
                    if (flames != null)
                    {
                        GameObject copy = UnityEngine.Object.Instantiate(flames, host.transform.position, flames.transform.rotation, host.transform);
                        foreach (Collider collider in copy.GetComponentsInChildren<Collider>(true))
                            collider.enabled = false;
                    }

                    UnityEngine.Object.Destroy(host, RaidWorldUtil.Range(_rng, MinBlaze, MaxBlaze));
                }

                if (_loop == null)
                    _loop = RaidWorldUtil.PlayFirstValid(_root.transform.position, 0.9f, FireLoopId);
            }
            catch (Exception ex)
            {
                diagnostics?.LogWarning("Camp: burning it failed: " + ex.Message);
            }
        }

        public void AddResident(Character character)
        {
            _residents.Add(new Resident
            {
                Character = character,
                Seat = _residents.Count,
                Waypoint = PatrolWalker.GiveWaypoint(character, SeatPosition(_residents.Count), WalkSpeed),
                TimeLeft = RaidWorldUtil.Range(_rng, MinSeatSeconds, MaxSeatSeconds)
            });
        }

        public void Tick(float deltaTime)
        {
            _timer += deltaTime;
            if (_timer < TickSeconds)
                return;
            float elapsed = _timer;
            _timer = 0f;
            for (int i = _residents.Count - 1; i >= 0; i--)
            {
                Resident man = _residents[i];
                if (man.Character == null || !man.Character.alive || man.Character.dying)
                {
                    Dismiss(man);
                    _residents.RemoveAt(i);
                    continue;
                }

                if (man.Waypoint == null || !man.Character.gameObject.activeInHierarchy)
                {
                    man.Settled = false;
                    continue;
                }

                if (PatrolWalker.IsEngaged(man.Character))
                {
                    man.CalmFor = 0f;
                    man.Settled = false;
                    continue;
                }

                man.CalmFor += elapsed;
                if (man.CalmFor >= CalmSeconds && !man.Character.playingCustomAni)
                    Lead(man, elapsed);
            }
        }

        private void Lead(Resident man, float elapsed)
        {
            Vector3 spot = man.OnWatch ? man.WatchSpot : SeatPosition(man.Seat);
            bool there = RaidWorldUtil.FlatDistance(man.Character.transform.position, spot) <= WatchReach;
            man.WalkingFor = there ? 0f : man.WalkingFor + elapsed;
            if (there)
                man.TimeLeft -= elapsed;
            // Someone else may stand in his way; then he turns around.
            if (man.TimeLeft <= 0f || man.WalkingFor > MaxWalkSeconds)
            {
                man.Settled = false;
                man.WalkingFor = 0f;
                man.OnWatch = !man.OnWatch && _watchSpots.Count > 0 && !_residents.Exists(other => other.OnWatch);
                man.TimeLeft = man.OnWatch
                    ? RaidWorldUtil.Range(_rng, MinWatchSeconds, MaxWatchSeconds)
                    : RaidWorldUtil.Range(_rng, MinSeatSeconds, MaxSeatSeconds);
                if (man.OnWatch)
                    man.WatchSpot = _watchSpots[_rng.Next(_watchSpots.Count)];
                spot = man.OnWatch ? man.WatchSpot : SeatPosition(man.Seat);
            }

            // Towards the fire, or away from it on watch.
            Vector3 view = man.OnWatch ? spot - Fire : Fire - spot;
            PatrolWalker.StandAt(man.Character, man.Waypoint, spot, view, ref man.Settled);
        }

        /// <summary>For the F9 overlay.</summary>
        public void Describe(StringBuilder text)
        {
            Vector3 player;
            if (!RaidWorldUtil.TryGetPlayerPosition(out player))
                return;
            int watching = _residents.FindAll(man => man.OnWatch).Count;
            int compass = Mathf.RoundToInt(RaidWorldUtil.Bearing(player, Fire) / 45f) % 8;
            text.Append("Camp ").Append(_label).Append(" x").Append(_residents.Count).Append("   ON WATCH ").Append(watching)
                .Append("   ").Append(Mathf.RoundToInt(RaidWorldUtil.FlatDistance(player, Fire) / 20f)).Append("m ")
                .AppendLine(EncounterDirector.CompassNames[compass]);
        }

        private static void Dismiss(Resident man)
        {
            if (man.Waypoint != null)
                UnityEngine.Object.Destroy(man.Waypoint.gameObject);
            man.Waypoint = null;
        }

        /// <summary>He goes his own way from now on.</summary>
        internal void Release(Character character)
        {
            foreach (Resident man in _residents.FindAll(one => one.Character == character))
            {
                Dismiss(man);
                _residents.Remove(man);
            }
        }

        public void Remove()
        {
            foreach (Resident man in _residents)
                Dismiss(man);
            _residents.Clear();
            AudioObject loop = _loop;
            _loop = null;
            try
            {
                // Audio objects are pooled: this one may by now be playing somebody else's sound.
                if (loop != null && loop.audioID == FireLoopId && loop.IsPlaying())
                    loop.Stop(0.4f);
            }
            catch (Exception)
            {
                // The audio pool may already be gone during a scene change.
            }

            if (Prompt != null)
                UnityEngine.Object.Destroy(Prompt.gameObject);
            Prompt = null;
            if (_root != null)
                UnityEngine.Object.Destroy(_root);
            _root = null;
        }
    }
}
