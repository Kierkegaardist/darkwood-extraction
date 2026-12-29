using System;
using System.Collections.Generic;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Services;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Raid
{
    using Character = global::Character;

    /// <summary>
    /// Fills a raid's places with the campaign's people, each once, and notes what becomes of them. Without a
    /// population (no raid of a campaign) everyone stays nameless.
    /// </summary>
    internal static class RaidPeople
    {
        private const int SeedSalt = 0x50454F50;
        private const float ToughHealth = 1.4f;
        private const float BrawlerDamage = 1.3f;
        private const float GoodShotSpread = 0.5f;
        private const int CarrierStacks = 4;
        private const float MedicTime = 0.5f;

        private static List<Person> _free;
        /// <summary>Prisoners. They are nowhere but in the base of their enemy.</summary>
        private static List<Person> _held = new List<Person>();
        private static CapturedRaidFacts _facts;
        private static System.Random _rng;

        public static void Begin(PeopleState population, WarState war, CapturedRaidFacts facts, int worldSeed, ICollection<string> staysHome)
        {
            _free = population != null ? population.Clone().People : null;
            _held = _free != null ? _free.FindAll(p => DiplomacyPolicy.IsHeld(war, p.Id)) : new List<Person>();
            _free?.RemoveAll(p => _held.Contains(p) || staysHome.Contains(p.Id));
            _facts = facts;
            _rng = new System.Random(worldSeed ^ SeedSalt);
        }

        public static void End()
        {
            _free = null;
            _held.Clear();
            _facts = null;
        }

        /// <summary>
        /// Picks a faction's man for a place and changes the prefab to his. False when the faction has nobody left;
        /// the place then stays empty.
        /// </summary>
        public static bool TryCast(string factionId, ref string prefab, bool exact, out Person person)
        {
            person = null;
            if (_free == null || !FactionStandingPolicy.IsKnownFaction(factionId) || !RaidEncounterIdentity.IsHumanPrefab(prefab))
                return true;
            person = PeopleRoster.Pick(_free, factionId, prefab, exact, _rng);
            if (person == null)
                return false;
            _free.Remove(person);
            prefab = person.Model;
            return true;
        }

        /// <summary>All of a faction who have no place yet, the wounded included.</summary>
        public static List<Person> TakeAll(string factionId)
        {
            List<Person> men = _free == null ? new List<Person>()
                : _free.FindAll(p => string.Equals(p.FactionId, factionId, StringComparison.OrdinalIgnoreCase));
            foreach (Person man in men)
                _free.Remove(man);
            return men;
        }

        public static bool IsFree(string personId)
        {
            return _free != null && _free.Exists(p => p.Id == personId);
        }

        /// <summary>Keeps one for a place of his own. Null if he is not there.</summary>
        public static Person Reserve(string personId)
        {
            Person person = _free != null ? _free.Find(p => p.Id == personId) : null;
            if (person != null)
                _free.Remove(person);
            return person;
        }

        public static Person Prisoner(string personId)
        {
            return _held.Find(p => p.Id == personId);
        }

        /// <summary>An outsider for this raid, or null. Those who are wounded can only be met as such.</summary>
        public static Person TakeOutsider(bool wounded)
        {
            if (_free == null)
                return null;
            Person person = wounded ? _free.Find(p => string.IsNullOrEmpty(p.FactionId) && p.WoundedFor > 0) : null;
            if (person == null)
                person = PeopleRoster.Choose(_free.FindAll(p => string.IsNullOrEmpty(p.FactionId) && p.WoundedFor == 0), _rng);

            _free.Remove(person);
            return person;
        }

        /// <summary>Last, once he is configured and armed.</summary>
        public static void Enlist(Character character, RaidEncounterIdentity identity, Person person)
        {
            if (character == null || identity == null || person == null)
                return;
            identity.Person = person;
            if (person.Has(PeopleRoster.Tough))
            {
                character.maxHealth *= ToughHealth;
                character.health = character.maxHealth;
            }

            if (person.Has(PeopleRoster.Brawler) || person.Has(PeopleRoster.GoodShot))
                ArmedScavConfigurator.ScaleSkill(character,
                    person.Has(PeopleRoster.Brawler) ? BrawlerDamage : 1f, person.Has(PeopleRoster.GoodShot) ? GoodShotSpread : 1f);
            if (identity.HasGrudge)
                FactionCombatAdapter.SetHostileToPlayer(character, false, null);
            else if (identity.IsFriend)
                FactionCombatAdapter.SetPeaceful(character);
        }

        /// <summary>By which he multiplies the damage of a melee weapon.</summary>
        public static float MeleeSkill(Person person)
        {
            return person != null && person.Has(PeopleRoster.Brawler) ? BrawlerDamage : 1f;
        }

        public static int ExtraStacks(RaidEncounterIdentity identity)
        {
            return identity != null && identity.Person != null && identity.Person.Has(PeopleRoster.Carrier) ? CarrierStacks : 0;
        }

        /// <summary>The share of the usual time he takes to bandage himself.</summary>
        public static float BandageTime(RaidEncounterIdentity identity)
        {
            return identity != null && identity.Person != null && identity.Person.Has(PeopleRoster.Medic) ? MedicTime : 1f;
        }

        public static void MarkDead(RaidEncounterIdentity identity)
        {
            PersonFate fate = FateOf(identity);
            if (fate != null)
                fate.Dead = true;
        }

        public static void MarkWounded(RaidEncounterIdentity identity)
        {
            PersonFate fate = FateOf(identity);
            if (fate != null)
                fate.Wounded = true;
        }

        public static void MarkHitByPlayer(RaidEncounterIdentity identity)
        {
            identity.HitByPlayer = true;
            PersonFate fate = FateOf(identity);
            if (fate != null)
                fate.HitByPlayer = true;
        }

        public static void MarkHelped(RaidEncounterIdentity identity)
        {
            identity.Helped = true;
            PersonFate fate = FateOf(identity);
            if (fate != null)
                fate.Helped = true;
        }

        public static void MarkTreated(RaidEncounterIdentity identity)
        {
            identity.Treated = true;
            PersonFate fate = FateOf(identity);
            if (fate != null)
                fate.Treated = true;
        }

        /// <summary>He comes closer to the player. True if that has just made him a friend.</summary>
        public static bool AddBond(RaidEncounterIdentity identity, int bond)
        {
            if (identity.IsFriend || bond <= 0)
                return false;
            identity.RaidBond += bond;
            PersonFate fate = FateOf(identity);
            if (fate != null)
                fate.Bond = identity.RaidBond;
            if (identity.Bond < PersonBondPolicy.FriendBond)
                return false;
            MarkHelped(identity);
            return true;
        }

        /// <summary>He does not go for the player now, but he will not forget it.</summary>
        public static void MarkRobbed(RaidEncounterIdentity identity)
        {
            identity.Robbed = true;
            PersonFate fate = FateOf(identity);
            if (fate != null)
                fate.HitByPlayer = true;
        }

        internal static PersonFate FateOf(RaidEncounterIdentity identity)
        {
            if (_facts == null || identity == null || identity.Person == null)
                return null;
            PersonFate fate = _facts.People.Find(one => one.PersonId == identity.Person.Id);
            if (fate == null)
            {
                fate = new PersonFate { PersonId = identity.Person.Id };
                _facts.People.Add(fate);
            }

            return fate;
        }
    }
}
