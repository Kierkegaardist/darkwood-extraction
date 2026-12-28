using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Services;
using DarkwoodExtraction.Plugin.Raid;
using DarkwoodExtraction.Plugin.Runtime;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Hideout
{
    /// <summary>
    /// A built security device in the scene: its lamp, the head of a camera and the light of an alarm. It lies on the
    /// picture of the piece, so it knows where that stands and which way it faces.
    /// </summary>
    internal sealed class SecurityDevice : MonoBehaviour
    {
        private const float LampSize = 2.6f;
        private const float GlowSize = 210f;
        private const float SwivelAngle = 32f;
        private const float SwivelSpeed = 70f;
        private static readonly Color Ready = new Color(0.35f, 1f, 0.35f, 1f);
        private static readonly Color Busy = new Color(1f, 0.72f, 0.2f, 1f);
        private static readonly Color Alert = new Color(1f, 0.16f, 0.1f, 1f);
        private static readonly List<SecurityDevice> Devices = new List<SecurityDevice>();
        private static Material _material;

        private Transform _head;
        private Quaternion _headRest;
        private float _headAngle;
        private Transform _watched;
        private Material _lamp;
        private Material _glow;
        private float _soundsUntil;
        private float _phase;

        internal static IReadOnlyList<SecurityDevice> All
        {
            get { return Devices; }
        }

        internal FurnitureDefinition Definition { get; private set; }

        /// <summary>A winder with something to do.</summary>
        internal bool IsWorking { get; set; }

        internal Vector3 Position
        {
            get { return new Vector3(transform.position.x, 0f, transform.position.z); }
        }

        /// <summary>The holder lies flat: its Y axis points to the back of the piece.</summary>
        internal float Yaw
        {
            get { return Mathf.Atan2(transform.up.x, transform.up.z) * Mathf.Rad2Deg; }
        }

        internal bool Is(string device)
        {
            return HideoutBuildPolicy.IsDevice(Definition, device);
        }

        internal bool Reaches(Vector3 spot)
        {
            var mult = PluginServices.OvenPerks?.ResolveModifiers(PluginServices.Coordinator?.CurrentProfile)?.SecurityDeviceRangeMultiplier ?? 1f;
            return RaidWorldUtil.FlatDistance(spot, Position) <= Definition.Reach * mult;
        }

        internal bool CanSee(Vector3 spot)
        {
            var from = Position;
            var mult = PluginServices.OvenPerks?.ResolveModifiers(PluginServices.Coordinator?.CurrentProfile)?.SecurityDeviceRangeMultiplier ?? 1f;
            if (!HideoutBuildPolicy.IsInView(Definition, from.x, from.z, Yaw, spot.x, spot.z, mult))
                return false;
            spot.y = 0f;
            return !Physics.Linecast(from + (spot - from).normalized * 12f, spot, EncounterDirector.WallLayerMask, QueryTriggerInteraction.Ignore);
        }

        internal void Begin(FurnitureDefinition definition, Transform head)
        {
            Definition = definition;
            _head = head;
            _headRest = head != null ? head.localRotation : Quaternion.identity;
            _phase = Random.Range(0f, 20f);
            if (definition.Lamp != null && definition.Lamp.Length == 2)
                _lamp = Disc("Lamp", new Vector3(definition.Lamp[0], definition.Lamp[1], -1.2f), LampSize, 1f);
            if (Is(FurnitureDefinition.DeviceAlarm))
                _glow = Disc("Glow", new Vector3(0f, -30f, -12f), GlowSize, 0f);
            Paint(_lamp, Color.clear);
            Paint(_glow, Color.clear);
            if (!Devices.Contains(this))
                Devices.Add(this);
        }

        private void OnDestroy()
        {
            Devices.Remove(this);
            foreach (var material in new[] { _lamp, _glow }.Where(m => m != null))
                Destroy(material);
            foreach (var disc in GetComponentsInChildren<MeshFilter>(true).Where(f => f.name == "Lamp" || f.name == "Glow"))
                Destroy(disc.sharedMesh);
        }

        /// <summary>Discarded furniture is gone from its frame on, not when Unity gets to it.</summary>
        private void OnDisable()
        {
            Devices.Remove(this);
        }

        private void OnEnable()
        {
            if (Definition != null && !Devices.Contains(this))
                Devices.Add(this);
        }

        /// <summary>The head follows this one, or nobody.</summary>
        internal void Watch(Transform target)
        {
            _watched = target;
            if (target == null)
                IsWorking = false;
        }

        internal void Sound(float seconds)
        {
            _soundsUntil = Time.time + seconds;
            RaidWorldUtil.PlayFirstValid(transform.position, 1f, "clock_alarm", "megaphone_start_1");
        }

        private void Update()
        {
            var powered = (PluginServices.HideoutProjection as HideoutProjectionService)?.IsPowered ?? false;
            var siege = PluginServices.IsInSiege;
            var sounds = powered && Time.time < _soundsUntil;
            var blink = Mathf.Repeat(Time.time + _phase, 1f) < 0.5f;
            var color = _watched != null || sounds ? Alert : IsWorking ? Busy : siege && Is(FurnitureDefinition.DeviceCamera) ? Alert : Ready;
            Paint(_lamp, !powered || (siege || IsWorking) && !blink ? Color.clear : color);
            if (_glow != null)
                Paint(_glow, sounds ? new Color(1f, 0.1f, 0.05f, 0.42f * Mathf.Abs(Mathf.Sin((_soundsUntil - Time.time) * 3.2f))) : Color.clear);
            if (_head == null || !powered)
                return;
            // From side to side with a rest at each end.
            var wanted = Mathf.Clamp(Mathf.Sin((Time.time + _phase) * 0.55f) * 1.5f, -1f, 1f) * SwivelAngle;
            if (_watched != null)
            {
                var way = _watched.position - Position;
                wanted = Mathf.Clamp(Mathf.DeltaAngle(Yaw + 180f, Mathf.Atan2(way.x, way.z) * Mathf.Rad2Deg), -Definition.Angle / 2f, Definition.Angle / 2f);
            }
            _headAngle = Mathf.MoveTowards(_headAngle, wanted, SwivelSpeed * (_watched != null ? 2f : 0.4f) * Time.deltaTime);
            // Clockwise from above is against the local Z axis.
            _head.localRotation = Quaternion.Euler(0f, 0f, -_headAngle) * _headRest;
        }

        // ---- lights ----------------------------------------------------------------------

        private static void Paint(Material material, Color color)
        {
            if (material != null)
                material.color = color;
        }

        /// <summary>A round light of its own that needs no lamp, and fades out to the given opacity at its edge.</summary>
        private Material Disc(string name, Vector3 at, float radius, float edge)
        {
            return Disc(transform, name, at, radius, edge);
        }

        internal static Material Disc(Transform parent, string name, Vector3 at, float radius, float edge)
        {
            const int steps = 20;
            var vertices = new Vector3[steps + 1];
            var colors = new Color[steps + 1];
            var triangles = new int[steps * 3];
            colors[0] = Color.white;
            for (var i = 0; i < steps; i++)
            {
                var angle = i * 2f * Mathf.PI / steps;
                vertices[i + 1] = new Vector3(Mathf.Cos(angle), Mathf.Sin(angle), 0f) * radius;
                colors[i + 1] = new Color(1f, 1f, 1f, edge);
                triangles[i * 3 + 1] = i + 1;
                triangles[i * 3 + 2] = (i + 1) % steps + 1;
            }
            var mesh = new Mesh { name = name, vertices = vertices, colors = colors, triangles = triangles };
            mesh.RecalculateBounds();
            if (_material == null)
                _material = new Material(Shader.Find("Sprites/Default")) { renderQueue = 3900, mainTexture = Texture2D.whiteTexture };
            var disc = new GameObject(name) { layer = parent.gameObject.layer };
            disc.transform.SetParent(parent, false);
            disc.transform.localPosition = at;
            disc.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = disc.AddComponent<MeshRenderer>();
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            return renderer.material = new Material(_material);
        }
    }

    /// <summary>What a device covers from a spot, for the builder.</summary>
    internal sealed class DeviceReach
    {
        private const int RoundSteps = 48;
        private static readonly RaycastHit[] Hits = new RaycastHit[32];

        internal Vector3 Center { get; private set; }
        internal bool IsRound { get; private set; }
        internal List<Vector3> Edge { get; } = new List<Vector3>();
        internal List<Vector3> Targets { get; } = new List<Vector3>();

        internal static DeviceReach Of(FurnitureDefinition definition, Vector3 at, float yaw)
        {
            at.y = 0f;
            var post = HideoutBuildPolicy.IsPost(definition);
            var arc = post || HideoutBuildPolicy.IsDevice(definition, FurnitureDefinition.DeviceCamera);
            var reach = new DeviceReach { Center = at, IsRound = !arc };
            if (post)
            {
                var stand = HideoutBuildPolicy.StandAt(definition, at.x, at.z, yaw);
                reach.Targets.Add(new Vector3(stand[0], 0f, stand[1]));
            }
            if (arc)
            {
                // Two degrees apart, so that a corner of the house leaves a straight shadow.
                var steps = Mathf.Max(8, Mathf.RoundToInt(definition.Angle / 2f));
                for (var i = 0; i <= steps; i++)
                {
                    var way = Quaternion.Euler(0f, yaw + 180f + definition.Angle * ((float)i / steps - 0.5f), 0f) * Vector3.forward;
                    var far = definition.Reach;
                    var count = Physics.RaycastNonAlloc(at + way * 12f, way, Hits, definition.Reach - 12f, EncounterDirector.WallLayerMask, QueryTriggerInteraction.Ignore);
                    for (var h = 0; h < count; h++)
                        far = Mathf.Min(far, Hits[h].distance + 12f);
                    reach.Edge.Add(at + way * far);
                }
                return reach;
            }
            for (var i = 0; i <= RoundSteps; i++)
                reach.Edge.Add(at + Quaternion.Euler(0f, 360f * i / RoundSteps, 0f) * Vector3.forward * definition.Reach);
            var targets = HideoutBuildPolicy.IsDevice(definition, FurnitureDefinition.DeviceWinder) ? (PluginServices.Traps as HideoutTrapService)?.MetalTraps(false)
                : HideoutBuildPolicy.IsDevice(definition, FurnitureDefinition.DeviceShock) ? PluginServices.Furniture?.Barricades.Wires() : null;
            if (targets != null)
                reach.Targets.AddRange(targets.Where(t => RaidWorldUtil.FlatDistance(t, at) <= definition.Reach));
            return reach;
        }
    }
}
