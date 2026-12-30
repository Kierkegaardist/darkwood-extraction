using System;
using System.Collections.Generic;
using DarkwoodExtraction.Domain.Contracts;
using DarkwoodExtraction.Domain.Inventory;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Plugin.Runtime;
using HarmonyLib;
using PathologicalGames;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Raid
{
    using Character = global::Character;
    using Object = UnityEngine.Object;
    using NPC = global::NPC;
    using Player = global::Player;

    /// <summary>
    /// Kill attribution, drops and loot denial. Characters without a <see cref="RaidEncounterIdentity"/> keep their
    /// vanilla behaviour; for daytime enemies among them, player kills are counted. Deaths of siege attackers go to the
    /// siege director instead.
    /// </summary>
    internal static class EncounterPatches
    {
        private const float PlayerCreditWindowSeconds = 10f;
        private const string BansheeBabyName = "BansheeBaby";
        internal const string BansheeBroodId = "banshee_brood";
        private const int NightBonusSeedSalt = 0x4E524E52;
        private const int SecondNightBonusSeedSalt = NightBonusSeedSalt ^ 0x5A3C9E1B;

        /// <summary>One running getHit call.</summary>
        internal sealed class PendingHit
        {
            public Character Victim;
            public bool ByPlayer;
            public bool HasAttacker;
            public Character Attacker;
            /// <summary>The game counts it as the player's too, and fires its own events for it.</summary>
            public bool NativeByPlayer;
            public float HealthBefore;
            public bool Committed;
            /// <summary>The player's man who dealt it.</summary>
            public TeamMate Mate;
        }

        internal sealed class DeathState
        {
            /// <summary>Null for an ambient enemy.</summary>
            public RaidEncounterIdentity Identity;
            public int AmbientId;
            /// <summary>A siege attacker: only the siege director hears about it.</summary>
            public bool Siege;
            /// <summary>One of the player's own men has died.</summary>
            public TeamMate Fallen;
        }

        /// <summary>
        /// A killing blow runs die2 inside getHit, before getHit's postfix, so die2 has to find the hit here.
        /// Hits nest when a death sets off an explosion.
        /// </summary>
        private static readonly List<PendingHit> HitsInProgress = new List<PendingHit>();

        // Untagged characters, by instance id. Valid for one session.
        private static readonly Dictionary<int, float> AmbientPlayerHits = new Dictionary<int, float>();
        private static readonly HashSet<int> AmbientNoCredit = new HashSet<int>();
        private static long _ambientSession;

        private static RaidEncounterIdentity Find(Character character)
        {
            if (character == null || !PluginServices.IsInExtractionRun)
                return null;
            RaidEncounterIdentity identity = character.GetComponent<RaidEncounterIdentity>();
            return identity != null ? identity : null;
        }

        /// <summary>True for a living attacker of the running siege. IsInExtractionRun is false then.</summary>
        private static bool IsSiegeHostile(Character character)
        {
            return PluginServices.IsInSiege
                && character != null
                && PluginServices.SiegeDirector != null
                && PluginServices.SiegeDirector.OwnsHostile(character);
        }

        private static bool IsBansheeBaby(Character character)
        {
            return character.name.IndexOf(BansheeBabyName, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        /// <summary>A native enemy worth a kill: no NPC, merchant, neutral villager, harmless animal or banshee brood.</summary>
        private static bool IsAmbientEnemy(Character character)
        {
            return character.npc == null
                && character.GetComponent<NPC>() == null
                && !character.isNightTrader
                && character.faction != Faction.player
                && character.faction != Faction.villagerNeutral
                && character.faction != Faction.animalPassive
                && !IsBansheeBaby(character);
        }

        private static void SyncAmbientSession()
        {
            var coordinator = PluginServices.Coordinator;
            long session = coordinator != null ? coordinator.SessionGenerationId : 0;
            if (session == _ambientSession)
                return;
            _ambientSession = session;
            AmbientPlayerHits.Clear();
            AmbientNoCredit.Clear();
        }

        /// <summary>For untagged characters that blow themselves up or despawn: their death is no kill.</summary>
        private static void DenyAmbientCredit(Character character)
        {
            SyncAmbientSession();
            AmbientNoCredit.Add(character.GetInstanceID());
        }

        /// <summary>Records who hit the character, but only once the hit has done damage.</summary>
        private static void CommitIfDamaged(PendingHit hit)
        {
            Character victim = hit.Victim;
            if (hit.Committed || victim == null
                || (victim.alive && !victim.dying && victim.health >= hit.HealthBefore - 0.001f))
                return;

            hit.Committed = true;
            // Bleeding, poison, burning ground and the like have no attacker. They keep the credit of whoever hit last,
            // but do not extend the credit window.
            if (!hit.ByPlayer && !hit.HasAttacker)
                return;

            if (hit.ByPlayer)
                PluginServices.Team?.OnPlayerHit(victim);
            RaidEncounterIdentity identity = Find(victim);
            if (identity != null)
            {
                identity.LastAttackerIsPlayer = hit.ByPlayer;
                identity.LastAttacker = hit.ByPlayer || !hit.HasAttacker ? null : Find(hit.Attacker);
                if (hit.ByPlayer)
                {
                    identity.LastPlayerHitTime = Time.time;
                    (PluginServices.Encounters as EncounterDirector)?.OnHitByPlayer(victim, identity);
                    if (identity.IsResident && !hit.NativeByPlayer)
                        (PluginServices.Encounters as EncounterDirector)?.RouseHerd("hit");
                }
                return;
            }

            SyncAmbientSession();
            if (!hit.ByPlayer)
                AmbientPlayerHits.Remove(victim.GetInstanceID());
            else if (PluginServices.Coordinator != null && PluginServices.Coordinator.LightPhase != LightPhase.Night && IsAmbientEnemy(victim))
                AmbientPlayerHits[victim.GetInstanceID()] = Time.time;
        }

        /// <summary>
        /// Banshees release their brood with a plain AddPrefab, day or night. Tagging each one as it wakes up leaves
        /// no moment in which it can drop loot or count as a kill. Also teaches ambient mutants about custom factions.
        /// </summary>
        [HarmonyPatch(typeof(Character), "Awake", new Type[0])]
        internal static class AwakePatch
        {
            private static void Postfix(Character __instance)
            {
                if (!PluginServices.IsInExtractionRun || __instance == null)
                    return;
                try
                {
                    FactionCombatAdapter.EnsureAmbientHostileSeesFactions(__instance);
                    EncounterDirector.NoteStranger(__instance);
                    if (!IsBansheeBaby(__instance))
                        return;
                    var coordinator = PluginServices.Coordinator;
                    // Attach also removes the native loot, because of DenyAll.
                    RaidEncounterIdentity identity = RaidEncounterIdentity.Attach(
                        __instance, coordinator != null ? coordinator.SessionGenerationId : 0, BansheeBroodId,
                        "baby_" + __instance.GetInstanceID(), EncounterOrigin.NightPursuit, EncounterLootPolicy.DenyAll,
                        RaidEncounterIdentity.MutantCategory, string.Empty);
                    identity.KillCreditEligible = false;
                }
                catch (Exception ex)
                {
                    PluginServices.Diagnostics?.LogError("Encounters: tagging a banshee baby failed: " + ex.Message);
                }
            }
        }

        /// <summary>
        /// Neutral or friendly faction members ignore alerts pointing at the player until provoked. The noise of a
        /// comrade's fight points at the comrade; they go for his enemy instead.
        /// </summary>
        [HarmonyPatch(typeof(Character), "beAlerted", new[] { typeof(Transform), typeof(bool) })]
        internal static class BeAlertedPatch
        {
            private static bool Prefix(Character __instance, ref Transform destTarget)
            {
                if (!TeamPatches.Redirect(__instance, ref destTarget))
                    return false;
                if (!PluginServices.IsInExtractionRun || __instance == null || destTarget == null)
                    return true;
                RaidEncounterIdentity identity = __instance.GetComponent<RaidEncounterIdentity>();
                if (identity == null || (string.IsNullOrEmpty(identity.FactionId) && !identity.IsOutsider))
                    return true;
                RaidEncounterIdentity source = destTarget.GetComponent<RaidEncounterIdentity>();
                if (identity.IsSameSide(source))
                {
                    Character comrade = destTarget.GetComponent<Character>();
                    CharBase enemy = comrade != null && comrade.target != null ? comrade.target.GetComponent<CharBase>() : null;
                    if (enemy == null || !enemy.alive || !__instance.attacksFaction(enemy.faction))
                        return false;
                    destTarget = enemy.transform;
                }

                Player player = Player.Instance;
                if (player == null || destTarget != player.transform)
                    return true;
                return __instance.attacksFaction(Faction.player);
            }
        }

        /// <summary>
        /// When a map is unloaded, the pools can be gone before a man who is just saying something. The game then fails
        /// over his words and skips the rest of his cleanup.
        /// </summary>
        [HarmonyPatch(typeof(CharBase), "removeAttachedGameObjects")]
        internal static class RemoveAttachedPatch
        {
            private static bool Prefix(CharBase __instance)
            {
                if (PoolManager.Pools["FX"] != null && PoolManager.Pools["UI"] != null)
                    return true;
                foreach (GameObject one in __instance.attachedGameObjects)
                {
                    if (one != null)
                        Object.Destroy(one);
                }

                __instance.attachedGameObjects.Clear();
                return false;
            }
        }

        /// <summary>The game tells only those close by about a shot. Groups farther off may come and look.</summary>
        [HarmonyPatch(typeof(Character), "alertInArea", new[] { typeof(Vector3), typeof(float), typeof(bool), typeof(float), typeof(bool) })]
        internal static class AlertInAreaPatch
        {
            private static void Postfix(Vector3 _pos, bool gunshot)
            {
                if (!gunshot)
                    return;
                EncounterDirector.ReportGunfire(_pos, Darkwood.Inventory.WeaponBuilds.ShotLoudness);
                PluginServices.Team?.OnShotHeard(_pos);
            }
        }

        /// <summary>A banshee attacks by dying. That is not a kill, even if the player wounded it just before.</summary>
        [HarmonyPatch(typeof(Character), "initiateBansheeAttack", new Type[0])]
        internal static class BansheeAttackPatch
        {
            private static void Prefix(Character __instance)
            {
                if (!PluginServices.IsInExtractionRun || __instance == null || !__instance.alive)
                    return;
                RaidEncounterIdentity identity = Find(__instance);
                if (identity != null)
                    identity.SelfDestructed = true;
                else
                    DenyAmbientCredit(__instance);
            }
        }

        /// <summary>The single-argument overload forwards here, so this sees every hit.</summary>
        [HarmonyPatch(typeof(Character), "getHit", new[]
        {
            typeof(float), typeof(Transform), typeof(bool), typeof(bool), typeof(bool),
            typeof(bool), typeof(bool), typeof(bool), typeof(bool)
        })]
        internal static class GetHitPatch
        {
            private static bool Prefix(Character __instance, ref float Damage, Transform attackerTransform, bool byPlayer, out PendingHit __state)
            {
                __state = null;
                if (__instance == null || !__instance.alive || __instance.invulnerable)
                    return true;
                TeamMate mate = TeamMate.Of(attackerTransform);
                TeamMate struck = TeamMate.Of(__instance);
                if (struck != null && (byPlayer || TeamMate.IsOwnSide(attackerTransform) || struck.Down))
                    return false;
                if (struck != null)
                    Damage = Hideout.HideoutBarricades.Reduce(Damage, __instance.transform, attackerTransform);
                if (struck != null && Damage >= __instance.health && PluginServices.Team != null && PluginServices.Team.TryGoDown(struck))
                    return false;
                if (!PluginServices.IsInExtractionRun)
                {
                    // In a siege only his own tally matters.
                    if (mate != null)
                        HitsInProgress.Add(__state = new PendingHit { Victim = __instance, Mate = mate, Committed = true });
                    return true;
                }

                // Thrown items and explosions pass the player's transform with byPlayer false.
                bool player = byPlayer || (attackerTransform != null && attackerTransform.GetComponent<Player>() != null) || mate != null;
                // Only another character takes the credit over. Hazards and the victim's own effects leave it alone.
                Character attacker = attackerTransform != null ? attackerTransform.GetComponentInParent<Character>() : null;
                RaidEncounterIdentity identity = attacker != null && !player && attacker.faction == Faction.mutant ? Find(__instance) : null;
                if (identity != null)
                    Damage *= identity.MutantDamageTaken;
                __state = new PendingHit
                {
                    Victim = __instance,
                    ByPlayer = player,
                    NativeByPlayer = byPlayer,
                    HasAttacker = attacker != null && attacker != __instance,
                    Attacker = attacker,
                    HealthBefore = __instance.health,
                    Mate = mate
                };
                HitsInProgress.Add(__state);
                return true;
            }

            private static void Postfix(PendingHit __state)
            {
                if (__state != null)
                    CommitIfDamaged(__state);
            }

            /// <summary>Also runs when getHit throws, so a failed hit never lingers in the list.</summary>
            private static void Finalizer(PendingHit __state)
            {
                if (__state != null)
                    HitsInProgress.Remove(__state);
            }
        }

        /// <summary>removeMe() calls die() on characters that only despawn. That is not a kill.</summary>
        [HarmonyPatch(typeof(Character), "removeMe", new Type[0])]
        internal static class RemoveMePatch
        {
            private static void Prefix(Character __instance)
            {
                if (IsSiegeHostile(__instance))
                {
                    RaidEncounterIdentity attacker = __instance.GetComponent<RaidEncounterIdentity>();
                    if (attacker != null)
                        attacker.Despawning = true;
                    return;
                }
                if (!PluginServices.IsInExtractionRun || __instance == null)
                    return;
                RaidEncounterIdentity identity = Find(__instance);
                if (identity != null)
                    identity.Despawning = true;
                else if (__instance.alive)
                    DenyAmbientCredit(__instance);
            }
        }

        [HarmonyPatch(typeof(Character), "die2", new[] { typeof(bool) })]
        internal static class Die2Patch
        {
            private static readonly AccessTools.FieldRef<Character, string> DeathAnim = AccessTools.FieldRefAccess<Character, string>("deathAnim");

            /// <summary>
            /// Whoever lies down is shown by the stopped last picture of a death. It has to go on, or that death never ends and
            /// the body cannot be opened. He stays as he lies.
            /// </summary>
            private static void EndLying(Character character)
            {
                tk2dSpriteAnimator animator = character != null ? character.GetComponent<tk2dSpriteAnimator>() : null;
                if (animator == null || !animator.Paused || animator.CurrentClip == null)
                    return;
                if (animator.CurrentClip.name.StartsWith("Death", StringComparison.Ordinal))
                    DeathAnim(character) = animator.CurrentClip.name;
                character.playingCustomAni = false;
                animator.Resume();
            }

            private static void Prefix(Character __instance, bool soundless, out DeathState __state)
            {
                __state = null;
                EndLying(__instance);
                TeamMate fallen = !soundless ? TeamMate.Of(__instance) : null;
                if (fallen != null)
                {
                    // His body holds nothing: his gear is dropped or carried home.
                    if (PrepareSiegeDeath(__instance))
                        __state = new DeathState { Fallen = fallen };
                    return;
                }
                if (!soundless && IsSiegeHostile(__instance))
                {
                    if (PrepareSiegeDeath(__instance))
                    {
                        CountForMate(__instance);
                        __state = new DeathState { Siege = true };
                    }
                    return;
                }
                if (!PluginServices.IsInExtractionRun || __instance == null || soundless)
                    return;

                // The killing blow is still inside getHit at this point.
                for (int i = HitsInProgress.Count - 1; i >= 0; i--)
                {
                    if (ReferenceEquals(HitsInProgress[i].Victim, __instance))
                    {
                        CommitIfDamaged(HitsInProgress[i]);
                        break;
                    }
                }

                RaidEncounterIdentity identity = Find(__instance);
                if (identity == null)
                {
                    if (TakeAmbientCredit(__instance))
                    {
                        CountForMate(__instance);
                        __state = new DeathState { AmbientId = __instance.GetInstanceID() };
                    }
                    return;
                }

                if (identity.TerminalProcessed)
                    return;

                identity.TerminalProcessed = true;
                // getHit pays saturation and raises native difficulty for kills that are not "temporary spawned".
                __instance.temporarySpawned = true;
                try
                {
                    if (identity.LootPolicy == EncounterLootPolicy.DenyAll)
                        identity.RemoveNativeLoot();
                }
                catch (Exception ex)
                {
                    PluginServices.Diagnostics?.LogError("Encounters: clearing loot failed: " + ex.Message);
                }

                if (identity.Despawning)
                    return;
                CountForMate(__instance);
                __state = new DeathState { Identity = identity };
            }

            private static void Postfix(Character __instance, DeathState __state)
            {
                if (__state == null)
                    return;
                try
                {
                    if (__state.Fallen != null)
                        PluginServices.Team?.OnDeath(__state.Fallen);
                    else if (__state.Siege)
                        PluginServices.SiegeDirector?.NotifyHostileDefeated(__instance);
                    else if (__state.Identity != null)
                        Settle(__instance, __state.Identity);
                    else
                        SettleAmbient(__instance, __state.AmbientId);
                }
                catch (Exception ex)
                {
                    PluginServices.Diagnostics?.LogError("Encounters: settling a death failed: " + ex);
                }
            }
        }

        /// <summary>
        /// The native split kills the original without die2, moves its inventory to a new ChomperHalf without an
        /// identity, and leaves that half alive. That would lose the kill and give night waves lootable corpses,
        /// so characters of ours die whole.
        /// </summary>
        [HarmonyPatch(typeof(Character), "cutMeInHalf", new Type[0])]
        internal static class CutMeInHalfPatch
        {
            private static bool Prefix(Character __instance)
            {
                // Siege attackers for the same reasons; die() then reports the death through die2.
                if (Find(__instance) == null && !IsSiegeHostile(__instance) && TeamMate.Of(__instance) == null)
                    return true;
                __instance.die();
                return false;
            }
        }

        /// <summary>
        /// Leaves the body without loot: a siege pays through its reward manifest only. False when the attacker merely
        /// despawns, which is no defeat. Whatever killed it, traps included, a real death counts.
        /// </summary>
        private static bool PrepareSiegeDeath(Character character)
        {
            // getHit pays saturation and raises native difficulty for kills that are not "temporary spawned".
            character.temporarySpawned = true;
            RaidEncounterIdentity identity = character.GetComponent<RaidEncounterIdentity>();
            if (identity == null)
                return true;
            if (identity.TerminalProcessed)
                return false;
            identity.TerminalProcessed = true;
            try
            {
                identity.RemoveNativeLoot();
            }
            catch (Exception ex)
            {
                PluginServices.Diagnostics?.LogError("Siege: clearing loot failed: " + ex.Message);
            }
            WidenHuman(character);
            return !identity.Despawning;
        }

        /// <summary>The killing blow is still in progress. If one of the player's men dealt it, it is his kill.</summary>
        private static void CountForMate(Character victim)
        {
            PendingHit blow = HitsInProgress.FindLast(hit => ReferenceEquals(hit.Victim, victim));
            if (blow != null && blow.Mate != null)
                blow.Mate.Kills++;
        }

        /// <summary>True, once, when the player damaged this native enemy shortly before its death.</summary>
        private static bool TakeAmbientCredit(Character character)
        {
            SyncAmbientSession();
            int id = character.GetInstanceID();
            float hitTime;
            if (!AmbientPlayerHits.TryGetValue(id, out hitTime))
                return false;
            AmbientPlayerHits.Remove(id);
            return !AmbientNoCredit.Contains(id) && Time.time - hitTime <= PlayerCreditWindowSeconds;
        }

        /// <summary>Counts the kill only. Ambient enemies keep their native corpse, so they get no salvage pouch.</summary>
        private static void SettleAmbient(Character character, int instanceId)
        {
            var coordinator = PluginServices.Coordinator;
            EncounterDirector director = PluginServices.Encounters as EncounterDirector;
            if (coordinator == null || director == null)
                return;

            WidenHuman(character);
            string category = RaidEncounterIdentity.CategoryForPrefab(character.name);
            director.OnAmbientPlayerKill(coordinator.SessionGenerationId, instanceId, category);
            coordinator.NotifyEnemyKilled(coordinator.SessionGenerationId);
        }

        internal static void Settle(Character character, RaidEncounterIdentity identity)
        {
            var coordinator = PluginServices.Coordinator;
            if (coordinator == null || !coordinator.IsSessionCurrent(identity.SessionGenerationId))
                return;

            bool credited = identity.KillCreditEligible
                && !identity.SelfDestructed
                && identity.LastAttackerIsPlayer
                && Time.time - identity.LastPlayerHitTime <= PlayerCreditWindowSeconds;

            // Facts first, so they are complete if the coordinator saves them on the notification.
            EncounterDirector director = PluginServices.Encounters as EncounterDirector;
            if (director != null)
                director.OnTerminalDeath(identity, credited);

            if (identity.LootPolicy == EncounterLootPolicy.AllowSalvageAndCorpse)
            {
                Vector3 position = DropPosition(character);
                IRaidDropService drops = PluginServices.Drops;
                bool inBody;
                bool leavesLoot = identity.LeavesLoot(out inBody) && (credited || director == null || !director.IsBattleDead(identity));
                if (credited || director == null || !director.IsBattleDead(identity))
                    identity.Carried.AddRange(OwnWeapon.Take(character, identity));
                if (!inBody && identity.CategoryTag == RaidEncounterIdentity.ScavCategory
                    && FillPerson(character, identity, drops as EncounterDropService, leavesLoot))
                {
                    if (leavesLoot)
                        TryAddNightBonus(identity, drops as EncounterDropService);
                }
                else if (leavesLoot && inBody)
                    (drops as EncounterDropService)?.FillBody(identity.SessionGenerationId, identity.SpawnId, identity.DropTierId, character);
                else if (leavesLoot && drops != null && drops.SpawnSalvagePouch(
                    identity.SessionGenerationId, identity.SpawnId, identity.DropTierId, position.x, position.y, position.z))
                    TryAddNightBonus(identity, drops as EncounterDropService);
                DropCarried(identity, drops as EncounterDropService, position);
                // Whoever killed the boss: the body is there, so its key may be too.
                if (director != null)
                {
                    director.TryDropHvtKey(identity);
                    if (credited)
                        director.DropBossPart(identity, position);
                }
            }

            else
            {
                WidenHuman(character);
            }

            if (credited)
                coordinator.NotifyEnemyKilled(identity.SessionGenerationId);
        }

        /// <summary>A dead man who leaves nothing opens like the others.</summary>
        internal static void WidenHuman(Character character)
        {
            if (character == null || character.inventory == null || character.cuttingInHalf || !RaidEncounterIdentity.IsHumanPrefab(character.name))
                return;
            character.inventory.init();
            LootService.WidenToBody(character.inventory);
        }

        /// <summary>His pockets and what he took on the way are in his body.</summary>
        private static bool FillPerson(Character character, RaidEncounterIdentity identity, EncounterDropService drops, bool leavesLoot)
        {
            if (drops == null)
                return false;
            List<SerializedItem> items = new List<SerializedItem>();
            if (leavesLoot && PluginServices.LootService != null)
                items.AddRange(PluginServices.LootService.RollRewardManifest(identity.DropTierId, null, EncounterDropService.StableHash(identity.SpawnId)));
            int taken = identity.Carried.Count;
            items.AddRange(identity.Carried);
            if (!drops.FillPerson(identity.SpawnId, character, items))
                return false;
            if (taken > 0)
                PluginServices.Diagnostics?.LogInfo("Scavengers: " + identity.SpawnId + " had " + taken + " stacks with him, his weapon included.");
            identity.Carried.Clear();
            return true;
        }

        /// <summary>The body of the sow stays solid, so nothing under it could be reached. Her drop lies in front of it.</summary>
        private static Vector3 DropPosition(Character character)
        {
            Vector3 position = character.transform.position;
            Collider body = character.dontSwitchColliderTriggerOnDeath ? character.GetComponent<Collider>() : null;
            Vector3 player;
            if (body == null || !body.enabled || !RaidWorldUtil.TryGetPlayerPosition(out player))
                return position;
            Vector3 center = body.bounds.center;
            float reach = Mathf.Max(body.bounds.extents.x, body.bounds.extents.z) + 40f;
            Vector3 towards = new Vector3(player.x - center.x, 0f, player.z - center.z);
            Vector3 drop = towards.magnitude <= reach ? player : center + towards.normalized * reach;
            return new Vector3(drop.x, position.y, drop.z);
        }

        /// <summary>For a body that cannot be opened: what he took lies in his pouch. Without one, it gets its own.</summary>
        private static void DropCarried(RaidEncounterIdentity identity, EncounterDropService drops, Vector3 position)
        {
            if (drops == null || identity.Carried.Count == 0)
                return;
            int placed = 0;
            if (drops.FindPouch(identity.SpawnId) == null)
            {
                if (drops.SpawnGearPouch(identity.SessionGenerationId, identity.SpawnId, identity.Carried, position))
                    placed = identity.Carried.Count;
            }
            else foreach (SerializedItem item in identity.Carried)
            {
                if (drops.TryAddBonusItemToLastPouch(identity.SpawnId, item))
                    placed++;
            }

            PluginServices.Diagnostics?.LogInfo("Scavengers: " + identity.SpawnId + " dropped " + placed + "/" + identity.Carried.Count + " stacks he had taken.");
            identity.Carried.Clear();
        }

        /// <summary>
        /// Staying out after dark pays: a dropped backpack may hold one item of the sector's high-value tier as well, or
        /// two when the raid's condition doubles it. A boss's always does. Only the raid's finite enemies qualify; endless night pursuers never do.
        /// </summary>
        private static void TryAddNightBonus(RaidEncounterIdentity identity, EncounterDropService drops)
        {
            var coordinator = PluginServices.Coordinator;
            if (drops == null || coordinator == null || coordinator.LightPhase != LightPhase.Night || coordinator.ActiveRaid == null
                || identity.Origin == EncounterOrigin.NightPursuit || identity.LootPolicy == EncounterLootPolicy.DenyAll)
                return;

            AddNightBonus(identity, drops, coordinator.ActiveRaid.HighValueLootTierId, NightBonusSeedSalt);
            if ((coordinator as RaidCoordinator)?.ActiveCondition.DoubleNightSalvage == true)
                AddNightBonus(identity, drops, coordinator.ActiveRaid.HighValueLootTierId, SecondNightBonusSeedSalt);
        }

        private static void AddNightBonus(RaidEncounterIdentity identity, EncounterDropService drops, string tierId, int salt)
        {
            try
            {
                // The loot service mixes the world seed in itself; an offset that contained it would cancel it out.
                int seedOffset = EncounterDropService.StableHash(identity.SpawnId) ^ salt;
                if (!identity.IsHvt && PluginServices.LootService?.RollNightBonus(seedOffset) != true)
                    return;
                List<SerializedItem> rolled = PluginServices.LootService?.RollRewardManifest(tierId, null, seedOffset);
                if (rolled == null || rolled.Count == 0)
                    return;
                if (drops.TryAddBonusItemToLastPouch(identity.SpawnId, rolled[0]))
                    PluginServices.Diagnostics?.LogInfo("Encounters: night bonus '" + rolled[0].TypeId + "' x" + rolled[0].Amount + " for " + identity.SpawnId + ".");
                else
                    PluginServices.Diagnostics?.LogWarning("Encounters: night bonus '" + rolled[0].TypeId + "' for " + identity.SpawnId + " could not be placed.");
            }
            catch (Exception ex)
            {
                // The kill still has to be credited and the boss key still has to drop.
                PluginServices.Diagnostics?.LogWarning("Encounters: night bonus for " + identity.SpawnId + " failed: " + ex.Message);
            }
        }
    }
}
