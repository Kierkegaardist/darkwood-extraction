using System;
using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Services;
using DarkwoodExtraction.Plugin.Hideout;
using DarkwoodExtraction.Plugin.Runtime;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Raid
{
    using Character = global::Character;
    using Core = global::Core;
    using PosType = global::PosType;

    /// <summary>Guards who walk around the house, and men who train at a dummy.</summary>
    internal sealed partial class TeamDirector
    {
        private const int Posts = 8;
        private const float PostMargin = 80f;
        private const float MinPostSeconds = 6f;
        private const float MaxPostSeconds = 14f;
        private const float WalkToPostSeconds = 40f;
        private const float SpotDistance = 1000f;
        private const float DummyReach = 58f;
        private const float TrainingRetrySeconds = 6f;
        private const float MinTrainingSeconds = 60f;
        private const float MaxTrainingSeconds = 120f;
        private const float MinBreakSeconds = 25f;
        private const float MaxBreakSeconds = 45f;

        // ---- guard ----

        private static bool TryGuard(TeamMate mate)
        {
            if (mate.Person.Duty != TeamPolicy.DutyGuard || PluginServices.StructureView == null || !PluginServices.StructureView.IsActive)
                return false;
            if (mate.Post >= 0 && mate.Settled && mate.LeavePostAt < 0f)
                mate.LeavePostAt = Time.time + UnityEngine.Random.Range(MinPostSeconds, MaxPostSeconds);
            if (mate.Post >= 0 && (mate.LeavePostAt < 0f ? mate.ApproachFor < WalkToPostSeconds : Time.time < mate.LeavePostAt))
            {
                mate.ApproachFor += TickSeconds;
                return true;
            }

            Rect house = PluginServices.StructureView.Bounds(PostMargin);
            // Two guards walk on opposite sides.
            int from = mate.Post >= 0 ? mate.Post + 1 : TeamMate.All.Count(one => one != null && one != mate && one.Post >= 0) % 2 * (Posts / 2);
            for (int i = 0; i < Posts; i++)
            {
                int post = (from + i) % Posts;
                FiringPost bags;
                bool rests = TryFindPostNear(house, post, out bags);
                Vector3 spot = rests ? bags.Stand : PostAt(house, post);
                if (!Core.isPointWalkable(spot) || IsInside(spot) || !Core.canWalkFromTo(mate.transform.position, spot))
                    continue;
                mate.Post = post;
                mate.Spot = spot;
                mate.View = rests ? bags.Front : spot - new Vector3(house.center.x, spot.y, house.center.y);
                mate.Settled = false;
                mate.LeavePostAt = -1f;
                mate.ApproachFor = 0f;
                return true;
            }

            mate.Post = -1;
            return false;
        }

        /// <summary>The corners and the middle of each side, clockwise.</summary>
        private static Vector3 PostAt(Rect house, int post)
        {
            int[] x = { 0, 0, 0, 1, 2, 2, 2, 1 };
            int[] z = { 0, 1, 2, 2, 2, 1, 0, 0 };
            return new Vector3(Mathf.Lerp(house.xMin, house.xMax, x[post] * 0.5f), Core.getYpos(PosType.character, false), Mathf.Lerp(house.yMin, house.yMax, z[post] * 0.5f));
        }

        private static Hideout.SiegeSecurity Security
        {
            get { return (PluginServices.SiegeDirector as Hideout.HideoutSiegeDirector)?.Security; }
        }

        /// <summary>In a siege, whoever has guard duty sees the attackers coming.</summary>
        private IEnumerable<Character> Spotted()
        {
            if (!_siege)
                return Enumerable.Empty<Character>();
            List<TeamMate> guards = _mates.FindAll(mate => mate != null && mate.IsUp && !mate.Down && !mate.Lying && mate.Person.Duty == TeamPolicy.DutyGuard);
            IReadOnlyList<Character> hostiles = guards.Count > 0 ? (PluginServices.SiegeDirector as Hideout.HideoutSiegeDirector)?.GetActiveHostileCharacters() : null;
            return hostiles == null ? Enumerable.Empty<Character>()
                : hostiles.Where(one => one != null && guards.Exists(mate => RaidWorldUtil.FlatDistance(mate.transform.position, one.transform.position) < SpotDistance));
        }

        // ---- training ----

        private bool TryTrain(TeamMate mate)
        {
            CampaignProfile profile = PluginServices.Coordinator?.CurrentProfile;
            if (mate.Person.Duty != TeamPolicy.DutyTrain || profile == null)
                return false;
            if (mate.DummyId != null && Time.time >= mate.NextBreakAt)
            {
                // Out of breath, he sits down for a while and leaves the dummy to someone else.
                mate.DummyId = null;
                mate.NextTrainingAt = Time.time + UnityEngine.Random.Range(MinBreakSeconds, MaxBreakSeconds);
                TryChooseSeat(mate);
            }
            Rect area = mate.DummyId != null ? PluginServices.Furniture.AreaOf(mate.DummyId) : new Rect();
            // It may have been moved or scrapped.
            if (mate.DummyId != null && (area.width <= 0f || RaidWorldUtil.FlatDistance(mate.WorkAt, new Vector3(area.center.x, 0f, area.center.y)) > 5f))
                mate.DummyId = null;
            if (mate.DummyId == null)
            {
                if (Time.time < mate.NextTrainingAt)
                    return false;
                mate.NextTrainingAt = Time.time + TrainingRetrySeconds;
                foreach (HideoutBuiltFurnitureRecord dummy in profile.Hideout.BuiltFurniture)
                {
                    if (!HideoutBuildPolicy.IsTraining(PluginServices.Catalog.Furniture.Find(dummy.TypeId)) || TeamMate.All.Any(one => one != null && one != mate && one.DummyId == dummy.FurnitureId))
                        continue;
                    area = PluginServices.Furniture.AreaOf(dummy.FurnitureId);
                    Vector3 center = new Vector3(area.center.x, Core.getYpos(PosType.character, false), area.center.y);
                    Vector3 spot;
                    if (area.width <= 0f || !TryFindPlaceAt(center, mate, out spot))
                        continue;
                    mate.DummyId = dummy.FurnitureId;
                    mate.DummyFound = true;
                    mate.Rest = RestKind.None;
                    mate.NextBreakAt = Time.time + UnityEngine.Random.Range(MinTrainingSeconds, MaxTrainingSeconds);
                    mate.WorkAt = center;
                    mate.Spot = spot;
                    mate.View = center - spot;
                    mate.Settled = false;
                    break;
                }

                if (mate.DummyId == null)
                {
                    mate.DummyFound = false;
                    return false;
                }
            }

            if (mate.Settled && Time.time >= mate.NextBlowAt)
            {
                // A few blows, then a breather.
                mate.NextBlowAt = Time.time + (UnityEngine.Random.value < 0.2f ? UnityEngine.Random.Range(4f, 8f) : UnityEngine.Random.Range(1.3f, 2f));
                Strike(mate);
            }

            return true;
        }

        private static bool TryFindPlaceAt(Vector3 center, TeamMate mate, out Vector3 spot)
        {
            Vector3 way = mate.transform.position - center;
            float from = Mathf.Atan2(way.x, way.z);
            for (int i = 0; i < 16; i++)
            {
                float angle = from + (i + 1) / 2 * (i % 2 == 0 ? 1f : -1f) * Mathf.PI / 8f;
                spot = center + new Vector3(Mathf.Sin(angle), 0f, Mathf.Cos(angle)) * DummyReach;
                if (IsInside(spot) && IsFree(spot, mate))
                    return true;
            }

            spot = Vector3.zero;
            return false;
        }

        /// <summary>Only the picture of an attack: nothing gets hurt.</summary>
        private static void Strike(TeamMate mate)
        {
            tk2dSpriteAnimator animator = mate.GetComponent<tk2dSpriteAnimator>();
            tk2dSpriteAnimationClip clip = animator == null || animator.Library == null ? null
                : animator.Library.clips.Where(one => one != null && !one.Empty && one.name != null && one.name.StartsWith("Attack", StringComparison.Ordinal))
                    .OrderBy(one => one.name, StringComparer.Ordinal).FirstOrDefault();
            if (clip == null || mate.Character.behaviour != Character.Behaviour.idle || mate.Character.attacking || mate.Character.playingCustomAni)
                return;
            mate.StartCoroutine(Swing(mate, animator, clip));
        }

        private static System.Collections.IEnumerator Swing(TeamMate mate, tk2dSpriteAnimator animator, tk2dSpriteAnimationClip clip)
        {
            Action<tk2dSpriteAnimator, tk2dSpriteAnimationClip> done = animator.AnimationCompleted;
            Action<tk2dSpriteAnimator, tk2dSpriteAnimationClip, int> happened = animator.AnimationEventTriggered;
            Character character = mate.Character;
            animator.AnimationCompleted = null;
            animator.AnimationEventTriggered = null;
            // Darkwood plays the picture that belongs to what he does each frame, unless he has one of his own.
            character.hasCustomAnimStartEndAnims = false;
            character.customAni = clip.name;
            character.playingCustomAni = true;
            animator.Play(clip);
            float length = Mathf.Min(1.5f, clip.frames.Length / Mathf.Max(1f, clip.fps));
            float hit = Time.time + length * 0.5f;
            float end = Time.time + length;
            bool struck = false;
            while (Time.time < end && mate != null && animator.CurrentClip == clip && character.playingCustomAni && !character.attacking)
            {
                if (!struck && Time.time >= hit)
                {
                    struck = true;
                    global::AudioController.Play("woodenObject_hit", mate.transform);
                }

                yield return null;
            }

            if (mate == null)
                yield break;
            if (character.playingCustomAni && character.customAni == clip.name)
            {
                character.playingCustomAni = false;
                character.customAni = "";
            }

            if (mate.Down)
            {
                // Someone struck him down in the middle of it. He gets them back when he gets up.
                mate.OnClipDone = done;
                mate.OnClipEvent = happened;
                yield break;
            }

            animator.AnimationCompleted = done;
            animator.AnimationEventTriggered = happened;
        }
    }
}
