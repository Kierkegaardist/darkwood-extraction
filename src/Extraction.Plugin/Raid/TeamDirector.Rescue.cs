using System;
using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Services;
using DarkwoodExtraction.Plugin.Runtime;
using HarmonyLib;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Raid
{
    using Aggressiveness = global::Aggressiveness;
    using Character = global::Character;
    using Player = global::Player;

    /// <summary>
    /// A man whose health runs out goes down first. Until his time is up the player or another man can get him back on
    /// his feet with a bandage. That works once per raid or siege.
    /// </summary>
    internal sealed partial class TeamDirector
    {
        private const float AidReach = 85f;
        private const float AidSeconds = 3f;
        private const float MateAidSeconds = 4f;
        private const float MateAidDistance = 1000f;
        private const float MateAidReach = 62f;
        private const float AidStandStill = 25f;
        private const float ForgetDistance = 1600f;
        private static readonly string[] Bandages = { "bandages", "bandages_alcohol" };
        private static readonly System.Reflection.MethodInfo Interrupt = AccessTools.Method(typeof(Character), "getInterrupted");

        private float _aid;
        /// <summary>He has to let go of the key before he helps again.</summary>
        private bool _aidGiven;
        private Vector3 _playerWas;

        /// <summary>The man the player could bandage from where he stands, or null.</summary>
        public TeamMate Patient { get; private set; }

        public bool PlayerHasBandage { get; private set; }

        /// <summary>From 0 to 1.</summary>
        public float AidDone
        {
            get { return _aid / (GivesRounds ? HandSeconds : AidSeconds); }
        }

        private bool InDanger
        {
            get { return _raid || _siege; }
        }

        /// <summary>Takes the blow that would have killed him. False when he has already been saved once.</summary>
        public bool TryGoDown(TeamMate mate)
        {
            if (!InDanger || mate.WasDown || mate.Lying || !mate.IsUp)
                return mate.Down;
            mate.WasDown = true;
            mate.Down = true;
            DropPlan(mate);
            mate.DownFor = 0f;
            mate.Hurt = false;
            mate.CleansNow = false;
            mate.Watches = null;
            mate.StopHelping();
            mate.StopSharing();
            EndBreakOff(mate);
            if (mate.Order == MateOrder.Attack)
            {
                mate.Order = mate.OrderBefore;
                mate.Victim = null;
            }

            Character character = mate.Character;
            Interrupt?.Invoke(character, null);
            PutDown(mate);
            Collapse(mate);
            foreach (Character enemy in EnemiesOf(mate))
            {
                enemy.target = null;
                enemy.superTarget = null;
                if (!enemy.attacking)
                    enemy.setBehaviour(Character.Behaviour.idle);
            }

            if (Selected == mate)
                Selected = null;
            float downSeconds = Config.DownSeconds + (PluginServices.OvenPerks?.ResolveModifiers(PluginServices.Coordinator?.CurrentProfile)?.BonusSquadDownSeconds ?? 0f);
            PluginServices.Coordinator?.NotifyContractToast(mate.Person.Name + ": DOWN  \u2022  " + Mathf.CeilToInt(downSeconds) + "s");
            _diagnostics?.LogInfo(LogTag + mate.Person.Name + " went down.");
            return true;
        }

        private static List<Character> EnemiesOf(TeamMate mate)
        {
            List<Character> found = new List<Character>();
            foreach (Collider near in Physics.OverlapSphere(mate.transform.position, ForgetDistance, CharacterMask))
            {
                Character one = near != null ? near.GetComponent<Character>() : null;
                if (one != null && one.alive && one.target != null && TeamMate.Of(one) == null && TeamMate.Of(one.target) == mate && !found.Contains(one))
                    found.Add(one);
            }

            return found;
        }

        private static void SetBody(TeamMate mate, bool on)
        {
            Collider collider = mate.GetComponent<Collider>();
            if (collider != null)
                collider.enabled = on;
            Rigidbody body = mate.GetComponent<Rigidbody>();
            if (body == null)
                return;
            if (!on && !body.isKinematic)
                body.velocity = Vector3.zero;
            body.isKinematic = !on;
        }

        /// <summary>Darkwood's own AI stops, and he falls and stays on his back.</summary>
        private static void Collapse(TeamMate mate)
        {
            Character character = mate.Character;
            character.enableComponents(false);
            tk2dSpriteAnimator animator = character.GetComponent<tk2dSpriteAnimator>();
            tk2dSpriteAnimationClip clip = animator != null ? animator.GetClipByName("Death1") : null;
            if (clip == null || clip.Empty)
                return;
            animator.enabled = true;
            mate.OnClipDone = animator.AnimationCompleted ?? mate.OnClipDone;
            mate.OnClipEvent = animator.AnimationEventTriggered ?? mate.OnClipEvent;
            animator.AnimationCompleted = null;
            animator.AnimationEventTriggered = null;
            if (mate.DownFor <= 0f)
            {
                animator.Play(clip);
                return;
            }

            animator.Play(clip);
            animator.SetFrame(clip.frames.Length - 1, false);
            animator.Pause();
        }

        private void GetUp(TeamMate mate, string how)
        {
            mate.Down = false;
            if (mate.Missing)
            {
                Found(mate);
                how = "FOUND";
            }

            Character character = mate.Character;
            character.invulnerable = false;
            character.ignoreMe = false;
            character.health = character.maxHealth * Config.RevivedHealth;
            Wake(mate);
            character.setBehaviour(Character.Behaviour.idle, true);
            character.aggressiveness = Aggressiveness.attackOnSight;
            mate.Settled = false;
            mate.StuckFor = 0f;
            mate.LeftBehindFor = 0f;
            // He has been bandaged just now and does not fall back again at once.
            mate.OwnBandage = false;
            mate.Hurt = true;
            PluginServices.Coordinator?.NotifyContractToast(mate.Person.Name + ": " + how);
            _diagnostics?.LogInfo(LogTag + mate.Person.Name + " is up again: " + how);
        }

        private static void Wake(TeamMate mate)
        {
            tk2dSpriteAnimator animator = mate.Character.GetComponent<tk2dSpriteAnimator>();
            if (animator != null)
            {
                animator.AnimationCompleted = mate.OnClipDone;
                animator.AnimationEventTriggered = mate.OnClipEvent;
                animator.Resume();
            }

            SetBody(mate, true);
            mate.Character.enableComponents(true);
        }

        private void TickDown(TeamMate mate, float elapsed)
        {
            if (!InDanger)
            {
                GetUp(mate, "UP");
                return;
            }

            // Whoever walks away and comes back wakes everyone in that part of the woods.
            if (mate.Character.enabled && mate.gameObject.activeInHierarchy)
                Collapse(mate);
            if (mate.Missing)
                return;
            // Nobody bleeds to death while a hand is on the wound.
            bool helped = Patient == mate && _aid > 0f || _mates.Exists(one => one != null && one.Patient == mate && one.HelpFor > 0f);
            if (!helped)
                mate.DownFor += elapsed;
            float downSeconds = Config.DownSeconds + (PluginServices.OvenPerks?.ResolveModifiers(PluginServices.Coordinator?.CurrentProfile)?.BonusSquadDownSeconds ?? 0f);
            if (mate.DownFor < downSeconds)
                return;
            mate.Down = false;
            Character character = mate.Character;
            character.invulnerable = false;
            Wake(mate);
            character.health = 0f;
            character.die();
        }

        // ---- one man helps another ----

        /// <summary>Goes to whoever is down and gets him up. True while he is busy with it.</summary>
        private bool TryHelpUp(TeamMate mate, float elapsed, out Vector3 spot, out Vector3 view)
        {
            spot = view = Vector3.zero;
            if (!mate.HasBandage || mate.Order == MateOrder.Attack || mate.Order == MateOrder.Go)
            {
                mate.StopHelping();
                return false;
            }

            Vector3 here = mate.transform.position;
            if (mate.Patient == null || !mate.Patient.Down || Patient == mate.Patient && _aid > 0f)
            {
                mate.StopHelping();
                float reach = mate.Order == MateOrder.Hold ? MateAidDistance * 0.4f : MateAidDistance;
                mate.Patient = _mates.Where(one => one != null && one.Down && !(Patient == one && _aid > 0f) && !_mates.Exists(other => other != mate && other.Patient == one))
                    .Where(one => RaidWorldUtil.FlatDistance(one.transform.position, here) < reach)
                    .OrderBy(one => RaidWorldUtil.FlatDistance(one.transform.position, here)).FirstOrDefault();
                if (mate.Patient == null)
                    return false;
                mate.Settled = false;
            }

            Vector3 patient = mate.Patient.transform.position;
            view = patient - here;
            view.y = 0f;
            float distance = view.magnitude;
            spot = distance > 1f ? patient - view / distance * CloseTo(MateAidReach) : here;
            if (distance > MateAidReach)
            {
                mate.HelpFor = 0f;
                mate.Settled = false;
                return true;
            }

            spot = here;
            mate.HelpFor += elapsed;
            if (mate.HelpFor < MateAidSeconds * RaidPeople.BandageTime(mate.Identity))
                return true;
            TeamMate saved = mate.Patient;
            mate.UseBandage();
            mate.Aid++;
            mate.StopHelping();
            GetUp(saved, "UP  \u2022  " + mate.Person.Name);
            saved.MendFor = Config.BandageSeconds;
            return false;
        }

        // ---- the player helps ----

        /// <param name="free">The player is up and no panel is open.</param>
        /// <param name="held">He holds the key.</param>
        public void TickAid(bool free, bool held)
        {
            _aidGiven &= held;
            held &= !_aidGiven;
            Player player = Player.Instance;
            if (!free || !InDanger || player == null || _mates.Count == 0)
            {
                Patient = null;
                GivesRounds = false;
                _aid = 0f;
                return;
            }

            Vector3 here = player.transform.position;
            float speed = Time.deltaTime > 0f ? RaidWorldUtil.FlatDistance(here, _playerWas) / Time.deltaTime : 0f;
            _playerWas = here;
            if (_aid <= 0f || Patient == null || !(GivesRounds ? HandfulFor(Patient, player) > 0 : NeedsAid(Patient)) || RaidWorldUtil.FlatDistance(Patient.transform.position, here) > AidReach * 1.3f)
            {
                _aid = 0f;
                TeamMate before = Patient;
                Patient = _mates.Where(one => one != null && NeedsAid(one) && RaidWorldUtil.FlatDistance(one.transform.position, here) <= AidReach)
                    .OrderBy(one => one.Down ? 0 : 1).ThenBy(one => RaidWorldUtil.FlatDistance(one.transform.position, here)).FirstOrDefault();
                if (Patient != before || GivesRounds)
                    PlayerHasBandage = Patient != null && CountBandages(player) > 0;
                GivesRounds = false;
                if (Patient == null || !Patient.Down && !PlayerHasBandage)
                    OfferRounds(player, here);
            }

            if (Patient == null || !held || !GivesRounds && !PlayerHasBandage)
            {
                _aid = 0f;
                return;
            }

            // An attacker may push him about. That holds him up, but he need not begin again.
            if (speed > AidStandStill)
                return;

            _aid += Time.deltaTime;
            if (_aid < (GivesRounds ? HandSeconds : AidSeconds))
                return;
            _aid = 0f;
            _aidGiven = true;
            TeamMate patient = Patient;
            Patient = null;
            if (GivesRounds)
            {
                GivesRounds = false;
                HandRounds(patient, player);
                return;
            }

            if (!TakeBandage(player))
                return;
            if (patient.Down)
            {
                GetUp(patient, "UP");
                patient.MendFor = Config.BandageSeconds;
                return;
            }

            Dress(patient);
            PluginServices.Coordinator?.NotifyContractToast(patient.Person.Name + ": BANDAGED");
        }

        private static bool NeedsAid(TeamMate mate)
        {
            return mate.IsUp && !mate.Lying && (mate.Down || GroupReactions.FallsBack(mate.Character.health, mate.Character.maxHealth));
        }

        private static int CountBandages(Player player)
        {
            return Bandages.Sum(type => player.Inventory.getAllItemsInPlayer(type).Sum(item => item.amount));
        }

        private static bool TakeBandage(Player player)
        {
            foreach (string type in Bandages)
            {
                if (player.Inventory.removeItemAmountFromPlayer(type, 1, false) > 0)
                    return true;
            }

            return false;
        }

        // ---- when to shoot ----

        /// <summary>Free fire, only at whoever attacks, or not at all. For everyone whom orders go to.</summary>
        public void NextFireRule()
        {
            TeamMate first = Ordered().FirstOrDefault();
            if (first != null)
                SetFireRule((FireRule)(((int)first.FireNow + 1) % 3));
        }

        private static void CeaseFire(TeamMate mate)
        {
            Character character = mate.Character;
            character.aggressiveness = Aggressiveness.neutral;
            character.target = null;
            character.superTarget = null;
            character.dontMoveTemporary = false;
            if (!character.attacking)
                character.setBehaviour(Character.Behaviour.idle);
            mate.Settled = false;
        }

        private static bool Restrained(TeamMate mate)
        {
            return RuleOf(mate) != FireRule.Free && mate.Order != MateOrder.Attack;
        }
    }
}
