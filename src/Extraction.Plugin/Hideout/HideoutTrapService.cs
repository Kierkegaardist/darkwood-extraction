using System;
using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Contracts;
using UnityEngine;
using UObject = UnityEngine.Object;

namespace DarkwoodExtraction.Plugin.Hideout
{
    /// <summary>
    /// The live copies of the traps in the campaign. They cannot go off until a siege arms them, so nobody is caught
    /// while walking around at home.
    /// </summary>
    public sealed class HideoutTrapService : IHideoutTrapService
    {
        private const string LogTag = "[Traps] ";
        private const string ObjectPrefix = "DWX_Trap_";

        private static readonly Dictionary<string, string> Prefabs = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            { HideoutFortificationCatalog.TrapBearTrap, "Prefabs/Traps/beartrap" },
            { HideoutFortificationCatalog.TrapChainTrap, "Prefabs/Traps/chaintrap" },
            { HideoutFortificationCatalog.TrapBrokenGlass, "Prefabs/Traps/broken_glass" }
        };

        private sealed class LiveTrap
        {
            public HideoutTrapRecord Record;
            public GameObject Object;
            public Trigger Trigger;
        }

        private readonly IDiagnosticsService _diagnostics;
        private readonly List<LiveTrap> _live = new List<LiveTrap>();
        // Saved traps without a live copy. They stay in every snapshot, or the next one would delete them.
        private readonly List<HideoutTrapRecord> _notShown = new List<HideoutTrapRecord>();
        // Chain traps that went off in this siege. They are used up unless a machine sets them again.
        private readonly List<HideoutTrapRecord> _spent = new List<HideoutTrapRecord>();
        private bool _siege;

        public HideoutTrapService(IDiagnosticsService diagnostics)
        {
            _diagnostics = diagnostics;
        }

        /// <summary>Only the standalone layout has positions that mean anything to the campaign.</summary>
        internal bool AcceptsPlacement { get; private set; }

        public int ActiveTrapCount
        {
            get { return _live.Count(t => t.Object != null && !t.Record.Triggered); }
        }

        public void InitializeForHideout(long sessionGenerationId, bool isStandaloneHideout, CampaignProfile profile)
        {
            Cleanup();
            AcceptsPlacement = isStandaloneHideout;
            var saved = profile != null && profile.Hideout != null ? profile.Hideout.PlacedTraps : null;
            foreach (var record in (saved ?? new List<HideoutTrapRecord>()).Where(r => r != null))
            {
                if (isStandaloneHideout)
                    SpawnPlacedTrap(record, false);
                else
                    _notShown.Add(record.Clone());
            }
            _diagnostics?.RecordCheck("Hideout", "TrapsRestored", !isStandaloneHideout || _notShown.Count == 0,
                _live.Count + " placed, " + _notShown.Count + " not shown");
        }

        public void SetSiegeArmed(bool armed)
        {
            _siege = armed;
            if (!armed)
                _spent.Clear();
            foreach (var trap in _live)
            {
                if (trap.Trigger != null && !trap.Record.Triggered && !trap.Trigger.triggered)
                    trap.Trigger.active = armed;
            }
        }

        public bool IsTrackedTrap(object itemOrTransform)
        {
            return Find(itemOrTransform) != null;
        }

        public string ResolveTrapId(object itemOrTransform)
        {
            var trap = Find(itemOrTransform);
            return trap != null ? trap.Record.TrapId : string.Empty;
        }

        internal bool IsSprung(object itemOrTransform)
        {
            var trap = Find(itemOrTransform);
            return trap != null && (trap.Record.Triggered || (trap.Trigger != null && trap.Trigger.triggered));
        }

        public void SpawnPlacedTrap(HideoutTrapRecord record, bool armed)
        {
            if (record == null || _live.Any(t => t.Record.TrapId == record.TrapId))
                return;
            var copy = record.Clone();
            _notShown.RemoveAll(r => r.TrapId == copy.TrapId);
            GameObject go = null;
            try
            {
                string path;
                var prefab = Prefabs.TryGetValue(copy.TypeId ?? string.Empty, out path) ? Resources.Load<GameObject>(path) : null;
                if (prefab == null)
                    throw new InvalidOperationException("no prefab for '" + copy.TypeId + "'");

                // Nothing wakes below an inactive parent, so the trap is harmless and empty before it first runs.
                var nursery = new GameObject("DWX_Nursery");
                nursery.SetActive(false);
                Trigger trigger;
                try
                {
                    go = UObject.Instantiate(prefab, new Vector3(copy.WorldX, copy.WorldY, copy.WorldZ),
                        Quaternion.Euler(90f, copy.RotationY, 0f), nursery.transform);
                    go.name = ObjectPrefix + copy.TypeId;
                    trigger = go.GetComponent<Trigger>();
                    if (trigger == null)
                        throw new InvalidOperationException(path + " carries no Trigger");
                    trigger.active = false;
                    trigger.setByPlayer = true;
                    StripInventory(go);
                    go.transform.SetParent(null, true);
                }
                finally
                {
                    UObject.Destroy(nursery);
                }

                if (copy.Triggered)
                {
                    if (!trigger.staysAfterTriggering)
                    {
                        // Used up. Only a save from an interrupted siege could still list it.
                        UObject.Destroy(go);
                        return;
                    }
                    new Trigger.SaveState { active = false, triggered = true, setByPlayer = true }.loadValues(trigger);
                }
                else
                {
                    trigger.active = armed;
                }
                _live.Add(new LiveTrap { Record = copy, Object = go, Trigger = trigger });
            }
            catch (Exception ex)
            {
                if (go != null)
                    UObject.Destroy(go);
                _notShown.Add(copy);
                _diagnostics?.LogError(LogTag + "Could not place trap " + copy.TrapId + ": " + ex);
            }
        }

        /// <summary>After traps were laid, moved or taken away in the campaign.</summary>
        internal void ShowTraps(CampaignProfile profile)
        {
            if (!AcceptsPlacement || _siege)
                return;
            var saved = (profile?.Hideout?.PlacedTraps ?? new List<HideoutTrapRecord>()).Where(r => r != null).ToList();
            foreach (var trap in _live.Where(t => !saved.Exists(r => r.TrapId == t.Record.TrapId && r.Triggered == t.Record.Triggered && r.WorldX.Equals(t.Record.WorldX)
                && r.WorldZ.Equals(t.Record.WorldZ) && r.RotationY.Equals(t.Record.RotationY))).ToList())
                RemoveTrapObject(trap.Record.TrapId);
            foreach (var record in saved)
                SpawnPlacedTrap(record, false);
        }

        /// <summary>Only the picture of a trap, for the builder. Null if there is none.</summary>
        internal static GameObject CreatePreview(string typeId)
        {
            var prefab = Prefabs.TryGetValue(typeId ?? string.Empty, out var path) ? Resources.Load<GameObject>(path) : null;
            var source = prefab != null ? prefab.GetComponentInChildren<tk2dBaseSprite>(true) : null;
            if (source == null)
                return null;
            var go = new GameObject("DWX_TrapPreview") { layer = source.gameObject.layer };
            var sprite = tk2dSprite.AddComponent(go, source.Collection, source.spriteId);
            sprite.scale = source.scale;
            sprite.color = new Color(1f, 1f, 1f, 0.8f);
            go.transform.localScale = source.transform.lossyScale;
            return go;
        }

        public void RemoveTrapObject(string trapId)
        {
            _notShown.RemoveAll(r => r.TrapId == trapId);
            foreach (var trap in _live.Where(t => t.Record.TrapId == trapId).ToList())
            {
                _live.Remove(trap);
                Destroy(trap);
            }
        }

        public void RecordTrapTriggered(object triggerComponent)
        {
            var trap = Find(triggerComponent);
            if (trap == null)
                return;
            trap.Record.Triggered = true;
            trap.Record.Armed = false;
            // The game removes glass and chain traps itself once they have gone off.
            if (trap.Trigger == null || !trap.Trigger.staysAfterTriggering)
            {
                _live.Remove(trap);
                if (_siege && trap.Record.TypeId == HideoutFortificationCatalog.TrapChainTrap)
                    _spent.Add(trap.Record);
            }
        }

        /// <summary>The spots of the metal traps. Glass cannot be set again.</summary>
        internal List<Vector3> MetalTraps(bool onlySprung)
        {
            return _live.Where(t => t.Object != null).Select(t => t.Record).Concat(_spent)
                .Where(r => r.TypeId != HideoutFortificationCatalog.TrapBrokenGlass && (r.Triggered || !onlySprung)).Select(SpotOf).ToList();
        }

        /// <summary>Sets the metal trap at this spot again. False if there is none that has gone off.</summary>
        internal bool SetAgain(Vector3 spot)
        {
            var record = _live.Select(t => t.Record).Concat(_spent)
                .FirstOrDefault(r => r.Triggered && r.TypeId != HideoutFortificationCatalog.TrapBrokenGlass && (SpotOf(r) - spot).sqrMagnitude < 1f);
            if (record == null)
                return false;
            // The game strips a trap that has gone off, so it takes a new one.
            RemoveTrapObject(record.TrapId);
            _spent.Remove(record);
            var ready = record.Clone();
            ready.Triggered = false;
            ready.Armed = true;
            SpawnPlacedTrap(ready, _siege);
            return true;
        }

        private static Vector3 SpotOf(HideoutTrapRecord record)
        {
            return new Vector3(record.WorldX, 0f, record.WorldZ);
        }

        public List<HideoutTrapRecord> SnapshotCurrentState()
        {
            return _live.Select(t => t.Record).Concat(_notShown).Select(r => r.Clone()).ToList();
        }

        public void Cleanup()
        {
            foreach (var trap in _live)
                Destroy(trap);
            _live.Clear();
            _notShown.Clear();
            _spent.Clear();
            _siege = false;
            AcceptsPlacement = false;
        }

        /// <summary>The prefabs hold scrap that native code hands out on top of what the campaign pays.</summary>
        private static void StripInventory(GameObject go)
        {
            foreach (var random in go.GetComponentsInChildren<InventoryRandom>(true))
                UObject.DestroyImmediate(random);
            foreach (var inventory in go.GetComponentsInChildren<Inventory>(true))
                UObject.DestroyImmediate(inventory);
        }

        private void Destroy(LiveTrap trap)
        {
            if (trap.Object == null)
                return;
            try
            {
                var player = Player.Instance;
                if (player != null && player.selectedObject != null && player.selectedObject.IsChildOf(trap.Object.transform))
                    player.deselectObject(true);
            }
            catch (Exception ex)
            {
                _diagnostics?.LogWarning(LogTag + "Deselecting a trap failed: " + ex.Message);
            }
            trap.Object.SetActive(false);
            UObject.Destroy(trap.Object);
        }

        private LiveTrap Find(object target)
        {
            var transform = HideoutObjects.TransformOf(target);
            return transform == null ? null
                : _live.FirstOrDefault(t => t.Object != null && transform.IsChildOf(t.Object.transform));
        }
    }
}
