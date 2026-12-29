using System;
using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Contracts;
using DarkwoodExtraction.Domain.Economy;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Domain.Services;
using DarkwoodExtraction.Plugin.Raid;
using DarkwoodExtraction.Plugin.Runtime;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Presentation
{
    /// <summary>What is drawn on top of the areas: a crown for each boss, a lock for the vault and a number for each job that has a place.</summary>
    internal static partial class WarMap
    {
        private const string Vault = "vault";
        private const string NeedsKey = "NEEDS KEY";
        private const string HasKey = "KEY";
        private const string Opened = "OPEN";
        private const float LeadY = 10.5f;
        private const float MarkY = 12f;
        private const float YouY = 13f;
        private const float MarkGap = 8f;
        private const float MarkReach = 96f;
        private const float DigitPitch = 32f;
        /// <summary>More than any fair way around, less than two marks on each other.</summary>
        private const float Blocked = 1000f;
        /// <summary>A line through a name or a picture.</summary>
        private const float Crossing = 300f;
        private const float FirstBoss = -142f;
        private const float BossPitch = 34f;
        private const float JobPitch = 32f;
        private const float LastRow = -456f;
        private static readonly Color MarkRed = new Color32(120, 21, 13, 255);

        private static List<Vector2> _markPlaces;

        private enum MarkKind
        {
            Boss = 0,
            Vault = 1,
            Job = 2
        }

        private sealed class Mark
        {
            internal MarkKind Kind;
            /// <summary>What it stands for, so that a job for the same thing joins it.</summary>
            internal string Target = string.Empty;
            internal string Letter = string.Empty;
            internal string State = string.Empty;
            internal bool Dead;
            internal bool HasPost;
            /// <summary>What it stands beside.</summary>
            internal Rect Anchor;
            internal readonly List<int> Digits = new List<int>();
            internal Vector2 At;

            /// <summary>Where the first digit goes, from the middle of the mark.</summary>
            internal float FirstDigit
            {
                get { return Kind == MarkKind.Boss ? 67f : Kind == MarkKind.Vault ? 53f : 0f; }
            }

            /// <summary>The room it takes, from its middle. The lock keeps the same in every state.</summary>
            internal Rect Room
            {
                get
                {
                    float left = Kind == MarkKind.Boss ? -22f : Kind == MarkKind.Vault ? -27f : -14f, right = Kind == MarkKind.Boss ? 50f : Kind == MarkKind.Vault ? 35f : 14f;
                    if (Digits.Count > 0)
                        right = FirstDigit + (Digits.Count - 1) * DigitPitch + 15f;
                    return Rect.MinMaxRect(left, -20f, right, 20f);
                }
            }

            internal Rect Taken
            {
                get { return new Rect(Room.position + At, Room.size); }
            }
        }

        private sealed class Job
        {
            internal string Title = string.Empty;
            internal string Progress = string.Empty;
            internal int Left;
            /// <summary>Empty for what has no place.</summary>
            internal string Target = string.Empty;
            internal Vector3 Place;
            internal int Number;
        }

        // ---- What there is ----

        private static bool HasVault(RaidDefinition raid, out string state)
        {
            VaultHudState vault = PluginServices.Vaults != null ? PluginServices.Vaults.HudState : null;
            state = string.Empty;
            if (raid.IsBase || vault == null || !vault.Present || vault.State == VaultLifecycleState.NotPresent)
                return false;
            state = vault.State == VaultLifecycleState.Unlocked ? Opened
                : vault.PlayerHasKey || vault.KeyInSecurePouch || vault.State == VaultLifecycleState.PaidPendingMaterialization ? HasKey : NeedsKey;
            return true;
        }

        private static string LetterOf(int index)
        {
            return ((char)('A' + index)).ToString();
        }

        /// <summary>First the ones with a place, numbered as on the map.</summary>
        private static List<Job> JobsOf(RaidDefinition raid, List<AreaFacts> areas, int bosses, out int more)
        {
            CampaignProfile profile = PluginServices.Coordinator.CurrentProfile;
            ContentCatalog catalog = PluginServices.Catalog;
            List<Job> all = new List<Job>();
            foreach (RadioCall call in DiplomacyPolicy.OpenCalls(profile.War).Where(one => one.Accepted && (one.SectorId == raid.SectorId || one.Kind == RadioCallKind.Supply)))
                all.Add(JobOf(call, raid, areas, catalog));
            foreach (ContractProgressEntry entry in profile.Contracts != null ? profile.Contracts.ActiveContracts : new List<ContractProgressEntry>())
            {
                ContractDefinition contract = entry != null && !entry.Claimed ? catalog.FindContract(entry.ContractId) : null;
                if (contract != null)
                    Add(all, contract, entry.Completed ? int.MaxValue : entry.Progress, raid, catalog);
            }

            foreach (QuestlineDefinition line in catalog.Questlines != null ? catalog.Questlines.Questlines : new List<QuestlineDefinition>())
            {
                MerchantQuestProgress progress = null;
                ContractDefinition step = PluginServices.Questlines != null && line != null ? PluginServices.Questlines.GetActiveStep(profile, line.MerchantId, out progress)?.Contract : null;
                if (step != null && step.MinStanding <= profile.Standing && ContractProgressEvaluator.AreRequiredFlagsMet(profile, step.RequiredFlags))
                    Add(all, step, progress.Progress, raid, catalog);
            }

            foreach (TeamMate mate in PluginServices.Team != null ? PluginServices.Team.Mates.Where(one => one != null && one.Missing) : Enumerable.Empty<TeamMate>())
                all.Add(new Job { Title = "FIND " + mate.Person.Name, Target = "missing " + mate.Person.Id, Place = mate.transform.position });

            // The same thing asked for twice is one line, with the count that takes longer.
            List<Job> jobs = all.GroupBy(one => one.Title + "|" + one.Target).Select(same => same.OrderByDescending(one => one.Left).First())
                .OrderBy(one => one.Target.Length > 0 ? 0 : 1).ToList();
            int most = RowsFor(bosses);
            more = Mathf.Max(0, jobs.Count - most);
            jobs = jobs.Take(most).ToList();
            for (int i = 0; i < jobs.Count; i++)
                jobs[i].Number = jobs[i].Target.Length > 0 ? i + 1 : 0;
            return jobs;
        }

        private static Job JobOf(RadioCall call, RaidDefinition raid, List<AreaFacts> areas, ContentCatalog catalog)
        {
            string home = catalog.FindBase(call.SectorId)?.DisplayName ?? call.SectorId;
            string area = WarPolicy.AreaName(catalog, new WarArea { SectorId = call.SectorId, LandmarkId = call.LandmarkId });
            Job job = new Job { Left = call.Amount - call.Done, Progress = call.Amount > 1 ? call.Done + "/" + call.Amount : string.Empty };
            switch (call.Kind)
            {
                case RadioCallKind.Kill: job.Title = "KILL " + WarPolicy.NameOf(call.Enemy); break;
                case RadioCallKind.Burn: job.Title = "BURN " + area; break;
                case RadioCallKind.Supply:
                    job.Title = "DELIVER " + (catalog.FindItem(call.TypeId)?.DisplayName ?? call.TypeId);
                    job.Progress = "X" + call.Amount;
                    break;
                case RadioCallKind.Chief: job.Title = "KILL CHIEF, " + home; break;
                case RadioCallKind.Defend: job.Title = "DEFEND " + home; break;
                case RadioCallKind.Storm: job.Title = "STORM " + home; break;
                case RadioCallKind.Rescue: job.Title = "FREE " + call.PersonName; break;
                default: job.Title = "TRUCE"; break;
            }

            if (call.Amount > 0 && call.Done >= call.Amount)
            {
                job.Progress = "DONE";
                return job;
            }

            if (call.Kind == RadioCallKind.Supply)
                return job;
            AreaFacts place = areas.Find(one => raid.IsBase || one.Area.LandmarkId == call.LandmarkId);
            if (place != null)
            {
                job.Target = "area " + place.Area.LandmarkId;
                job.Place = place.Center;
            }

            return job;
        }

        private static void Add(List<Job> jobs, ContractDefinition contract, int progress, RaidDefinition raid, ContentCatalog catalog)
        {
            if ((!string.IsNullOrEmpty(contract.SectorId) && contract.SectorId != raid.SectorId)
                || contract.Kind == ContractObjectiveKind.SurviveSiege || contract.Kind == ContractObjectiveKind.SurviveSiegePowered)
                return;
            EncounterDirector encounters = (EncounterDirector)PluginServices.Encounters;
            CapturedRaidFacts facts = encounters.CapturedFacts;
            List<TransmissionState> signals = Snapshot != null && Snapshot.Transmissions != null ? Snapshot.Transmissions : new List<TransmissionState>();
            string vault, title;
            bool hasVault = HasVault(raid, out vault);
            int gain = 0, target = Mathf.Max(1, contract.TargetCount);
            Job job = new Job();
            switch (contract.Kind)
            {
                case ContractObjectiveKind.DeliverItems: title = "DELIVER " + (catalog.FindItem(contract.TargetItemTypeId)?.DisplayName ?? contract.TargetItemTypeId); break;
                case ContractObjectiveKind.ExtractSector: title = "EXTRACT"; break;
                case ContractObjectiveKind.ExtractNightfall: title = "EXTRACT AT NIGHT"; break;
                case ContractObjectiveKind.EliminateAny: title = "KILL ANYTHING"; gain = facts.PlayerAttributedKills; break;
                case ContractObjectiveKind.EliminateScavs: title = "KILL SCAVS"; gain = facts.ScavKills; break;
                case ContractObjectiveKind.EliminateMutants: title = "KILL MUTANTS"; gain = facts.MutantKills; break;
                case ContractObjectiveKind.EliminateHvt:
                    title = "KILL BOSS";
                    gain = facts.HvtDefeated ? 1 : 0;
                    int index = encounters.Bosses.ToList().FindIndex(one => one.IsTarget && !one.Dead);
                    if (index >= 0)
                    {
                        title += " " + LetterOf(index);
                        job.Target = "boss " + index;
                    }

                    break;
                case ContractObjectiveKind.OpenVault:
                    title = "OPEN VAULT";
                    gain = hasVault && vault == Opened ? 1 : 0;
                    if (hasVault && vault != Opened)
                        job.Target = Vault;
                    break;
                case ContractObjectiveKind.LootLastTransmission:
                    title = "LOOT RADIO CACHE";
                    gain = signals.Count(one => one != null && one.Looted);
                    TransmissionState signal = signals.Find(one => one != null && one.Triggered && !one.Looted);
                    if (signal != null)
                    {
                        job.Target = "signal " + signals.IndexOf(signal);
                        job.Place = new Vector3(signal.WorldX, 0f, signal.WorldZ);
                    }

                    break;
                case ContractObjectiveKind.ExtractShortcut:
                    title = "EXIT BY SHORTCUT";
                    ExtractionPointInfo exit = PluginServices.Extracts != null ? PluginServices.Extracts.Points.FirstOrDefault(one => one != null && one.Kind == ExtractionPointKind.ConditionalShortcut) : null;
                    if (exit != null)
                    {
                        job.Target = "shortcut";
                        job.Place = new Vector3(exit.WorldX, 0f, exit.WorldZ);
                    }

                    break;
                case ContractObjectiveKind.LootFieldCache: title = target > 1 ? "LOOT FIELD CACHES" : "LOOT FIELD CACHE"; break;
                default: title = contract.Title; break;
            }

            int done = progress == int.MaxValue ? target : Mathf.Min(target, progress + gain);
            job.Title = title;
            job.Left = target - done;
            job.Progress = contract.Kind == ContractObjectiveKind.DeliverItems && done < target ? "X" + target
                : done >= target ? "DONE" : target > 1 ? done + "/" + target : string.Empty;
            if (done >= target)
            {
                job.Title = contract.Kind == ContractObjectiveKind.EliminateHvt ? "KILL BOSS" : title;
                job.Target = string.Empty;
            }

            jobs.Add(job);
        }

        private static List<Mark> MarksOf(RaidDefinition raid, IReadOnlyList<BossRecord> bosses, List<Job> jobs, Func<Vector3, Vector2> project, List<Rect> icons)
        {
            Func<Vector3, Rect> beside = world =>
            {
                Vector2 at = project(world);
                Rect near = icons.Where(one => one.Contains(at)).OrderBy(one => (one.center - at).sqrMagnitude).FirstOrDefault();
                return near.width > 0f ? near : Around(at, 10f, 10f);
            };
            List<Mark> marks = new List<Mark>();
            for (int i = 0; i < bosses.Count; i++)
                marks.Add(new Mark { Kind = MarkKind.Boss, Target = "boss " + i, Letter = LetterOf(i), Dead = bosses[i].Dead, HasPost = true, Anchor = Around(project(bosses[i].Post), 6f, 6f) });
            string state;
            Vector3 safe;
            VaultService vaults = PluginServices.Vaults as VaultService;
            if (HasVault(raid, out state) && vaults != null && vaults.TryGetPosition(out safe))
                marks.Add(new Mark { Kind = MarkKind.Vault, Target = Vault, State = state, HasPost = true, Anchor = Around(project(safe), 6f, 6f) });
            foreach (Job job in jobs.Where(one => one.Number > 0))
            {
                Mark mark = marks.Find(one => one.Target == job.Target);
                if (mark == null)
                {
                    Rect anchor = beside(job.Place);
                    // Several jobs at one place stand in one row.
                    mark = marks.Find(one => one.Kind == MarkKind.Job && one.Anchor == anchor);
                    if (mark == null)
                        marks.Add(mark = new Mark { Kind = MarkKind.Job, Target = job.Target, Anchor = anchor });
                }

                mark.Digits.Add(job.Number);
            }

            return marks;
        }

        // ---- Where it goes ----

        /// <summary>Beside its place, close to it and on nothing else. How badly the worst one stands.</summary>
        private static float PlaceMarks(List<Mark> marks, List<Rect> icons, IEnumerable<Rect> labels, List<Vector2> centers, Rect window, Func<Rect, int, float> beyond)
        {
            List<Rect> occupied = icons.Concat(labels).ToList();
            float worst = 0f;
            foreach (Mark mark in marks)
            {
                Rect room = mark.Room, from = mark.Anchor;
                int own = Enumerable.Range(0, centers.Count).OrderBy(i => (centers[i] - from.center).sqrMagnitude).First();
                float least = float.MaxValue;
                for (float step = 0f; step <= MarkReach; step += 12f)
                {
                    for (int way = 0; way < 6; way++)
                    {
                        float away = MarkGap + step;
                        float left = way == 0 || way == 2 ? from.xMax + away : way == 1 || way == 3 ? from.xMin - away - room.width : from.center.x - room.width / 2f;
                        float bottom = way == 0 || way == 1 || way == 4 ? from.yMax + away : way == 5 ? from.yMin - away - room.height : from.center.y - room.height / 2f;
                        Rect place = new Rect(Mathf.Round(left), Mathf.Round(bottom), room.width, room.height);
                        Rect clear = Rect.MinMaxRect(place.xMin - 4f, place.yMin - 2f, place.xMax + 4f, place.yMax + 2f);
                        float cost = step + way * 3f + beyond(place, own);
                        if (place.xMin < window.xMin || place.xMax > window.xMax || place.yMin < window.yMin || place.yMax > window.yMax)
                            cost += Blocked;
                        for (int k = 0; k < occupied.Count && cost < least; k++)
                        {
                            float covered = Covered(clear, occupied[k]);
                            if (covered > 0f)
                                cost += Blocked + covered;
                        }

                        // Nothing else between it and its place.
                        Vector2 end = Nearest(place, from.center);
                        for (int k = 0; k < occupied.Count && cost < least; k++)
                        {
                            if (Crosses(occupied[k], from.center, end))
                                cost += Crossing;
                        }

                        if (cost >= least)
                            continue;
                        least = cost;
                        mark.At = place.position - room.position;
                    }
                }

                occupied.Add(mark.Taken);
                worst = Mathf.Max(worst, least);
            }

            return worst;
        }

        private static bool Crosses(Rect one, Vector2 from, Vector2 to)
        {
            if (one.Contains(from))
                return false;
            for (int i = 1; i < 10; i++)
            {
                if (one.Contains(Vector2.Lerp(from, to, i / 10f)))
                    return true;
            }

            return false;
        }

        /// <summary>The line to the place, as small boxes for the names to keep off.</summary>
        private static IEnumerable<Rect> LeadOf(Mark mark)
        {
            Vector2 from = mark.Anchor.center, end = Nearest(mark.Taken, from);
            return mark.HasPost || Vector2.Distance(Nearest(mark.Anchor, end), end) > 24f ? Enumerable.Range(1, 5).Select(i => Around(Vector2.Lerp(from, end, i / 6f), 8f, 8f)) : Enumerable.Empty<Rect>();
        }

        private static Vector2 Nearest(Rect room, Vector2 at)
        {
            return new Vector2(Mathf.Clamp(at.x, room.xMin, room.xMax), Mathf.Clamp(at.y, room.yMin, room.yMax));
        }

        // ---- How it looks ----

        private static void DrawMarks(List<Mark> marks, System.Random hand)
        {
            Strokes redLeads = new Strokes(hand), inkLeads = new Strokes(hand), red = new Strokes(hand), ink = new Strokes(hand);
            foreach (Mark mark in marks)
            {
                if (mark.HasPost)
                {
                    Vector2 post = mark.Anchor.center;
                    bool isInk = mark.Dead || mark.Kind == MarkKind.Vault;
                    Rect drawn = Rect.MinMaxRect(mark.At.x - 19f, mark.At.y - 17f, mark.At.x + (mark.Digits.Count > 0 ? mark.Room.xMax - 3f : mark.Kind == MarkKind.Vault ? 14f : 42f), mark.At.y + 16f);
                    Vector2 end = Nearest(drawn, post);
                    float length = Vector2.Distance(post, end) - 4f;
                    if (length > 8f)
                        (isInk ? inkLeads : redLeads).Path(post, 3f, 0f, 0f, (end - post).normalized.x * length, -(end - post).normalized.y * length);
                    (isInk ? ink : red).Path(post, 4f, -4f, -1f, 0f, -4f, 4f, -1f, 2f, 3f, -3f, 3f, -4f, -2f, 3f, 1f);
                }

                if (!mark.HasPost)
                {
                    // Pushed away from its place: a line shows where it belongs.
                    Rect number = Rect.MinMaxRect(mark.At.x - 13f, mark.At.y - 18f, mark.Taken.xMax - 2f, mark.At.y + 16f);
                    Vector2 near = Nearest(mark.Anchor, number.center), far = Nearest(number, near), way = far - near;
                    if (way.magnitude > 24f)
                        redLeads.Path(near, 3f, 0f, 0f, way.x, -way.y);
                }

                if (mark.Kind == MarkKind.Boss)
                    DrawBoss(mark.Dead ? ink : red, mark.At, mark.Letter, mark.Dead);
                else if (mark.Kind == MarkKind.Vault)
                    DrawLock(ink, red, mark.At, mark.State);
                for (int i = 0; i < mark.Digits.Count; i++)
                    DrawDigit(red, mark.At + new Vector2(mark.FirstDigit + i * DigitPitch, 0f), mark.Digits[i]);
            }

            redLeads.Build("RedLeads", MarkRed, LeadY);
            inkLeads.Build("InkLeads", Ink, LeadY);
            red.Build("RedMarks", MarkRed, MarkY);
            ink.Build("InkMarks", Ink, MarkY);
        }

        private static void DrawBoss(Strokes strokes, Vector2 at, string letter, bool dead)
        {
            strokes.Path(at, 4f, -14f, 9f, -19f, -10f, -7f, 0f, 0f, -14f, 7f, -2f, 18f, -12f, 13f, 8f, -15f, 10f);
            strokes.Path(at, 3f, -14f, 14f, 2f, 13f, 14f, 12f);
            if (dead)
                strokes.Path(at, 4f, -19f, 17f, 0f, 0f, 20f, -18f);
            if (letter.Length > 0)
                Write(letter, at.x + 27f, at.y, Body, TextAnchor.MiddleLeft, dead ? Ink : MarkRed);
        }

        private static void DrawLock(Strokes ink, Strokes red, Vector2 at, string state)
        {
            ink.Path(at, 4f, -13f, -3f, 12f, -4f, 13f, 14f, -13f, 15f, -13f, -5f);
            ink.Path(at, 4f, 0f, 2f, 0f, 10f);
            if (state == Opened)
                ink.Path(at, 4f, -8f, -4f, -8f, -12f, -12f, -17f, -19f, -17f, -24f, -12f, -24f, -7f);
            else
                ink.Path(at, 4f, -8f, -4f, -8f, -12f, -4f, -17f, 3f, -17f, 8f, -13f, 8f, -4f);
            if (state != HasKey)
                return;
            red.Path(at, 4f, 5f, 12f, 21f, -5f, 19f, -10f, 23f, -15f, 29f, -14f, 31f, -8f, 26f, -3f, 21f, -5f);
            red.Path(at, 4f, 10f, 6f, 15f, 11f);
        }

        private static void DrawDigit(Strokes red, Vector2 at, int number)
        {
            Write(number.ToString(), at.x, at.y + 3f, Body, TextAnchor.MiddleCenter, MarkRed);
            red.Path(at, 3f, -11f, 15f, 1f, 14f, 12f, 12f);
        }

        // ---- Beside the map ----

        private static float FirstJob(int bosses)
        {
            return bosses > 0 ? FirstBoss - (bosses - 1) * BossPitch - 50f : FirstBoss + 50f;
        }

        /// <summary>One below the other as long as they fit.</summary>
        private static int RowsFor(int bosses)
        {
            return Mathf.FloorToInt((FirstJob(bosses) - 46f - LastRow) / JobPitch) + 1;
        }

        private static void WriteBosses(Strokes rules, Strokes ink, Strokes red, IReadOnlyList<BossRecord> bosses)
        {
            if (bosses.Count == 0)
                return;
            string title = bosses.Count > 1 ? "BOSSES" : "BOSS";
            Write(title, SheetLeft, FirstBoss + 50f, Title, TextAnchor.MiddleLeft, Ink);
            rules.Rule(SheetLeft - 2f, FirstBoss + 24f, WidthOf(title, Title) + 16f);
            for (int i = 0; i < bosses.Count; i++)
            {
                float z = FirstBoss - i * BossPitch;
                DrawBoss(bosses[i].Dead ? ink : red, new Vector2(556f, z), LetterOf(i), bosses[i].Dead);
                Write(Fit(bosses[i].Name, SheetRight - 626f - (bosses[i].Dead ? 90f : 0f)), 626f, z, Body, TextAnchor.MiddleLeft, Ink);
                if (bosses[i].Dead)
                    Write("DEAD", SheetRight, z, Body, TextAnchor.MiddleRight, Ink);
            }
        }

        private static void WriteJobs(Strokes rules, Strokes red, List<Job> jobs, int more, int bosses)
        {
            if (jobs.Count == 0)
                return;
            float z = FirstJob(bosses);
            Write("JOBS", SheetLeft, z, Title, TextAnchor.MiddleLeft, Ink);
            rules.Rule(SheetLeft - 2f, z - 26f, 120f);
            if (more > 0)
                Write("+" + more, SheetRight, z, Body, TextAnchor.MiddleRight, Ink);
            for (int i = 0; i < jobs.Count; i++)
            {
                Job job = jobs[i];
                float row = z - 46f - i * JobPitch, title = SheetLeft + 52f, progress = job.Progress.Length > 0 ? WidthOf(job.Progress, Body) + 12f : 0f;
                if (job.Number > 0)
                    DrawDigit(red, new Vector2(SheetLeft + 14f, row), job.Number);
                else
                    Write("-", SheetLeft + 14f, row, Body, TextAnchor.MiddleCenter, Ink);
                Write(Fit(job.Title, SheetRight - title - progress), title, row, Body, TextAnchor.MiddleLeft, Ink);
                if (progress > 0f)
                    Write(job.Progress, SheetRight, row, Body, TextAnchor.MiddleRight, Ink);
            }
        }

        /// <summary>What the marks mean. Only the ones that are on this map.</summary>
        private static void WriteLegend(Map map, Strokes ink, Strokes red, bool anyExit, bool anyBoss, string vault)
        {
            const float z = -425f;
            if (anyExit)
            {
                ink.Arrow(new Vector2(-428f, z), new Vector2(-376f, z));
                Write("EXIT", -358f, z, Body, TextAnchor.MiddleLeft, Ink);
            }

            AddIcon(map, "gps", new Vector2(-240f, z), YouInk);
            Write("YOU", -212f, z, Body, TextAnchor.MiddleLeft, Ink);
            if (anyBoss)
            {
                DrawBoss(red, new Vector2(-88f, z), string.Empty, false);
                Write("BOSS", -56f, z, Body, TextAnchor.MiddleLeft, Ink);
            }

            if (vault.Length == 0)
                return;
            DrawLock(ink, red, new Vector2(99f, z), vault);
            Write("VAULT / " + vault, 140f, z, Body, TextAnchor.MiddleLeft, Ink);
        }
    }
}
