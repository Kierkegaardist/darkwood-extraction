using System.Collections.Generic;

namespace DarkwoodExtraction.Plugin.Darkwood.Inventory
{
    /// <summary>
    /// Replaces native item texts that are spoken by the story's protagonist, or that contradict what the item does in
    /// this mode. The game's text table outlives scenes, so the originals are put back for the base game.
    /// The Language class itself is never patched: that could start it before the game's resources are ready.
    /// </summary>
    internal static class ItemTextOverrides
    {
        private const string Sheet = "Items";

        private static readonly Dictionary<string, string> Texts = new Dictionary<string, string>
        {
            { "old_medical_bag_name", "Field Doctor's Case" }, // as in items.json
            { "old_medical_bag_desc", "" },
            { "zenit_desc", "" },
            { "notatnik_doktora_01_desc", "" },
            { "gps_ear_desc", "" },
            { "gps_nose_desc", "" },
            { "gps_finger_desc", "" },
            { "key_dream_tutorial_desc", "" },
            // Says that the key is useless, but here it opens a vault.
            { "key_bunker_01_maskFamily_desc", "" }
        };

        private static readonly Dictionary<string, string> Added = new Dictionary<string, string>
        {
            { SmallRound.TypeId + "_name", SmallRound.Name },
            { SmallRound.TypeId + "_desc", "" }
        };

        private static readonly Dictionary<string, string> Originals = new Dictionary<string, string>();
        private static Dictionary<string, string> _table;

        /// <summary>Safe to repeat. Switching the language loads a new table, which the next call covers.</summary>
        public static void Apply()
        {
            var table = Language.GetAllKeysForSheet(Sheet);
            if (ReferenceEquals(table, _table))
                return;
            Originals.Clear();
            _table = table;
            foreach (var pair in Texts)
            {
                if (!table.TryGetValue(pair.Key, out var original))
                    continue;
                Originals[pair.Key] = original;
                table[pair.Key] = pair.Value;
            }
            foreach (var pair in Added)
                table[pair.Key] = pair.Value;
        }

        public static void Restore()
        {
            if (_table == null)
                return;
            foreach (var pair in Originals)
                _table[pair.Key] = pair.Value;
            foreach (var key in Added.Keys)
                _table.Remove(key);
            Originals.Clear();
            _table = null;
        }
    }
}
