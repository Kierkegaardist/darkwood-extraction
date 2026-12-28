using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Services;
using DarkwoodExtraction.Plugin.Runtime;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Raid
{
    using Character = global::Character;

    /// <summary>
    /// Men who went missing in this sector while they were on their own. They lie somewhere until the player or one of
    /// his men gets them up with a bandage, and then belong to the squad.
    /// </summary>
    internal sealed partial class TeamDirector
    {
        private void PlaceMissing(CampaignProfile profile, Vector3 spawn)
        {
            EncounterDirector encounters = PluginServices.Encounters as EncounterDirector;
            string sector = profile?.ActiveRun?.SectorId;
            int placed = 0;
            foreach (Person person in TripPolicy.MissingIn(profile, sector))
            {
                Vector3 at;
                TeamMate mate = encounters != null && encounters.TryFindLostPlace(spawn, person.Id, out at) ? Spawn(person, at) : null;
                if (mate == null)
                {
                    _diagnostics?.LogWarning(LogTag + "no place for " + person.Name + ", who is missing here.");
                    continue;
                }

                placed++;
                mate.Order = MateOrder.Follow;
                mate.Missing = true;
                mate.Down = true;
                // Long enough to lie still.
                mate.DownFor = 1f;
                PutDown(mate);
                Collapse(mate);
                encounters.SleepWhileFar(mate.Character);
                mate.Pin = RaidWorldUtil.AddMapPin(mate.gameObject, "MISSING: " + person.Name);
            }

            if (placed > 0)
                PluginServices.Coordinator?.NotifyContractToast("MISSING HERE: " + placed + "  \u2022  MAP " + Presentation.ModKeys.NativeTag("Map", "M"));
        }

        private static void PutDown(TeamMate mate)
        {
            Character character = mate.Character;
            character.health = 1f;
            character.target = null;
            character.superTarget = null;
            character.dontMoveTemporary = false;
            character.setBehaviour(Character.Behaviour.idle, true);
            character.invulnerable = true;
            character.ignoreMe = true;
            SetBody(mate, false);
        }

        private static void Found(TeamMate mate)
        {
            mate.Missing = false;
            mate.Rescued = true;
            RaidWorldUtil.RemoveMapPin(mate.Pin);
            mate.Pin = null;
        }
    }
}
