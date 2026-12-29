using System.Collections.Generic;
using DarkwoodExtraction.Domain.Economy;
using DarkwoodExtraction.Domain.Inventory;
using DarkwoodExtraction.Domain.Services;
using DarkwoodExtraction.Plugin.Runtime;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Raid
{
    /// <summary>
    /// The weapon a man fights with. It is what the player sees in his hands, and what is left in his body: worn, and a
    /// gun with one round at most. Without this component, what he holds follows from his model.
    /// </summary>
    public sealed class OwnWeapon : MonoBehaviour
    {
        private const int SeedSalt = 0x47554E;
        private const float BurstSeconds = 0.09f;

        public string TypeId;
        public int Burst = 1;
        private bool _taken;
        private int _left;
        private int _inFlight;
        private int _damage;
        private float _nextAt;

        internal static void Mark(global::Character character, string typeId, int burst)
        {
            OwnWeapon weapon = character.GetComponent<OwnWeapon>();
            if (weapon == null)
                weapon = character.gameObject.AddComponent<OwnWeapon>();
            weapon.TypeId = typeId;
            weapon.Burst = burst;
        }

        /// <summary>Null for bare hands.</summary>
        internal static string TypeOf(global::Character character)
        {
            OwnWeapon weapon = character != null ? character.GetComponent<OwnWeapon>() : null;
            return weapon != null ? weapon.TypeId : character != null ? ArmsPolicy.MeleeOf(character.name) : null;
        }

        /// <summary>His weapon, once. Empty for the unarmed, and for the endless pursuers of the night.</summary>
        internal static List<SerializedItem> Take(global::Character character, RaidEncounterIdentity identity)
        {
            string typeId = TypeOf(character);
            ArmsConfig arms = PluginServices.Catalog?.Arms;
            if (typeId == null || arms == null || PluginServices.LootService == null || identity.Origin == EncounterOrigin.NightPursuit)
                return new List<SerializedItem>();
            OwnWeapon weapon = character.GetComponent<OwnWeapon>();
            if (weapon != null && weapon._taken)
                return new List<SerializedItem>();
            if (weapon != null)
                weapon._taken = true;
            VaultGuaranteedDropSpec left = new VaultGuaranteedDropSpec
            {
                TypeId = typeId, MaxAmmo = ArmsPolicy.Find(arms, typeId) != null ? arms.MaxAmmo : 0,
                MinDurabilityFraction = arms.MinDurability, MaxDurabilityFraction = arms.MaxDurability
            };
            return PluginServices.LootService.RollRewardManifest(null, new[] { left }, EncounterDropService.StableHash(identity.SpawnId) ^ SeedSalt);
        }

        /// <summary>Nobody has taken it out of his body.</summary>
        internal bool IsIn(Inventory body)
        {
            return _taken && Contains(body, TypeId);
        }

        internal static bool Contains(Inventory body, string typeId)
        {
            if (body == null || body.slots == null || typeId == null)
                return false;
            foreach (InvSlot slot in body.slots)
            {
                if (slot != null && !InvItemClass.isNull(slot.invItem) && slot.invItem.type == typeId)
                    return true;
            }

            return false;
        }

        /// <summary>A round has left the barrel. The first of a burst brings the others along.</summary>
        internal void OnShot(int damage)
        {
            if (_inFlight > 0)
            {
                _inFlight--;
                return;
            }

            if (Burst <= 1)
                return;
            _left = Burst - 1;
            _damage = damage;
            _nextAt = Time.time + BurstSeconds;
        }

        private void Update()
        {
            if (_left <= 0 || Time.time < _nextAt)
                return;
            global::Character character = GetComponent<global::Character>();
            if (character == null || !character.alive || character.gettingHit || character.target == null)
            {
                _left = 0;
                return;
            }

            _nextAt = Time.time + BurstSeconds;
            _left--;
            _inFlight++;
            if (!ArmedScavConfigurator.Shoot(character, character.target, _damage, character.accuracy, PluginServices.Diagnostics))
                _inFlight--;
        }
    }
}
