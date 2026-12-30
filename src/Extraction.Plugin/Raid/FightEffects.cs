using System;
using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Services;
using DarkwoodExtraction.Plugin.Darkwood.Inventory;
using DarkwoodExtraction.Plugin.Runtime;
using HarmonyLib;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Raid
{
    using Character = global::Character;
    using Player = global::Player;

    /// <summary>The gun of a man who shoots, enemy or team. For as long as it is jammed he does not attack.</summary>
    internal sealed class ManGunJam : MonoBehaviour
    {
        /// <summary>He is slower at it than the player.</summary>
        private const float ClearSeconds = 2.5f;

        internal int Dirt;
        internal float Until;
        private float _lastShotAt = -999f;

        internal bool IsJammed
        {
            get { return Time.time < Until; }
        }

        internal static bool Holds(Character man)
        {
            ManGunJam jam = man != null ? man.GetComponent<ManGunJam>() : null;
            return jam != null && jam.IsJammed;
        }

        internal static void Give(Character man, int dirt)
        {
            ManGunJam jam = man.GetComponent<ManGunJam>();
            if (jam == null)
                jam = man.gameObject.AddComponent<ManGunJam>();
            jam.Dirt = dirt;
        }

        /// <summary>One bullet has left. The next one may not.</summary>
        internal static void AfterShot(Character man, List<WeaponPart> parts, string typeId)
        {
            ManGunJam jam = man != null ? man.GetComponent<ManGunJam>() : null;
            RaidEncounterIdentity identity = jam != null ? man.GetComponent<RaidEncounterIdentity>() : null;
            // The moves of a boss are his own.
            if (jam == null || jam.IsJammed || identity != null && identity.BossId.Length > 0)
                return;
            bool rested = Time.time - jam._lastShotAt >= GunCondition.PauseSeconds;
            jam._lastShotAt = Time.time;
            jam.Dirt = GunCondition.AfterShot(jam.Dirt, parts, man.inWater, UnityEngine.Random.value);
            if (rested || UnityEngine.Random.value >= GunCondition.JamChance(jam.Dirt, parts))
                return;
            jam.Until = Time.time + ClearSeconds;
            InvItem gun = typeId != null && ItemsDatabase.Instance.hasItem(typeId) ? ItemsDatabase.Instance.getItem(typeId, false) : null;
            if (gun != null)
                GunJams.PlayJam(gun, man.transform);
        }
    }

    /// <summary>Dogs smell what became of theirs and do not bite at once.</summary>
    internal sealed class DogDread : MonoBehaviour
    {
        /// <summary>After this long without coming close he hesitates again.</summary>
        private const float ForgetSeconds = 12f;

        private float _until = -1f, _seenAt = -999f;

        internal static bool Holds(Character dog)
        {
            Player player = Player.Instance;
            if (dog == null || player == null || dog.target != player.transform || dog.name.IndexOf("dog", StringComparison.OrdinalIgnoreCase) < 0)
                return false;
            WeaponBuilds.Build build = WeaponBuilds.Of(player.currentItem);
            float wait = build != null ? build.Parts.Sum(p => p.DogsWait) : 0f;
            if (wait <= 0f)
                return false;
            DogDread dread = dog.GetComponent<DogDread>();
            if (dread == null)
                dread = dog.gameObject.AddComponent<DogDread>();
            if (Time.time - dread._seenAt > ForgetSeconds)
                dread._until = Time.time + wait;
            dread._seenAt = Time.time;
            return Time.time < dread._until;
        }
    }

    [HarmonyPatch(typeof(Character), "chooseAttack", new[] { typeof(int) })]
    internal static class HeldBackPatch
    {
        private static bool Prefix(Character __instance)
        {
            return !ManGunJam.Holds(__instance) && !DogDread.Holds(__instance);
        }
    }

    /// <summary>Whoever is on the ground for a moment.</summary>
    internal sealed class KnockedDown : MonoBehaviour
    {
        private const float SlideSeconds = 0.18f, SlideSpeed = 260f;
        private static readonly string[] Poses = { "Hit2", "Hit1" };

        private Character _man;
        private BossBody _body;
        private float _until, _slideUntil;
        private Vector3 _way;

        internal static void Add(Character man, float seconds, Vector3 way)
        {
            RaidEncounterIdentity identity = man.GetComponent<RaidEncounterIdentity>();
            if (identity != null && identity.BossId.Length > 0 || man.dontGetInterrupted || man.immobilised || man.inBearTrap || man.jumping || man.spawning || man.sleeping || man.GetComponent<KnockedDown>() != null)
                return;
            BossBody body = new BossBody(man, 1f);
            string pose = Poses.FirstOrDefault(body.Has);
            if (pose == null)
                return;
            KnockedDown down = man.gameObject.AddComponent<KnockedDown>();
            down._man = man;
            down._body = body;
            down._until = Time.time + seconds;
            down._slideUntil = Time.time + SlideSeconds;
            way.y = 0f;
            down._way = way.normalized;
            man.attacking = false;
            body.Hold(pose);
        }

        private void Update()
        {
            if (_man == null || !_man.alive || _man.health <= 0f || Time.time >= _until)
            {
                Destroy(this);
                return;
            }

            _body.Keep();
            if (Time.time < _slideUntil && _way != Vector3.zero)
                _body.Step(_way, SlideSpeed);
        }

        private void OnDestroy()
        {
            if (_man != null && _body != null)
                _body.Release();
        }
    }

    /// <summary>Whoever was hit through the captain's sight is seen for a while, wherever he goes.</summary>
    internal static class MarkedMen
    {
        private static readonly Dictionary<Character, float> Until = new Dictionary<Character, float>();
        private static readonly List<Character> Now = new List<Character>();

        internal static void Add(Character man, float seconds)
        {
            Until[man] = Time.time + seconds;
        }

        internal static List<Character> All()
        {
            Now.Clear();
            if (Until.Count == 0)
                return Now;
            foreach (KeyValuePair<Character, float> one in Until.ToList())
            {
                if (one.Key == null || !one.Key.alive || Time.time >= one.Value)
                    Until.Remove(one.Key);
                else
                    Now.Add(one.Key);
            }

            return Now;
        }
    }
}
