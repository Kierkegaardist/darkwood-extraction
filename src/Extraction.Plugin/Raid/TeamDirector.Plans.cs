using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Services;
using DarkwoodExtraction.Plugin.Runtime;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Raid
{
    using Character = global::Character;
    using Inventory = global::Inventory;

    internal enum StepKind
    {
        Go,
        Attack,
        Search
    }

    /// <summary>What a man waits for between two steps.</summary>
    internal enum PlanWait
    {
        None,
        /// <summary>Until everyone with such a stop has reached his.</summary>
        All,
        /// <summary>Until the player gives the word again.</summary>
        Signal
    }

    /// <summary>One order of a plan.</summary>
    internal sealed class PlannedStep
    {
        public StepKind Kind;
        public Vector3 Point;
        public Vector3 View;
        public Character Victim;
        public AttackWith With;
        public Inventory Container;
        /// <summary>Once it is done.</summary>
        public PlanWait Wait;
        /// <summary>From its beginning to the next step or order. Null for his own rule.</summary>
        public FireRule? Fire;
        /// <summary>The player has chosen where he looks.</summary>
        public bool Looks;

        public Vector3 At
        {
            get { return Kind == StepKind.Attack && Victim != null ? Victim.transform.position : Point; }
        }

        /// <summary>The enemy is dead, or the container gone.</summary>
        public bool IsVoid
        {
            get { return Kind == StepKind.Attack && (Victim == null || !Victim.alive || Victim.dying) || Kind == StepKind.Search && Container == null; }
        }
    }

    /// <summary>Orders that wait until the player gives the word. Then everyone starts at once and goes through his own, one after the other.</summary>
    internal sealed partial class TeamDirector
    {
        internal const int MaxSteps = 4;

        /// <summary>Orders are collected instead of carried out.</summary>
        internal bool Planning { get; private set; }

        internal bool HasPlan
        {
            get { return _mates.Any(mate => mate != null && mate.Steps.Count > 0); }
        }

        internal void SetPlanning(bool on)
        {
            if (Planning == on)
                return;
            Planning = on;
            if (on)
                return;
            foreach (TeamMate mate in _mates.Where(one => one != null && !one.RunsPlan))
                mate.Steps.Clear();
        }

        internal void ClearPlan()
        {
            foreach (TeamMate mate in Ordered())
                DropPlan(mate);
        }

        private static void DropPlan(TeamMate mate)
        {
            mate.Steps.Clear();
            mate.RunsPlan = false;
            mate.WaitsFor = PlanWait.None;
            mate.Waits = false;
            mate.MeetingsPassed = 0;
            mate.PlanFire = null;
        }

        /// <summary>Someone stands ready and goes on when the player says so.</summary>
        internal bool AwaitsSignal
        {
            get { return _mates.Any(mate => mate != null && mate.Waits && mate.WaitsFor == PlanWait.Signal); }
        }

        internal void Signal()
        {
            foreach (TeamMate mate in _mates.Where(one => one != null && one.Waits && one.WaitsFor == PlanWait.Signal).ToList())
                GoOn(mate);
        }

        /// <summary>What the picked men do after the last step planned so far.</summary>
        internal PlanWait NextWait
        {
            get
            {
                TeamMate first = Ordered().FirstOrDefault(HasOpenStep);
                return first == null ? PlanWait.None : first.Steps[first.Steps.Count - 1].Wait;
            }
        }

        private static bool HasOpenStep(TeamMate mate)
        {
            return !mate.RunsPlan && mate.Steps.Count > 0;
        }

        internal void SetWait(PlanWait wait)
        {
            foreach (TeamMate mate in Ordered().Where(HasOpenStep))
                mate.Steps[mate.Steps.Count - 1].Wait = wait;
        }

        /// <summary>Go on at once, wait for all, wait for the player.</summary>
        internal void CycleWait()
        {
            SetWait((PlanWait)(((int)NextWait + 1) % 3));
        }

        /// <summary>Under which rule the picked men carry out the last step planned so far.</summary>
        internal FireRule? NextFire
        {
            get
            {
                TeamMate first = Ordered().FirstOrDefault(HasOpenStep);
                return first == null ? null : first.Steps[first.Steps.Count - 1].Fire;
            }
        }

        /// <summary>His own rule, hold fire, return fire, free fire.</summary>
        internal void CyclePlanFire()
        {
            FireRule? now = NextFire;
            FireRule? next = now == null ? FireRule.Hold : now == FireRule.Hold ? FireRule.Return : now == FireRule.Return ? FireRule.Free : (FireRule?)null;
            foreach (TeamMate mate in Ordered().Where(HasOpenStep))
                mate.Steps[mate.Steps.Count - 1].Fire = next;
        }

        internal bool CanLook
        {
            get { return Ordered().Any(mate => Planning ? HasOpenStep(mate) && mate.Steps[mate.Steps.Count - 1].Kind == StepKind.Go : mate.Order == MateOrder.Hold); }
        }

        /// <summary>Where the picked men look at the end of the last step planned, or now if they hold.</summary>
        internal void LookAt(Vector3 point)
        {
            foreach (TeamMate mate in Ordered().ToList())
            {
                PlannedStep last = Planning && HasOpenStep(mate) ? mate.Steps[mate.Steps.Count - 1] : null;
                if (last != null && last.Kind == StepKind.Go)
                {
                    last.View = Flat(point - last.Point);
                    last.Looks = true;
                }
                else if (!Planning && mate.Order == MateOrder.Hold)
                {
                    mate.View = Flat(point - mate.transform.position);
                    mate.Settled = false;
                }
            }
        }

        private void GoOn(TeamMate mate)
        {
            if (mate.WaitsFor == PlanWait.All)
                mate.MeetingsPassed++;
            else if (mate.WaitsFor == PlanWait.Signal)
                mate.PlanFire = null;
            mate.WaitsFor = PlanWait.None;
            mate.Waits = false;
            NextStep(mate);
        }

        /// <summary>Lets everyone go on together as soon as nobody who still has to come to this stop is missing.</summary>
        private void TryMeet(TeamMate mate)
        {
            int number = mate.MeetingsPassed;
            List<TeamMate> all = _mates.Where(one => one != null && one.RunsPlan && !one.Down && !one.Lying
                && one.MeetingsPassed + (one.WaitsFor == PlanWait.All ? 1 : 0) + one.Steps.Count(step => step.Wait == PlanWait.All && !step.IsVoid) > number).ToList();
            if (!all.TrueForAll(one => one.MeetingsPassed > number || one.Waits && one.WaitsFor == PlanWait.All))
                return;
            foreach (TeamMate one in all.Where(one => one.MeetingsPassed == number).ToList())
                GoOn(one);
        }

        private static void DropPlans(IEnumerable<TeamMate> men)
        {
            foreach (TeamMate mate in men)
                DropPlan(mate);
        }

        private static void AddStep(TeamMate mate, PlannedStep step)
        {
            // A new plan replaces what is left of the one before.
            if (mate.RunsPlan)
                DropPlan(mate);
            if (mate.Steps.Count >= MaxSteps)
                mate.Steps.RemoveAt(MaxSteps - 1);
            mate.Steps.Add(step);
        }

        /// <summary>The order that fits the place, for later.</summary>
        internal void PlanTo(Vector3 point)
        {
            Character victim = VictimAt(point);
            Inventory container = victim == null ? FindContainer(point) : null;
            if (victim != null)
                PlanAttack(victim, AttackWith.Rules);
            else if (container != null)
                PlanSearch(container);
            else
                PlanGo(point);
        }

        internal void PlanGo(Vector3 point)
        {
            Planning = true;
            int number = 0;
            foreach (TeamMate mate in Ordered().ToList())
            {
                Vector3 from = mate.Steps.Count > 0 && !mate.RunsPlan ? mate.Steps[mate.Steps.Count - 1].At : mate.transform.position;
                Vector3 spot = SpreadOut(point, number++);
                AddStep(mate, new PlannedStep { Kind = StepKind.Go, Point = spot, View = spot - from });
            }
        }

        private void PlanAttack(Character victim, AttackWith with)
        {
            Planning = true;
            foreach (TeamMate mate in Ordered().ToList())
                AddStep(mate, new PlannedStep { Kind = StepKind.Attack, Victim = victim, With = with, Point = victim.transform.position });
        }

        private void PlanSearch(Inventory container)
        {
            Planning = true;
            foreach (TeamMate mate in Ordered().ToList())
                AddStep(mate, new PlannedStep { Kind = StepKind.Search, Container = container, Point = container.transform.position });
        }

        /// <summary>Everyone who has a plan starts now, also those who are not selected.</summary>
        internal void StartPlan()
        {
            Planning = false;
            int men = 0;
            foreach (TeamMate mate in _mates.ToList())
            {
                if (mate == null || !mate.IsUp || mate.Down || mate.Lying || mate.Steps.Count == 0 || mate.RunsPlan)
                    continue;
                mate.RunsPlan = true;
                NextStep(mate);
                men++;
            }

            if (men > 0)
                PluginServices.Coordinator?.NotifyContractToast("PLAN STARTED  \u2022  " + men + (men == 1 ? " MAN" : " MEN"));
        }

        /// <summary>He has done one step and nothing keeps him.</summary>
        private void TickPlan(TeamMate mate)
        {
            if (!mate.RunsPlan)
                return;
            bool isFighting = IsFighting(mate.Character);
            if (isFighting && mate.WaitsFor == PlanWait.None && (mate.Order == MateOrder.Go || mate.Order == MateOrder.Hold)
                && mate.Steps.Count > 0 && mate.Steps[0].Kind == StepKind.Attack && !mate.Steps[0].IsVoid && mate.Character.target == mate.Steps[0].Victim.transform)
            {
                // The one he was to attack next is upon him already.
                NextStep(mate);
                return;
            }

            if (mate.Order != MateOrder.Hold || isFighting)
                return;
            // With nothing left to do, a signal still frees him from the rule of his last step.
            bool isRestrained = mate.WaitsFor == PlanWait.Signal && mate.PlanFire.HasValue;
            if (mate.WaitsFor == PlanWait.None || !isRestrained && mate.Steps.TrueForAll(step => step.IsVoid))
            {
                GoOn(mate);
                return;
            }

            if (!mate.Waits)
            {
                mate.Waits = true;
                mate.Say("READY", ReportSeconds);
            }

            if (mate.WaitsFor == PlanWait.All)
                TryMeet(mate);
        }

        private void NextStep(TeamMate mate)
        {
            mate.Steps.RemoveAll(step => step.IsVoid);
            if (mate.Steps.Count == 0)
            {
                // The rule of the last step stays until the next order, or he would open up on arrival.
                FireRule? rule = mate.PlanFire;
                DropPlan(mate);
                mate.PlanFire = rule;
                mate.Say("IN POSITION", ReportSeconds);
                return;
            }

            PlannedStep next = mate.Steps[0];
            mate.Steps.RemoveAt(0);
            mate.WaitsFor = next.Wait;
            mate.PlanFire = next.Fire;
            if (next.Fire == FireRule.Hold)
            {
                mate.UnleashedUntil = 0f;
                if (next.Kind != StepKind.Attack && IsFighting(mate.Character))
                    CeaseFire(mate);
            }
            // The last step is the one he carries out, so he goes on afterwards from where it has led him.
            EndBreakOff(mate);
            mate.NextCoverAt = Time.time + OrderedSeconds;
            mate.Nurses = false;
            mate.Victim = null;
            mate.Container = null;
            mate.PostId = null;
            mate.Order = MateOrder.Hold;
            mate.Spot = mate.transform.position;
            mate.View = Facing(mate.Character);
            mate.Settled = false;
            switch (next.Kind)
            {
                case StepKind.Attack:
                    Attack(mate, next.Victim, next.With);
                    break;
                case StepKind.Search:
                    OrderSearch(next.Container, new List<TeamMate> { mate });
                    break;
                default:
                    mate.Order = MateOrder.Go;
                    mate.Spot = next.Point;
                    mate.View = next.View;
                    break;
            }

            UpdateRelations(mate);
        }
    }
}
