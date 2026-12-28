using System;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Raid
{
    using Character = global::Character;

    /// <summary>What people call out, over their heads and in the game's own letters.</summary>
    internal static class PersonSpeech
    {
        internal const string BackOff = "Back off!";
        internal const string LastWarning = "Last warning!";
        internal const string Attack = "Attack!";
        internal const string Help = "Help!";
        internal const string Free = "Get me out!";
        /// <summary>From one who has a score to settle.</summary>
        internal const string Grudge = "You!";
        internal const string Friend = "Hello, friend!";
        internal const string Seen = "There he is!";
        /// <summary>From a friend who comes along.</summary>
        internal const string ComesAlong = "I'm with you!";
        /// <summary>From one whose faction the player has turned against himself.</summary>
        internal const string LeavesTeam = "Not against my own!";

        // In a base:
        internal const string Intruder = "Intruder!";
        internal const string Thief = "Thief!";
        internal const string Gather = "Over here!";
        internal const string Charge = "Now!";
        internal const string Lost = "He's gone.";
        internal const string ToTheGates = "To the gates!";
        internal const string ChiefDead = "The chief is dead!";
        internal const string Food = "Food's ready!";
        internal const string Prayer = "Time to pray!";

        private const int ShortWord = 2;

        internal static void Say(Character speaker, string text)
        {
            try
            {
                if (speaker != null && speaker.alive && !speaker.dying && speaker.gameObject.activeInHierarchy && !string.IsNullOrEmpty(text))
                    SpeechPlace.Attach(global::Core.displayMessage(text, speaker.transform), speaker.transform);
            }
            catch (Exception ex)
            {
                Runtime.PluginServices.Diagnostics?.LogWarning("Encounters: a call could not be shown: " + ex.Message);
            }
        }

        /// <summary>"NE  31m  x3", as the team list shows it.</summary>
        private static readonly Regex Contact = new Regex(@"^([NESW]{1,2})\s+(\d+)m(?:\s+x(\d+))?$");
        private static readonly string[] Numbers = { "", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine" };
        private const int RoundTo = 5;

        private static string WayOf(char letter)
        {
            return letter == 'N' ? "north" : letter == 'S' ? "south" : letter == 'E' ? "east" : "west";
        }

        /// <summary>"NE  31m  x3" becomes "Three north-east, 30 meters!". As the game writes: "NO AMMO" becomes "No ammo". Directions like NE stay as they are.</summary>
        internal static string Spoken(string label)
        {
            Match contact = Contact.Match(label ?? string.Empty);
            if (contact.Success)
            {
                string way = string.Join("-", contact.Groups[1].Value.Length == 2
                    ? new[] { WayOf(contact.Groups[1].Value[0]), WayOf(contact.Groups[1].Value[1]) } : new[] { WayOf(contact.Groups[1].Value[0]) });
                int count = contact.Groups[3].Success ? int.Parse(contact.Groups[3].Value) : 1;
                int meters = Mathf.Max(RoundTo, Mathf.RoundToInt(int.Parse(contact.Groups[2].Value) / (float)RoundTo) * RoundTo);
                string said = (count > 1 ? (count < Numbers.Length ? Numbers[count] : "many") + " " : string.Empty) + way + ", " + meters + " meters!";
                return char.ToUpperInvariant(said[0]) + said.Substring(1);
            }

            string text = string.Join(" ", (label ?? string.Empty).Split(' ').Select(word => word.Length > ShortWord || word == "NO" || word == "IN" ? word.ToLowerInvariant() : word).ToArray());
            return text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text.Substring(1);
        }

        /// <summary>"ARTYOM K." becomes "Artyom K."</summary>
        internal static string NameOf(string name)
        {
            return string.Join(" ", (name ?? string.Empty).Split(' ').Select(word => word.Length > 1 ? char.ToUpperInvariant(word[0]) + word.Substring(1).ToLowerInvariant() : word).ToArray());
        }
    }
}
