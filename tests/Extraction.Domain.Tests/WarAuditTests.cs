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
    /// <summary>What goes on without the player, raid by raid: the war moves, nothing in it gets stuck and the report tells what happened.</summary>
    public class WarAuditTests
    {
        private const int Campaigns = 20, Raids = 150;
        private static readonly ContentCatalog Catalog = Content.Load();
        private readonly ITestOutputHelper _output;

        public WarAuditTests(ITestOutputHelper output)
        {
            _output = output;
        }

        [Theory]
        [InlineData("", 3, 0.0)]
        [InlineData("", 0, 0.0)]
        [InlineData("piotrek", 3, 0.5)]
        [InlineData("wolfman", 3, 1.0)]
        public void TheWarGoesOnByItself(string joined, int radio, double accepts)
        {
            var errors = new List<string>();
            var stats = new SortedDictionary<string, double>(StringComparer.Ordinal);
            var held = new Dictionary<string, int>();
            var changed = new HashSet<string>();
            var swings = new List<int>();
            int stillest = 0, longestContest = 0;
            void Add(string key, double n = 1) => stats[key] = (stats.TryGetValue(key, out var v) ? v : 0) + n;
            for (var c = 0; c < Campaigns; c++)
            {
                var rng = new Random(c * 31 + 7);
                var profile = Start(c, joined, radio);
                var still = 0;
                var areasOf = FactionStandingPolicy.All.ToDictionary(f => f.FactionId, f => new List<int>());
                var contest = new Dictionary<string, int>();
                var ids = new HashSet<string>(profile.Population.People.Select(p => p.Id));
                for (var r = 1; r <= Raids; r++)
                {
                    foreach (var call in DiplomacyPolicy.OpenCalls(profile.War).Where(x => !x.Accepted).ToList())
                        if (rng.NextDouble() < accepts && DiplomacyPolicy.AcceptRefusal(profile, call.Id) == null)
                            DiplomacyPolicy.Accept(profile, call.Id);
                    var old = profile.Clone();
                    var raid = Catalog.Raids.Raids[rng.Next(Catalog.Raids.Raids.Count)];
                    // He looks around and comes back.
                    var run = new ActiveRunLedger { RunId = joined + c + "/" + r, SectorId = raid.SectorId, CapturedOutcome = RunOutcomeKind.Extracted, CapturedFacts = new CapturedRaidFacts { SectorId = raid.SectorId } };
                    profile.ActiveRun = run;
                    profile = RaidSettlementCalculator.Settle(profile, run.RunId, Catalog, out var report);
                    profile.Hideout.Heat = 0;
                    var at = $"campaign {c} raid {r}: ";
                    var moves = 0;
                    foreach (var area in profile.War.Areas)
                    {
                        var before = old.War.Areas.Find(a => a.SectorId == area.SectorId && a.LandmarkId == area.LandmarkId);
                        var key = c + "|" + area.SectorId + "|" + area.LandmarkId;
                        var name = WarPolicy.AreaName(Catalog, area);
                        if (area.Hold < 0 || area.Hold > 100 || area.Holder.Length > 0 && area.Hold == 0) errors.Add(at + name + " hold " + area.Hold + " " + area.Holder);
                        if (area.Rival.Length > 0 && area.Rival == area.Holder) errors.Add(at + name + " fights itself");
                        if (area.Holder != before.Holder)
                        {
                            moves++;
                            changed.Add(key);
                            Add("taken by " + WarPolicy.NameOf(area.Holder));
                            Add("lost by " + WarPolicy.NameOf(before.Holder));
                            if (!report.WarUpdates.Any(l => l.Contains(name) && l.Contains("\u2192"))) errors.Add(at + name + " changed hands without a line");
                            if (DiplomacyPolicy.AreAtPeace(profile.War, area.Holder, before.Holder)) errors.Add(at + name + " taken at peace");
                        }
                        if (area.Hold != before.Hold) Add("areas whose hold moved");
                        contest[key] = WarPolicy.IsContested(area.Holder, area.Hold, area.Rival) ? (contest.TryGetValue(key, out var n) ? n : 0) + 1 : 0;
                        longestContest = Math.Max(longestContest, contest[key]);
                        if (contest[key] > 0) Add("contested areas");
                        held[WarPolicy.NameOf(area.Holder)] = (held.TryGetValue(WarPolicy.NameOf(area.Holder), out var h) ? h : 0) + 1;
                    }
                    Add("areas changed hands", moves);
                    still = moves > 0 ? 0 : still + 1;
                    stillest = Math.Max(stillest, still);

                    foreach (var man in profile.Population.People)
                    {
                        if (man.WoundedFor < 0 || man.WoundedFor > PeopleRoster.WoundedRaids) errors.Add(at + man.Name + " wounded for " + man.WoundedFor);
                        if (ids.Add(man.Id)) Add("newcomers");
                    }
                    if (profile.Population.People.GroupBy(p => p.Name).Any(g => g.Count() > 1)) errors.Add(at + "two men of one name");
                    foreach (var man in old.Population.People.Where(o => !profile.Population.People.Exists(p => p.Id == o.Id)))
                    {
                        Add("men lost");
                        if (DiplomacyPolicy.IsHeld(old.War, man.Id) && !report.WarUpdates.Any(l => l.StartsWith("PRISONER KILLED: " + man.Name))) errors.Add(at + man.Name + " died while held");
                    }
                    foreach (var man in profile.Population.People.Where(p => p.FactionId.Length > 0 && old.Population.People.Exists(o => o.Id == p.Id && o.FactionId.Length == 0)))
                        Add("recruited");
                    foreach (var faction in FactionStandingPolicy.All)
                    {
                        var chief = profile.War.Chiefs.TryGetValue(faction.FactionId, out var id) ? id : string.Empty;
                        if (BasePolicy.StateOf(profile.War, faction.FactionId).ChiefGoneFor == 0 && !profile.Population.People.Exists(p => p.Id == chief && p.FactionId == faction.FactionId))
                            errors.Add(at + faction.ShortName + " has no chief");
                    }
                    foreach (var call in profile.War.Calls)
                    {
                        if (call.RaidsLeft < 0 || call.RaidsLeft > DiplomacyPolicy.CallRaids && call.Done < call.Amount) errors.Add(at + "call " + call.Kind + " left " + call.RaidsLeft);
                        if (call.Kind == RadioCallKind.Rescue && call.Done < call.Amount && !profile.Population.People.Exists(p => p.Id == call.PersonId)) errors.Add(at + "nobody to free: " + call.PersonName);
                        if (!old.War.Calls.Exists(o => o.Id == call.Id)) Add("call " + call.Kind);
                    }
                    foreach (var call in old.War.Calls.Where(o => o.Accepted && o.Kind != RadioCallKind.Truce && !profile.War.Calls.Exists(n => n.Id == o.Id)))
                    {
                        Add("accepted job over");
                        if (!report.WarUpdates.Any(l => l.StartsWith("JOB ") && l.Contains(WarPolicy.NameOf(call.FactionId)))) errors.Add(at + "job " + call.Kind + " ended without a line");
                    }
                    if (radio == 0 && profile.War.Calls.Count > 0) errors.Add(at + "a call without a radio");
                    foreach (var state in profile.War.Bases)
                        if (state.HitFor < 0 || state.HitFor > BasePolicy.HitRaids) errors.Add(at + "base hit for " + state.HitFor);
                    Add("lines", report.WarUpdates.Count + report.PeopleUpdates.Count);
                    foreach (var line in report.WarUpdates)
                    {
                        if (line.Contains(" RAIDED: ")) Add("bases raided");
                        if (line.Contains(" HELD: ")) Add("bases held");
                        if (line.StartsWith("OFFENSIVE: ")) Add("offensives");
                        if (line.StartsWith("OFFENSIVE OVER: ") && !line.Contains(", 0 AREAS")) Add("offensives that took ground");
                    }
                    var push = WarPolicy.OffensiveOf(profile.War);
                    if (push != null && (push.RaidsLeft > WarPolicy.OffensiveRaids || Catalog.FindRaid(push.SectorId) == null)) errors.Add(at + "offensive " + push.SectorId + " " + push.RaidsLeft);
                    foreach (var f in FactionStandingPolicy.All)
                    {
                        var held30 = areasOf[f.FactionId];
                        held30.Add(profile.War.Areas.Count(a => a.Holder == f.FactionId));
                        if (r % 30 == 0)
                        {
                            swings.Add(held30.Skip(r - 30).Max() - held30.Skip(r - 30).Min());
                        }
                    }
                }
            }
            double all = Campaigns * Raids;
            _output.WriteLine($"== joined '{joined}' radio {radio} accepts {accepts}: longest without a change {stillest} raids, longest contest {longestContest} raids, areas that ever changed {changed.Count * 100 / (Campaigns * profileAreas())}%");
            _output.WriteLine("   per raid: " + string.Join(", ", stats.Select(s => s.Key + " " + (s.Value / all).ToString("0.00"))));
            _output.WriteLine("   areas held: " + string.Join(", ", held.OrderByDescending(h => h.Value).Select(h => h.Key + " " + (h.Value / all).ToString("0.0"))));
            _output.WriteLine($"   areas won and lost by a faction within 30 raids: {swings.Average():0.0}");
            // The war develops: ground changes hands all the time, fronts are pushed, enemies raid each other's homes, and it is never the same faction.
            Assert.InRange(stats["areas changed hands"] / all, 0.35, 0.9);
            Assert.InRange(stillest, 1, 20);
            Assert.InRange(swings.Average(), 2.2, 5.0);
            Assert.InRange((stats["bases raided"] + stats["bases held"]) / all, 0.08, 0.3);
            Assert.InRange(stats["bases held"] / (stats["bases raided"] + stats["bases held"]), 0.25, 0.75);
            Assert.InRange(stats["offensives"] / all, 0.05, 0.2);
            Assert.True(stats["offensives that took ground"] / stats["offensives"] > 0.6);
            foreach (var f in FactionStandingPolicy.All)
            {
                Assert.True(stats["taken by " + f.ShortName] / all > 0.03, f.ShortName + " takes nothing");
                Assert.True(stats["lost by " + f.ShortName] / all > 0.03, f.ShortName + " loses nothing");
            }
            Assert.True(errors.Count == 0, errors.Count + " problems\n" + string.Join("\n", errors.Take(12)));

            int profileAreas() => WarPolicy.StateOf(Make.NewCampaign(0), Catalog).Areas.Count;
        }

        private static CampaignProfile Start(int number, string joined, int radio)
        {
            var profile = Make.NewCampaign(500);
            profile.CreatedUtc = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddDays(number);
            profile.Standing = 99;
            profile.TotalExtractions = 99;
            profile.Upgrades.FieldRadioLevel = radio;
            FactionStandingPolicy.EnsureInitializedWithDefaults(profile);
            MerchantTrustPolicy.EnsureInitialized(profile, 0);
            PeopleRoster.EnsureInitialized(profile);
            WarPolicy.EnsureInitialized(profile, Catalog);
            BasePolicy.Appoint(profile, new Dictionary<string, int>());
            if (joined.Length > 0)
            {
                FactionStandingPolicy.Adjust(profile, joined, 100);
                DiplomacyPolicy.Join(profile, joined);
            }
            return profile;
        }
    }
}
