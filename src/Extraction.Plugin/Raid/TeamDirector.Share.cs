using System.Linq;
using DarkwoodExtraction.Domain.Services;
using DarkwoodExtraction.Plugin.Darkwood.Inventory;
using DarkwoodExtraction.Plugin.Runtime;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Raid
{
    using Player = global::Player;

    /// <summary>The men share rounds and bandages, and the player hands them rounds.</summary>
    internal sealed partial class TeamDirector
    {
        private const float ShareDistance = 900f;
        /// <summary>For a man who holds his position or defends the house.</summary>
        private const float ShareNearby = 420f;
        private const float ShareReach = 85f;
        private const float HandSeconds = 1.5f;
        private const float DressSeconds = 4f;
        private const float SharePauseSeconds = 1f;

        /// <summary>The player is about to hand over rounds instead of a bandage.</summary>
        public bool GivesRounds { get; private set; }

        public int HandfulRounds
        {
            get
            {
                Player player = Player.Instance;
                return Patient == null || player == null ? 0 : HandfulFor(Patient, player) * TeamSharing.PerItem(Patient.Weapon);
            }
        }

        // ---- man to man ----

        /// <summary>Brings a bandage or rounds to whoever needs them more. True while he is busy with it.</summary>
        private bool TryShare(TeamMate mate, float elapsed, out Vector3 spot, out Vector3 view)
        {
            spot = view = Vector3.zero;
            bool stays = mate.Order == MateOrder.Hold || mate.Order == MateOrder.Home;
            if (!InDanger || !stays && mate.Order != MateOrder.Follow || mate.RunsPlan)
            {
                mate.StopSharing();
                return false;
            }

            Vector3 here = mate.transform.position;
            float reach = stays ? ShareNearby : ShareDistance;
            if (mate.Receiver == null || !NeedsFrom(mate, mate.Receiver) || RaidWorldUtil.FlatDistance(mate.Receiver.transform.position, here) > reach * 1.3f)
            {
                mate.StopSharing();
                if (Time.time < mate.NextShareAt)
                    return false;
                mate.NextShareAt = Time.time + SharePauseSeconds;
                mate.Receiver = _mates.Where(one => one != null && RaidWorldUtil.FlatDistance(one.transform.position, here) < reach && NeedsFrom(mate, one)
                        && !_mates.Exists(other => other != mate && other.Receiver == one))
                    .OrderBy(one => NeedsDressing(one) ? 0 : 1).ThenBy(one => RaidWorldUtil.FlatDistance(one.transform.position, here)).FirstOrDefault();
                if (mate.Receiver == null)
                    return false;
                mate.Settled = false;
            }

            TeamMate receiver = mate.Receiver;
            view = receiver.transform.position - here;
            view.y = 0f;
            float distance = view.magnitude;
            if (distance > ShareReach)
            {
                mate.ShareFor = 0f;
                mate.Settled = false;
                spot = receiver.transform.position - view / distance * CloseTo(ShareReach);
                return true;
            }

            spot = here;
            mate.ShareFor += elapsed;
            bool dresses = mate.HasBandage && NeedsDressing(receiver);
            if (mate.ShareFor < (dresses ? DressSeconds * RaidPeople.BandageTime(mate.Identity) : HandSeconds))
                return true;
            mate.StopSharing();
            if (dresses)
            {
                mate.UseBandage();
                mate.Aid++;
                Dress(receiver);
                EndBreakOff(receiver);
                PluginServices.Coordinator?.NotifyContractToast(receiver.Person.Name + ": BANDAGED  \u2022  " + mate.Person.Name);
                return false;
            }

            int items = TeamSharing.ItemsToShare(mate.Weapon, mate.Rounds, receiver.Weapon, receiver.Rounds);
            int given = items * TeamSharing.PerItem(mate.Weapon);
            mate.Rounds -= given;
            mate.RoundsGiven += given;
            Load(receiver, items, mate.Person.Name);
            return false;
        }

        /// <summary>He stops up to ArriveReach short of where he is sent, and has to be in reach even then.</summary>
        private static float CloseTo(float reach)
        {
            return Mathf.Max(0f, reach - ArriveReach - 5f);
        }

        private bool NeedsFrom(TeamMate mate, TeamMate other)
        {
            if (other == null || other == mate || !other.IsUp || other.Down || other.Lying || other.Missing)
                return false;
            return mate.HasBandage && NeedsDressing(other)
                || TeamSharing.ItemsToShare(mate.IsGuest ? null : mate.Weapon, mate.Rounds, other.IsGuest ? null : other.Weapon, other.Rounds) > 0;
        }

        /// <summary>Badly hurt, and nothing left to see to it himself.</summary>
        private static bool NeedsDressing(TeamMate mate)
        {
            return mate.Hurt && !mate.HasBandage && mate.MendFor <= 0f;
        }

        private static void Load(TeamMate mate, int items, string from)
        {
            int rounds = items * TeamSharing.PerItem(mate.Weapon);
            mate.Rounds += rounds;
            mate.FoundRounds += rounds;
            PluginServices.Coordinator?.NotifyContractToast(mate.Person.Name + ": +" + rounds + " RDS" + (from.Length > 0 ? "  \u2022  " + from : string.Empty));
        }

        // ---- the player to a man ----

        private static int HandfulFor(TeamMate mate, Player player)
        {
            if (!mate.IsUp || mate.Down || mate.Lying || mate.Missing || mate.IsGuest || mate.Weapon == null || !mate.Weapon.IsGun
                || TeamSharing.Handful(mate.Weapon, mate.Rounds, int.MaxValue) <= 0)
                return 0;
            int owned = LiveAmmo.Carried(mate.Weapon.AmmoTypeId);
            if (mate.Weapon.UsesMagazines)
                owned = owned * mate.Weapon.RoundsPerItem + LiveAmmo.Carried(mate.Weapon.LooseTypeId);
            return TeamSharing.Handful(mate.Weapon, mate.Rounds, owned);
        }

        /// <summary>Nobody close by could be bandaged, but someone could do with rounds.</summary>
        private void OfferRounds(Player player, Vector3 here)
        {
            TeamMate low = _mates.Where(one => one != null && RaidWorldUtil.FlatDistance(one.transform.position, here) <= AidReach && HandfulFor(one, player) > 0)
                .OrderBy(one => one.Rounds).FirstOrDefault();
            if (low == null)
                return;
            Patient = low;
            GivesRounds = true;
        }

        internal int HandfulRoundsFor(TeamMate mate)
        {
            Player player = Player.Instance;
            return mate == null || player == null ? 0 : HandfulFor(mate, player) * TeamSharing.PerItem(mate.Weapon);
        }

        internal int GiveRoundsTo(TeamMate mate)
        {
            Player player = Player.Instance;
            if (mate == null || player == null)
                return 0;
            int before = mate.Rounds;
            HandRounds(mate, player);
            return mate.Rounds - before;
        }

        internal bool CanGiveBandageTo(TeamMate mate, out string refusal)
        {
            refusal = string.Empty;
            if (mate == null || mate.IsGuest)
            {
                refusal = "UNAVAILABLE";
                return false;
            }

            if (mate.Bandages >= Config.MaxBandages)
            {
                refusal = "FULL";
                return false;
            }

            Player player = Player.Instance;
            bool has = player != null && player.Inventory != null
                && (player.Inventory.getItemAmount(Config.BandageTypeId) > 0
                    || (player.Hotbar != null && player.Hotbar.getItemAmount(Config.BandageTypeId) > 0));
            if (!has)
            {
                refusal = "NEEDS 1 BANDAGE";
                return false;
            }

            return true;
        }

        internal bool GiveBandageTo(TeamMate mate)
        {
            string refusal;
            Player player = Player.Instance;
            if (!CanGiveBandageTo(mate, out refusal) || player == null)
                return false;
            if (player.Inventory.removeItemAmountFromPlayer(Config.BandageTypeId, 1, false) <= 0)
                return false;
            mate.Bandages++;
            PluginServices.Coordinator?.NotifyContractToast(mate.Person.Name + ": +1 BANDAGE");
            return true;
        }

        internal bool CanNursePlayer(TeamMate mate)
        {
            Player player = Player.Instance;
            return mate != null && mate.HasBandage && player != null && player.alive && player.health < player.maxHealth * FullHealth;
        }

        internal void OrderNurseFrom(TeamMate mate)
        {
            if (!CanNursePlayer(mate))
                return;
            foreach (TeamMate one in _mates)
                one.Nurses = one == mate;
            mate.HelpFor = 0f;
            mate.Settled = false;
        }

        private static void HandRounds(TeamMate mate, Player player)
        {
            int items = HandfulFor(mate, player);
            var magazine = mate.Weapon != null && mate.Weapon.UsesMagazines ? LiveAmmo.Magazine(mate.Weapon.AmmoTypeId) : null;
            if (items > 0)
                items = magazine != null ? LiveAmmo.Draw(magazine, items) : player.Inventory.removeItemAmountFromPlayer(mate.Weapon.AmmoTypeId, items, false);
            if (items > 0)
                Load(mate, items, string.Empty);
        }
    }
}
