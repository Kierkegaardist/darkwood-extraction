using System.Collections.Generic;
using DarkwoodExtraction.Domain.Services;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Raid
{
    using Aggressiveness = global::Aggressiveness;
    using Character = global::Character;
    using Core = global::Core;

    /// <summary>
    /// A badly wounded faction member breaks off once, bandages himself out of reach and comes back. The running is
    /// Darkwood's own; caught or cornered, he fights on.
    /// </summary>
    internal sealed class WoundedRetreat
    {
        private const float TickSeconds = 0.25f;
        private const float Chance = 0.75f;
        private const float RetreatDistance = 750f;
        private const float SafeDistance = 450f;
        private const float BandageSeconds = 8f;
        private const float MaxRetreatSeconds = 35f;

        private sealed class Case
        {
            public Character Character;
            public RaidEncounterIdentity Identity;
            public Aggressiveness Before;
            public Transform Enemy;
            public bool HelpedBefore;
            public float Time;
            public float BandagedFor;
        }

        private readonly List<Case> _cases = new List<Case>();
        /// <summary>Everyone who has had his one decision.</summary>
        private readonly HashSet<Character> _decided = new HashSet<Character>();
        private readonly System.Random _rng = new System.Random();
        private float _timer;

        public void Tick(float deltaTime, IEnumerable<Character> characters)
        {
            _timer += deltaTime;
            if (_timer < TickSeconds)
                return;
            float elapsed = _timer;
            _timer = 0f;
            for (int i = _cases.Count - 1; i >= 0; i--)
            {
                if (!TickCase(_cases[i], elapsed))
                    _cases.RemoveAt(i);
            }

            foreach (Character character in characters)
            {
                if (character == null || !character.alive || character.dying || !character.gameObject.activeInHierarchy || character.target == null
                    || !GroupReactions.FallsBack(character.health, character.maxHealth) || _decided.Contains(character))
                    continue;
                global::CharBase enemy = character.target.GetComponent<global::CharBase>();
                RaidEncounterIdentity identity = character.GetComponent<RaidEncounterIdentity>();
                if (enemy == null || !enemy.alive || identity == null || identity.BossId.Length > 0 || identity.IsHvt || identity.IsRenegade || identity.IsChief || identity.IsLeader
                    || identity.CategoryTag != RaidEncounterIdentity.ScavCategory)
                    continue;
                _decided.Add(character);
                if (_rng.NextDouble() >= Chance)
                    continue;
                Case wounded = new Case { Character = character, Identity = identity, Before = character.aggressiveness, Enemy = character.target, HelpedBefore = identity.Helped };
                _cases.Add(wounded);
                identity.Wounded = true;
                // One of the player's own may still get back on his feet before the raid is over.
                if (!identity.IsTeammate)
                    RaidPeople.MarkWounded(identity);
                // Whoever comes near now makes him run again.
                character.aggressiveness = Aggressiveness.flee;
                Run(wounded);
            }
        }

        public void Cleanup()
        {
            _cases.Clear();
            _decided.Clear();
            _timer = 0f;
        }

        /// <summary>False when it is over.</summary>
        private static bool TickCase(Case wounded, float elapsed)
        {
            Character character = wounded.Character;
            if (character == null || !character.alive || character.dying)
            {
                if (wounded.Identity != null)
                    wounded.Identity.Wounded = false;
                return false;
            }

            wounded.Time += elapsed;
            // Asleep means nobody is near him any more. Helped means the player has dealt with it.
            bool away = !character.gameObject.activeInHierarchy || (wounded.Identity.Helped && !wounded.HelpedBefore);
            if (!away && wounded.Time < MaxRetreatSeconds)
            {
                if (character.behaviour == Character.Behaviour.escaping)
                    return true;
                if (IsClose(wounded))
                {
                    Run(wounded);
                    return true;
                }

                character.target = null;
                wounded.BandagedFor += elapsed;
                if (wounded.BandagedFor < BandageSeconds * RaidPeople.BandageTime(wounded.Identity))
                    return true;
                away = true;
            }

            if (away)
                character.health = Mathf.Max(character.health, character.maxHealth * GroupReactions.BandagedShare);
            character.aggressiveness = wounded.Before;
            wounded.Identity.Wounded = false;
            // Cornered: what is behind him is what he turns on.
            if (!away && IsClose(wounded))
            {
                character.setBehaviour(Character.Behaviour.idle);
                character.attackCharacter(wounded.Enemy);
            }

            return false;
        }

        private static bool IsClose(Case wounded)
        {
            global::CharBase enemy = wounded.Enemy != null ? wounded.Enemy.GetComponent<global::CharBase>() : null;
            return enemy != null && enemy.alive && enemy.gameObject.activeInHierarchy
                && RaidWorldUtil.FlatDistance(enemy.transform.position, wounded.Character.transform.position) < SafeDistance;
        }

        private static void Run(Case wounded)
        {
            Character character = wounded.Character;
            Vector3 here = character.transform.position;
            Vector3 enemy = wounded.Enemy != null ? wounded.Enemy.position : here - character.transform.up;
            wounded.BandagedFor = 0f;
            character.runAway(enemy);
            // Left to itself the game sends him out of sight altogether.
            Vector3 away = here - enemy;
            away.y = 0f;
            Vector3 spot = Core.getWalkablePointAround(here + away.normalized * RetreatDistance);
            if (spot == Vector3.zero || character.AIpath == null || character.behaviour != Character.Behaviour.escaping || BiomeRaidSector.IsWater(spot)
                || RaidWorldUtil.FlatDistance(spot, enemy) <= RaidWorldUtil.FlatDistance(here, enemy))
                return;
            character.AIpath.setTarget(spot);
            character.AIpath.SearchPath();
        }
    }
}
