using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Hideout
{
    /// <summary>
    /// The lamps of the house. Each keeps its own switch; one that is switched on burns for as long as there is power.
    /// The game itself loses lamps: a flicker that reaches zero puts them out for good, and power only reaches the lamps
    /// that its generator has listed.
    /// </summary>
    internal sealed class HideoutLamps
    {
        private const float CheckSeconds = 0.25f;

        private sealed class Lamp
        {
            public Item Item;
            /// <summary>Empty for one whose switch cannot be saved.</summary>
            public string Id = string.Empty;
        }

        private readonly List<Lamp> _lamps = new List<Lamp>();
        private HashSet<string> _saved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private float _nextCheck;

        internal int Count
        {
            get { return _lamps.Count; }
        }

        internal void Begin(IEnumerable<string> switchedOff)
        {
            _lamps.Clear();
            _saved = new HashSet<string>((switchedOff ?? new string[0]).Where(id => !string.IsNullOrEmpty(id)), StringComparer.OrdinalIgnoreCase);
        }

        internal void Add(Item item, string id)
        {
            // A workbench has a light as well, but no switch.
            if (item == null || !item.isLight || !item.switchable || item.GetComponent<Workbench>() != null || _lamps.Any(l => l.Item == item))
                return;
            // Not turnOn: that would make a sound for every lamp on arrival.
            item.isOn = string.IsNullOrEmpty(id) || !_saved.Contains(id);
            _lamps.Add(new Lamp { Item = item, Id = id ?? string.Empty });
            _nextCheck = 0f;
        }

        internal void Remove(Item item)
        {
            _lamps.RemoveAll(l => l.Item == null || l.Item == item);
        }

        internal void Clear()
        {
            _lamps.Clear();
        }

        /// <summary>The lamps that are switched off now. Ids without a live lamp are forgotten.</summary>
        internal List<string> SwitchedOff()
        {
            return _lamps.Where(l => l.Item != null && l.Id.Length > 0 && !l.Item.isOn).Select(l => l.Id).OrderBy(id => id, StringComparer.Ordinal).ToList();
        }

        internal bool HasChanges
        {
            get { return !_saved.SetEquals(SwitchedOff()); }
        }

        internal void MarkSaved(IEnumerable<string> switchedOff)
        {
            _saved = new HashSet<string>(switchedOff, StringComparer.OrdinalIgnoreCase);
        }

        internal void Tick(bool powered)
        {
            if (Time.unscaledTime < _nextCheck)
                return;
            _nextCheck = Time.unscaledTime + CheckSeconds;
            var changed = false;
            foreach (var lamp in _lamps)
                changed |= lamp.Item != null && Check(lamp.Item, powered);
            if (changed && Controller.Instance != null)
                Controller.Instance.updateLogicLights();
        }

        private static bool Check(Item item, bool powered)
        {
            if (item.itemLight == null)
                item.itemLight = item.GetComponent<ItemLight>();
            var bulb = item.itemLight;
            if (bulb == null || bulb.light == null)
                return false;
            item.hasPower = powered;
            // Knocked out for a while by something else.
            var lit = powered && item.isOn && !item.disabled;
            var glow = bulb.light.gameObject;
            if (lit)
            {
                bulb.poweringDown = false;
                bulb.destLightIntensity = 1f;
            }
            if (glow.activeSelf == lit)
                return false;
            if (lit)
            {
                bulb.powerUp();
                // Ends any flicker at full light.
                bulb.setLowPower(false);
            }
            else
            {
                bulb.powerDown();
            }
            return true;
        }
    }
}
