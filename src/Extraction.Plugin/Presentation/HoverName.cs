using DarkwoodExtraction.Plugin.Hideout;
using DarkwoodExtraction.Plugin.Raid;
using DarkwoodExtraction.Plugin.Runtime;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Presentation
{
    using Character = global::Character;
    using Player = global::Player;

    /// <summary>
    /// The name of whoever the pointer is on, in the game's own text at the pointer and in the color of his faction.
    /// Nobody carries a label.
    /// </summary>
    internal sealed class HoverName
    {
        private const float WorldRange = 700f;
        private const float Reach = 42f;
        /// <summary>At night a man away from any light is only a shape beyond this.</summary>
        private const float DarkRange = 220f;
        private const int SightRays = 16;

        private bool _shown;
        private Color _before;

        internal void Tick(bool visible)
        {
            Player player = Player.Instance;
            GameObject label = player != null ? player.MouseText : null;
            tk2dTextMesh text = label != null ? label.GetComponent<tk2dTextMesh>() : null;
            if (text == null)
            {
                _shown = false;
                return;
            }

            Character character = visible ? Pointed(player) : null;
            if (character == null)
            {
                Clear(player, label, text);
                return;
            }

            if (!_shown)
                _before = text.color;
            _shown = true;
            RaidEncounterIdentity identity = character.GetComponent<RaidEncounterIdentity>();
            string name = EncounterDirector.HoverNameOf(character);
            if (!identity.IsTeammate && identity.IsFriend && EncounterDirector.IsFighting(character))
                name += ", fighting";
            if (text.text != name)
                text.text = name;
            text.color = FactionCombatAdapter.GetFactionAccentColor(identity.FactionId);
            if (!label.activeSelf)
                label.SetActive(true);
        }

        private void Clear(Player player, GameObject label, tk2dTextMesh text)
        {
            if (!_shown)
                return;
            _shown = false;
            text.color = _before;
            // Whatever the game has selected by now shows its own name.
            if (player.selectedObject == null || player.selectedObject.GetComponentInParent<RaidEncounterIdentity>() != null)
                label.SetActive(false);
        }

        private static Character Pointed(Player player)
        {
            if (player.Inventory != null && player.Inventory.open || player.inMenu())
                return null;
            // Anything the game lets the player use comes first.
            if (player.selectedObject != null && player.selectedObject.GetComponentInParent<RaidEncounterIdentity>() == null)
                return null;
            IEnumerable<Character> people = People();
            Vector3 pointer = global::Core.mouseWorldPosition(true), here = player.transform.position;
            Character closest = null;
            float least = Reach;
            foreach (Character one in people)
            {
                if (one == null || !one.alive || one.dying || !one.gameObject.activeInHierarchy)
                    continue;
                float distance = RaidWorldUtil.FlatDistance(one.transform.position, pointer);
                if (distance >= least || RaidWorldUtil.FlatDistance(one.transform.position, here) > WorldRange || one.GetComponent<RaidEncounterIdentity>()?.Person == null)
                    continue;
                least = distance;
                closest = one;
            }

            return closest != null && Sees(player, closest) ? closest : null;
        }

        private static IEnumerable<Character> People()
        {
            EncounterDirector raid = PluginServices.IsInExtractionHideout ? null : PluginServices.Encounters as EncounterDirector;
            if (raid != null)
                return raid.People();
            IEnumerable<Character> own = PluginServices.Team != null ? PluginServices.Team.Mates.Where(mate => mate != null).Select(mate => mate.Character) : Enumerable.Empty<Character>();
            HideoutSiegeDirector siege = PluginServices.IsInSiege ? PluginServices.SiegeDirector as HideoutSiegeDirector : null;
            return siege != null ? siege.GetActiveHostileCharacters().Concat(own) : own;
        }

        /// <summary>The pointer must not find anybody the player cannot see.</summary>
        private static bool Sees(Player player, Character one)
        {
            Vector3 there = one.transform.position;
            if (!global::Core.isDay() && RaidWorldUtil.FlatDistance(there, player.transform.position) > DarkRange && !global::Core.isInLight(there, false))
                return false;
            return player.canSee(player.transform, one.transform, SightRays * 2);
        }
    }
}
