using System;
using System.Collections.Generic;
using DarkwoodExtraction.Domain.Contracts;
using DarkwoodExtraction.Domain.Services;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Raid
{
    using Character = global::Character;
    using CustomCursorAction = global::CustomCursorAction;
    using EventTrigger = global::EventTrigger;
    using EventTriggers = global::EventTriggers;
    using GameEvent = global::GameEvent;
    using GameEvents = global::GameEvents;
    using InteractiveItem = global::InteractiveItem;
    using Inventory = global::Inventory;
    using Item = global::Item;
    using JournalNoteReference = global::JournalNoteReference;
    using OnSelected = global::OnSelected;
    using Selectable = global::Selectable;

    /// <summary>Takes note, photo and picture pickups out of the raid world, and thins out the mushrooms inside buildings.</summary>
    internal sealed class RaidLoreSweeper
    {
        private const int MushroomSeedSalt = 0x4D555348;
        private const string ExamineAction = "Examine";

        private readonly IDiagnosticsService _diagnostics;

        public int NotesRemoved { get; private set; }

        /// <summary>The object stays because an event may need it, or because it is furniture. It can no longer be used.</summary>
        public int NotesDefused { get; private set; }

        public int MushroomsRemoved { get; private set; }
        public int MushroomsKept { get; private set; }
        public int Failures { get; private set; }

        public RaidLoreSweeper(IDiagnosticsService diagnostics)
        {
            _diagnostics = diagnostics;
        }

        public void Sweep(ISectorContainment sector, float margin, int worldSeed, RaidSceneProbe probe)
        {
            foreach (JournalNoteReference note in RaidSceneProbe.FindInSector<JournalNoteReference>(sector, margin))
                Guard(note, () => RemoveNote(note, probe));
            foreach (InteractiveItem picture in RaidSceneProbe.FindInSector<InteractiveItem>(sector, margin))
                Guard(picture, () => RemovePicture(picture));

            System.Random rng = new System.Random(worldSeed ^ MushroomSeedSalt);
            foreach (Item item in RaidSceneProbe.FindInSector<Item>(sector, margin))
            {
                // Item.name hides the object's own name.
                if (!RaidLootPolicy.IsIndoorMushroom(item.gameObject.name))
                    continue;
                bool keep = rng.NextDouble() < RaidLootPolicy.IndoorMushroomKeepChance;
                Guard(item, () => ThinMushroom(item.gameObject, keep, probe));
            }
        }

        private void RemoveNote(JournalNoteReference note, RaidSceneProbe probe)
        {
            GameObject go = note.gameObject;
            if (IsOffLimits(go))
                return;

            // The note is only an extra on these, so the object itself stays as it is.
            if (go.GetComponent<Inventory>() != null || go.GetComponent<Character>() != null)
            {
                UnityEngine.Object.Destroy(note);
                NotesDefused++;
                return;
            }

            bool furniture = string.Equals(note.actionText, ExamineAction, StringComparison.OrdinalIgnoreCase);
            if (!furniture && !probe.IsNeededByEvents(go) && HasOnlyPickupEvents(go))
            {
                // Destroy works at the end of the frame. Darkwood destroys a collected note the same way.
                go.SetActive(false);
                UnityEngine.Object.Destroy(go);
                NotesRemoved++;
                return;
            }

            UnityEngine.Object.Destroy(note);
            RemovePrompt(go);
            if (!furniture)
            {
                foreach (Renderer renderer in go.GetComponentsInChildren<Renderer>(true))
                    renderer.enabled = false;
            }
            NotesDefused++;
        }

        /// <summary>A picture that fires events is a switch, and those keep working.</summary>
        private void RemovePicture(InteractiveItem picture)
        {
            if (IsOffLimits(picture.gameObject) || picture.onTrigger != null || picture.offTrigger != null)
                return;
            RemovePrompt(picture.gameObject);
            UnityEngine.Object.Destroy(picture);
            NotesDefused++;
        }

        private void ThinMushroom(GameObject go, bool keep, RaidSceneProbe probe)
        {
            if (keep || IsOffLimits(go) || probe.IsNeededByEvents(go))
            {
                MushroomsKept++;
                return;
            }

            // Switching it off is not enough: its location switches every object back on when the player enters.
            go.SetActive(false);
            UnityEngine.Object.Destroy(go);
            MushroomsRemoved++;
        }

        private static bool IsOffLimits(GameObject go)
        {
            return RaidSceneProbe.IsUnderEvents(go.transform) || LootService.IsInsidePlayerBase(go.transform);
        }

        /// <summary>True when the note's events only file it in the journal and remove the note itself.</summary>
        private static bool HasOnlyPickupEvents(GameObject note)
        {
            foreach (EventTriggers triggers in note.GetComponentsInChildren<EventTriggers>(true))
            {
                foreach (EventTrigger trigger in triggers.eventTriggers)
                {
                    if (trigger != null && (IsElsewhere(trigger.gameEvents, note) || IsElsewhere(trigger.gameEventsExit, note)
                        || IsElsewhere(trigger.gameEventsElse, note)))
                        return false;
                }
            }

            foreach (GameEvents group in note.GetComponentsInChildren<GameEvents>(true))
            {
                foreach (GameEvent gameEvent in group.events)
                {
                    if (gameEvent != null && !IsPickupEvent(gameEvent, note))
                        return false;
                }
            }

            return true;
        }

        private static bool IsElsewhere(GameEvents group, GameObject note)
        {
            return group != null && !group.transform.IsChildOf(note.transform);
        }

        private static bool IsPickupEvent(GameEvent gameEvent, GameObject note)
        {
            if (RaidLoreGuard.IsJournalEvent(gameEvent.type))
                return true;
            return gameEvent.type == GameEvent.Type.gameObject
                && !gameEvent.getTargetFromLocation && !gameEvent.getTargetGameObjectsFromParent
                && IsEmpty(gameEvent.targetUniqueObjects) && IsEmpty(gameEvent.locationObjects) && IsEmpty(gameEvent.prefabList)
                && !IsEmpty(gameEvent.targetGameObjects) && gameEvent.targetGameObjects.TrueForAll(t => t == null || t == note);
        }

        private static bool IsEmpty<T>(List<T> list)
        {
            return list == null || list.Count == 0;
        }

        /// <summary>Without a Selectable the player cannot select the object. It stays solid.</summary>
        private static void RemovePrompt(GameObject go)
        {
            Item item = go.GetComponent<Item>();
            if (item != null)
                item.isSelectable = false;
            foreach (Component prompt in new Component[] { go.GetComponent<Selectable>(), go.GetComponent<CustomCursorAction>(), go.GetComponent<OnSelected>() })
            {
                if (prompt != null)
                    UnityEngine.Object.Destroy(prompt);
            }
        }

        private void Guard(Component target, Action action)
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                Failures++;
                _diagnostics?.LogWarning("Loot: '" + target.gameObject.name + "' skipped by the lore sweep: " + ex.Message);
            }
        }
    }
}
