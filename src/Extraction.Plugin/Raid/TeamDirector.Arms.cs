using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Services;
using DarkwoodExtraction.Plugin.Runtime;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Raid
{
    using Character = global::Character;
    using Core = global::Core;
    using Inventory = global::Inventory;
    using Player = global::Player;

    /// <summary>With what an ordered attack is carried out.</summary>
    internal enum AttackWith
    {
        Rules,
        Gun,
        Melee,
        /// <summary>He keeps the enemy behind his cover.</summary>
        Suppress,
        /// <summary>He goes around him first.</summary>
        Flank
    }

    /// <summary>Which weapon a man uses on whom, how he heals, and the orders of the command wheel.</summary>
    internal sealed partial class TeamDirector
    {
        /// <summary>For so long he keeps the weapon of his last fight.</summary>
        private const float AimDistance = 900f;
        private const float AimDegrees = 22f;
        private const float AheadDistance = 320f;
        private const float NearPoint = 60f;
        private const float KeepWeaponSeconds = 4f;
        /// <summary>After an ordered attack a man who holds his fire still answers whoever comes for him.</summary>
        private const float UnleashedSeconds = 12f;
        private const float PlayerShotSeconds = 10f;
        private const float OrderedBandageSeconds = 1.5f;
        private const float NurseReach = 85f;
        private const float NurseSeconds = 4f;
        private const float FullHealth = 0.98f;
        private const float WheelReach = 60f;
        private const float PlayerPinSeconds = 1.5f;

        private float _playerShotAt = float.NegativeInfinity;

        // ---- which weapon ----

        internal static GunTargets KindOf(Character one)
        {
            string name = one.name.Replace("(Clone)", string.Empty);
            bool human = RaidEncounterIdentity.IsHumanPrefab(name) || name.StartsWith("Wolfman", System.StringComparison.OrdinalIgnoreCase);
            return FirePolicy.KindOf(name, human, one.hasRangedAttack);
        }

        private static FireRule RuleOf(TeamMate mate)
        {
            return mate.FireNow == FireRule.Hold && Time.time < mate.UnleashedUntil ? FireRule.Return : mate.FireNow;
        }

        private GunTargets TargetsOf(TeamMate mate, Character foe)
        {
            return Waits(mate, foe) ? GunTargets.None : mate.Targets;
        }

        /// <summary>He holds his fire, and nothing has happened that would let him use the gun on this one.</summary>
        private bool Waits(TeamMate mate, Character foe)
        {
            return RuleOf(mate) == FireRule.Hold && !IsOpened(foe) && !IsVictim(mate, foe);
        }

        private static bool IsVictim(TeamMate mate, Character foe)
        {
            return mate.Order == MateOrder.Attack && mate.Victim == foe;
        }

        /// <summary>Whether he would fire at this one from farther off.</summary>
        private bool MayShoot(TeamMate mate, Character foe)
        {
            return Shoots(mate, foe, float.PositiveInfinity);
        }

        private bool Shoots(TeamMate mate, Character foe, float distance)
        {
            if (!mate.HasLoadedGun || foe == null)
                return false;
            bool ordered = IsVictim(mate, foe);
            if (ordered && mate.With == AttackWith.Melee)
                return false;
            return FirePolicy.UsesGun(TargetsOf(mate, foe), KindOf(foe), ordered && (mate.With == AttackWith.Gun || mate.With == AttackWith.Suppress), mate.AimsGun,
                mate.Melee != null, mate.LastResort, mate.Hurt, distance);
        }

        /// <summary>He has a gun but may not use it on this one, and nothing else to fight with.</summary>
        private bool IsHelpless(TeamMate mate, Character foe, float distance)
        {
            return mate.HasLoadedGun && mate.Melee == null && distance > FirePolicy.LastResortDistance && !IsVictim(mate, foe) && !MayShoot(mate, foe);
        }

        private void ChooseWeapon(TeamMate mate)
        {
            if (!mate.CanChangeWeapon)
                return;
            Character foe = mate.Character.target != null ? mate.Character.target.GetComponent<Character>() : null;
            bool gun;
            if (foe != null && foe.alive && !foe.dying && IsFighting(mate.Character))
            {
                float distance = RaidWorldUtil.FlatDistance(foe.transform.position, mate.transform.position);
                if (Waits(mate, foe) && distance > FirePolicy.GunDistance)
                    return;
                mate.LastFoeAt = Time.time;
                gun = Shoots(mate, foe, distance);
            }
            else if (Time.time - mate.LastFoeAt < KeepWeaponSeconds && mate.HasLoadedGun)
            {
                return;
            }
            else
            {
                gun = mate.HasLoadedGun && (mate.Targets != GunTargets.None || mate.Melee == null);
            }

            mate.Draw(gun);
        }

        // ---- the player strikes first ----

        /// <summary>The player has fired. Whoever comes for him now is fair game, even if the shot missed.</summary>
        internal void OnShotHeard(Vector3 at)
        {
            Player player = Player.Instance;
            if (_mates.Count > 0 && player != null && RaidWorldUtil.FlatDistance(at, player.transform.position) < WheelReach)
                _playerShotAt = Time.time;
            if (player != null && RaidWorldUtil.FlatDistance(at, player.transform.position) < WheelReach)
                GunmanCover.OnShot(player.transform, player.transform.position, player.transform.up, PlayerPinSeconds);
        }

        /// <summary>A fight the player has begun goes on until the enemy gives up or is dead.</summary>
        private void KeepOpen()
        {
            foreach (Character one in _opened.Keys.ToList())
            {
                if (one != null && ComesForUs(one))
                    _opened[one] = Time.time + OpenedSeconds;
            }

            if (Time.time - _playerShotAt > PlayerShotSeconds)
                return;
            foreach (Character one in _sighted.Keys.ToList())
            {
                if (one != null && ComesForUs(one) && !IsOpened(one))
                    _opened[one] = Time.time + OpenedSeconds;
            }
        }

        private static bool ComesForUs(Character one)
        {
            return one.alive && !one.dying && one.target != null && one.behaviour == Character.Behaviour.chasingTarget && TeamMate.IsOwnSide(one.target);
        }

        // ---- healing ----

        /// <summary>The wound is dressed: some health at once, and the rest soon.</summary>
        private static void Dress(TeamMate mate)
        {
            Character character = mate.Character;
            character.health = Mathf.Max(character.health, character.maxHealth * Config.BandagedHealth);
            mate.MendFor = Config.BandageSeconds;
            mate.Hurt = false;
            mate.QuietFor = 0f;
            mate.WantsBandage = false;
        }

        private static void Heal(TeamMate mate, float elapsed, bool fights)
        {
            Character character = mate.Character;
            if (character.health < character.maxHealth)
            {
                var healMult = PluginServices.OvenPerks?.ResolveModifiers(PluginServices.Coordinator?.CurrentProfile)?.SquadHealingMultiplier ?? 1f;
                var healBonus = HouseBonus.Healing + Mathf.RoundToInt((healMult - 1f) * 100f);
                character.health = Mathf.Min(character.maxHealth, character.health + TeamPolicy.Healing(Config, character.maxHealth, elapsed, fights, mate.MendFor > 0f, healBonus));
            }
            mate.MendFor = Mathf.Max(0f, mate.MendFor - elapsed);
        }

        /// <summary>He goes to the player and dresses their wounds. False when there is nothing to do.</summary>
        private bool TryNurse(TeamMate mate, float elapsed, Vector3 player, out Vector3 spot, out Vector3 view)
        {
            Player patient = Player.Instance;
            spot = mate.transform.position;
            view = player - spot;
            view.y = 0f;
            if (!mate.Nurses)
                return false;
            if (!mate.HasBandage || patient == null || !patient.alive || patient.health >= patient.maxHealth * FullHealth)
            {
                mate.Nurses = false;
                return false;
            }

            float distance = view.magnitude;
            if (distance > NurseReach)
            {
                mate.HelpFor = 0f;
                mate.Settled = false;
                spot = player - view / distance * CloseTo(NurseReach);
                return true;
            }

            mate.HelpFor += elapsed;
            if (mate.HelpFor < NurseSeconds * RaidPeople.BandageTime(mate.Identity))
                return true;
            mate.HelpFor = 0f;
            mate.Nurses = false;
            mate.UseBandage();
            global::InvItem bandage = Singleton<global::ItemsDatabase>.Instance.getItem(Config.BandageTypeId, false);
            foreach (global::InvItemEffect effect in bandage != null ? bandage.effects : new List<global::InvItemEffect>())
                patient.effects.activate(effect);
            PluginServices.Coordinator?.NotifyContractToast("BANDAGED  \u2022  " + mate.Person.Name);
            return false;
        }

        // ---- orders of the wheel ----

        /// <summary>Whom orders go to.</summary>
        internal List<TeamMate> Commanded()
        {
            return Ordered().ToList();
        }

        internal List<TeamMate> Selectable()
        {
            return _mates.FindAll(mate => mate != null && mate.IsUp && !mate.Lying && !mate.Down);
        }

        /// <summary>Null for everyone.</summary>
        internal void Select(TeamMate mate)
        {
            Selected = Selectable().Contains(mate) ? mate : null;
        }

        /// <summary>For the pad, which has no pointer: the enemy he looks at, else a spot ahead of him.</summary>
        internal Vector3 PointAhead()
        {
            Player player = Player.Instance;
            Vector3 here = player.transform.position;
            Vector3 way = player.transform.up;
            way.y = 0f;
            way.Normalize();
            Character foe = Contacts().Where(one => one != null && RaidWorldUtil.FlatDistance(one.transform.position, here) < AimDistance)
                .OrderBy(one => Vector3.Angle(way, Flat(one.transform.position - here))).FirstOrDefault();
            if (foe != null && Vector3.Angle(way, Flat(foe.transform.position - here)) < AimDegrees)
                return foe.transform.position;
            // Whatever he stands before, a container for example.
            Vector3 close = here + way * NearPoint;
            if (CanSearch(close))
                return close;
            RaycastHit wall;
            float reach = Physics.Raycast(here, way, out wall, AheadDistance, EncounterDirector.WallLayerMask, QueryTriggerInteraction.Ignore) ? Mathf.Max(20f, wall.distance - 30f) : AheadDistance;
            return here + way * reach;
        }

        private static Vector3 Flat(Vector3 way)
        {
            way.y = 0f;
            return way;
        }

        /// <summary>The enemy at that point, if the men have met him.</summary>
        internal Character VictimAt(Vector3 point)
        {
            Character victim = FindVictim(point);
            return victim != null && Contacts().Contains(victim) ? victim : null;
        }

        internal void OrderAttack(Character victim, AttackWith with)
        {
            if (victim == null || !victim.alive)
                return;
            if (Planning)
            {
                PlanAttack(victim, with);
                return;
            }

            foreach (TeamMate mate in Ordered().ToList())
            {
                DropPlan(mate);
                mate.NextCoverAt = Time.time + OrderedSeconds;
                Attack(mate, victim, with);
            }
        }

        private static void Attack(TeamMate mate, Character victim, AttackWith with)
        {
            EndBreakOff(mate);
            if (mate.Order != MateOrder.Attack)
                mate.OrderBefore = mate.Order;
            mate.Order = MateOrder.Attack;
            mate.Victim = victim;
            mate.With = with;
            mate.Nurses = false;
            mate.UnleashedUntil = Time.time + UnleashedSeconds;
            if (with == AttackWith.Suppress && !victim.hasRangedAttack)
                mate.With = AttackWith.Gun;
            if (with == AttackWith.Flank)
            {
                mate.With = AttackWith.Rules;
                if (TryFlank(mate, victim))
                    return;
            }

            mate.Character.attackCharacter(victim.transform);
        }

        internal void OrderHold()
        {
            Planning = false;
            Halt(true);
        }

        internal void OrderFollow()
        {
            Planning = false;
            Halt(false);
        }

        internal bool CanSearch(Vector3 point)
        {
            return ContainersNear(point, SweepRadius).Count > 0;
        }

        /// <summary>The container there, then the others around it.</summary>
        internal void OrderSearch(Vector3 point)
        {
            Inventory container = ContainersNear(point, SweepRadius).FirstOrDefault();
            if (container != null && Planning)
                PlanSearch(container);
            else if (container != null)
            {
                DropPlans(Ordered());
                OrderSearch(container, Ordered().ToList());
            }
        }

        internal void OrderDropBags()
        {
            foreach (TeamMate mate in Ordered().Where(one => one.Identity.Carried.Count > 0).ToList())
                DropBag(mate);
        }

        internal static bool NeedsBandage(TeamMate mate)
        {
            return mate.HasBandage && mate.MendFor <= 0f && mate.Character.health < mate.Character.maxHealth * FullHealth;
        }

        internal void OrderBandage()
        {
            foreach (TeamMate mate in Ordered().Where(NeedsBandage))
                mate.WantsBandage = true;
        }

        /// <summary>The closest one with a bandage. Null when nobody can, or the player is unhurt.</summary>
        internal TeamMate FindNurse()
        {
            Player player = Player.Instance;
            return player == null || player.health >= player.maxHealth * FullHealth ? null : Ordered().Where(one => one.HasBandage)
                .OrderBy(one => one.Person.Has(PeopleRoster.Medic) ? 0 : 1).ThenBy(one => RaidWorldUtil.FlatDistance(one.transform.position, player.transform.position)).FirstOrDefault();
        }

        internal void OrderNurse()
        {
            TeamMate nurse = FindNurse();
            if (nurse == null)
                return;
            foreach (TeamMate mate in _mates)
                mate.Nurses = mate == nurse;
            nurse.HelpFor = 0f;
            nurse.Settled = false;
        }

        internal void SetFireRule(FireRule rule)
        {
            List<TeamMate> men = Ordered().ToList();
            foreach (TeamMate mate in men)
            {
                mate.Fire = rule;
                mate.PlanFire = null;
                mate.UnleashedUntil = 0f;
                if (rule == FireRule.Hold && mate.Order != MateOrder.Attack && IsFighting(mate.Character))
                    CeaseFire(mate);
                UpdateRelations(mate);
            }
        }

        /// <summary>Everyone may, or nobody any more.</summary>
        internal void ToggleTarget(GunTargets kind)
        {
            List<TeamMate> men = Ordered().ToList();
            bool on = !men.TrueForAll(mate => (mate.Targets & kind) != 0);
            foreach (TeamMate mate in men)
                mate.Targets = on ? mate.Targets | kind : mate.Targets & ~kind;
        }

        internal void ToggleLastResort()
        {
            List<TeamMate> men = Ordered().ToList();
            bool on = !men.TrueForAll(mate => mate.LastResort);
            foreach (TeamMate mate in men)
                mate.LastResort = on;
        }

        internal void SetShape(SquadShape shape)
        {
            Shape = shape;
            foreach (TeamMate mate in _mates)
            {
                if (mate != null && mate.Order == MateOrder.Follow)
                    mate.Settled = false;
            }
        }
    }
}
