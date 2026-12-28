using System;
using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Domain.Services;
using Xunit;
using Xunit.Abstractions;

namespace DarkwoodExtraction.Domain.Tests
{
    /// <summary>Whole campaigns with different kinds of players: no way of playing may finish a faction or stop the war.</summary>
    public class WarCampaignTests
    {
        private const int Campaigns = 12, Raids = 120;
        private static readonly ContentCatalog Catalog = Content.Load();
        private readonly ITestOutputHelper _output;

        public WarCampaignTests(ITestOutputHelper output)
        {
            _output = output;
        }

        /// <param name="joined">Where he is a member. Empty for nobody's man.</param>
        /// <param name="victim">Whom he shoots. Empty for whoever is there.</param>
        /// <param name="kills">How many of them in each raid, at most.</param>
        /// <param name="jobs">Share of the calls that he takes and finishes.</param>
        /// <param name="reinforces">He pays for every outpost of his faction that he passes.</param>
        /// <param name="income">Credits from his loot, each raid.</param>
        /// <param name="baseEvery">He raids the base of his victim every so many raids. 0 for never.</param>
        [Theory]
        [InlineData("peaceful", "", "", 0, 0.0, 0)]
        [InlineData("drifter", "", "", 3, 0.5, 0)]
        [InlineData("soldier", "trader", "wolfman", 4, 0.8, 8)]
        [InlineData("butcher", "piotrek", "the_three", 7, 1.0, 3)]
        [InlineData("deserter", "wolfman", "trader", 2, 0.0, 0)]
        [InlineData("member", "piotrek", "", 0, 0.0, 0)]
        [InlineData("sponsor", "piotrek", "", 0, 0.0, 0, true)]
        [InlineData("tycoon", "piotrek", "", 0, 0.0, 0, true, 400)]
        [InlineData("wolf tycoon", "wolfman", "", 0, 0.0, 0, true, 400)]
        public void EveryKindOfPlayerFindsAWarThatGoesOn(string name, string joined, string victim, int kills, double jobs, int baseEvery, bool reinforces = false, int income = 0)
        {
            var men = FactionStandingPolicy.All.ToDictionary(f => f.FactionId, f => new List<int>());
            var areas = FactionStandingPolicy.All.ToDictionary(f => f.FactionId, f => new List<int>());
            var calls = new Dictionary<RadioCallKind, int>();
            int done = 0, failed = 0, credits = 0, raided = 0, prisoners = 0, weak = 0, posts = 0, ruins = 0, paid = 0, kept = 0, watched = 0, passed = 0;
            var last = new Dictionary<string, int>();
            for (var c = 0; c < Campaigns; c++)
            {
                var rng = new Random(c * 977 + 5);
                var profile = Start(c, joined);
                var seen = new HashSet<string>();
                var due = new List<KeyValuePair<int, string>>();
                for (var r = 1; r <= Raids; r++)
                {
                    foreach (var call in profile.War.Calls.Where(x => !x.Accepted && !seen.Contains(x.Id)).ToList())
                    {
                        seen.Add(call.Id);
                        calls[call.Kind] = calls.TryGetValue(call.Kind, out var n) ? n + 1 : 1;
                        if (call.Kind == RadioCallKind.Truce)
                            continue;
                        if (rng.NextDouble() < jobs && string.IsNullOrEmpty(DiplomacyPolicy.AcceptRefusal(profile, call.Id)))
                            DiplomacyPolicy.Accept(profile, call.Id);
                    }
                    profile.Credits += income;
                    var facts = new CapturedRaidFacts();
                    var job = profile.War.Calls.Find(x => x.Accepted && x.Kind != RadioCallKind.Supply);
                    facts.SectorId = job != null ? job.SectorId : baseEvery > 0 && r % baseEvery == 0 ? "base_" + victim : Catalog.Raids.Raids[rng.Next(Catalog.Raids.Raids.Count)].SectorId;
                    Play(profile, facts, job, victim, kills, rng);
                    var own = profile.War.Areas.Where(a => a.SectorId == facts.SectorId && a.Holder == joined && WarPolicy.HasOutpost(Catalog, a)).ToList();
                    passed += own.Count;
                    foreach (var area in reinforces ? own : new List<WarArea>())
                    {
                        if (profile.Credits + facts.TradeCredits < WarPolicy.ReinforceCost)
                            break;
                        facts.TradeCredits -= WarPolicy.ReinforceCost;
                        facts.ReinforcedOutposts.Add(WarPolicy.LossKey(area.LandmarkId, joined));
                        paid++;
                    }
                    // How many of the outposts he passes still stand five raids later.
                    foreach (var mark in due.Where(d => d.Key == r).ToList())
                    {
                        watched++;
                        kept += profile.War.Areas.Any(a => a.LandmarkId == mark.Value && a.Holder == joined) ? 1 : 0;
                    }
                    due.AddRange(own.Select(a => new KeyValuePair<int, string>(r + 5, a.LandmarkId)));
                    profile.ActiveRun = new ActiveRunLedger { RunId = c + "/" + r, SectorId = facts.SectorId, CapturedOutcome = RunOutcomeKind.Extracted, CapturedFacts = facts };
                    var before = profile.Credits;
                    profile = RaidSettlementCalculator.Settle(profile, profile.ActiveRun.RunId, Catalog, out var report);
                    profile.Hideout.Heat = 0;
                    foreach (var line in report.WarUpdates)
                    {
                        if (line.StartsWith("JOB DONE"))
                            done++;
                        if (line.StartsWith("JOB FAILED"))
                            failed++;
                        if (line.Contains(" RAIDED: "))
                            raided++;
                        if (line.StartsWith("PRISONER KILLED"))
                            prisoners++;
                    }
                    credits += profile.Credits - before;
                    var next = Catalog.Raids.Raids[r % Catalog.Raids.Raids.Count].Clone();
                    WarPolicy.ApplyToRaid(next, profile.War, r);
                    posts += next.Territory.Count(WarPolicy.HasOutpost);
                    ruins += next.Territory.Count(WarPolicy.LeavesRuin);
                    foreach (var f in FactionStandingPolicy.All)
                    {
                        men[f.FactionId].Add(PeopleRoster.CountMen(profile, f.FactionId));
                        areas[f.FactionId].Add(profile.War.Areas.Count(a => a.Holder == f.FactionId));
                        if (BasePolicy.Strength(profile.War, f.FactionId) < 1)
                            weak++;
                    }
                }
                last[c.ToString()] = DiplomacyPolicy.Rank(profile.War);
            }
            _output.WriteLine($"== {name}: calls {string.Join(", ", calls.OrderBy(k => k.Key).Select(k => k.Key + " " + k.Value))} | done {done} failed {failed} raided {raided} prisoners dead {prisoners}"
                + $" | credits per raid {credits / (double)(Campaigns * Raids):0} | weakened {weak * 100 / (Campaigns * Raids * 4)}% | rank {last.Values.Average():0.0} | outposts {posts / (double)(Campaigns * Raids):0.00} ruins {ruins / (double)(Campaigns * Raids):0.00} per raid | own outposts passed {passed} paid {paid} held after 5 raids {kept * 100 / Math.Max(1, watched)}%");
            Assert.InRange(posts / (double)(Campaigns * Raids), 0.3, 3.0);
            Assert.InRange(ruins / (double)(Campaigns * Raids), 0.02, 1.0);
            foreach (var f in FactionStandingPolicy.All)
            {
                var m = men[f.FactionId];
                var a = areas[f.FactionId];
                _output.WriteLine($"   {f.ShortName,-10} men {m.Average():0.0} ({m.Min()}-{m.Max()}, under 8: {m.Count(x => x < 8) * 100 / m.Count}%)   areas {a.Average():0.0} ({a.Min()}-{a.Max()})");
                Assert.InRange(m.Min(), 2, PeopleRoster.FactionSize);
                Assert.InRange(m.Average(), 9.0, 20.0);
                Assert.InRange(a.Min(), 1, 24);
                Assert.InRange(a.Max(), 3, 14);
                Assert.InRange(a.Average(), 1.6, 8.0);
            }
        }

        private static CampaignProfile Start(int number, string joined)
        {
            var profile = Make.NewCampaign(0);
            profile.CreatedUtc = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddDays(number);
            profile.Credits = 500;
            profile.Standing = 99;
            profile.TotalExtractions = 99;
            profile.Upgrades.FieldRadioLevel = 3;
            FactionStandingPolicy.EnsureInitializedWithDefaults(profile);
            MerchantTrustPolicy.EnsureInitialized(profile, 0);
            PeopleRoster.EnsureInitialized(profile);
            WarPolicy.EnsureInitialized(profile, Catalog);
            if (joined.Length > 0)
            {
                FactionStandingPolicy.Adjust(profile, joined, 100);
                DiplomacyPolicy.Join(profile, joined);
            }
            return profile;
        }

        private static void Play(CampaignProfile profile, CapturedRaidFacts facts, RadioCall job, string victim, int kills, Random rng)
        {
            var home = Catalog.FindRaid(facts.SectorId);
            var side = job != null && FactionStandingPolicy.IsKnownFaction(job.Enemy) ? job.Enemy : victim.Length > 0 ? victim : home.HomeFactionId;
            var ground = profile.War.Areas.Where(a => a.SectorId == facts.SectorId && (a.Holder == side || a.Rival == side)).ToList();
            // Nobody finds seven of them where they hold nothing.
            var most = home.IsBase ? kills + 2 : ground.Count == 0 ? Math.Min(1, kills) : kills;
            if (job != null && job.Kind != RadioCallKind.Rescue)
                most = Math.Max(most, job.Enemy == WarPolicy.Mutants ? 0 : job.Amount);
            var alive = profile.Population.People.Where(p => p.FactionId == side && !DiplomacyPolicy.IsHeld(profile.War, p.Id)).OrderBy(_ => rng.Next()).ToList();
            var dead = alive.Take(rng.Next(kills == 0 ? 0 : 1, Math.Max(1, most) + 1)).Take(most).ToList();
            foreach (var man in dead)
                facts.People.Add(new PersonFate { PersonId = man.Id, Dead = true, HitByPlayer = true });
            facts.ScavKills = facts.PlayerAttributedKills = dead.Count;
            if (dead.Count > 0)
                facts.FactionKills[side] = dead.Count;
            if (ground.Count > 0 && dead.Count > 0)
                facts.AreaLosses[WarPolicy.LossKey(ground[rng.Next(ground.Count)].LandmarkId, side)] = dead.Count;
            if (home.IsBase && job?.Kind != RadioCallKind.Rescue && job?.Kind != RadioCallKind.Defend && job?.Kind != RadioCallKind.Storm)
                facts.BaseChiefKilled = facts.BaseArmoryOpened = rng.Next(2) == 0;
            if (job == null)
                return;
            if (job.Kind == RadioCallKind.Chief)
                facts.BaseChiefKilled = true;
            if (job.Kind == RadioCallKind.Defend)
                facts.BaseDefended = true;
            if (job.Kind == RadioCallKind.Storm)
            {
                facts.BaseLost = rng.Next(3) > 0;
                facts.BaseDefended = !facts.BaseLost;
                foreach (var man in profile.Population.People.Where(p => p.FactionId == job.FactionId && p.WoundedFor == 0).OrderBy(_ => rng.Next()).Take(rng.Next(3, 8)))
                    facts.People.Add(new PersonFate { PersonId = man.Id, Dead = true });
                // As counted in the game: a taken base has lost most of its men.
                foreach (var man in alive.Except(dead).Take(facts.BaseLost ? rng.Next(6, 16) : rng.Next(3, 7)))
                    facts.People.Add(new PersonFate { PersonId = man.Id, Dead = true });
            }
            if (job.Kind == RadioCallKind.Rescue)
                facts.People.Add(new PersonFate { PersonId = job.PersonId, Freed = true });
            if (job.Kind == RadioCallKind.Burn)
                facts.BurnedOutposts.Add(WarPolicy.LossKey(job.LandmarkId, job.Enemy));
            if (job.Kind == RadioCallKind.Kill)
                facts.AreaKills[WarPolicy.LossKey(job.LandmarkId, job.Enemy)] = job.Amount;
        }
    }
}
