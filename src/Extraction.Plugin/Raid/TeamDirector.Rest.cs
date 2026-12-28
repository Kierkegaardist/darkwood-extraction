using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Services;
using DarkwoodExtraction.Plugin.Runtime;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Raid
{
    using Character = global::Character;
    using Core = global::Core;
    using Player = global::Player;
    using PosType = global::PosType;
    using Random = UnityEngine.Random;

    internal enum RestKind
    {
        None,
        Sit,
        Nap
    }

    /// <summary>What the men do at home when there is nothing to do: they sit down together, sleep, and meet whoever comes back.</summary>
    internal sealed partial class TeamDirector
    {
        private const float SeatChance = 0.5f;
        private const float NapChance = 0.1f;
        private const float MinSitSeconds = 25f;
        private const float MaxSitSeconds = 65f;
        private const float MinNapSeconds = 60f;
        private const float MaxNapSeconds = 120f;
        /// <summary>One in so many may sleep at the same time.</summary>
        private const int NapShare = 3;
        private const float WalkToRestSeconds = 60f;
        private const float MinRestSeconds = 12f;
        private const float NapPauseSeconds = 240f;
        private const float CompanyDistance = 190f;
        private const float SlideSeconds = 0.35f;
        private const float StrollSpeed = 80f;
        private const float WelcomeSeconds = 11f;
        private const float WelcomeDistance = 95f;
        private const float WelcomeReach = 1400f;
        private const string SitClip = "SitIdle";
        private const string HungryClip = "SitIdleHungry";
        /// <summary>Every model shares its clips with the others, but only two can sit.</summary>
        private const string SittingModel = "Prefabs/Characters/Villager3_plank";

        private static tk2dSpriteAnimation _sitting;
        /// <summary>The player has been out since the men were last at home.</summary>
        private bool _wasOut;

        private struct Seat
        {
            public HideoutBuiltFurnitureRecord Piece;
            public Vector3 At;
            public Vector3 Front;
        }

        // ---- choosing ----

        /// <summary>He sets out for a seat or his bed.</summary>
        private bool TryRest(TeamMate mate)
        {
            float dice = Random.value;
            if (dice < NapChance && Time.time >= mate.NextNapAt && _mates.Count(one => one != null && one.Rest == RestKind.Nap) * NapShare < _mates.Count && TryChooseBed(mate))
                return true;
            return dice < NapChance + SeatChance && TryChooseSeat(mate);
        }

        private static bool TryChooseBed(TeamMate mate)
        {
            CampaignProfile profile = PluginServices.Coordinator?.CurrentProfile;
            HideoutBuiltFurnitureRecord bed;
            if (!TeamPolicy.AssignBeds(PluginServices.Catalog.Furniture, profile).TryGetValue(mate.Person.Id, out bed) || bed == null)
                return false;
            float yaw;
            Vector3 at = PoseOf(bed, profile, out yaw);
            Vector3 stand;
            if (!TryFindStandAt(mate, at, Quaternion.Euler(0f, yaw, 0f) * Vector3.right, 60f, out stand))
                return false;
            HideoutBuiltFurnitureRecord live = bed.Clone();
            live.WorldX = at.x;
            live.WorldZ = at.z;
            live.RotationY = yaw;
            Head(mate, RestKind.Nap, live, at, yaw + 180f, stand);
            return true;
        }

        private bool TryChooseSeat(TeamMate mate, HouseRoom within = null)
        {
            // Rather beside someone than alone, and rather in a room made for it.
            foreach (Seat seat in Seats().Where(one => !IsTaken(one.At, mate) && (within == null || within.Pieces.Contains(one.Piece.FurnitureId)))
                .OrderBy(one => Random.value - (HasCompany(one.At, mate) ? 0.6f : 0f) - (IsInWorkingRoom(one.Piece) ? RoomPull : 0f)).Take(6))
            {
                Vector3 stand;
                if (!TryFindStandAt(mate, seat.At, seat.Front, 45f, out stand))
                    continue;
                Head(mate, RestKind.Sit, seat.Piece, seat.At, Mathf.Atan2(seat.Front.x, seat.Front.z) * Mathf.Rad2Deg, stand);
                return true;
            }

            return false;
        }

        private static void Head(TeamMate mate, RestKind kind, HideoutBuiltFurnitureRecord piece, Vector3 at, float yaw, Vector3 stand)
        {
            mate.Rest = kind;
            mate.Eats = false;
            mate.Errand = null;
            mate.RestPiece = piece;
            mate.RestAt = at;
            mate.RestYaw = yaw;
            mate.Spot = stand;
            mate.View = at - stand;
            mate.Settled = false;
            mate.NextErrandAt = Time.time + WalkToRestSeconds;
        }

        private static IEnumerable<Seat> Seats()
        {
            CampaignProfile profile = PluginServices.Coordinator?.CurrentProfile;
            if (profile?.Hideout?.BuiltFurniture == null)
                yield break;
            foreach (HideoutBuiltFurnitureRecord piece in profile.Hideout.BuiltFurniture)
            {
                FurnitureDefinition definition = piece != null ? PluginServices.Catalog.Furniture.Find(piece.TypeId) : null;
                if (definition == null)
                    continue;
                float yaw;
                Vector3 center = PoseOf(piece, profile, out yaw);
                HideoutBuiltFurnitureRecord live = piece.Clone();
                live.WorldX = center.x;
                live.WorldZ = center.z;
                live.RotationY = yaw;
                foreach (float[] seat in definition.Seats)
                {
                    Vector3 at = PointOf(live, seat[0], seat[1]);
                    yield return new Seat
                    {
                        Piece = live,
                        At = at,
                        Front = definition.Faces.HasValue ? Quaternion.Euler(0f, yaw + definition.Faces.Value, 0f) * Vector3.forward : FrontOfStool(profile, at)
                    };
                }
            }
        }

        /// <summary>On a stool he turns to the closest thing people use, else to the middle of the room.</summary>
        private static Vector3 FrontOfStool(CampaignProfile profile, Vector3 at)
        {
            Vector3 best = Vector3.back;
            float closest = 160f;
            foreach (HideoutBuiltFurnitureRecord piece in profile.Hideout.BuiltFurniture)
            {
                FurnitureDefinition definition = piece != null ? PluginServices.Catalog.Furniture.Find(piece.TypeId) : null;
                Vector3 way = piece != null ? PoseOf(piece, profile, out _) - at : Vector3.zero;
                way.y = 0f;
                if (definition == null || !definition.Used || definition.Seats.Count > 0 || way.magnitude >= closest || way.sqrMagnitude < 1f)
                    continue;
                closest = way.magnitude;
                best = way.normalized;
            }

            return best;
        }

        private static Vector3 PoseOf(HideoutBuiltFurnitureRecord piece, CampaignProfile profile, out float yaw)
        {
            Vector3 pos;
            if (PluginServices.Furniture != null && PluginServices.Furniture.TryGetFurniturePose(piece.FurnitureId, profile, out pos, out yaw, out _))
            {
                pos.y = Core.getYpos(PosType.character, false);
                return pos;
            }
            yaw = piece.RotationY;
            return new Vector3(piece.WorldX, Core.getYpos(PosType.character, false), piece.WorldZ);
        }

        private static Vector3 PointOf(HideoutBuiltFurnitureRecord piece, float x, float z)
        {
            Vector3 at = new Vector3(piece.WorldX, 0f, piece.WorldZ) + Quaternion.Euler(0f, piece.RotationY, 0f) * new Vector3(x, 0f, z);
            at.y = Core.getYpos(PosType.character, false);
            return at;
        }

        internal static bool IsSeatOccupied(Vector3 seat)
        {
            return TeamMate.All.Any(one => one != null && one.Rest != RestKind.None && RaidWorldUtil.FlatDistance(one.RestAt, seat) < 40f);
        }

        /// <summary>Someone sits or lies on this piece, which stands there.</summary>
        internal static bool IsRestingOn(string furnitureId, Vector3 at)
        {
            return TeamMate.All.Any(one => one != null && (one.AtRest && one.RestPiece != null && string.Equals(one.RestPiece.FurnitureId, furnitureId, StringComparison.OrdinalIgnoreCase)
                || one.Lying && RaidWorldUtil.FlatDistance(one.transform.position, at) < 60f));
        }

        private static bool IsTaken(Vector3 seat, TeamMate except)
        {
            return Hideout.PlayerRestController.IsOccupying(seat)
                || TeamMate.All.Any(one => one != null && one != except && one.Rest != RestKind.None && RaidWorldUtil.FlatDistance(one.RestAt, seat) < 40f);
        }

        private static bool HasCompany(Vector3 seat, TeamMate except)
        {
            return TeamMate.All.Any(one => one != null && one != except && one.Rest == RestKind.Sit && RaidWorldUtil.FlatDistance(one.RestAt, seat) < CompanyDistance);
        }

        /// <summary>Where he can stand beside it, best in front.</summary>
        private static bool TryFindStandAt(TeamMate mate, Vector3 at, Vector3 front, float reach, out Vector3 stand)
        {
            for (int ring = 0; ring < 4; ring++)
            {
                foreach (float turn in new[] { 0f, 45f, -45f, 90f, -90f, 135f, -135f, 180f })
                {
                    stand = at + Quaternion.Euler(0f, turn, 0f) * front * (reach + ring * 16f);
                    if (IsInside(stand) && IsFree(stand, mate) && IsOpen(at, stand))
                        return true;
                }
            }

            stand = Vector3.zero;
            return false;
        }

        // ---- sitting and lying ----

        /// <summary>He stands before his seat. True while he is on it or on his way.</summary>
        private static bool TickRest(TeamMate mate)
        {
            if (mate.Rest == RestKind.None)
                return false;
            if (!mate.AtRest)
            {
                // Someone may have moved it, or built something in his way.
                if (!IsStillThere(mate) || Time.time >= mate.NextErrandAt)
                {
                    mate.Rest = RestKind.None;
                    mate.NextErrandAt = 0f;
                    return false;
                }

                if (mate.Settled && mate.Character.behaviour == Character.Behaviour.idle && !mate.Character.attacking && !mate.Character.playingCustomAni)
                    LetRest(mate);
                return true;
            }

            if (!mate.GetsUp && (Time.time >= mate.RestUntil || !IsStillThere(mate) || Time.time >= mate.RestSince + MinRestSeconds && HasWork(mate)))
                mate.GetsUp = true;
            return true;
        }

        private static bool IsStillThere(TeamMate mate)
        {
            HideoutBuiltFurnitureRecord piece = mate.RestPiece;
            CampaignProfile profile = PluginServices.Coordinator?.CurrentProfile;
            HideoutBuiltFurnitureRecord current = (profile?.Hideout?.BuiltFurniture ?? new List<HideoutBuiltFurnitureRecord>())
                .Find(one => one != null && one.FurnitureId == piece.FurnitureId);
            if (current == null)
                return false;
            float yaw;
            Vector3 at = PoseOf(current, profile, out yaw);
            return Mathf.Abs(at.x - piece.WorldX) < 4f && Mathf.Abs(at.z - piece.WorldZ) < 4f
                && Mathf.Abs(Mathf.DeltaAngle(yaw, piece.RotationY)) < 3f;
        }

        /// <summary>His duty calls him.</summary>
        private static bool HasWork(TeamMate mate)
        {
            switch (mate.Person.Duty)
            {
                case TeamPolicy.DutyGuard:
                    return true;
                case TeamPolicy.DutyTrain:
                    return Time.time >= mate.NextTrainingAt && mate.DummyFound;
                case TeamPolicy.DutyClean:
                    return PluginServices.MessView?.FindFor(mate) != null;
                case TeamPolicy.DutyRepair:
                    CampaignProfile profile = PluginServices.Coordinator?.CurrentProfile;
                    return PluginServices.Building != null && Time.time >= mate.NextRepairAt && profile != null && HideoutBuildPolicy.Damaged(PluginServices.Catalog.Furniture, profile)
                        .Any(one => !TeamMate.All.Any(other => other != null && other.RepairId == one.FurnitureId)
                            && PluginServices.Building.FindRepairRefusal(profile, one.FurnitureId).Length == 0);
                default:
                    return false;
            }
        }

        private static void LetRest(TeamMate mate)
        {
            Character character = mate.Character;
            tk2dSpriteAnimator animator = character.GetComponent<tk2dSpriteAnimator>();
            if (animator == null)
            {
                mate.Rest = RestKind.None;
                return;
            }

            mate.AtRest = true;
            mate.GetsUp = false;
            mate.RestUntil = Time.time + (mate.Rest == RestKind.Nap ? Random.Range(MinNapSeconds, MaxNapSeconds) : Random.Range(MinSitSeconds, MaxSitSeconds));
            if (mate.Eats)
                mate.RestUntil = Mathf.Max(Time.time + MinRestSeconds, _mealUntil + Random.Range(0f, MealLeaveSeconds));
            mate.RestSince = Time.time;
            mate.StandAt = mate.transform.position;
            mate.StandLibrary = animator.Library;
            // Darkwood would go on with what he did when a clip ends.
            mate.OnClipDone = animator.AnimationCompleted;
            mate.OnClipEvent = animator.AnimationEventTriggered;
            animator.AnimationCompleted = null;
            animator.AnimationEventTriggered = null;
            SetBody(mate, false);
            character.enableComponents(false);
            animator.enabled = true;
            mate.Resting = mate.StartCoroutine(mate.Rest == RestKind.Nap ? Nap(mate, animator) : Sit(mate, animator));
        }

        private static IEnumerator Sit(TeamMate mate, tk2dSpriteAnimator animator)
        {
            tk2dSpriteAnimation library = SittingLibrary(animator.Library);
            string kind = library != null && library.GetClipByName(HungryClip + "_Loop") != null && Random.value < 0.35f ? HungryClip : SitClip;
            // He turns his back to the seat before he sits down.
            yield return Slide(mate, mate.StandAt, mate.RestYaw);
            if (library != null)
                animator.Library = library;
            PlayIfThere(animator, kind + "_Start");
            yield return Slide(mate, mate.RestAt, mate.RestYaw);
            while (animator.Playing && animator.CurrentClip != null && animator.CurrentClip.name == kind + "_Start" && !mate.GetsUp)
                yield return null;
            PlayIfThere(animator, kind + "_Loop");
            while (!mate.GetsUp)
                yield return null;
            PlayIfThere(animator, kind + "_End");
            yield return new WaitForSeconds(0.6f);
            yield return Slide(mate, WayOff(mate), mate.RestYaw);
            StandUp(mate);
        }

        private static IEnumerator Nap(TeamMate mate, tk2dSpriteAnimator animator)
        {
            Transform man = mate.transform;
            tk2dSpriteAnimationClip clip = animator.GetClipByName("Death1");
            // The picture lies beside its center: head on the pillow, feet on the bed.
            Vector3 pillow = mate.RestAt - Quaternion.Euler(90f, mate.RestYaw, 0f) * Vector3.right * PillowOffset;
            yield return Slide(mate, pillow, mate.RestYaw);
            man.rotation = Quaternion.Euler(90f, mate.RestYaw, 0f);
            if (clip != null && !clip.Empty)
            {
                animator.Play(clip);
                animator.SetFrame(clip.frames.Length - 1, false);
                animator.Pause();
            }

            while (!mate.GetsUp)
                yield return null;
            mate.NextNapAt = Time.time + NapPauseSeconds;
            PlayIfThere(animator, "Idle");
            yield return Slide(mate, WayOff(mate), mate.RestYaw);
            StandUp(mate);
        }

        /// <summary>Where he came from, unless something has been put there.</summary>
        private static Vector3 WayOff(TeamMate mate)
        {
            if (Core.isPointWalkable(mate.StandAt))
                return mate.StandAt;
            Vector3 around = Core.getWalkablePointAround(mate.StandAt);
            return around == Vector3.zero ? mate.StandAt : new Vector3(around.x, mate.StandAt.y, around.z);
        }

        private static IEnumerator Slide(TeamMate mate, Vector3 to, float yaw)
        {
            Transform man = mate.transform;
            Vector3 from = man.position;
            to.y = from.y;
            float facing = man.eulerAngles.y;
            for (float past = 0f; past < SlideSeconds; past += Time.deltaTime)
            {
                if (!mate.AtRest)
                    yield break;
                float share = Mathf.SmoothStep(0f, 1f, past / SlideSeconds);
                man.position = Vector3.Lerp(from, to, share);
                man.rotation = Quaternion.Euler(90f, Mathf.LerpAngle(facing, yaw, share), 0f);
                yield return null;
            }

            if (!mate.AtRest)
                yield break;
            man.position = to;
            man.rotation = Quaternion.Euler(90f, yaw, 0f);
        }

        /// <summary>He is on his feet and minds his business again.</summary>
        private static void StandUp(TeamMate mate)
        {
            if (!mate.AtRest)
            {
                mate.Rest = RestKind.None;
                return;
            }

            if (mate.Resting != null)
                mate.StopCoroutine(mate.Resting);
            Character character = mate.Character;
            tk2dSpriteAnimator animator = character.GetComponent<tk2dSpriteAnimator>();
            Vector3 off = WayOff(mate);
            mate.transform.position = new Vector3(off.x, mate.StandAt.y, off.z);
            animator.Library = mate.StandLibrary;
            animator.AnimationCompleted = mate.OnClipDone;
            animator.AnimationEventTriggered = mate.OnClipEvent;
            SetBody(mate, true);
            character.enableComponents(true);
            PlayIfThere(animator, "Idle");
            character.setBehaviour(Character.Behaviour.idle);
            mate.Resting = null;
            mate.AtRest = false;
            mate.GetsUp = false;
            mate.Rest = RestKind.None;
            mate.StandLibrary = null;
            mate.Spot = mate.transform.position;
            mate.LastPosition = mate.transform.position;
            mate.StuckFor = 0f;
            mate.NextErrandAt = Time.time + Random.Range(1f, 4f);
        }

        private static void PlayIfThere(tk2dSpriteAnimator animator, string name)
        {
            tk2dSpriteAnimationClip clip = animator.GetClipByName(name);
            if (clip != null && !clip.Empty)
                animator.Play(clip);
        }

        private static tk2dSpriteAnimation SittingLibrary(tk2dSpriteAnimation own)
        {
            if (own != null && own.GetClipByName(SitClip + "_Loop") != null)
                return own;
            if (_sitting == null)
            {
                GameObject prefab = Resources.Load(SittingModel) as GameObject;
                _sitting = prefab != null ? prefab.GetComponent<tk2dSpriteAnimator>()?.Library : null;
            }

            return _sitting;
        }

        // ---- coming home ----

        /// <summary>Those who stayed at home come to the player, and stand around him for a while.</summary>
        private void Welcome(Vector3 player)
        {
            int number = 0;
            // He may still stand outside the door.
            bool outside = !IsInside(player);
            foreach (TeamMate mate in _mates)
            {
                if (mate == null || !mate.IsUp || mate.Lying || RaidWorldUtil.FlatDistance(mate.transform.position, player) > WelcomeReach)
                    continue;
                for (int i = 0; i < 16; i++)
                {
                    Vector3 way = Quaternion.Euler(0f, (number * 3 + i) * 50f, 0f) * Vector3.forward;
                    Vector3 spot = player + way * (WelcomeDistance + i / 7 * 40f);
                    spot.y = mate.transform.position.y;
                    if (!outside && !IsInside(spot) || !IsFree(spot, mate) || !IsOpen(player, spot))
                        continue;
                    mate.Rest = RestKind.None;
                    mate.Spot = spot;
                    mate.View = -way;
                    mate.Settled = false;
                    mate.WelcomesUntil = Time.time + WelcomeSeconds + RaidWorldUtil.FlatDistance(mate.transform.position, spot) / StrollSpeed + Random.Range(0f, 5f);
                    mate.NextErrandAt = mate.WelcomesUntil;
                    break;
                }

                number++;
            }
        }

        /// <summary>The men of the squad come in with the player.</summary>
        private static Vector3 BesidePlayer(HideoutBuiltFurnitureRecord bed)
        {
            Vector3 player = Player.Instance.transform.position;
            bool outside = !IsInside(player);
            for (int i = 0; i < 24; i++)
            {
                Vector3 spot = player + Quaternion.Euler(0f, 180f + i * 50f, 0f) * Vector3.forward * (WelcomeDistance * 0.8f + i / 7 * 35f);
                spot.y = Core.getYpos(PosType.character, false);
                if ((outside || IsInside(spot)) && IsFree(spot, null) && IsOpen(player, spot))
                    return spot;
            }

            return HomeSpot(bed);
        }
    }
}
