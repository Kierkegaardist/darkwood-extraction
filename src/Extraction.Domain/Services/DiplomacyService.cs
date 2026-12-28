using System;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Contracts;
using DarkwoodExtraction.Domain.Economy;
using DarkwoodExtraction.Domain.Raids;

namespace DarkwoodExtraction.Domain.Services
{
    public enum RadioAction
    {
        Truce,
        Supplies,
        Ceasefire,
        Attack,
        Join,
        Leave,
        AcceptCall,
        DeclineCall,
        DeliverCall
    }

    /// <summary>Everything the radio desk changes, each saved in one write.</summary>
    public sealed class DiplomacyService
    {
        private readonly ICampaignStore _store;
        private readonly ContentCatalog _catalog;

        public DiplomacyService(ICampaignStore store, ContentCatalog catalog)
        {
            _store = store ?? throw new ArgumentNullException(nameof(store));
            _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        }

        /// <summary>A copy of the campaign that surely has a war, for asking about refusals.</summary>
        public CampaignProfile Prepare(CampaignProfile profile)
        {
            var copy = profile?.Clone();
            WarPolicy.EnsureInitialized(copy, _catalog);
            return copy;
        }

        /// <param name="prepared">From <see cref="Prepare"/>.</param>
        /// <param name="subject">The faction, or for calls the id of the call.</param>
        /// <returns>Null if it may go ahead.</returns>
        public string Refusal(CampaignProfile prepared, RadioAction action, string subject, string sectorId = "", string landmarkId = "")
        {
            if (prepared == null)
                return "NO SIGNAL";
            switch (action)
            {
                case RadioAction.Truce: return DiplomacyPolicy.TruceRefusal(prepared, subject);
                case RadioAction.Supplies: return DiplomacyPolicy.SupplyRefusal(prepared, subject);
                case RadioAction.Ceasefire: return DiplomacyPolicy.CeasefireRefusal(prepared, subject);
                case RadioAction.Attack: return DiplomacyPolicy.AttackRefusal(prepared, _catalog, subject, sectorId, landmarkId);
                case RadioAction.Join: return DiplomacyPolicy.JoinRefusal(prepared, subject);
                case RadioAction.Leave: return DiplomacyPolicy.IsMember(prepared.War, subject) ? Busy(prepared) : "NOT A MEMBER";
                case RadioAction.AcceptCall: return DiplomacyPolicy.AcceptRefusal(prepared, subject);
                case RadioAction.DeclineCall: return Call(prepared, subject) == null ? "NO SIGNAL" : Busy(prepared);
                case RadioAction.DeliverCall:
                    var call = Call(prepared, subject);
                    return call == null ? "NO SIGNAL" : Busy(prepared) ?? (DiplomacyPolicy.CanDeliver(prepared, call, _catalog) ? null
                        : DiplomacyPolicy.CountOwned(prepared, call, _catalog) + "/" + call.Amount);
                default: return "NO SIGNAL";
            }
        }

        public TradeResult Send(RadioAction action, string subject, string sectorId = "", string landmarkId = "")
        {
            var profile = _store.Current;
            if (profile == null)
                return TradeResult.Fail("NO SIGNAL");
            var updated = Prepare(profile);
            var refusal = Refusal(updated, action, subject, sectorId, landmarkId);
            if (refusal != null)
                return ProfileTransaction.Fail(profile, refusal);

            var name = WarPolicy.NameOf(subject);
            string message;
            switch (action)
            {
                case RadioAction.Truce:
                    DiplomacyPolicy.SignTruce(updated, subject);
                    message = "TRUCE, " + name + ": " + DiplomacyPolicy.TruceRaids + " RAIDS";
                    break;
                case RadioAction.Supplies:
                    var before = FactionStandingPolicy.GetStanding(updated, subject);
                    var calmed = DiplomacyPolicy.HasEnemies(updated, subject);
                    DiplomacyPolicy.SendSupplies(updated, subject);
                    var gained = FactionStandingPolicy.GetStanding(updated, subject) - before;
                    message = name + (gained > 0 ? " +" + gained : string.Empty) + (gained > 0 && calmed ? "," : string.Empty)
                        + (calmed ? " ENEMIES \u2212" + DiplomacyPolicy.SupplyGrudge + " RAIDS" : string.Empty);
                    break;
                case RadioAction.Ceasefire:
                    DiplomacyPolicy.BrokerCeasefire(updated, subject);
                    message = "CEASEFIRE, " + name + " / " + WarPolicy.NameOf(FactionStandingPolicy.RivalOf(subject)) + ": " + DiplomacyPolicy.CeasefireRaids + " RAIDS";
                    break;
                case RadioAction.Attack:
                    DiplomacyPolicy.OrderAttack(updated, _catalog, subject, sectorId, landmarkId);
                    var stormed = DiplomacyPolicy.FindStormed(_catalog, updated.War.Areas.Find(a => a.SectorId == sectorId && a.LandmarkId == landmarkId) ?? new WarArea());
                    message = stormed != null ? "JOB: STORM " + stormed.DisplayName : "ATTACK AFTER NEXT RAID, " + name + ": " + WarPolicy.AreaName(_catalog, new WarArea { SectorId = sectorId, LandmarkId = landmarkId });
                    break;
                case RadioAction.Join:
                    DiplomacyPolicy.Join(updated, subject);
                    message = "JOINED: " + name;
                    break;
                case RadioAction.Leave:
                    DiplomacyPolicy.Leave(updated);
                    message = "LEFT: " + name + ", " + -DiplomacyPolicy.LeavePenalty;
                    break;
                case RadioAction.AcceptCall:
                    message = "ACCEPTED: " + DiplomacyPolicy.Describe(Call(updated, subject), _catalog);
                    DiplomacyPolicy.Accept(updated, subject);
                    break;
                case RadioAction.DeclineCall:
                    DiplomacyPolicy.Decline(updated, subject);
                    message = "DECLINED";
                    break;
                default:
                    var call = Call(updated, subject);
                    if (!DiplomacyPolicy.Deliver(updated, subject, _catalog))
                        return ProfileTransaction.Fail(profile, "ITEMS MISSING");
                    message = "DELIVERED: +" + call.Credits + " CR, " + WarPolicy.NameOf(call.FactionId) + " +" + call.Standing;
                    break;
            }
            return ProfileTransaction.Commit(_store, profile, updated, message);
        }

        private static RadioCall Call(CampaignProfile profile, string callId)
        {
            return profile.War?.Calls.Find(c => c.Id == callId);
        }

        private static string Busy(CampaignProfile profile)
        {
            return profile.ActiveRun != null || profile.ActiveSiege != null ? "RAID OR SIEGE UNRESOLVED" : null;
        }
    }
}
