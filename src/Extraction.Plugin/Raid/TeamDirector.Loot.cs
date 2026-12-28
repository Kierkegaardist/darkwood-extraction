using System;
using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Inventory;
using DarkwoodExtraction.Domain.Services;
using DarkwoodExtraction.Plugin.Runtime;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Raid
{
    using Character = global::Character;
    using Inventory = global::Inventory;
    using Player = global::Player;

    /// <summary>
    /// The men search containers when they are told to, and carry what they find. It comes home with them, or lies where
    /// they fall. At home they repair barricades if that is their duty.
    /// </summary>
    internal sealed partial class TeamDirector
    {
        private const float ContainerReach = 60f;
        private const float BagReach = 45f;
        /// <summary>After the first container they go on with the others this close to it.</summary>
        private const float SweepRadius = 450f;
        private const float ApproachSeconds = 25f;
        private const float HintSeconds = 0.1f;
        private const float RepairPauseSeconds = 20f;
        private const float HammerSeconds = 1.1f;

        private float _nextHintAt;
        private string _hint = string.Empty;
        private int _nextBagNumber;

        // ---- orders ----

        /// <summary>What the send key would do there.</summary>
        public string DescribeOrder(Vector3 point)
        {
            if (Time.unscaledTime < _nextHintAt)
                return _hint;
            _nextHintAt = Time.unscaledTime + HintSeconds;
            Character victim = FindVictim(point);
            // No hint about anyone whom the men have not met yet.
            _hint = victim != null ? Contacts().Contains(victim) ? "ATTACK" : "GO HERE" : FindBag(point) != null ? "DROP BAG" : FindContainer(point) != null ? "SEARCH" : "GO HERE";
            return _hint;
        }

        private TeamMate FindBag(Vector3 point)
        {
            return !_raid ? null : _mates.Where(mate => mate != null && mate.IsUp && !mate.Down && mate.Identity.Carried.Count > 0
                && RaidWorldUtil.FlatDistance(mate.transform.position, point) < BagReach)
                .OrderBy(mate => RaidWorldUtil.FlatDistance(mate.transform.position, point)).FirstOrDefault();
        }

        private Inventory FindContainer(Vector3 point)
        {
            return ContainersNear(point, ContainerReach).FirstOrDefault();
        }

        /// <summary>The closest first.</summary>
        private List<Inventory> ContainersNear(Vector3 point, float radius)
        {
            List<Inventory> found = new List<Inventory>();
            if (!_raid)
                return found;
            (PluginServices.LootService as LootService)?.AddSearchable(found, point, radius);
            (PluginServices.Drops as EncounterDropService)?.AddPouches(found, point, radius);
            return found.OrderBy(one => RaidWorldUtil.FlatDistance(one.transform.position, point)).ToList();
        }

        /// <summary>Everything he has found goes on the ground, for the player or another man.</summary>
        private void DropBag(TeamMate mate)
        {
            List<SerializedItem> bag = mate.Identity.Carried;
            EncounterDropService drops = PluginServices.Drops as EncounterDropService;
            if (drops == null || !drops.SpawnGearPouch(_sessionId, "bag/" + mate.Person.Id + "/" + _nextBagNumber++, bag, mate.transform.position))
                return;
            bag.Clear();
            PluginServices.Coordinator?.NotifyContractToast(mate.Person.Name + ": BAG DROPPED");
        }

        /// <summary>One container for each man, as long as there are any. Whoever gets none keeps to his order.</summary>
        private void OrderSearch(Inventory container, List<TeamMate> men)
        {
            Vector3 center = container.transform.position;
            List<TeamMate> free = men.FindAll(HasRoom);
            if (free.Count == 0)
            {
                PluginServices.Coordinator?.NotifyContractToast("BAG FULL");
                return;
            }

            bool first = true;
            foreach (TeamMate mate in free.OrderBy(one => RaidWorldUtil.FlatDistance(one.transform.position, center)))
            {
                MateOrder before = mate.Order == MateOrder.Loot ? mate.LootBefore : mate.Order == MateOrder.Attack ? mate.OrderBefore : mate.Order;
                Vector3 spotBefore = mate.Order == MateOrder.Loot ? mate.SpotBefore : mate.Spot;
                mate.Container = null;
                mate.PassedBy.Clear();
                mate.LootCenter = center;
                if (!(first ? TryAssign(mate, container) || TryNextContainer(mate) : TryNextContainer(mate)))
                {
                    if (mate.Order == MateOrder.Loot)
                    {
                        mate.Order = mate.LootBefore;
                        mate.Spot = mate.SpotBefore;
                        mate.Settled = false;
                    }

                    continue;
                }

                first = false;
                EndBreakOff(mate);
                mate.Victim = null;
                mate.LootBefore = before == MateOrder.Loot ? MateOrder.Follow : before;
                mate.SpotBefore = spotBefore;
                mate.Order = MateOrder.Loot;
            }

            if (first)
                PluginServices.Coordinator?.NotifyContractToast("NO WAY THERE");
        }

        private static int BagCapacity(Person person)
        {
            var bonus = PluginServices.OvenPerks?.ResolveModifiers(PluginServices.Coordinator?.CurrentProfile)?.BonusSquadBagStacks ?? 0;
            return Config.BagOf(person) + bonus;
        }

        private static bool HasRoom(TeamMate mate)
        {
            return mate.Identity.Carried.Count < BagCapacity(mate.Person);
        }

        // ---- searching ----

        private static bool IsSearchable(Inventory container)
        {
            return container != null && !container.open && container.getAllItems().Count > 0;
        }

        private bool TryNextContainer(TeamMate mate)
        {
            if (!HasRoom(mate))
                return false;
            Vector3 here = mate.transform.position;
            return ContainersNear(mate.LootCenter, SweepRadius)
                .Where(one => !mate.PassedBy.Contains(one) && !_mates.Exists(other => other != null && other != mate && other.Container == one))
                .OrderBy(one => RaidWorldUtil.FlatDistance(one.transform.position, here)).Any(one => TryAssign(mate, one));
        }

        private static bool TryAssign(TeamMate mate, Inventory container)
        {
            Vector3 spot;
            if (!TryFindStand(container.transform.position, mate, out spot))
            {
                mate.PassedBy.Add(container);
                return false;
            }

            mate.Container = container;
            mate.Spot = spot;
            mate.View = container.transform.position - spot;
            mate.Settled = false;
            mate.WorkedFor = 0f;
            mate.ApproachFor = 0f;
            return true;
        }

        /// <summary>Beside it, with no wall in between.</summary>
        private static bool TryFindStand(Vector3 thing, TeamMate mate, out Vector3 spot)
        {
            Vector3 here = mate.transform.position;
            List<Vector3> spots = EncounterDirector.WalkableSpotsAround(thing)
                .FindAll(one => !Physics.Linecast(thing, one, EncounterDirector.WallLayerMask, QueryTriggerInteraction.Ignore));
            spot = spots.Count == 0 ? Vector3.zero : spots.OrderBy(one => RaidWorldUtil.FlatDistance(one, thing) * 3f + RaidWorldUtil.FlatDistance(one, here)).First();
            return spots.Count > 0;
        }

        /// <summary>False when there is nothing left for him to do here.</summary>
        private bool TickLoot(TeamMate mate, float elapsed)
        {
            if (mate.Hurt)
                return false;
            if (!IsSearchable(mate.Container))
            {
                mate.Container = null;
                if (!TryNextContainer(mate))
                    return false;
            }

            if (!mate.Settled)
            {
                mate.ApproachFor += elapsed;
                if (mate.ApproachFor > ApproachSeconds)
                {
                    mate.PassedBy.Add(mate.Container);
                    mate.Container = null;
                }

                return true;
            }

            Vector3 at = mate.Container.transform.position;
            mate.WorkAt = at;
            mate.CleansNow = true;
            if (mate.WorkedFor <= 0f)
                global::AudioController.Play("open_drawer", mate.Container.transform);
            mate.WorkedFor += elapsed;
            var searchMult = PluginServices.OvenPerks?.ResolveModifiers(PluginServices.Coordinator?.CurrentProfile)?.SquadSearchSpeedMultiplier ?? 1f;
            if (mate.WorkedFor < Mathf.Max(1f, Config.SearchSeconds * searchMult))
                return true;
            Take(mate, mate.Container);
            mate.PassedBy.Add(mate.Container);
            mate.Container = null;
            mate.CleansNow = false;
            return HasRoom(mate) && TryNextContainer(mate);
        }

        private void EndLoot(TeamMate mate)
        {
            mate.Container = null;
            mate.CleansNow = false;
            mate.Order = mate.LootBefore;
            mate.Spot = mate.SpotBefore;
            mate.Settled = false;
            PluginServices.Coordinator?.NotifyContractToast(mate.Person.Name + ": " + (HasRoom(mate) ? "SEARCH DONE" : "BAG FULL") + "  \u2022  " + BagText(mate));
        }

        public static string BagText(TeamMate mate)
        {
            return "BAG " + mate.Identity.Carried.Count + "/" + Mathf.Max(mate.Identity.Carried.Count, BagCapacity(mate.Person));
        }

        /// <summary>The most valuable first. Ammo that fits his gun is loaded.</summary>
        private void Take(TeamMate mate, Inventory container)
        {
            List<SerializedItem> bag = mate.Identity.Carried;
            int limit = BagCapacity(mate.Person);
            int loaded = 0;
            List<string> names = new List<string>();
            foreach (KeyValuePair<global::InvSlot, SerializedItem> pair in LootService.Contents(container)
                .OrderByDescending(one => EconomyCalculator.GetStackSellValue(one.Value, PluginServices.Catalog)))
            {
                SerializedItem item = pair.Value;
                bool loose = mate.Weapon != null && string.Equals(item.TypeId, mate.Weapon.RoundTypeId, StringComparison.OrdinalIgnoreCase);
                if (mate.Weapon != null && mate.Weapon.IsGun && !mate.IsGuest && (loose || string.Equals(item.TypeId, mate.Weapon.AmmoTypeId, StringComparison.OrdinalIgnoreCase)))
                {
                    int per = loose ? 1 : Mathf.Max(1, mate.Weapon.RoundsPerItem);
                    int items = Mathf.Clamp((mate.Weapon.MaxRounds - mate.Rounds) / per, 0, item.Amount);
                    mate.Rounds += items * per;
                    mate.FoundRounds += items * per;
                    loaded += items * per;
                    item.Amount -= items;
                }

                if (item.Amount > 0 && !TryMerge(bag, item))
                {
                    if (bag.Count >= limit)
                    {
                        pair.Key.invItem.amount = item.Amount;
                        continue;
                    }

                    bag.Add(item);
                    names.Add(DarkwoodExtraction.Plugin.Presentation.ItemText.Name(item.TypeId).ToUpperInvariant() + (item.Amount > 1 ? " x" + item.Amount : string.Empty));
                }

                pair.Key.removeItem();
            }

            if (container.removeWhenEmpty && container.getAllItems().Count == 0)
                UnityEngine.Object.Destroy(container.gameObject);
            if (loaded > 0)
                names.Add("+" + loaded + " RDS");
            if (names.Count > 0)
                PluginServices.Coordinator?.NotifyContractToast(mate.Person.Name + ": " + string.Join(", ", names.ToArray()));
            _diagnostics?.LogInfo(LogTag + mate.Person.Name + " searched '" + container.name + "': " + string.Join(", ", names.ToArray()) + ". " + BagText(mate));
        }

        private static bool TryMerge(List<SerializedItem> bag, SerializedItem item)
        {
            int stack = PluginServices.Catalog.FindItem(item.TypeId)?.MaxStack ?? 1;
            SerializedItem same = stack <= 1 ? null : bag.Find(one => one.TypeId == item.TypeId && one.Origin == item.Origin && one.Amount + item.Amount <= stack
                && Mathf.Approximately(one.Durability, item.Durability));
            if (same == null)
                return false;
            same.Amount += item.Amount;
            return true;
        }

        // ---- repairs at home ----

        /// <summary>Goes to the worst barricade there is material for.</summary>
        private bool TryRepair(TeamMate mate)
        {
            CampaignProfile profile = PluginServices.Coordinator?.CurrentProfile;
            if (mate.Person.Duty != TeamPolicy.DutyRepair || PluginServices.Building == null || Time.time < mate.NextRepairAt)
                return false;
            if (mate.RepairId != null && PluginServices.Building.FindRepairRefusal(profile, mate.RepairId).Length > 0)
                mate.StopRepairing();
            if (mate.RepairId == null)
            {
                foreach (HideoutBuiltFurnitureRecord barricade in HideoutBuildPolicy.Damaged(PluginServices.Catalog.Furniture, profile))
                {
                    Rect area = PluginServices.Furniture.AreaOf(barricade.FurnitureId);
                    Vector3 spot;
                    if (area.width <= 0f || _mates.Exists(one => one != null && one.RepairId == barricade.FurnitureId)
                        || PluginServices.Building.FindRepairRefusal(profile, barricade.FurnitureId).Length > 0)
                        continue;
                    Vector3 center = new Vector3(area.center.x, mate.transform.position.y, area.center.y);
                    if (!TryFindInsideStand(center, mate, out spot))
                        continue;
                    mate.RepairId = barricade.FurnitureId;
                    mate.WorkAt = center;
                    mate.WorkedFor = 0f;
                    mate.NextHammerAt = 0f;
                    mate.Spot = spot;
                    mate.View = center - spot;
                    mate.Settled = false;
                    break;
                }
            }

            if (mate.RepairId != null)
                return true;
            mate.NextRepairAt = Time.time + RepairPauseSeconds * 0.25f;
            return false;
        }

        private static bool TryFindInsideStand(Vector3 center, TeamMate mate, out Vector3 spot)
        {
            Vector3 here = mate.transform.position;
            List<Vector3> spots = EncounterDirector.WalkableSpotsAround(center).FindAll(one => IsFree(one, mate));
            // What stands in the yard is repaired from the yard.
            spots = spots.Exists(IsInside) ? spots.FindAll(IsInside) : spots.FindAll(one => Core.canWalkFromTo(here, one));
            spot = spots.Count == 0 ? Vector3.zero : spots.OrderBy(one => RaidWorldUtil.FlatDistance(one, center) * 3f + RaidWorldUtil.FlatDistance(one, here)).First();
            return spots.Count > 0;
        }

        private void Repair(TeamMate mate, float elapsed)
        {
            if (!mate.Settled)
                return;
            mate.CleansNow = true;
            mate.WorkedFor += elapsed;
            if (Time.time >= mate.NextHammerAt)
            {
                mate.NextHammerAt = Time.time + HammerSeconds;
                global::AudioController.Play("hammer_barricade", mate.transform);
            }

            if (mate.WorkedFor < Config.RepairSeconds || !CanTakeFromStorage())
                return;
            string id = mate.RepairId;
            mate.StopRepairing();
            (PluginServices.Coordinator as RaidCoordinator)?.RequestRepairBarricade(id);
            // The materials may be in the player's hands just now.
            if (HideoutBuildPolicy.Damaged(PluginServices.Catalog.Furniture, PluginServices.Coordinator?.CurrentProfile).Exists(one => one.FurnitureId == id))
                mate.NextRepairAt = Time.time + RepairPauseSeconds;
        }

        /// <summary>Not while the player has anything open or in his hands.</summary>
        private static bool CanTakeFromStorage()
        {
            Player player = Player.Instance;
            return player != null && player.alive && !player.inMenu() && !player.dragging && !player.startingDragging && !player.endingDragging
                && (player.Inventory == null || !player.Inventory.open) && PluginServices.InputGate?.IsModalActive != true;
        }

        // ---- whom to fight ----

        /// <summary>
        /// How far away an enemy seems. Whoever is after the player comes first. Gunmen shoot at the same one, the
        /// others spread out.
        /// </summary>
        private float Priority(TeamMate mate, Character enemy, float distance)
        {
            if (enemy.target != null && Player.Instance != null && enemy.target.IsChildOf(Player.Instance.transform))
                distance *= 0.55f;
            else if (enemy.target != null && TeamMate.Of(enemy.target) == mate)
                distance *= 0.75f;
            int others = _mates.Count(one => one != null && one != mate && one.IsUp && !one.Down && one.Character.target == enemy.transform);
            bool shoots = MayShoot(mate, enemy);
            // Someone else has the right weapon for that one.
            if (mate.HasLoadedGun && !shoots)
                distance *= 1.4f;
            return distance * Mathf.Pow(shoots ? 0.9f : 1.3f, others);
        }

        /// <summary>The enemies the men are fighting, for the marks at the edge of the screen.</summary>
        public IEnumerable<Character> Contacts()
        {
            IEnumerable<Character> fought = _mates.Where(mate => mate != null && mate.IsUp && !mate.Down && mate.Character.target != null && IsFighting(mate.Character))
                .Select(mate => mate.Character.target.GetComponent<Character>());
            return fought.Concat(Spotted()).Concat(_sighted.Keys.Where(IsSighted)).Concat(Security?.Seen ?? Enumerable.Empty<Character>()).Where(one => one != null && one.alive).Distinct();
        }

        /// <summary>Whoever stands guard looks about.</summary>
        private static Vector3 LookAbout(TeamMate mate, Vector3 view)
        {
            if (Time.time >= mate.NextGlanceAt)
            {
                mate.NextGlanceAt = Time.time + UnityEngine.Random.Range(2.5f, 7f);
                mate.Glance = UnityEngine.Random.value < 0.3f ? 0f : UnityEngine.Random.Range(-65f, 65f);
            }

            view.y = 0f;
            return Quaternion.Euler(0f, mate.Glance, 0f) * view;
        }
    }
}
