using System;
using System.Collections.Generic;
using DarkwoodExtraction.Domain.Contracts;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Raid
{
    using CullableObject = global::CullableObject;
    using GameEvent = global::GameEvent;
    using GameEvents = global::GameEvents;
    using Location = global::Location;
    using UniqueObject = global::UniqueObject;

    /// <summary>Questions about native raid objects. Distant locations are inactive, so nothing here relies on active objects.</summary>
    internal sealed class RaidSceneProbe
    {
        private const string EventsRootName = "Events";

        /// <summary>Everything an event on another object points at.</summary>
        private readonly HashSet<GameObject> _eventTargets = new HashSet<GameObject>();

        public RaidSceneProbe()
        {
            foreach (GameEvents group in Resources.FindObjectsOfTypeAll<GameEvents>())
            {
                if (group == null || group.events == null || !group.gameObject.scene.IsValid())
                    continue;
                foreach (GameEvent gameEvent in group.events)
                {
                    if (gameEvent == null)
                        continue;
                    foreach (GameObject target in gameEvent.targetGameObjects ?? new List<GameObject>())
                        AddTarget(group, target);
                    AddTarget(group, gameEvent.sourceTransform != null ? gameEvent.sourceTransform.gameObject : null);
                    AddTarget(group, gameEvent.targetTransform != null ? gameEvent.targetTransform.gameObject : null);
                }
            }
        }

        private void AddTarget(GameEvents owner, GameObject target)
        {
            if (target != null && target != owner.gameObject)
                _eventTargets.Add(target);
        }

        /// <summary>An event elsewhere uses the object, so it has to stay.</summary>
        public bool IsNeededByEvents(GameObject go)
        {
            return _eventTargets.Contains(go) || go.GetComponent<UniqueObject>() != null;
        }

        /// <summary>Objects of the sector in a fixed order, so a seed always gives the same result.</summary>
        public static List<T> FindInSector<T>(ISectorContainment sector, float margin) where T : Component
        {
            List<T> found = new List<T>();
            foreach (T component in Resources.FindObjectsOfTypeAll<T>())
            {
                // Prefab assets are listed too; they belong to no scene.
                if (component == null || !component.gameObject.scene.IsValid())
                    continue;
                Vector3 position = component.transform.position;
                if (sector.IsPointInSector(position.x, position.z, margin))
                    found.Add(component);
            }

            found.Sort(CompareByPlace);
            return found;
        }

        public static int CompareByPlace(Component a, Component b)
        {
            Vector3 pa = a.transform.position;
            Vector3 pb = b.transform.position;
            int byX = pa.x.CompareTo(pb.x);
            if (byX != 0)
                return byX;
            int byZ = pa.z.CompareTo(pb.z);
            return byZ != 0 ? byZ : string.CompareOrdinal(a.name, b.name);
        }

        /// <summary>GetComponentInParent skips inactive parents, so this walks up by hand.</summary>
        public static T FindInParents<T>(Transform transform) where T : Component
        {
            for (Transform current = transform; current != null; current = current.parent)
            {
                T component = current.GetComponent<T>();
                if (component != null)
                    return component;
            }

            return null;
        }

        public static bool IsUnderEvents(Transform transform)
        {
            for (Transform current = transform; current != null; current = current.parent)
            {
                if (string.Equals(current.name, EventsRootName, StringComparison.OrdinalIgnoreCase))
                    return true;
            }

            return false;
        }

        /// <summary>
        /// True when the object, or a parent, was switched off by its designer and waits for a story event. A
        /// location left by the player switches off its own list of objects, and the world grid does the same with
        /// what is registered there; those come back by themselves.
        /// </summary>
        public static bool IsDormant(Transform transform)
        {
            List<Location> locations = new List<Location>();
            for (Transform current = transform; current != null; current = current.parent)
            {
                Location location = current.GetComponent<Location>();
                if (location != null)
                    locations.Add(location);
            }

            for (Transform current = transform; current != null; current = current.parent)
            {
                GameObject go = current.gameObject;
                if (go.activeSelf || go.GetComponent<Location>() != null || go.GetComponent<CullableObject>() != null)
                    continue;
                if (!locations.Exists(l => l.objects != null && l.objects.Contains(go)))
                    return true;
            }

            return false;
        }
    }
}
