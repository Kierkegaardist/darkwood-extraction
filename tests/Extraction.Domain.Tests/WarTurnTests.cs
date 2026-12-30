using System;
using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Domain.Services;
using Newtonsoft.Json;
using Xunit;

namespace DarkwoodExtraction.Domain.Tests
{
    /// <summary>What the factions do by themselves after a raid: offensives, raids on each other's bases, long fights.</summary>
    public class WarTurnTests
    {
        private static readonly ContentCatalog Catalog = Content.Load();

        private static CampaignProfile Campaign(int radio = 0)
        {
            var profile = Make.NewCampaign(0);
            profile.CreatedUtc = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            profile.Standing = 99;
            profile.TotalExtractions = 99;
            profile.Upgrades.FieldRadioLevel = radio;
            FactionStandingPolicy.EnsureInitializedWithDefaults(profile);
            PeopleRoster.EnsureInitialized(profile);
            WarPolicy.EnsureInitialized(profile, Catalog);
            BasePolicy.Appoint(profile, new Dictionary<string, int>());
            return profile;
        }

        private static List<string> Pass(CampaignProfile profile, string run, bool timePasses = true)
        {
            return WarPolicy.AfterRaid(profile, new CapturedRaidFacts { SectorId = "dry_meadow" }, run, timePasses, Catalog);
        }

        /// <summary>The same campaign after one raid, in many versions.</summary>
        private static IEnumerable<(CampaignProfile Profile, List<string> Lines)> Versions(CampaignProfile start, int count = 400)
        {
            for (var i = 0; i < count; i++)
            {
                var profile = start.Clone();
                yield return (profile, Pass(profile, "v" + i));
            }
        }

        private static bool IsRaid(string line) => line.Contains(" RAIDED: ") || line.Contains(" HELD: ");

        private static void MakePeace(CampaignProfile profile, string a, string b) => profile.War.Treaties.Add(new WarTreaty { A = a, B = b, RaidsLeft = 5 });

        [Fact]
        public void FactionsRaidEachOthersBases()
        {
            var raids = Versions(Campaign()).Where(v => v.Lines.Any(IsRaid)).ToList();
            Assert.InRange(raids.Count, 40, 140);
            Assert.All(raids, v => Assert.Single(v.Lines, l => IsRaid(l)));
            foreach (var faction in FactionStandingPolicy.All)
                Assert.Contains(raids, v => v.Lines.Any(l => l.StartsWith(Catalog.FindBaseOf(faction.FactionId).DisplayName + " ")));
        }

        [Fact]
        public void AWonBaseRaidLeavesDamageAndALostOneWeakensTheAttacker()
        {
            int won = 0, held = 0, chiefs = 0;
            for (var i = 0; i < 300; i++)
            {
                var profile = Campaign();
                var men = PeopleRoster.CountMen(profile, "trader");
                var lines = BasePolicy.RaidBase(profile, Catalog, "wolfman", "trader", new Random(i));
                var state = BasePolicy.StateOf(profile.War, "trader");
                Assert.True(PeopleRoster.CountMen(profile, "trader") < men && PeopleRoster.CountMen(profile, "wolfman") < men);
                if (lines[0].StartsWith("COURIER DEPOT RAIDED: "))
                {
                    won++;
                    Assert.True(state.HitFor > 0 && state.ArmoryEmptyFor > 0);
                    Assert.Equal(0, BasePolicy.StateOf(profile.War, "wolfman").BeatenFor);
                    if (state.ChiefGoneFor > 0)
                    {
                        chiefs++;
                        Assert.Contains("COURIERS CHIEF KILLED: WEAKER FOR 6 RAIDS", lines);
                    }
                }
                else
                {
                    held++;
                    Assert.StartsWith("COURIER DEPOT HELD: THE PACK -", lines[0]);
                    Assert.Equal((0, 0, 0), (state.HitFor, state.ArmoryEmptyFor, state.ChiefGoneFor));
                    Assert.True(BasePolicy.StateOf(profile.War, "wolfman").BeatenFor > 0);
                    Assert.False(BasePolicy.CanRaidBase(profile, Catalog, "wolfman", "trader"));
                    Assert.DoesNotContain(profile.War.Areas, a => a.Holder == "trader" && a.Rival == "wolfman");
                }
            }
            Assert.True(won > 100 && held > 60 && chiefs > 10, won + " " + held + " " + chiefs);
        }

        [Fact]
        public void AChiefThePlayerKnowsIsNotKilledBehindHisBack()
        {
            for (var i = 0; i < 200; i++)
            {
                var profile = Campaign();
                BasePolicy.Residents(profile, "trader", out var chief);
                if (i % 2 == 0)
                    chief.Grateful = true;
                else
                    chief.GrudgeFor = 3;
                BasePolicy.RaidBase(profile, Catalog, "wolfman", "trader", new Random(i));
                Assert.Contains(chief, profile.Population.People);
            }
        }

        [Fact]
        public void NobodyRaidsABaseWhoCannotOrMayNot()
        {
            var profile = Campaign();
            Assert.True(BasePolicy.CanRaidBase(profile, Catalog, "wolfman", "trader"));
            Assert.False(BasePolicy.CanRaidBase(profile, Catalog, "trader", "trader"));
            Assert.False(BasePolicy.CanRaidBase(profile, Catalog, "wolfman", WarPolicy.Mutants));

            profile = Campaign();
            MakePeace(profile, "trader", "wolfman");
            Assert.False(BasePolicy.CanRaidBase(profile, Catalog, "wolfman", "trader"));

            profile = Campaign();
            profile.War.Bases.Add(new WarBase { FactionId = "trader", HitFor = 1 });
            Assert.False(BasePolicy.CanRaidBase(profile, Catalog, "wolfman", "trader"));

            profile = Campaign();
            profile.War.Bases.Add(new WarBase { FactionId = "wolfman", BeatenFor = 1 });
            Assert.False(BasePolicy.CanRaidBase(profile, Catalog, "wolfman", "trader"));

            // Whoever is asked to take part in it is not left out.
            profile = Campaign();
            profile.War.Calls.Add(new RadioCall { Id = "s", Kind = RadioCallKind.Storm, FactionId = "wolfman", Enemy = "trader", SectorId = "base_trader", Amount = 1, RaidsLeft = 2 });
            Assert.False(BasePolicy.CanRaidBase(profile, Catalog, "wolfman", "trader"));
            Assert.False(BasePolicy.CanRaidBase(profile, Catalog, "trader", "wolfman"));

            profile = Campaign();
            foreach (var man in profile.Population.People.Where(p => p.FactionId == "wolfman").Skip(DiplomacyPolicy.StormMen - 1))
                man.WoundedFor = 1;
            Assert.False(BasePolicy.CanRaidBase(profile, Catalog, "wolfman", "trader"));
        }

        [Fact]
        public void AtPeaceNobodyRaidsAnybody()
        {
            var profile = Campaign();
            var all = FactionStandingPolicy.All.Select(f => f.FactionId).ToList();
            foreach (var a in all)
                foreach (var b in all.Where(o => string.CompareOrdinal(a, o) < 0))
                    MakePeace(profile, a, b);
            Assert.DoesNotContain(Versions(profile), v => v.Lines.Any(IsRaid));
        }

        [Fact]
        public void AFriendWithARadioCallsBeforeTheAttackComes()
        {
            // Too distant to ask, or nothing to ask with.
            Assert.DoesNotContain(Versions(Campaign(1)), v => v.Lines.Any(l => l.StartsWith("RADIO: ")));
            var deaf = Campaign();
            FactionStandingPolicy.Adjust(deaf, "trader", 5);
            Assert.DoesNotContain(Versions(deaf), v => v.Lines.Any(l => l.StartsWith("RADIO: ")));

            var friend = Campaign(1);
            FactionStandingPolicy.Adjust(friend, "trader", 5);
            var called = Versions(friend).Where(v => v.Lines.Contains("RADIO: COURIERS")).ToList();
            Assert.NotEmpty(called);
            foreach (var (profile, lines) in called)
            {
                Assert.DoesNotContain(lines, IsRaid);
                var call = Assert.Single(profile.War.Calls);
                Assert.Equal((RadioCallKind.Defend, "trader", "wolfman", "base_trader", DiplomacyPolicy.DefendRaids), (call.Kind, call.FactionId, call.Enemy, call.SectorId, call.RaidsLeft));
                Assert.True(call.Credits > 0 && call.Id.Length > 0);
                Assert.Null(DiplomacyPolicy.AcceptRefusal(profile, call.Id));
                Assert.Equal(0, BasePolicy.StateOf(profile.War, "trader").HitFor);
            }
            // The rival is the only one it can happen with, and it never comes to the depot unannounced.
            Assert.DoesNotContain(Versions(friend), v => v.Lines.Any(l => l.StartsWith("COURIER DEPOT ") && l.Contains("THE PACK -")));

            // With a truce he would have to break his word.
            MakePeace(friend, DiplomacyPolicy.Player, "wolfman");
            Assert.DoesNotContain(Versions(friend), v => v.Lines.Any(l => l.StartsWith("RADIO: ")));
        }

        [Fact]
        public void AnOffensivePressesOneSectorAndEnds()
        {
            int started = 0, took = 0;
            foreach (var (profile, first) in Versions(Campaign(), 200))
            {
                var lines = first;
                var push = WarPolicy.OffensiveOf(profile.War);
                Assert.Equal(push != null, lines.Any(l => l.StartsWith("OFFENSIVE: ")));
                if (push == null)
                    continue;
                started++;
                string who = push.FactionId, where = push.SectorId;
                Assert.Contains("OFFENSIVE: " + WarPolicy.NameOf(who) + ", " + WarPolicy.SectorName(Catalog, where) + ", 5 RAIDS", lines);
                Assert.True(profile.War.Areas.Count(a => a.SectorId == where && a.Holder != who) >= 2);
                for (var r = 1; r <= WarPolicy.OffensiveRaids; r++)
                {
                    var takenBefore = push.Taken;
                    lines = Pass(profile, "r" + r);
                    push = profile.War.Offensive;
                    Assert.Equal(who, push.FactionId);
                    Assert.True(push.RaidsLeft == WarPolicy.OffensiveRaids - r || push.RaidsLeft == 0);
                    Assert.True(push.Taken >= takenBefore);
                    if (push.RaidsLeft == 0)
                        break;
                    Assert.DoesNotContain(lines, l => l.StartsWith("OFFENSIVE"));
                    // A base that held out can end a front, and lost ground can fall to a third side.
                    if (!lines.Any(IsRaid) && !profile.War.Areas.Any(a => a.SectorId == where && a.Taken))
                        Assert.True(profile.War.Areas.Any(a => a.SectorId == where && a.Rival == who), who + " " + where + "\n" + string.Join("\n", lines) + "\n" + string.Join("\n", profile.War.Areas.Where(a => a.SectorId == where).Select(a => a.LandmarkId + " " + a.Holder + " " + a.Hold + " " + a.Rival + " " + a.Delta)));
                }
                Assert.Single(lines, l => l.StartsWith("OFFENSIVE OVER: " + WarPolicy.NameOf(who) + ", "));
                Assert.Null(WarPolicy.OffensiveOf(profile.War));
                took += push.Taken > 0 ? 1 : 0;
                // The next one is another's.
                for (var i = 0; i < 30 && WarPolicy.OffensiveOf(profile.War) == null; i++)
                    Pass(profile, "n" + i);
                Assert.True(WarPolicy.OffensiveOf(profile.War) == null || WarPolicy.OffensiveOf(profile.War).FactionId != who);
            }
            Assert.InRange(started, 20, 60);
            Assert.True(took * 2 > started, took + "/" + started);
        }

        [Fact]
        public void AnOffensiveEndsWithoutMenOrEnemies()
        {
            CampaignProfile Pushing()
            {
                var p = Campaign();
                p.War.Offensive = new WarOffensive { FactionId = "wolfman", SectorId = "dry_meadow", RaidsLeft = 4, Taken = 1 };
                return p;
            }

            var weak = Pushing();
            foreach (var man in weak.Population.People.Where(p => p.FactionId == "wolfman").Skip(8))
                man.WoundedFor = 2;
            Assert.Contains("OFFENSIVE OVER: THE PACK, DRY MEADOW, 1 AREA TAKEN", Pass(weak, "a"));

            var peace = Pushing();
            foreach (var side in new[] { "trader", "piotrek", "the_three" })
                MakePeace(peace, "wolfman", side);
            foreach (var area in peace.War.Areas.Where(a => a.SectorId == "dry_meadow"))
                (area.Holder, area.Rival) = ("trader", "");
            Assert.Contains(Pass(peace, "a"), l => l.StartsWith("OFFENSIVE OVER: THE PACK, DRY MEADOW, "));

            // A sector or a faction that is gone from the files does no harm.
            var broken = Pushing();
            broken.War.Offensive.SectorId = "nowhere";
            Assert.Contains(Pass(broken, "a"), l => l.StartsWith("OFFENSIVE OVER: THE PACK, "));
            broken = Pushing();
            broken.War.Offensive.FactionId = "nobody";
            Assert.Null(WarPolicy.OffensiveOf(broken.War));
            Pass(broken, "a");
        }

        [Fact]
        public void WithoutTimeNothingHappens()
        {
            var profile = Campaign();
            profile.War.Offensive = new WarOffensive { FactionId = "wolfman", SectorId = "dry_meadow", RaidsLeft = 4 };
            profile.War.Areas[1].ContestedFor = 3;
            (profile.War.Areas[1].Holder, profile.War.Areas[1].Rival, profile.War.Areas[1].Hold) = ("trader", "wolfman", 30);
            for (var i = 0; i < 50; i++)
                Assert.Empty(Pass(profile, "x" + i, false));
            Assert.Equal((4, 3), (profile.War.Offensive.RaidsLeft, profile.War.Areas[1].ContestedFor));
        }

        [Fact]
        public void ALongFightIsDecided()
        {
            Assert.Equal(1.0, WarPolicy.LongFightFactor(0));
            Assert.Equal(1.0, WarPolicy.LongFightFactor(WarPolicy.LongFight));
            Assert.Equal(1.3, WarPolicy.LongFightFactor(WarPolicy.LongFight + 2), 3);
            Assert.Equal(2.5, WarPolicy.LongFightFactor(500), 3);

            foreach (var (profile, _) in Versions(Campaign(), 60))
                foreach (var area in profile.War.Areas)
                    Assert.Equal(!area.Taken && WarPolicy.IsContested(area.Holder, area.Hold, area.Rival) ? 1 : 0, area.ContestedFor);
        }

        [Fact]
        public void QuietGroundIsNotUnassailable()
        {
            var profile = Campaign();
            foreach (var area in profile.War.Areas)
                (area.Hold, area.Rival) = (area.Holder.Length > 0 ? 74 : 0, "");
            var firm = profile.War.Areas.First(a => a.Holder == "trader" && a.SectorId == "dry_meadow" && !IsBase(a));
            firm.Hold = 97;
            var grown = 0;
            foreach (var (after, _) in Versions(profile, 100).Where(v => !v.Lines.Any(IsRaid)))
                foreach (var area in after.War.Areas.Where(a => a.Delta > 0 && a.Holder != WarPolicy.Mutants && !IsBase(a)))
                {
                    grown++;
                    Assert.NotEqual(firm.LandmarkId, area.LandmarkId);
                    Assert.True(area.Hold <= (FactionStandingPolicy.Find(area.Holder).HomeSectorId == area.SectorId ? WarPolicy.QuietHoldAtHome : WarPolicy.QuietHoldAbroad), area.LandmarkId + " " + area.Hold);
                }
            Assert.True(grown > 100);

            bool IsBase(WarArea area) => Catalog.FindRaid(area.SectorId).Territory.Find(t => t.LandmarkId == area.LandmarkId).IsBase;
        }

        [Fact]
        public void TheWarIsSavedAndOldCampaignsGetIt()
        {
            var profile = Campaign();
            profile.War.Offensive = new WarOffensive { FactionId = "wolfman", SectorId = "dry_meadow", RaidsLeft = 4, Taken = 2 };
            profile.War.Areas[3].ContestedFor = 7;
            var copy = profile.Clone();
            copy.War.Offensive.Taken = 3;
            Assert.Equal(2, profile.War.Offensive.Taken);
            var loaded = JsonConvert.DeserializeObject<CampaignProfile>(JsonConvert.SerializeObject(profile));
            WarPolicy.EnsureInitialized(loaded, Catalog);
            Assert.Equal(("wolfman", "dry_meadow", 4, 2), (loaded.War.Offensive.FactionId, loaded.War.Offensive.SectorId, loaded.War.Offensive.RaidsLeft, loaded.War.Offensive.Taken));
            Assert.Equal(7, loaded.War.Areas[3].ContestedFor);

            var json = JsonConvert.SerializeObject(Campaign()).Replace("\"Offensive\":null,", "").Replace("\"ContestedFor\":0,", "");
            Assert.DoesNotContain("ContestedFor", json);
            var old = JsonConvert.DeserializeObject<CampaignProfile>(json);
            Assert.Null(old.War.Offensive);
            Assert.NotEmpty(Enumerable.Range(0, 5).SelectMany(i => Pass(old, "o" + i)));
        }
    }
}
