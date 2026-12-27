using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Services;
using DarkwoodExtraction.Plugin.Raid;
using DarkwoodExtraction.Plugin.Runtime;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Hideout
{
    /// <summary>What the alarm, cameras, trap winders and shock boxes do during a siege. All of it stops without power.</summary>
    internal sealed class SiegeSecurity
    {
        private const float WaveMarkSeconds = 6f;
        private const float LookSeconds = 0.25f;
        // Long enough to follow someone behind a tree.
        private const float RememberSeconds = 1.5f;
        private const float SirenSeconds = 5f;
        private const int Sparks = 3;
        private const float SparkSpread = 38f;
        private const float ClearOfTrap = 75f;
        private const int PeopleMask = 1 << 11 | 1 << 21;
        private static readonly Collider[] Near = new Collider[16];

        private readonly Dictionary<Character, float> _seenUntil = new Dictionary<Character, float>();
        private readonly Dictionary<SecurityDevice, float> _winding = new Dictionary<SecurityDevice, float>();
        private bool _active;
        private bool _powered;
        private float _time;
        private float _nextLook;
        private float _markUntil;
        private string _report = string.Empty;

        internal float HeadStart { get; private set; }

        internal int TrapsSet { get; private set; }

        /// <summary>True while anything could show marks.</summary>
        internal bool IsWatching
        {
            get { return _active && _powered && _seenUntil.Count > 0; }
        }

        internal IEnumerable<Character> Seen
        {
            get { return IsWatching ? _seenUntil.Keys.Where(Sees) : Enumerable.Empty<Character>(); }
        }

        internal bool Sees(Character one)
        {
            return _active && _powered && one != null && one.alive && _seenUntil.TryGetValue(one, out var until) && until >= _time;
        }

        internal void Begin(bool powered)
        {
            End();
            _active = true;
            _powered = powered;
            if (!powered)
                return;
            var alarm = SecurityDevice.All.FirstOrDefault(d => d.Is(FurnitureDefinition.DeviceAlarm));
            HeadStart = alarm != null ? Mathf.Max(0f, alarm.Definition.Seconds) : 0f;
            Sound();
            SetAllTraps();
        }

        internal void End()
        {
            _active = false;
            _powered = false;
            _time = 0f;
            _nextLook = 0f;
            _markUntil = 0f;
            _report = string.Empty;
            HeadStart = 0f;
            TrapsSet = 0;
            _seenUntil.Clear();
            _winding.Clear();
            foreach (var device in SecurityDevice.All)
                device.Watch(null);
        }

        internal void OnWave()
        {
            if (!_active || !_powered || !SecurityDevice.All.Any(d => d.Is(FurnitureDefinition.DeviceAlarm)))
                return;
            // The attackers appear one after the other.
            _markUntil = _time + WaveMarkSeconds;
            if (_time > 0f)
                Sound();
        }

        private static void Sound()
        {
            foreach (var alarm in SecurityDevice.All.Where(d => d.Is(FurnitureDefinition.DeviceAlarm)))
                alarm.Sound(SirenSeconds);
        }

        internal void Tick(float deltaTime, bool powered, IReadOnlyList<Character> hostiles)
        {
            if (!_active)
                return;
            _powered = powered;
            _time += deltaTime;
            if (!powered)
            {
                _winding.Clear();
                return;
            }
            Wind(deltaTime);
            if (_time < _nextLook)
                return;
            _nextLook = _time + LookSeconds;
            foreach (var gone in _seenUntil.Keys.Where(one => one == null || !one.alive).ToList())
                _seenUntil.Remove(gone);
            foreach (var device in SecurityDevice.All.Where(d => d.Is(FurnitureDefinition.DeviceCamera)))
            {
                Character nearest = null;
                var best = float.MaxValue;
                foreach (var one in hostiles)
                {
                    if (!device.CanSee(one.transform.position))
                        continue;
                    _seenUntil[one] = _time + RememberSeconds;
                    var distance = RaidWorldUtil.FlatDistance(one.transform.position, device.Position);
                    if (distance >= best)
                        continue;
                    best = distance;
                    nearest = one;
                }
                device.Watch(nearest != null ? nearest.transform : null);
            }
            if (_time > _markUntil)
                return;
            foreach (var one in hostiles)
                _seenUntil[one] = Mathf.Max(_markUntil, _seenUntil.TryGetValue(one, out var until) ? until : 0f);
        }

        // ---- traps -----------------------------------------------------------------------

        /// <summary>Each machine sets one trap after the other, the closest first.</summary>
        private void Wind(float deltaTime)
        {
            var traps = PluginServices.Traps as HideoutTrapService;
            if (traps == null)
                return;
            foreach (var device in SecurityDevice.All.Where(d => d.Is(FurnitureDefinition.DeviceWinder)).ToList())
            {
                var sprung = traps.MetalTraps(true).Where(device.Reaches).OrderBy(spot => (spot - device.Position).sqrMagnitude).ToList();
                _winding.TryGetValue(device, out var worked);
                if (sprung.Count == 0)
                {
                    _winding.Remove(device);
                    device.IsWorking = false;
                    continue;
                }
                device.IsWorking = true;
                var winderMult = PluginServices.OvenPerks?.ResolveModifiers(PluginServices.Coordinator?.CurrentProfile)?.TrapWinderTimeMultiplier ?? 1f;
                var targetSeconds = Mathf.Max(2f, device.Definition.Seconds * winderMult);
                worked = Mathf.Min(targetSeconds, worked + deltaTime);
                _winding[device] = worked;
                if (worked < targetSeconds)
                    continue;
                // Nobody may stand in it: a trap only catches who walks into it.
                var free = sprung.FindIndex(spot => !IsAnyoneAt(spot));
                if (free < 0 || !traps.SetAgain(sprung[free]))
                    continue;
                _winding[device] = 0f;
                TrapsSet++;
                _report = "TRAP RESET";
                RaidWorldUtil.PlayFirstValid(sprung[free], 1f, "beartrap_use");
            }
        }

        /// <summary>Before the first wave and after the last one there is time for all of them.</summary>
        internal void SetAllTraps()
        {
            var traps = PluginServices.Traps as HideoutTrapService;
            if (!_active || !_powered || traps == null)
                return;
            foreach (var spot in traps.MetalTraps(true).Where(spot => SecurityDevice.All.Any(d => d.Is(FurnitureDefinition.DeviceWinder) && d.Reaches(spot))).ToList())
            {
                if (traps.SetAgain(spot))
                    TrapsSet++;
            }
        }

        private static bool IsAnyoneAt(Vector3 spot)
        {
            var count = Physics.OverlapSphereNonAlloc(spot, ClearOfTrap, Near, PeopleMask);
            for (var i = 0; i < count; i++)
            {
                var one = Near[i].GetComponent<Character>();
                if (one != null && one.alive || Near[i].GetComponent<Player>() != null)
                    return true;
            }
            return false;
        }

        internal bool TakeReport(out string report)
        {
            report = _report;
            _report = string.Empty;
            return report.Length > 0;
        }

        // ---- wire ------------------------------------------------------------------------

        /// <summary>The damage from electricity at this wire, with sparks. 0 if nothing powers it.</summary>
        internal int ShockAt(Vector3 wire)
        {
            if (!_active || !_powered)
                return 0;
            var damage = 0;
            foreach (var box in SecurityDevice.All.Where(d => d.Is(FurnitureDefinition.DeviceShock) && d.Reaches(wire)))
                damage = Mathf.Max(damage, box.Definition.Shock);
            if (damage > 0)
            {
                var shockBonus = PluginServices.OvenPerks?.ResolveModifiers(PluginServices.Coordinator?.CurrentProfile)?.BonusShockWireDamage ?? 0;
                damage += shockBonus;
                for (var i = 0; i < Sparks; i++)
                {
                    var at = new Vector3(wire.x + Random.Range(-SparkSpread, SparkSpread), Core.getYpos(PosType.character, false) + 5f, wire.z + Random.Range(-SparkSpread, SparkSpread));
                    Core.AddPrefab("FX/Sparks_02", at, Quaternion.Euler(90f, Random.Range(0f, 360f), 0f), null);
                }
                RaidWorldUtil.PlayFirstValid(wire, 0.8f, "sparks_01", "lamp_buzz", "light_buzz");
            }
            return damage;
        }
    }
}
