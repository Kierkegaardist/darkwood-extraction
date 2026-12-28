using System.Collections;
using DarkwoodExtraction.Plugin.Runtime;
using HarmonyLib;

namespace DarkwoodExtraction.Plugin.Raid
{
    using GameEvent = global::GameEvent;
    using Inventory = global::Inventory;
    using Journal = global::Journal;
    using JournalNote = global::JournalNote;
    using JournalNoteReference = global::JournalNoteReference;

    /// <summary>Catches what the sweep at raid start cannot see: notes that appear later or come from events.</summary>
    internal static class RaidLoreGuard
    {
        public static bool IsActive
        {
            get { return PluginServices.IsInExtractionRun && !PluginServices.IsInExtractionHideout; }
        }

        public static bool IsJournalEvent(GameEvent.Type type)
        {
            return type == GameEvent.Type.addJournalItem || type == GameEvent.Type.addAllJournalItems;
        }

        /// <summary>Stands in for a blocked coroutine; StartCoroutine() must never be handed null.</summary>
        public static IEnumerator EmptyCoroutine()
        {
            yield break;
        }
    }

    /// <summary>
    /// TransitionContainmentPatches has a prefix on the same method. The two handle different event types and leave
    /// the result alone for all others, so their order does not matter.
    /// </summary>
    [HarmonyPatch(typeof(GameEvent), "fire", new[] { typeof(UnityEngine.GameObject) })]
    internal static class JournalEventFirePatch
    {
        private static bool Prefix(GameEvent __instance, ref IEnumerator __result)
        {
            if (!RaidLoreGuard.IsActive || __instance == null || !RaidLoreGuard.IsJournalEvent(__instance.type))
                return true;
            __result = RaidLoreGuard.EmptyCoroutine();
            return false;
        }
    }

    [HarmonyPatch(typeof(JournalNoteReference), "pickup", new[] { typeof(bool), typeof(bool) })]
    internal static class JournalNotePickupPatch
    {
        private static bool Prefix()
        {
            return !RaidLoreGuard.IsActive;
        }
    }

    [HarmonyPatch(typeof(Journal), "showNote", new[] { typeof(JournalNote.Note) })]
    internal static class JournalShowNotePatch
    {
        private static bool Prefix()
        {
            return !RaidLoreGuard.IsActive;
        }
    }

    [HarmonyPatch(typeof(Inventory), "addJournalItem", new[] { typeof(string), typeof(bool), typeof(bool) })]
    internal static class AddJournalItemPatch
    {
        private static bool Prefix(ref Inventory.JournalItemReturn __result)
        {
            if (!RaidLoreGuard.IsActive)
                return true;
            // Callers read the result without a null check.
            __result = new Inventory.JournalItemReturn();
            return false;
        }
    }

    /// <summary>Characters spawned after the sweep fill their slots here.</summary>
    [HarmonyPatch(typeof(Inventory), "init", new[] { typeof(bool), typeof(bool) })]
    internal static class LateInventoryPatch
    {
        private static void Postfix(Inventory __instance)
        {
            if (RaidLoreGuard.IsActive)
                (PluginServices.LootService as LootService)?.PurgeLateCharacter(__instance);
        }
    }
}
