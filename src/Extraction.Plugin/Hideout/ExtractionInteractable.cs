using System.Collections.Generic;
using DarkwoodExtraction.Domain.Raids;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Hideout
{
    /// <summary>
    /// Marks a world object as an extraction interaction point. The object also carries a native
    /// <see cref="Selectable"/> and <see cref="Item"/> so Darkwood's own cursor finds and clicks it.
    /// </summary>
    public class ExtractionInteractable : MonoBehaviour
    {
        // Player.getSelectedObject raycasts against exactly these layers.
        private const int NativeSelectableMask = 44165633;

        public InteractionKind Kind;
        public string TargetId;
        public string SessionId;
        public string PromptText;

        /// <summary>
        /// Finds the live marker for a clicked object. Prefabs may carry their collider or Item on a
        /// different level than the marker, so the parents and then the children are searched too.
        /// </summary>
        internal static ExtractionInteractable Resolve(Component component)
        {
            if (component == null)
                return null;
            var own = component.GetComponent<ExtractionInteractable>();
            if (IsLive(own))
                return own;
            // The bench keeps its native behaviour even when a station prop is nested near it.
            if (component.GetComponent<Workbench>() != null)
                return null;
            var parent = component.GetComponentInParent<ExtractionInteractable>();
            if (IsLive(parent))
                return parent;
            var child = component.GetComponentInChildren<ExtractionInteractable>();
            return IsLive(child) ? child : null;
        }

        private static bool IsLive(ExtractionInteractable marker)
        {
            return marker != null && marker.isActiveAndEnabled;
        }

        public static ExtractionInteractable EnsureSelectableProxy(
            GameObject go,
            InteractionKind kind,
            string targetId,
            string sessionId,
            string promptText,
            float radius)
        {
            if (go == null)
                return null;

            // Native characters are selected and clicked through their NPC, never through an Item.
            if (go.GetComponent<Character>() != null || go.GetComponent<NPC>() != null)
            {
                if (go.GetComponent<Collider>() == null)
                    EnsureCollider(go, radius);
                EnsureSelectable(go);
                return Attach(go, kind, targetId, sessionId, promptText);
            }

            var item = go.GetComponent<Item>();
            bool isNewItem = item == null;
            bool wasActive = go.activeSelf;

            // Item.Awake caches Selectable and the collider, so a new Item must wake up last.
            if (isNewItem && wasActive)
                go.SetActive(false);

            try
            {
                EnsureLayer(go, isNewItem);
                EnsureCollider(go, radius);

                EnsureSelectable(go);

                if (isNewItem)
                {
                    item = go.AddComponent<Item>();
                    item.name = "extraction_" + kind;
                    item.maxHealth = 100;
                    item.health = 100;
                    item.draggable = false;
                    if (item.particlesWhileOn == null)
                        item.particlesWhileOn = new List<ParticleSystem>();
                    if (item.gameObjectsToDeactivateWhilePlacing == null)
                        item.gameObjectsToDeactivateWhilePlacing = new List<GameObject>();
                }

                item.isSelectable = true;
                item.destructible = false;

                if (isNewItem)
                {
                    var body = go.GetComponent<Rigidbody>();
                    if (body != null)
                        body.isKinematic = true;
                }

                return Attach(go, kind, targetId, sessionId, promptText);
            }
            finally
            {
                if (isNewItem && wasActive)
                    go.SetActive(true);
            }
        }

        internal static void EnsureSelectable(GameObject go)
        {
            var selectable = go.GetComponent<Selectable>();
            if (selectable == null)
                selectable = go.AddComponent<Selectable>();
            // Selectable.requirementsMet dereferences this list without a null check.
            if (selectable.requirements == null)
                selectable.requirements = new List<EventTriggerRequirement>();
            selectable.requirements.Clear();
            selectable.inverseRequirements = false;
            selectable.enabled = true;
        }

        private static ExtractionInteractable Attach(
            GameObject go, InteractionKind kind, string targetId, string sessionId, string promptText)
        {
            var interactable = go.GetComponent<ExtractionInteractable>();
            if (interactable == null)
                interactable = go.AddComponent<ExtractionInteractable>();
            interactable.Kind = kind;
            interactable.TargetId = targetId;
            interactable.SessionId = sessionId;
            interactable.PromptText = promptText;
            interactable.enabled = true;
            return interactable;
        }

        private static void EnsureLayer(GameObject go, bool isNewItem)
        {
            bool selectableLayer = (NativeSelectableMask & (1 << go.layer)) != 0;
            // Layer 0 is technically selectable but also blocks sight lines, so new proxies leave it.
            if (selectableLayer && !(isNewItem && go.layer == 0))
                return;

            int layer = LayerMask.NameToLayer("Furniture");
            if (layer < 0 || (NativeSelectableMask & (1 << layer)) == 0)
                layer = LayerMask.NameToLayer("ClickSensor");
            go.layer = layer >= 0 ? layer : 0;
        }

        private static void EnsureCollider(GameObject go, float radius)
        {
            var existing = go.GetComponent<Collider>();
            if (existing != null)
            {
                existing.enabled = true;
                return;
            }

            var scale = go.transform.lossyScale;
            float largest = Mathf.Max(Mathf.Abs(scale.x), Mathf.Abs(scale.y), Mathf.Abs(scale.z));
            var sphere = go.AddComponent<SphereCollider>();
            sphere.isTrigger = true;
            sphere.radius = Mathf.Max(1f, radius) / Mathf.Max(0.0001f, largest);
        }
    }
}
