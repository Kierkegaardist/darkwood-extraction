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

        private sealed class Piece
        {
            public string Prefab;
            public float X;
            public float Z;
            public float Yaw;
            /// <summary>Half the width and length of what cannot be walked over. Zero for things flat on the ground.</summary>
            public Vector2 Solid;
        }

        private static readonly Piece[] Layout =
        {
            new Piece { Prefab = "Prefabs/Objects/WoodLogs/log_medium_01", X = 0f, Z = -190f, Yaw = 55f },
            new Piece { Prefab = "Prefabs/Objects/WoodLogs/log_medium_02", X = -185f, Z = 25f, Yaw = -30f },
            new Piece { Prefab = "Prefabs/Objects/WoodLogs/log_big_cut_01", X = 262f, Z = -30f, Yaw = -15f },
            new Piece { Prefab = "Prefabs/Objects/tent_01", X = -95f, Z = 265f, Yaw = -14f, Solid = new Vector2(58f, 85f) },
            new Piece { Prefab = "Prefabs/Objects/tent_02", X = 150f, Z = 255f, Yaw = 12f, Solid = new Vector2(78f, 55f) }
        };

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
        private GameObject _root;
        private AudioObject _loop;
        private float _timer;

        public RaidCamp(string label, Vector3 fire, List<Vector3> watchSpots, System.Random rng)
        {
            _label = label;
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

        public void Build(IDiagnosticsService diagnostics)
        {
            try
            {
                _root = new GameObject("ExtractionCamp");
                _root.transform.position = Core.getYPos(Fire, PosType.objects, false);
                // The pit is not in the middle of its picture.
                Place(new Piece { Prefab = "Prefabs/Objects/camp_fire", X = _mirrored ? -17f : 17f, Z = 9f });
                foreach (Piece piece in Layout)
                    Place(piece);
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
        private void Place(Piece piece)
        {
            GameObject prefab = Resources.Load<GameObject>(piece.Prefab);
            tk2dBaseSprite source = prefab != null ? prefab.GetComponent<tk2dBaseSprite>() : null;
            if (source == null)
                return;
            float side = _mirrored ? -1f : 1f;
            GameObject copy = new GameObject(prefab.name) { layer = prefab.layer };
            tk2dSprite sprite = tk2dSprite.AddComponent(copy, source.Collection, source.spriteId);
            sprite.scale = source.scale;
            sprite.color = source.color;
            sprite.SortingOrder = source.SortingOrder;
            copy.transform.SetParent(_root.transform, false);
            copy.transform.position = _root.transform.position + new Vector3(piece.X * side, 0f, piece.Z);
            copy.transform.rotation = Quaternion.Euler(90f, piece.Yaw * side, 0f);
            copy.transform.localScale = prefab.transform.localScale;
            if (piece.Solid == Vector2.zero)
                return;
            GameObject solid = new GameObject(prefab.name + "_solid") { layer = SolidLayer };
            solid.transform.SetParent(_root.transform, false);
            solid.transform.position = copy.transform.position;
            solid.transform.rotation = Quaternion.Euler(0f, piece.Yaw * side, 0f);
            solid.AddComponent<BoxCollider>().size = new Vector3(piece.Solid.x * 2f, 200f, piece.Solid.y * 2f);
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

            if (_root != null)
                UnityEngine.Object.Destroy(_root);
            _root = null;
        }
    }
}
