using System;
using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Contracts;
using DarkwoodExtraction.Domain.Economy;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Domain.Services;
using DarkwoodExtraction.Plugin.Runtime;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Presentation
{
    /// <summary>The radio desk: the four factions, what can be settled with each, who holds what, who can be called and how the hideout stands.</summary>
    internal sealed class RadioPanel : PaperPanel
    {
        private const int Diplomacy = 0;
        private const int Areas = 1;
        private const int Calls = 2;
        /// <summary>Where the scrolled part of both pages begins.</summary>
        private const float Top = 194f;
        private const float NextLine = 36f;
        private const float Gap = 20f;
        private static readonly float[] Steps = { 2f, 1.875f, 1.75f };
        private static readonly string[] TabNames = { "DIPLOMACY", "AREAS", "CALLS", "MERCHANTS", "BASE" };

        private DiplomacyService _service;
        private CampaignProfile _profile;
        private string _faction = "trader";
        private string _sector = string.Empty;
        private string _landmark = string.Empty;
        /// <summary>The player picked the area himself.</summary>
        private bool _picked;
        private bool _leaveAsked;
        private int _tab;
        /// <summary>The page that is being written on.</summary>
        private Leaf _leaf;

        /// <summary>A page, or the part of it that scrolls. Takes places of the whole sheet.</summary>
        private sealed class Leaf
        {
            internal RectTransform On;
            internal float X;
            internal float Y;
            internal float Left;
            internal float Right;
        }

        /// <summary>A piece of writing. With an action it is underlined and can be clicked.</summary>
        private sealed class Word
        {
            internal string Text;
            internal Color Ink = Paper.Ink;
            internal string Name;
            internal Action Do;
        }

        internal RadioPanel(Transform parent, Action onClose)
            : base(parent, "Radio", onClose)
        {
        }

        protected override string FirstName
        {
            get { return "Faction" + _faction; }
        }

        internal void Show()
        {
            SetStatus(string.Empty, true);
            _leaveAsked = false;
            _tab = Diplomacy;
            Open();
            Refresh();
        }

        internal void Hide()
        {
            Close();
        }

        internal void RefreshIfOpen()
        {
            if (IsVisible)
                Refresh();
        }

        private void Refresh()
        {
            _service = PluginServices.Diplomacy;
            _profile = _service?.Prepare(PluginServices.Coordinator?.CurrentProfile);
            if (_profile == null)
                return;
            if (!_picked || FindTarget() == null)
                Suggest();
            Redraw();
        }

        private WarArea FindTarget()
        {
            return _profile.War.Areas.Find(a => a.SectorId == _sector && a.LandmarkId == _landmark);
        }

        /// <summary>Until the player picks one: the first area this faction could be sent to.</summary>
        private void Suggest()
        {
            _picked = false;
            WarArea first = _profile.War.Areas.Find(a => _service.Refusal(_profile, RadioAction.Attack, _faction, a.SectorId, a.LandmarkId) == null)
                ?? _profile.War.Areas.Find(a => a.Holder != _faction);
            _sector = first?.SectorId ?? string.Empty;
            _landmark = first?.LandmarkId ?? string.Empty;
        }

        // ---- Pages ----

        protected override void DrawSheets()
        {
            Paper.OpenBook(Sheets, Paper.Spread);
        }

        protected override void Draw()
        {
            Paper.Tabs(Under, 1648f, 84f, TabNames, _tab, Turn);
            DrawFactions();
            switch (_tab)
            {
                case Diplomacy: DrawDiplomacy(); break;
                case Areas: DrawAreas(); break;
                case Calls: DrawCalls(); break;
                case 3: DrawMerchants(); break;
                default: DrawHideout(); break;
            }
        }

        private void Turn(int tab)
        {
            _tab = tab;
            _leaveAsked = false;
            Redraw();
        }

        private int Level
        {
            get { return _profile.Upgrades?.FieldRadioLevel ?? 0; }
        }

        // ---- Writing ----

        private static Word Ink(string text)
        {
            return new Word { Text = text };
        }

        private static Word Grey(string text)
        {
            return new Word { Text = text, Ink = Paper.Grey };
        }

        private static Word Red(string text)
        {
            return new Word { Text = text, Ink = Paper.Red };
        }

        /// <summary>Red carries out what it says, ink chooses.</summary>
        private static Word Link(string name, string text, Action action, bool isChoice = false)
        {
            return new Word { Text = text, Name = name, Do = action, Ink = isChoice ? Paper.Ink : Paper.Red };
        }

        /// <summary>Grey and without a line while it is refused. The reason stands beside it.</summary>
        private static Word Verb(string name, string text, string refusal, Action action)
        {
            return refusal == null ? Link(name, text, action) : Grey(text);
        }

        private float Put(Word word, float x, float y, Side side, float size)
        {
            float width = Writing.WidthOf(word.Text, size), left = x - width * (int)side / 2f;
            if (word.Do != null)
            {
                InkButton zone = Paper.Zone(_leaf.On, word.Name, left - _leaf.X - 10f, y - _leaf.Y - 33f, width + 20f, 44f, left - _leaf.X, y - _leaf.Y + 11f, width, word.Do);
                Paper.Underline(zone.transform, 10f, 40f, width, word.Ink);
            }

            Paper.Write(_leaf.On, left - _leaf.X, y - _leaf.Y, word.Text, size, word.Ink, Side.Left);
            return width;
        }

        /// <summary>One line, what belongs to it at the right end. What does not fit goes on below. The y of the last line.</summary>
        private float Line(float y, Word left, Word right = null, float from = 0f)
        {
            from = from > 0f ? from : _leaf.Left;
            float room = _leaf.Right - from;
            foreach (float size in Steps)
            {
                float width = Writing.WidthOf(left.Text, size) + (right != null && right.Text.Length > 0 ? Gap + Writing.WidthOf(right.Text, size) : 0f);
                if (width > room)
                    continue;
                Put(left, from, y, Side.Left, size);
                if (right != null && right.Text.Length > 0)
                    Put(right, _leaf.Right, y, Side.Right, size);
                return y;
            }

            y = Lines(y, left, from, Side.Left);
            return right == null || right.Text.Length == 0 ? y : Lines(y + NextLine, right, from, Side.Right);
        }

        private float Lines(float y, Word word, float from, Side side)
        {
            float room = _leaf.Right - from;
            float size = Array.Find(Steps, one => Writing.WidthOf(word.Text, one) <= room);
            List<string> parts = size > 0f ? new List<string> { word.Text } : Paper.Wrap(word.Text, Paper.Body, room);
            size = size > 0f ? size : Paper.Body;
            for (int i = 0; i < parts.Count; i++)
                Put(new Word { Text = parts[i], Ink = word.Ink, Name = word.Name, Do = word.Do }, side == Side.Left ? from : _leaf.Right, y + i * NextLine, side, size);
            return y + (parts.Count - 1) * NextLine;
        }

        private void Rule(float y)
        {
            Paper.Rule(_leaf.On, _leaf.Left - 1f - _leaf.X, y - _leaf.Y, 485f);
        }

        private void Swatch(string side, float x, float y, int width, int height)
        {
            Paper.Swatch(_leaf.On, side, x - _leaf.X, y - _leaf.Y, width, height);
        }

        private void Circle(float x, float y, float width)
        {
            Paper.Ring(_leaf.On, x + width / 2f - _leaf.X, y - 13f - _leaf.Y, width + 40f, 46f, Paper.Red);
        }

        /// <summary>Begins the scrolled part of a page.</summary>
        private void Open(string name, bool isLeft)
        {
            float x = isLeft ? 358f : 1024f;
            _leaf = new Leaf { On = Roll(name, x, Top, isLeft ? 514f : 506f, 802f), X = x, Y = Top, Left = isLeft ? 380f : 1040f, Right = isLeft ? 864f : 1524f };
        }

        /// <summary>Ends it below the last line.</summary>
        private void End(float y)
        {
            Paper.SetHeight(_leaf.On, y + 22f - Top);
        }

        private void Head(string title)
        {
            Paper.Write(Body, 1040f, 166f, title, Paper.Title, Paper.Ink, Side.Left);
            Paper.Write(Body, 1524f, 159f, _profile.Credits + " CR", Paper.Body, Paper.Ink, Side.Right);
            Paper.Rule(Body, 1039f, 184f, 485f);
        }

        // ---- The page of the factions ----

        private void DrawFactions()
        {
            WarState war = _profile.War;
            Paper.Write(Body, 380f, 166f, "FIELD RADIO", Paper.Title, Paper.Ink, Side.Left);
            Paper.Write(Body, 864f, 159f, "DESK LV " + Level, Paper.Body, Paper.Grey, Side.Right);
            Paper.Rule(Body, 379f, 184f, 485f);
            Open("Factions", true);
            Line(230f, Grey("FACTIONS"), Grey("YOUR REPUTATION"));
            float y = 284f;
            foreach (FactionDescriptor faction in FactionStandingPolicy.All)
            {
                string id = faction.FactionId;
                FactionStance stance = FactionStandingPolicy.GetStance(_profile, id);
                bool member = DiplomacyPolicy.IsMember(war, id);
                string name = WarPolicy.NameOf(id);
                float width = Writing.WidthOf(name, Paper.Body);
                List<KeyValuePair<string, string>> more = StateOf(id);
                float height = 106f + more.Count * NextLine;
                Paper.Zone(_leaf.On, "Faction" + id, 365f - _leaf.X, y - 37f - _leaf.Y, 505f, height, 476f - _leaf.X, y + 11f - _leaf.Y, width, () => Pick(id));
                Swatch(id, 375f, y - 32f, 82, 40);
                Put(Ink(name), 476f, y, Side.Left, Paper.Body);
                if (id == _faction)
                    Circle(476f, y, width);
                else
                    Paper.Underline(_leaf.On, 476f - _leaf.X, y + 7f - _leaf.Y, width, Paper.Ink);
                string standing = (member ? "MEMBER" : FactionStandingPolicy.FormatStanceLabel(stance)) + "   " + SovietUiStyle.Signed(FactionStandingPolicy.GetStanding(_profile, id));
                Put(stance == FactionStance.Hostile && !member ? Red(standing) : Ink(standing), 864f, y, Side.Right, Paper.Body);
                Line(y + 48f, Grey("ROSTER  " + PeopleRoster.CountMen(_profile, id) + "/" + PeopleRoster.FactionSize),
                    Grey("AREAS HELD  " + war.Areas.Count(a => a.Holder == id) + "/" + war.Areas.Count), 389f);
                float line = y + 50f;
                foreach (KeyValuePair<string, string> state in more)
                    Line(line += NextLine, Grey(state.Key), Grey(state.Value), 389f);
                y += 116f + more.Count * NextLine;
            }

            End(DrawFirstCall(y - 27f));
        }

        private List<KeyValuePair<string, string>> StateOf(string id)
        {
            WarState war = _profile.War;
            List<Person> friends, enemies;
            PeopleRoster.Known(_profile, id, out friends, out enemies);
            string rival = FactionStandingPolicy.RivalOf(id);
            int truce = DiplomacyPolicy.RaidsOfPeace(war, DiplomacyPolicy.Player, id), ceasefire = DiplomacyPolicy.RaidsOfPeace(war, id, rival), weaker = BasePolicy.WeakerFor(war, id);
            var lines = new List<KeyValuePair<string, string>>();
            Add(truce > 0, "YOUR TRUCE", Raids(truce));
            Add(ceasefire > 0, "CEASEFIRE / " + WarPolicy.NameOf(rival), Raids(ceasefire));
            Add(weaker > 0, "WEAKENED", Raids(weaker));
            WarOffensive offensive = WarPolicy.OffensiveOf(war);
            Add(offensive != null && offensive.FactionId == id, "OFFENSIVE / " + WarPolicy.SectorName(PluginServices.Catalog, offensive?.SectorId), Raids(offensive?.RaidsLeft ?? 0));
            Add(war.Orders.Any(o => o.FactionId == id), "ATTACK ORDERED", string.Empty);
            Add(friends.Count > 0, "FRIENDS", friends.Count.ToString());
            Add(enemies.Count > 0, "ENEMIES", enemies.Count.ToString());
            return lines;

            void Add(bool shown, string label, string value)
            {
                if (shown)
                    lines.Add(new KeyValuePair<string, string>(label, value));
            }
        }

        private float DrawFirstCall(float rule)
        {
            Rule(rule);
            float down = rule - 721f;
            List<RadioCall> calls = DiplomacyPolicy.OpenCalls(_profile.War);
            RadioCall first = calls.Find(c => c.Accepted) ?? calls.FirstOrDefault();
            if (first == null)
            {
                Paper.Write(_leaf.On, 380f - _leaf.X, 789f + down - _leaf.Y, "INCOMING CALLS", Paper.Title, Paper.Ink, Side.Left);
                if (_tab != Calls)
                    Line(858f + down, Grey(NoCalls()));
                return 858f + down;
            }

            Paper.Write(_leaf.On, 380f - _leaf.X, 779f + down - _leaf.Y, "CALLS", Paper.Title, Paper.Ink, Side.Left);
            Put(Link("AllCalls", "VIEW ALL  " + calls.Count, () => Turn(Calls)), 860f, 775f + down, Side.Right, Paper.Body);
            if (first.Kind == RadioCallKind.Supply)
                Paper.Item(_leaf.On, first.TypeId, 419f - _leaf.X, 856f + down - _leaf.Y, 84f);
            else
                Swatch(first.FactionId, 375f, 822f + down, 82, 40);
            float y = Line(843f + down, Ink(WarPolicy.NameOf(first.FactionId)), Red(Raids(first.RaidsLeft) + " LEFT"), 478f);
            string task = TaskOf(first), place = PlaceOf(first);
            if (first.Kind == RadioCallKind.Supply)
                task += "  " + DiplomacyPolicy.CountOwned(_profile, first, PluginServices.Catalog) + "/" + first.Amount;
            else if (first.Kind == RadioCallKind.Kill)
                task += "  " + first.Done + "/" + first.Amount;
            y = Line(y + 47f, Ink(task), null, 478f);
            if (place.Length > 0)
                y = Line(y + 38f, Grey(place), null, 478f);
            return Line(y + (place.Length > 0 ? 38f : 47f), Grey(first.Accepted ? "ACCEPTED" : "NEW OFFER"), null, 478f);
        }

        private string NoCalls()
        {
            return Level < 1 ? "NEEDS DESK LV 1" : "NO OPEN CALLS";
        }

        private static string Raids(int count)
        {
            return count + (count == 1 ? " RAID" : " RAIDS");
        }

        // ---- Diplomacy ----

        private void DrawDiplomacy()
        {
            Head(WarPolicy.NameOf(_faction));
            Open("Diplomacy", false);
            float y;
            if (Level < DiplomacyPolicy.BrokerRadioLevel)
            {
                if (Level < 1)
                {
                    Line(239f, Grey("LOCKED"), Grey("NEEDS DESK LV 1"));
                    Line(294f, Ink("TRUCE WITH YOU"), Ink(DiplomacyPolicy.TruceCredits(_profile, _faction) + " CR / " + Raids(DiplomacyPolicy.TruceRaids)));
                    Line(341f, Ink("SEND SUPPLIES"), Ink(DiplomacyPolicy.SupplyCredits + " CR / REP +1"));
                    y = DiplomacyPolicy.IsMember(_profile.War, _faction) ? DrawBelonging(388f)
                        : Line(388f, Ink("JOIN " + WarPolicy.NameOf(_faction)), Ink("REP " + SovietUiStyle.Signed(DiplomacyPolicy.JoinStanding) + " REQUIRED"));
                }
                else
                {
                    Line(239f, Grey("AGREEMENTS"));
                    y = DrawTruce(286f, true);
                    y = DrawSupplies(Mathf.Max(367f, y + 45f), true);
                    y = DrawBelonging(Mathf.Max(448f, y + 45f)) - 6f;
                }

                y = DrawLocked(y + 30f);
            }
            else
            {
                y = DrawOrder() + 23f;
                Rule(y);
                y = DrawTruce(y + 49f, false);
                y = DrawSupplies(y + 48f, false);
                y = DrawCeasefire(y + 48f) + 22f;
                Rule(y);
                y = DrawBelonging(y + 46f);
            }

            DrawTravel(Mathf.Max(915f, y + 24f));
        }

        /// <summary>What a better desk brings, and the target that can be chosen without it.</summary>
        private float DrawLocked(float y)
        {
            int cost = DiplomacyPolicy.AttackCost(_profile, _faction);
            Rule(y);
            Line(y + 52f, Grey("LOCKED"), Grey("NEEDS DESK LV " + DiplomacyPolicy.BrokerRadioLevel));
            Line(y + 108f, Ink("CEASEFIRE"), Ink(WarPolicy.NameOf(FactionStandingPolicy.RivalOf(_faction)) + " / " + Raids(DiplomacyPolicy.CeasefireRaids)));
            Line(y + 151f, Grey(string.Empty), Grey(DiplomacyPolicy.CeasefireCredits + " CR"));
            y += 175f;
            Rule(y);
            bool trusted = FactionStandingPolicy.IsFriendly(_profile, _faction) || DiplomacyPolicy.IsMember(_profile.War, _faction);
            y = Line(y + 51f, Ink("ATTACK BY " + WarPolicy.NameOf(_faction)), Grey(cost > 0 ? cost + " CR" : "FREE"));
            y = Line(y + 46f, Grey("AFTER NEXT RAID"), Grey(trusted ? string.Empty : "REP " + SovietUiStyle.Signed(FactionStandingPolicy.FriendlyThreshold) + " REQUIRED"));
            return DrawTarget(y + 60f, 49f, 47f) + 45f;
        }

        /// <summary>What the attack goes against. Who is there says nothing about how he stands to the player.</summary>
        private float DrawTarget(float y, float toName, float toHolder)
        {
            WarArea target = FindTarget();
            if (target == null)
                return Line(y, Link("Target", "CHOOSE TARGET", () => Turn(Areas)));
            Line(y, Grey(_picked ? "TARGET" : "SUGGESTED TARGET"), Link("Target", "CHANGE", () => Turn(Areas)));
            y += toName;
            Paper.MapIcon(_leaf.On, target.LandmarkId, 1088f - _leaf.X, y + 11f - _leaf.Y, 3f);
            string place = NameOf(target.SectorId, target.LandmarkId), sector = SectorOf(target.SectorId);
            if (Writing.WidthOf(place + " / " + sector, 1.75f) <= 372f)
            {
                y = Line(y, Ink(place + " / " + sector), null, 1152f);
            }
            else
            {
                y = Line(y, Ink(place), null, 1152f);
                y = Line(y + NextLine, Ink(sector), null, 1152f);
            }

            return Line(y + toHolder, Grey(HolderOf(target)), null, 1152f);
        }

        private float DrawOrder()
        {
            WarState war = _profile.War;
            WarArea target = FindTarget();
            bool member = DiplomacyPolicy.IsMember(war, _faction);
            RaidDefinition stormed = target != null && member && target.Holder != _faction ? DiplomacyPolicy.FindStormed(PluginServices.Catalog, target) : null;
            WarOrder order = war.Orders.Find(o => o.FactionId == _faction);
            string refusal = Short(_service.Refusal(_profile, RadioAction.Attack, _faction, _sector, _landmark));
            float y = stormed != null ? Line(238f, Ink("STORM " + stormed.DisplayName), Grey("JOB")) : Line(238f, Ink("ATTACK ORDER"), Grey("AFTER NEXT RAID"));
            y = Line(y + 47f, Grey(stormed != null ? "WITH" : "ATTACKER"), Ink(WarPolicy.NameOf(_faction)));
            y = DrawTarget(y + 47f, 52f, 44f) + 58f;
            Action send = () => Try(RadioAction.Attack, null);
            if (stormed != null)
                return Line(y, Verb("Attack", "START JOB", refusal, send), refusal == null ? Ink(Raids(DiplomacyPolicy.CallRaids)) : Grey(refusal));
            if (order != null)
                return Line(y, Ink("ORDERED"), Ink(NameOf(order.SectorId, order.LandmarkId) + " / " + SectorOf(order.SectorId)));
            int cost = DiplomacyPolicy.AttackCost(_profile, _faction);
            return Line(y, Verb("Attack", "ORDER ATTACK", refusal, send), refusal == null ? Ink(cost > 0 ? cost + " CR" : "FREE") : Grey(refusal));
        }

        private float DrawTruce(float y, bool always)
        {
            return Offer(y, RadioAction.Truce, "TRUCE WITH YOU", DiplomacyPolicy.TruceCredits(_profile, _faction) + " CR", Raids(DiplomacyPolicy.TruceRaids) + " / ENDS ON KILL", always);
        }

        private float DrawSupplies(float y, bool always)
        {
            bool gains = FactionStandingPolicy.GetStanding(_profile, _faction) < DiplomacyPolicy.SupplyMaxStanding, calms = DiplomacyPolicy.HasEnemies(_profile, _faction);
            string effect = (gains || !calms ? "REP +1 / CAP " + SovietUiStyle.Signed(DiplomacyPolicy.SupplyMaxStanding) : string.Empty) + (gains && calms ? " / " : string.Empty)
                + (calms ? "GRUDGES -" + Raids(DiplomacyPolicy.SupplyGrudge) : string.Empty);
            return Offer(y, RadioAction.Supplies, "SEND SUPPLIES", DiplomacyPolicy.SupplyCredits + " CR", effect, always);
        }

        private float DrawCeasefire(float y)
        {
            string rival = FactionStandingPolicy.RivalOf(_faction);
            y = Offer(y, RadioAction.Ceasefire, "CEASEFIRE", DiplomacyPolicy.CeasefireCredits + " CR", string.Empty, false);
            return Line(y + 44f, Grey(WarPolicy.NameOf(_faction) + " / " + WarPolicy.NameOf(rival) + "   " + Raids(DiplomacyPolicy.CeasefireRaids)));
        }

        private float Offer(float y, RadioAction action, string label, string price, string effect, bool always)
        {
            string refusal = Short(_service.Refusal(_profile, action, _faction, _sector, _landmark), action);
            y = Line(y, Verb("Do" + (int)action, label, refusal, () => Try(action, null)), refusal == null ? Ink(price) : Grey(refusal));
            return effect.Length > 0 && (always || refusal == null) ? Line(y + NextLine, Grey(effect)) : y;
        }

        /// <summary>To join them, or what it is to be one of them.</summary>
        private float DrawBelonging(float y)
        {
            WarState war = _profile.War;
            string name = WarPolicy.NameOf(_faction), rival = FactionStandingPolicy.RivalOf(_faction);
            if (DiplomacyPolicy.IsMember(war, _faction))
            {
                int next = DiplomacyPolicy.NextRankAt(war);
                y = Line(y, Ink(DiplomacyPolicy.RankName(war)), Ink(next > 0 ? "SERVICE " + war.Service + "/" + next : "MAX RANK"));
                y = Line(y + 41f, Grey("RAID ESCORT " + DiplomacyPolicy.EscortSize(war)), Grey("SIEGE HELP " + DiplomacyPolicy.SiegeHelpSize(war)));
                y = Line(y + 39f, Grey("JOB PAY +40%"), Grey("+" + DiplomacyPolicy.Share(war) + " CR / RAID"));
                if (DiplomacyPolicy.IsOfficer(war))
                    y = Line(y + 39f, Grey("ARMORY / STORM BASE"));
                string refusal = Short(_service.Refusal(_profile, RadioAction.Leave, _faction));
                return Line(y + 45f, Verb("Do3", (_leaveAsked ? "CONFIRM LEAVE" : "LEAVE " + name), refusal, () => Try(RadioAction.Leave, null)),
                    refusal == null ? Ink("REP -" + DiplomacyPolicy.LeavePenalty) : Grey(refusal));
            }

            string no = Short(_service.Refusal(_profile, RadioAction.Join, _faction));
            y = Line(y, Verb("Do3", "JOIN " + name, no, () => Try(RadioAction.Join, null)), no == null ? Ink("JOB PAY +40%") : Grey(no));
            int calls = DiplomacyPolicy.OpenCalls(war).Count(c => c.FactionId == rival || c.Enemy == _faction);
            var costs = new List<string> { "RANKS" };
            if (FactionStandingPolicy.GetStanding(_profile, rival) > DiplomacyPolicy.JoinRivalStanding)
                costs.Add(WarPolicy.NameOf(rival) + " REP TO " + DiplomacyPolicy.JoinRivalStanding);
            if (DiplomacyPolicy.HasTruce(war, rival))
                costs.Add("ENDS " + WarPolicy.NameOf(rival) + " TRUCE");
            if (calls > 0)
                costs.Add("ENDS " + calls + (calls == 1 ? " CALL" : " CALLS"));
            return Line(y + NextLine, Grey(string.Join(" / ", costs.ToArray())));
        }

        private void DrawTravel(float rule)
        {
            RaidDefinition home = PluginServices.Catalog?.FindBaseOf(_faction);
            if (home == null)
            {
                End(rule - 24f);
                return;
            }

            Rule(rule);
            bool open = SectorUnlockPolicy.IsUnlocked(_profile, home);
            float y = Line(rule + (open ? 50f : 38f), Verb("Travel", "PLAN RAID / " + home.DisplayName, open ? null : string.Empty, () => Travel(home)));
            if (!open)
                y = Line(y + 34f, Grey(SectorUnlockPolicy.FormatRequirement(_profile, home, PluginServices.Catalog)));
            End(y);
        }

        /// <summary>A refusal of the service, as short as it goes.</summary>
        private string Short(string refusal, RadioAction action = RadioAction.Attack)
        {
            if (refusal == null)
                return null;
            if (action == RadioAction.Ceasefire && refusal.StartsWith("BOTH SIDES", StringComparison.Ordinal))
            {
                string rival = FactionStandingPolicy.RivalOf(_faction);
                bool own = FactionStandingPolicy.GetFieldStanding(_profile, _faction) < 0, other = FactionStandingPolicy.GetFieldStanding(_profile, rival) < 0;
                return own && other ? "BOTH HOSTILE" : WarPolicy.NameOf(own ? _faction : rival) + " HOSTILE";
            }

            if (refusal.StartsWith("REP ", StringComparison.Ordinal) && refusal.EndsWith(" MAX", StringComparison.Ordinal))
                return "SUPPLY CAP " + SovietUiStyle.Signed(DiplomacyPolicy.SupplyMaxStanding);
            int needed;
            return refusal.StartsWith("NEEDS REP ", StringComparison.Ordinal) && int.TryParse(refusal.Substring(10), out needed) ? "NEEDS REP " + SovietUiStyle.Signed(needed) : refusal;
        }

        // ---- Areas ----

        private static string SectorOf(string sectorId)
        {
            return (PluginServices.Catalog.FindRaid(sectorId)?.DisplayName ?? sectorId).ToUpperInvariant();
        }

        private static RaidAreaConfig ConfigOf(string sectorId, string landmarkId)
        {
            return PluginServices.Catalog.FindRaid(sectorId)?.Territory.Find(a => a.LandmarkId == landmarkId);
        }

        private static string NameOf(string sectorId, string landmarkId)
        {
            return (ConfigOf(sectorId, landmarkId)?.DisplayName ?? landmarkId).ToUpperInvariant();
        }

        private static string HolderOf(WarArea area)
        {
            return area.Holder.Length == 0 ? "UNCLAIMED" : WarPolicy.NameOf(area.Holder) + " CONTROL " + area.Hold + "%";
        }

        private void DrawAreas()
        {
            Head("AREAS");
            Open("Areas", false);
            Line(238f, Ink("ATTACK TARGET"), Ink("FOR " + WarPolicy.NameOf(_faction)));
            float y = 300f;
            string sector = null;
            foreach (WarArea area in _profile.War.Areas)
            {
                string sectorId = area.SectorId, landmarkId = area.LandmarkId;
                if (sectorId != sector)
                {
                    if (sector != null)
                    {
                        Rule(y - 34f);
                        y += 8f;
                    }

                    sector = sectorId;
                    Paper.WriteFit(_leaf.On, 1040f - _leaf.X, y - _leaf.Y, SectorOf(sectorId), 2.5f, Paper.Ink, Side.Left, 484f);
                    Rule(y + 19f);
                    y += 71f;
                }

                string name = NameOf(sectorId, landmarkId) + (ConfigOf(sectorId, landmarkId)?.IsBase == true ? " / HOME" : string.Empty);
                float size = Array.Find(Steps, one => Writing.WidthOf(name, one) <= 378f), width;
                size = size > 0f ? size : 378f / Writing.WidthOf(name, 1f);
                width = Writing.WidthOf(name, size);
                float zoneTop = y - 36f;
                Swatch(area.Holder, 1039f, y - 18f, 85, 45);
                Paper.MapIcon(_leaf.On, landmarkId, 1082f - _leaf.X, y + 4f - _leaf.Y, 2f);
                Paper.Write(_leaf.On, 1146f - _leaf.X, y - _leaf.Y, name, size, Paper.Ink, Side.Left);
                if (_picked && area == FindTarget())
                    Circle(1146f, y, width);
                else
                    Paper.Underline(_leaf.On, 1146f - _leaf.X, y + 7f - _leaf.Y, width, Paper.Ink);
                float line = Line(y + 41f, Grey(HolderOf(area)), null, 1146f);
                if (area.Taken || area.Delta != 0)
                    line = Line(line + NextLine, area.Taken ? Red("NEW") : Grey("HOLD CHANGE " + SovietUiStyle.Signed(area.Delta) + (Math.Abs(area.Delta) == 1 ? " POINT" : " POINTS")), null, 1146f);
                if (WarPolicy.IsContested(area.Holder, area.Hold, area.Rival))
                    line = Line(line + NextLine, Red("CONTESTED BY " + WarPolicy.NameOf(area.Rival)), null, 1146f);
                Paper.Zone(_leaf.On, "Area" + sectorId + landmarkId, 1032f - _leaf.X, zoneTop - _leaf.Y, 492f, line + 19f - zoneTop, 1146f - _leaf.X, y + 11f - _leaf.Y, width, () =>
                {
                    _sector = sectorId;
                    _landmark = landmarkId;
                    _picked = true;
                    Turn(Diplomacy);
                });
                y = line + 59f;
            }

            End(y - 59f);
        }

        // ---- Calls ----

        private static string TaskOf(RadioCall call)
        {
            string enemy = WarPolicy.NameOf(call.Enemy), home = SectorOf(call.SectorId);
            switch (call.Kind)
            {
                case RadioCallKind.Kill: return "KILL " + enemy;
                case RadioCallKind.Burn: return "BURN " + enemy + " OUTPOST";
                case RadioCallKind.Supply: return "DELIVER " + (PluginServices.Catalog.FindItem(call.TypeId)?.DisplayName ?? call.TypeId).ToUpperInvariant();
                case RadioCallKind.Chief: return "KILL CHIEF / " + home;
                case RadioCallKind.Defend: return "DEFEND " + home + " / VS " + enemy;
                case RadioCallKind.Storm: return "STORM " + home + " / WITH " + WarPolicy.NameOf(call.FactionId);
                case RadioCallKind.Rescue: return "FREE " + call.PersonName.ToUpperInvariant() + " / " + home;
                default: return "TRUCE WITH YOU / " + Raids(DiplomacyPolicy.TruceRaids);
            }
        }

        private static string PlaceOf(RadioCall call)
        {
            return call.Kind == RadioCallKind.Kill || call.Kind == RadioCallKind.Burn ? NameOf(call.SectorId, call.LandmarkId) + " / " + SectorOf(call.SectorId) : string.Empty;
        }

        private string ProgressOf(RadioCall call)
        {
            switch (call.Kind)
            {
                case RadioCallKind.Truce: return string.Empty;
                case RadioCallKind.Supply: return "OWNED " + DiplomacyPolicy.CountOwned(_profile, call, PluginServices.Catalog) + "/" + call.Amount;
                case RadioCallKind.Kill: return "KILLS " + call.Done + "/" + call.Amount;
                default: return "PROGRESS " + call.Done + "/" + call.Amount;
            }
        }

        private void DrawCalls()
        {
            Head("CALLS");
            Open("Calls", false);
            List<RadioCall> calls = DiplomacyPolicy.OpenCalls(_profile.War);
            if (calls.Count == 0)
                Line(238f, Grey(NoCalls()));
            float y = 238f;
            for (int i = 0; i < calls.Count; i++)
            {
                RadioCall call = calls[i];
                string id = call.Id, place = PlaceOf(call);
                Swatch(call.FactionId, 1038f, y - 33f, 76, 40);
                y = Line(y, Ink(WarPolicy.NameOf(call.FactionId)), Red(Raids(call.RaidsLeft) + " LEFT"), 1130f);
                y = Line(y + 50f, Ink(TaskOf(call)));
                if (place.Length > 0)
                    y = Line(y + 38f, Grey(place));
                bool isFree = call.Kind == RadioCallKind.Truce;
                y = Line(y + (place.Length > 0 ? 38f : 44f), Grey(isFree ? "COST" : "REWARD"), Ink(isFree ? "FREE" : (call.Credits > 0 ? call.Credits + " CR / " : string.Empty) + "REP +" + call.Standing));
                y = Line(y + 44f, Grey(call.Accepted ? "ACCEPTED" : "NEW OFFER"), Ink(ProgressOf(call)));
                bool isDelivery = call.Accepted && call.Kind == RadioCallKind.Supply;
                RadioAction main = isDelivery ? RadioAction.DeliverCall : RadioAction.AcceptCall;
                string refusal = _service.Refusal(_profile, main, id);
                Word verb = call.Accepted && !isDelivery ? Grey(string.Empty) : Verb("Accept" + id, isDelivery ? "DELIVER" : "ACCEPT", refusal, () => Try(main, null, id));
                y = Line(y + 46f, verb, Link("Decline" + id, call.Accepted ? "ABANDON" : "DECLINE", () => Send(RadioAction.DeclineCall, id), true));
                // What is missing for a delivery stands above it already.
                if (refusal != null && verb.Text.Length > 0 && !(isDelivery && refusal.IndexOf('/') > 0))
                    y = Line(y + NextLine, Grey(refusal));
                if (i == calls.Count - 1)
                    break;
                Rule(y + 26f);
                y += 74f;
            }

            End(y);
        }

        // ---- Merchants ----

        private void DrawMerchants()
        {
            Head("MERCHANTS");
            Open("Merchants", false);
            var catalog = PluginServices.Catalog?.Merchants;
            int cost = catalog?.RadioCallInCost ?? 0, fuel = HideoutPower.Cost(_profile, HideoutPower.RadioCost);
            MerchantProfileConfig visiting = QuartermasterPanel.ActiveMerchant(_profile);
            CapacityPlan plan = PluginServices.Upgrades?.ResolveCapacityPlan(_profile);
            string locked = plan == null || !plan.MerchantCallInUnlocked ? "NEEDS DESK LV 2"
                : HideoutPower.PowerRefusal(_profile, fuel) ?? (_profile.Credits < cost ? "NEEDS " + cost + " CR" : null);
            float y = Line(235f, Ink("SUMMON COST"), Ink(cost + " CR / " + fuel + " FUEL"));
            if (locked != null)
                y = Line(y + 41f, Red("SUMMON LOCKED"), Red(locked));
            Rule(y + 21f);
            y += 66f;
            foreach (MerchantProfileConfig merchant in (catalog?.Merchants ?? new List<MerchantProfileConfig>()).Where(m => m != null))
            {
                string id = merchant.MerchantId, name = QuartermasterPanel.MerchantName(merchant);
                bool here = visiting != null && string.Equals(visiting.MerchantId, id, StringComparison.OrdinalIgnoreCase);
                y = Line(y, Ink(name), Grey((merchant.RoleTag ?? string.Empty).ToUpperInvariant()));
                FactionDescriptor faction = FactionStandingPolicy.Find(id);
                y = Line(y + 40f, Ink("TRUST " + MerchantTrustPolicy.GetTrust(_profile, id) + (MerchantTrustPolicy.IsTrusted(_profile, id) ? " / BUY -10%" : string.Empty)),
                    Ink(faction != null ? "FACTION REP " + SovietUiStyle.Signed(FactionStandingPolicy.GetStanding(_profile, faction.FactionId)) : string.Empty));
                y = Line(y + 40f, Grey("PAYS " + QuartermasterPanel.BonusTag(merchant) + "   " + QuartermasterPanel.Specialties(merchant).Replace(", ", " / ")));
                string refusal = locked != null || here ? null : HideoutPower.Refusal(PluginServices.HideoutActions?.QuoteRadioCallIn(_profile, id));
                if (here)
                    y = Line(y + 44f, Ink("VISITING NOW"));
                else if (refusal != null)
                    y = Line(y + 44f, Grey("SUMMON"), Grey(refusal));
                else if (locked == null)
                    y = Line(y + 44f, Link("Summon" + id, "SUMMON", () => Summon(id, name)));
                Rule(y + 23f);
                y += 58f;
            }

            End(y - 35f);
        }

        // ---- Hideout ----

        private void DrawHideout()
        {
            Head("BASE");
            Open("Base", false);
            HideoutState hideout = _profile.Hideout;
            if (hideout == null)
                return;
            var siege = hideout.PendingSiege;
            var audit = HideoutOpeningPolicy.Analyze(PluginServices.Catalog?.Furniture, _profile);
            bool invalid = audit != null && !audit.IsCompliant;
            string heat = SiegeText.Heat(hideout) + "/" + SiegeText.MaxHeat, note = SiegeText.HeatNote(hideout);
            float y = Line(243f, Ink("HEAT"), siege != null || note.Length > 0 ? Red(heat) : Ink(heat));
            if (siege != null)
            {
                string style = AssaultStyle.Of(siege.AttackerFactionId).InSiege.Replace(", ", " / ");
                y = Line(y + 59f, Red(SiegeText.Kind(siege.Kind, siege.AttackerFactionId).ToUpperInvariant()), Red("TIER " + siege.ThreatTier));
                if (style.Length > 0)
                    y = Line(y + 47f, Grey(style));
            }
            else if (note.Length > 0)
            {
                y = Line(y + 47f, Red(note));
            }

            if (invalid)
            {
                y = Line(y + 47f, Red("BASE INVALID"), Ink(ModKeys.Tag(ModKey.Build)));
                y = Line(y + NextLine, Grey(audit.Summary));
            }

            if (siege != null)
                y = Line(y + 61f, invalid ? Grey("DEFEND BASE") : Link("Defend", "DEFEND BASE", Defend));
            Rule(y + 30f);
            y += 85f;
            var walls = PluginServices.Fortifications;
            if (walls != null)
                y = Line(y, Ink("PERIMETER FORTIFIED"), Ink(walls.FortifiedPerimeterCount + "/" + walls.TotalPerimeterCount)) + 49f;
            y = Line(y, Ink("TRAPS ARMED"), Ink((hideout.PlacedTraps ?? new List<HideoutTrapRecord>()).Count(trap => trap != null && trap.Armed && !trap.Triggered) + "/" + HideoutFortificationCatalog.MaxPlacedTraps)) + 49f;
            var barricades = HideoutBuildPolicy.Barricades(PluginServices.Catalog?.Furniture, _profile);
            y = Line(y, Ink("BARRICADES STANDING"), Ink(barricades.FindAll(b => b.Health > 0).Count + "/" + barricades.Count));
            Rule(y + 30f);
            y += 86f;

            float mult = PluginServices.OvenPerks?.ResolveModifiers(_profile).BarricadeHpMultiplier ?? 1f;
            var damaged = new List<KeyValuePair<FixtureBaselineSpec, string>>();
            foreach (FixtureBaselineSpec spec in HideoutFortificationCatalog.GetSpecs(hideout))
            {
                string damage = QuartermasterPanel.DescribeDamage(spec, HideoutFortificationCatalog.ResolveEffective(hideout, spec.FixtureId, mult), mult);
                if (damage.Length > 0)
                    damaged.Add(new KeyValuePair<FixtureBaselineSpec, string>(spec, damage));
            }

            if (damaged.Count == 0)
            {
                End(Line(y, Grey("NO REPAIRS NEEDED")));
                return;
            }

            int wood = HideoutFortificationCatalog.RepairWoodCost, nails = HideoutFortificationCatalog.RepairNailCost;
            y = Line(y, Ink("REPAIR COST"), Ink(wood + " WOOD / " + nails + (nails == 1 ? " NAIL" : " NAILS"))) + 69f;
            for (int i = 0; i < damaged.Count; i++)
            {
                string id = damaged[i].Key.FixtureId, name = damaged[i].Key.DisplayName.ToUpperInvariant();
                string[] parts = damaged[i].Value.Split(new[] { "   " }, StringSplitOptions.RemoveEmptyEntries);
                for (int part = 0; part < parts.Length; part++)
                {
                    string text = parts[part] == "DOOR DESTROYED" ? "DESTROYED" : parts[part].StartsWith("DOOR ", StringComparison.Ordinal) ? "HP " + parts[part].Substring(5) : parts[part];
                    y = Line(part == 0 ? y : y + NextLine, Ink(part == 0 ? name : string.Empty), Red(text));
                }

                string refusal = QuartermasterPanel.RepairRefusal(_profile, id);
                y = Line(y + 49f, Verb("Repair" + id, "REPAIR", refusal, () => Repair(id, name)), Grey(refusal ?? string.Empty));
                if (i == damaged.Count - 1)
                    break;
                Rule(y + 25f);
                y += 78f;
            }

            End(y);
        }

        private void Defend()
        {
            string error;
            if (!SiegeText.TryStartSiege(out error))
                SetStatus(error, false);
        }

        // ---- What can be done ----

        private void Pick(string factionId)
        {
            if (factionId != _faction && !_picked)
                _sector = string.Empty;
            _faction = factionId;
            _leaveAsked = false;
            _tab = _tab == Calls || _tab == Areas || _tab > Calls ? Diplomacy : _tab;
            Refresh();
            FactionDescriptor faction = FactionStandingPolicy.Find(factionId);
            SetStatus(string.Join("   ", new[]
            {
                faction?.ShortName, WarPolicy.StyleOf(factionId), AssaultStyle.Of(factionId).Text, "RIVAL: " + WarPolicy.NameOf(FactionStandingPolicy.RivalOf(factionId))
            }.Where(one => !string.IsNullOrEmpty(one)).ToArray()).Replace('\u2212', '-'), true);
        }

        private void Try(RadioAction action, string refusal, string subject = null)
        {
            if (refusal != null)
            {
                SetStatus(refusal, false);
                return;
            }

            if (action == RadioAction.Leave && !_leaveAsked)
            {
                _leaveAsked = true;
                Redraw();
                return;
            }

            Send(action, subject ?? _faction);
        }

        private void Send(RadioAction action, string subject)
        {
            IRaidCoordinator coordinator = PluginServices.Coordinator;
            if (coordinator == null)
                return;
            _leaveAsked = false;
            string message;
            bool done = coordinator.RequestRadio(action, subject, _sector, _landmark, out message);
            if (done)
                DarkwoodAssetBridge.PlayConfirm();
            Refresh();
            SetStatus(done ? message : string.IsNullOrEmpty(coordinator.LastError) ? "NO SIGNAL" : coordinator.LastError.ToUpperInvariant(), done);
        }

        /// <summary>To the deployment screen, with their base chosen.</summary>
        private static void Travel(RaidDefinition home)
        {
            IRaidCoordinator coordinator = PluginServices.Coordinator;
            if (coordinator == null)
                return;
            coordinator.SelectSector(home.SectorId);
            (PluginServices.Presentation as RaidPresentationController)?.HideRadio();
            coordinator.HandleInteraction(InteractionKind.DeployMap, "radio_travel", coordinator.SessionGenerationId);
        }

        private void Summon(string merchantId, string name)
        {
            IRaidCoordinator coordinator = PluginServices.Coordinator;
            if (coordinator == null)
                return;
            coordinator.RequestCallMerchant(merchantId);
            bool done = string.IsNullOrEmpty(coordinator.LastError);
            if (done)
                DarkwoodAssetBridge.PlayConfirm();
            Refresh();
            SetStatus(done ? name + " ON THE WAY" : coordinator.LastError.ToUpperInvariant(), done);
        }

        private void Repair(string fixtureId, string name)
        {
            IRaidCoordinator coordinator = PluginServices.Coordinator;
            if (coordinator == null)
                return;
            string before = QuartermasterPanel.FixtureState(coordinator.CurrentProfile, fixtureId);
            coordinator.RequestRepairFixture(fixtureId);
            bool done = QuartermasterPanel.FixtureState(coordinator.CurrentProfile, fixtureId) != before;
            if (done)
                DarkwoodAssetBridge.PlayConfirm();
            Refresh();
            SetStatus(done ? name + " REPAIRED" : string.IsNullOrEmpty(coordinator.LastError) ? "REPAIR REFUSED" : coordinator.LastError.ToUpperInvariant(), done);
        }
    }
}
